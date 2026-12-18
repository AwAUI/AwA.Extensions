// Full C# Dev Kit Solution Explorer TreeDataProvider ("C# 项目详细信息"):
// Solution -> Nested Solution Folders -> Projects ->
//   [依赖项 (框架 / 包 + 递归传递依赖 / 项目 / 分析器), 属性 (launchSettings.json), 源文件目录与文件].

import { execFile } from 'node:child_process';
import { existsSync, readdirSync, statSync } from 'node:fs';
import { basename, dirname, extname, join, resolve } from 'node:path';
import { promisify } from 'node:util';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { Event, TreeDataProvider, TreeItem } from '../host/vscodeTypes.ts';
import { detectCSharpTooling } from '../server/serverDetector.ts';

const execFileAsync = promisify(execFile);
import {
	loadProjectAssetsGraph,
	type AnalyzerReferenceInfo,
	type PackageDependencyNode,
	type ProjectAssetsGraph,
	type TargetFrameworkAssetsGraph,
} from '../solution/assetsGraphParser.ts';
import {
	getSavedLaunchProfile,
	loadProjectLaunchSettings,
	type LaunchProfileInfo,
} from '../solution/launchSettingsParser.ts';
import type { ParsedProject, ParsedSolution } from '../solution/solutionParser.ts';
import type { CSharpWorkspaceModel, WorkspaceModelSnapshot } from '../solution/workspaceModel.ts';

export const STATE_STARTUP_PROJECT = 'awacode.csharp.startupProject';

const IGNORED_FS_ENTRIES = new Set([
	'bin',
	'obj',
	'.git',
	'.vs',
	'.idea',
	'node_modules',
	'TestResults',
	'.DS_Store',
	'Thumbs.db',
]);

export type SolutionTreeNodeKind =
	| 'solution'
	| 'solutionFolder'
	| 'project'
	| 'dependenciesRoot'
	| 'tfmGroup'
	| 'frameworksGroup'
	| 'frameworkItem'
	| 'packagesGroup'
	| 'packageItem'
	| 'projectRefsGroup'
	| 'projectRefItem'
	| 'analyzersGroup'
	| 'analyzerPackageGroup'
	| 'analyzerItem'
	| 'propertiesRoot'
	| 'launchProfileItem'
	| 'directory'
	| 'file'
	| 'info';

export interface SolutionTreeNode {
	id: string;
	kind: SolutionTreeNodeKind;
	label: string;
	description?: string;
	tooltip?: string;
	collapsible: 'none' | 'collapsed' | 'expanded';
	contextValue: string;
	iconId: string;
	filePath?: string;
	projectPath?: string;
	solutionPath?: string;
	folderPath?: string;
	tfm?: string;
	packageNode?: PackageDependencyNode;
	assetsGraph?: ProjectAssetsGraph;
	targetGraph?: TargetFrameworkAssetsGraph;
	analyzers?: AnalyzerReferenceInfo[];
	launchProfile?: LaunchProfileInfo;
	project?: ParsedProject;
	solution?: ParsedSolution;
}

function normalizeFolderPath(raw: string | null | undefined): string {
	if (!raw) return '/';
	const clean = raw.replace(/\\/g, '/').replace(/^\/+|\/+$/g, '');
	return clean ? `/${clean}/` : '/';
}

function parentFolderPath(folderPath: string): string {
	const trimmed = folderPath.replace(/^\/+|\/+$/g, '');
	if (!trimmed) return '/';
	const idx = trimmed.lastIndexOf('/');
	return idx < 0 ? '/' : `/${trimmed.slice(0, idx)}/`;
}

function collectAllFolderPaths(solution: ParsedSolution): Set<string> {
	const set = new Set<string>();
	const addWithAncestors = (fp: string | null | undefined) => {
		let cur = normalizeFolderPath(fp);
		while (cur !== '/') {
			set.add(cur);
			cur = parentFolderPath(cur);
		}
	};
	for (const f of solution.folders) addWithAncestors(f.path);
	for (const p of solution.projects) addWithAncestors(p.folderPath);
	return set;
}

function iconForFile(filePath: string): string {
	const ext = extname(filePath).toLowerCase();
	if (ext === '.cs' || ext === '.csx') return 'symbol-class';
	if (ext === '.razor' || ext === '.cshtml' || ext === '.awaui') return 'code';
	if (ext === '.csproj' || ext === '.fsproj' || ext === '.props' || ext === '.targets') return 'file-code';
	if (ext === '.json') return 'json';
	if (ext === '.md') return 'markdown';
	return 'file';
}

export class SolutionExplorerProvider implements TreeDataProvider<SolutionTreeNode> {
	private readonly runtime: HostRuntime;
	private readonly workspaceModel: CSharpWorkspaceModel;
	private readonly emitter;
	private readonly assetsCache = new Map<string, ProjectAssetsGraph>();
	private snapshot: WorkspaceModelSnapshot | null = null;
	public readonly onDidChangeTreeData: Event<SolutionTreeNode | undefined | null | void>;

	constructor(runtime: HostRuntime, workspaceModel: CSharpWorkspaceModel) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.emitter = runtime.createEventEmitter<SolutionTreeNode | undefined | null | void>();
		this.onDidChangeTreeData = this.emitter.event;
	}

	public refresh(explicitRoots?: string[]): WorkspaceModelSnapshot {
		this.assetsCache.clear();
		const settings = this.runtime.getSettings();
		const roots = explicitRoots ?? this.runtime.getWorkspaceRoots();
		this.snapshot = this.workspaceModel.scan(roots, {
			workspaceState: this.runtime.context.workspaceState,
			defaultSolutionSetting: settings.defaultSolution,
			defaultConfiguration: settings.buildConfiguration,
			defaultTargetFramework: settings.targetFramework,
		});
		this.emitter.fire(undefined);
		return this.snapshot;
	}

	public async refreshAsync(explicitRoots?: string[], signal?: AbortSignal): Promise<WorkspaceModelSnapshot | null> {
		const settings = this.runtime.getSettings();
		const roots = explicitRoots ?? this.runtime.getWorkspaceRoots();
		const scanned = await this.workspaceModel.scanAsync(roots, {
			workspaceState: this.runtime.context.workspaceState,
			defaultSolutionSetting: settings.defaultSolution,
			defaultConfiguration: settings.buildConfiguration,
			defaultTargetFramework: settings.targetFramework,
			signal,
		});
		if (!scanned || signal?.aborted) {
			return null;
		}
		this.assetsCache.clear();
		this.snapshot = scanned;
		this.emitter.fire(undefined);
		return scanned;
	}

	public applySnapshot(nextSnapshot: WorkspaceModelSnapshot): void {
		this.assetsCache.clear();
		this.snapshot = nextSnapshot;
		this.emitter.fire(undefined);
	}

	public getStartupProjectPath(): string | null {
		const saved = this.runtime.context.workspaceState?.get<string>(STATE_STARTUP_PROJECT);
		if (saved) return resolve(saved);
		const cfg = this.runtime.getSettings().startupProject;
		if (cfg) return resolve(cfg);
		const snap = this.ensureSnapshot();
		const firstExe = snap.projects.find(p => p.isExecutable && !p.isTestProject);
		return firstExe ? resolve(firstExe.filePath) : null;
	}

	private ensureSnapshot(): WorkspaceModelSnapshot {
		const existing = this.snapshot ?? this.workspaceModel.getSnapshot();
		if (existing) {
			this.snapshot = existing;
			return existing;
		}
		return this.refresh();
	}

	private getAssetsGraph(project: ParsedProject): ProjectAssetsGraph {
		const key = resolve(project.filePath);
		let cached = this.assetsCache.get(key);
		if (!cached) {
			cached = loadProjectAssetsGraph(project.filePath, project.directoryPackagesPropsPath);
			this.assetsCache.set(key, cached);
		}
		return cached;
	}

	public getTreeItem(element: SolutionTreeNode): TreeItem {
		const stateMap = this.runtime.vscode.TreeItemCollapsibleState ?? { None: 0, Collapsed: 1, Expanded: 2 };
		const collapsibleState = element.collapsible === 'expanded'
			? stateMap.Expanded
			: (element.collapsible === 'collapsed' ? stateMap.Collapsed : stateMap.None);

		const item = this.runtime.createTreeItem(element.label, collapsibleState);
		item.id = element.id;
		item.description = element.description;
		item.tooltip = element.tooltip ?? element.label;
		item.contextValue = element.contextValue;
		item.iconPath = this.runtime.createThemeIcon(element.iconId);

		if (element.filePath) {
			item.resourceUri = this.runtime.vscode.Uri.file(element.filePath);
			if (element.kind === 'file' || element.kind === 'projectRefItem') {
				item.command = {
					title: 'Open File',
					command: 'awacode.csharp.solutionExplorer.openFile',
					arguments: [element.filePath],
				};
			}
		}

		if (element.kind === 'launchProfileItem' && element.projectPath && element.launchProfile) {
			item.command = {
				title: 'Select Launch Profile',
				command: 'awacode.csharp.selectLaunchProfile',
				arguments: [{ projectPath: element.projectPath, profileName: element.launchProfile.name }],
			};
		}

		return item;
	}

	public getChildren(element?: SolutionTreeNode): SolutionTreeNode[] {
		const snap = this.ensureSnapshot();

		if (!element) {
			if (snap.activeSolution) {
				const slnFile = basename(snap.activeSolution.filePath);
				return [
					{
						id: `sln:${snap.activeSolution.filePath}`,
						kind: 'solution',
						label: `解决方案 '${snap.activeSolution.name}'`,
						description: `${slnFile} • 项目: ${snap.activeSolution.projects.length}`,
						tooltip: snap.activeSolution.filePath,
						collapsible: 'expanded',
						contextValue: 'csharpSolution',
						iconId: 'folder-library',
						filePath: snap.activeSolution.filePath,
						solutionPath: snap.activeSolution.filePath,
						solution: snap.activeSolution,
					},
				];
			}

			if (snap.projects.length === 0) {
				return [
					{
						id: 'empty:no-projects',
						kind: 'info',
						label: '未检测到 C# 解决方案或项目',
						description: '可运行 "New .NET Project..." 创建',
						collapsible: 'none',
						contextValue: 'csharpInfo',
						iconId: 'info',
					},
				];
			}

			return snap.projects.map(p => this.createProjectNode(p));
		}

		switch (element.kind) {
			case 'solution':
				return this.getSolutionFolderChildren(element.solution!, '/');
			case 'solutionFolder':
				return this.getSolutionFolderChildren(element.solution!, element.folderPath ?? '/');
			case 'project':
				return this.getProjectChildren(element.project!);
			case 'dependenciesRoot':
				return this.getDependenciesRootChildren(element.project!, element.assetsGraph!);
			case 'tfmGroup':
				return this.getTargetDependenciesCategories(element.project!, element.assetsGraph!, element.targetGraph!);
			case 'frameworksGroup':
				return this.getFrameworkChildren(element);
			case 'packagesGroup':
				return this.getPackagesGroupChildren(element);
			case 'packageItem':
				return this.getTransitivePackageChildren(element);
			case 'projectRefsGroup':
				return this.getProjectRefChildren(element);
			case 'analyzersGroup':
				return this.getAnalyzersGroupChildren(element);
			case 'analyzerPackageGroup':
				return this.getAnalyzerPackageChildren(element);
			case 'propertiesRoot':
				return this.getPropertiesChildren(element.project!);
			case 'directory':
				return this.getDirectoryChildren(element.filePath!, element.projectPath!);
			default:
				return [];
		}
	}

	private getSolutionFolderChildren(solution: ParsedSolution, parentPath: string): SolutionTreeNode[] {
		const snap = this.ensureSnapshot();
		const normalizedParent = normalizeFolderPath(parentPath);
		const allFolders = collectAllFolderPaths(solution);
		const nodes: SolutionTreeNode[] = [];

		// Direct child solution folders
		const childFolders = [...allFolders]
			.filter(fp => parentFolderPath(fp) === normalizedParent)
			.sort((a, b) => a.localeCompare(b));

		for (const fp of childFolders) {
			const cleanName = fp.replace(/^\/+|\/+$/g, '').split('/').pop() ?? fp;
			nodes.push({
				id: `slnfolder:${solution.filePath}:${fp}`,
				kind: 'solutionFolder',
				label: cleanName,
				tooltip: `Solution Folder ${fp}`,
				collapsible: 'expanded',
				contextValue: 'csharpSolutionFolder',
				iconId: 'folder',
				solutionPath: solution.filePath,
				folderPath: fp,
				solution,
			});
		}

		// Projects directly inside this solution folder
		const projectByPath = new Map<string, ParsedProject>();
		for (const p of snap.projects) {
			projectByPath.set(resolve(p.filePath), p);
		}

		const matchingEntries = solution.projects
			.filter(pe => normalizeFolderPath(pe.folderPath) === normalizedParent)
			.sort((a, b) => a.name.localeCompare(b.name));

		for (const entry of matchingEntries) {
			const parsed = projectByPath.get(resolve(entry.fullPath));
			if (parsed) {
				nodes.push(this.createProjectNode(parsed));
			} else {
				nodes.push({
					id: `missingproj:${entry.fullPath}`,
					kind: 'info',
					label: entry.name,
					description: '(missing .csproj)',
					tooltip: entry.fullPath,
					collapsible: 'none',
					contextValue: 'csharpMissingProject',
					iconId: 'warning',
					filePath: entry.fullPath,
				});
			}
		}

		return nodes;
	}

	private createProjectNode(project: ParsedProject): SolutionTreeNode {
		const startupPath = this.getStartupProjectPath();
		const isStartup = startupPath !== null && resolve(project.filePath) === startupPath;
		const tfmLabel = project.targetFrameworks.join('; ') || 'unknown';
		const badges: string[] = [tfmLabel];
		if (isStartup) badges.push('★ 启动项');
		if (project.isTestProject) badges.push('Test');

		return {
			id: `proj:${project.filePath}`,
			kind: 'project',
			label: project.name,
			description: badges.join(' • '),
			tooltip: `${project.filePath}\nSDK: ${project.sdk ?? 'legacy'}\nOutput: ${project.outputType}`,
			collapsible: 'collapsed',
			contextValue: 'awaCSharpProject',
			iconId: project.isTestProject ? 'beaker' : (isStartup ? 'play-circle' : 'project'),
			filePath: project.filePath,
			projectPath: project.filePath,
			project,
		};
	}

	private getProjectChildren(project: ParsedProject): SolutionTreeNode[] {
		const nodes: SolutionTreeNode[] = [];
		const assets = this.getAssetsGraph(project);
		const restoreBadge = assets.restoreStatus === 'restored'
			? undefined
			: `(${assets.restoreStatus})`;

		nodes.push({
			id: `deps:${project.filePath}`,
			kind: 'dependenciesRoot',
			label: '依赖项 (Dependencies)',
			description: restoreBadge,
			tooltip: assets.restoreMessage,
			collapsible: 'collapsed',
			contextValue: 'csharpDependenciesRoot',
			iconId: 'library',
			projectPath: project.filePath,
			project,
			assetsGraph: assets,
		});

		const launchSettings = loadProjectLaunchSettings(project.filePath);
		if (launchSettings.exists && launchSettings.profiles.length > 0) {
			nodes.push({
				id: `props:${project.filePath}`,
				kind: 'propertiesRoot',
				label: '属性 (Properties)',
				description: `${launchSettings.profiles.length} launch profile(s)`,
				tooltip: launchSettings.filePath,
				collapsible: 'collapsed',
				contextValue: 'csharpPropertiesRoot',
				iconId: 'settings-gear',
				filePath: launchSettings.filePath,
				projectPath: project.filePath,
				project,
			});
		}

		const projDir = dirname(project.filePath);
		nodes.push(...this.getDirectoryChildren(projDir, project.filePath));
		return nodes;
	}

	private getDependenciesRootChildren(project: ParsedProject, assets: ProjectAssetsGraph): SolutionTreeNode[] {
		const tfms = assets.targetFrameworks;
		if (tfms.length > 1) {
			return tfms.map(tfm => ({
				id: `tfm:${project.filePath}:${tfm}`,
				kind: 'tfmGroup',
				label: tfm,
				description: `${assets.targets[tfm].directPackages.length} pkgs • ${assets.targets[tfm].projectReferences.length} refs`,
				collapsible: 'collapsed',
				contextValue: 'csharpTfmGroup',
				iconId: 'layers',
				projectPath: project.filePath,
				tfm,
				project,
				assetsGraph: assets,
				targetGraph: assets.targets[tfm],
			}));
		}

		if (tfms.length === 1) {
			return this.getTargetDependenciesCategories(project, assets, assets.targets[tfms[0]]);
		}

		// Fallback when obj/project.assets.json is not yet restored: synthesize categories from .csproj directly
		const fallbackTarget: TargetFrameworkAssetsGraph = {
			targetFramework: project.targetFrameworks[0] ?? 'unrestored',
			frameworks: [],
			directPackages: project.packageReferences.map(p => ({
				id: p.id,
				version: p.resolvedVersion ?? '(unrestored)',
				isDirect: true,
				requestedRange: p.version,
				dependencies: [],
				analyzerCount: 0,
			})),
			allPackages: project.packageReferences.map(p => ({
				id: p.id,
				version: p.resolvedVersion ?? '(unrestored)',
				isDirect: true,
				dependencyIds: [],
			})),
			projectReferences: project.projectReferences.map(r => ({
				name: r.name,
				version: '1.0.0',
				isDirect: true,
				msbuildProject: r.relativePath,
				fullPath: r.fullPath,
			})),
			analyzers: [],
		};

		return this.getTargetDependenciesCategories(project, assets, fallbackTarget);
	}

	private getTargetDependenciesCategories(
		project: ParsedProject,
		assets: ProjectAssetsGraph,
		target: TargetFrameworkAssetsGraph
	): SolutionTreeNode[] {
		const tfm = target.targetFramework;
		const baseId = `depcat:${project.filePath}:${tfm}`;
		return [
			{
				id: `${baseId}:frameworks`,
				kind: 'frameworksGroup',
				label: '框架 (Frameworks)',
				description: `${target.frameworks.length}`,
				collapsible: target.frameworks.length > 0 ? 'collapsed' : 'none',
				contextValue: 'csharpFrameworksGroup',
				iconId: 'circuit-board',
				projectPath: project.filePath,
				tfm,
				project,
				assetsGraph: assets,
				targetGraph: target,
			},
			{
				id: `${baseId}:packages`,
				kind: 'packagesGroup',
				label: '包 (Packages)',
				description: `${target.directPackages.length} direct / ${target.allPackages.length} total`,
				collapsible: target.directPackages.length > 0 ? 'collapsed' : 'none',
				contextValue: 'csharpPackagesGroup',
				iconId: 'package',
				projectPath: project.filePath,
				tfm,
				project,
				assetsGraph: assets,
				targetGraph: target,
			},
			{
				id: `${baseId}:projects`,
				kind: 'projectRefsGroup',
				label: '项目 (Projects)',
				description: `${target.projectReferences.length}`,
				collapsible: target.projectReferences.length > 0 ? 'collapsed' : 'none',
				contextValue: 'csharpProjectRefsGroup',
				iconId: 'references',
				projectPath: project.filePath,
				tfm,
				project,
				assetsGraph: assets,
				targetGraph: target,
			},
			{
				id: `${baseId}:analyzers`,
				kind: 'analyzersGroup',
				label: '分析器 (Analyzers)',
				description: `${target.analyzers.length}`,
				collapsible: target.analyzers.length > 0 ? 'collapsed' : 'none',
				contextValue: 'csharpAnalyzersGroup',
				iconId: 'shield',
				projectPath: project.filePath,
				tfm,
				project,
				assetsGraph: assets,
				targetGraph: target,
			},
		];
	}

	private getFrameworkChildren(element: SolutionTreeNode): SolutionTreeNode[] {
		const target = element.targetGraph;
		if (!target) return [];
		return target.frameworks.map(fw => ({
			id: `fw:${element.id}:${fw.name}`,
			kind: 'frameworkItem',
			label: fw.name,
			description: fw.privateAssets ? `privateAssets=${fw.privateAssets}` : target.targetFramework,
			collapsible: 'none',
			contextValue: 'csharpFrameworkItem',
			iconId: 'symbol-namespace',
			projectPath: element.projectPath,
		}));
	}

	private getPackagesGroupChildren(element: SolutionTreeNode): SolutionTreeNode[] {
		const target = element.targetGraph;
		if (!target) return [];
		return target.directPackages.map(pkg => this.createPackageTreeNode(element.id, element.projectPath!, pkg));
	}

	private createPackageTreeNode(parentId: string, projectPath: string, pkg: PackageDependencyNode): SolutionTreeNode {
		const extras: string[] = [pkg.version];
		if (pkg.dependencies.length > 0) extras.push(`${pkg.dependencies.length} deps`);
		if (pkg.analyzerCount > 0) extras.push(`${pkg.analyzerCount} analyzers`);

		return {
			id: `pkg:${parentId}:${pkg.id}@${pkg.version}`,
			kind: 'packageItem',
			label: pkg.id,
			description: extras.join(' • '),
			tooltip: `${pkg.id} ${pkg.version}${pkg.isDirect ? ' (Direct)' : ' (Transitive)'}`,
			collapsible: pkg.dependencies.length > 0 ? 'collapsed' : 'none',
			contextValue: pkg.isDirect ? 'csharpDirectPackage' : 'csharpTransitivePackage',
			iconId: 'package',
			projectPath,
			packageNode: pkg,
		};
	}

	private getTransitivePackageChildren(element: SolutionTreeNode): SolutionTreeNode[] {
		const pkg = element.packageNode;
		if (!pkg) return [];
		return pkg.dependencies.map(child => this.createPackageTreeNode(element.id, element.projectPath!, child));
	}

	private getProjectRefChildren(element: SolutionTreeNode): SolutionTreeNode[] {
		const target = element.targetGraph;
		if (!target) return [];
		return target.projectReferences.map(ref => ({
			id: `projref:${element.id}:${ref.name}`,
			kind: 'projectRefItem',
			label: ref.name,
			description: ref.isDirect ? 'Direct' : 'Transitive',
			tooltip: ref.fullPath ?? ref.msbuildProject ?? ref.name,
			collapsible: 'none',
			contextValue: 'csharpProjectRefItem',
			iconId: 'project',
			filePath: ref.fullPath ?? undefined,
			projectPath: element.projectPath,
		}));
	}

	private getAnalyzersGroupChildren(element: SolutionTreeNode): SolutionTreeNode[] {
		const target = element.targetGraph;
		if (!target) return [];
		const byPkg = new Map<string, AnalyzerReferenceInfo[]>();
		for (const a of target.analyzers) {
			const key = `${a.packageId}/${a.packageVersion}`;
			let list = byPkg.get(key);
			if (!list) {
				list = [];
				byPkg.set(key, list);
			}
			list.push(a);
		}
		return [...byPkg.entries()].map(([pkgKey, list]) => ({
			id: `anpkg:${element.id}:${pkgKey}`,
			kind: 'analyzerPackageGroup',
			label: pkgKey,
			description: `${list.length} DLL(s)`,
			collapsible: 'collapsed',
			contextValue: 'csharpAnalyzerPackageGroup',
			iconId: 'shield',
			projectPath: element.projectPath,
			analyzers: list,
		}));
	}

	private getAnalyzerPackageChildren(element: SolutionTreeNode): SolutionTreeNode[] {
		return (element.analyzers ?? []).map(a => ({
			id: `an:${element.id}:${a.assemblyName}`,
			kind: 'analyzerItem',
			label: a.assemblyName,
			description: a.relativePath,
			tooltip: a.fullPath ?? a.relativePath,
			collapsible: 'none',
			contextValue: 'csharpAnalyzerItem',
			iconId: 'symbol-interface',
			projectPath: element.projectPath,
		}));
	}

	private getPropertiesChildren(project: ParsedProject): SolutionTreeNode[] {
		const ls = loadProjectLaunchSettings(project.filePath);
		const activeName = getSavedLaunchProfile(this.runtime.context.workspaceState, project.filePath)
			?? ls.defaultProfileName;
		return ls.profiles.map(prof => {
			const isActive = prof.name === activeName;
			const descParts = [prof.commandName];
			if (prof.applicationUrl) descParts.push(prof.applicationUrl);
			if (isActive) descParts.push('★ Active');
			return {
				id: `launchprof:${project.filePath}:${prof.name}`,
				kind: 'launchProfileItem',
				label: prof.name,
				description: descParts.join(' • '),
				tooltip: `Launch Profile '${prof.name}' (${prof.commandName})`,
				collapsible: 'none',
				contextValue: 'csharpLaunchProfile',
				iconId: isActive ? 'debug-alt' : 'run',
				projectPath: project.filePath,
				launchProfile: prof,
			};
		});
	}

	private getDirectoryChildren(dirPath: string, projectPath: string): SolutionTreeNode[] {
		if (!existsSync(dirPath)) return [];
		let names: string[];
		try {
			names = readdirSync(dirPath);
		} catch {
			return [];
		}

		const dirs: SolutionTreeNode[] = [];
		const files: SolutionTreeNode[] = [];

		for (const name of names) {
			if (IGNORED_FS_ENTRIES.has(name) || name.startsWith('.')) continue;
			const full = join(dirPath, name);
			let st;
			try {
				st = statSync(full);
			} catch {
				continue;
			}
			if (st.isDirectory()) {
				dirs.push({
					id: `dir:${full}`,
					kind: 'directory',
					label: name,
					tooltip: full,
					collapsible: 'collapsed',
					contextValue: 'csharpDirectory',
					iconId: 'folder',
					filePath: full,
					projectPath,
				});
			} else if (st.isFile()) {
				// Hide project's own .csproj from root file listing? Keep it visible for quick access!
				files.push({
					id: `file:${full}`,
					kind: 'file',
					label: name,
					tooltip: full,
					collapsible: 'none',
					contextValue: name.endsWith('.csproj') ? 'csharpProjectFile' : 'csharpSourceFile',
					iconId: iconForFile(full),
					filePath: full,
					projectPath,
				});
			}
		}

		dirs.sort((a, b) => a.label.localeCompare(b.label));
		files.sort((a, b) => a.label.localeCompare(b.label));
		return [...dirs, ...files];
	}
}

export function registerSolutionExplorerView(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel
): { provider: SolutionExplorerProvider; registered: boolean } {
	const provider = new SolutionExplorerProvider(runtime, workspaceModel);
	const reg = runtime.safeRegisterTreeView('awacode.csharp.solutionExplorer', provider, true);
	const { vscode, context } = runtime;

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.refresh', async () => {
			const snap = (await provider.refreshAsync()) ?? workspaceModel.getSnapshot();
			return { ok: true, projectCount: snap?.projects.length ?? 0, activeSolution: snap?.activeSolution?.filePath ?? null };
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.openFile', async (arg?: unknown) => {
			const filePath = typeof arg === 'string'
				? arg
				: ((arg as SolutionTreeNode | undefined)?.filePath ?? (arg as SolutionTreeNode | undefined)?.projectPath);
			if (!filePath) return { ok: false, reason: 'no-file-path' };
			const res = await runtime.openAndShowFile(filePath);
			return { ok: res.opened, filePath, ...res };
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.openProjectFile', async (node?: unknown) => {
			const projPath = typeof node === 'string'
				? node
				: ((node as SolutionTreeNode | undefined)?.projectPath ?? (node as SolutionTreeNode | undefined)?.filePath);
			if (!projPath) return { ok: false, reason: 'no-project-path' };
			const res = await runtime.openAndShowFile(projPath);
			return { ok: res.opened, projectPath: projPath, ...res };
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.buildProject', async (node?: unknown) => {
			const projPath = typeof node === 'string'
				? node
				: (node as SolutionTreeNode | undefined)?.projectPath;
			return await vscode.commands.executeCommand('awacode.csharp.dotnetBuild', projPath ? { target: projPath } : undefined);
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.rebuildProject', async (node?: unknown) => {
			const projPath = typeof node === 'string'
				? node
				: (node as SolutionTreeNode | undefined)?.projectPath;
			await vscode.commands.executeCommand('awacode.csharp.dotnetClean', projPath ? { target: projPath } : undefined);
			return await vscode.commands.executeCommand('awacode.csharp.dotnetBuild', projPath ? { target: projPath } : undefined);
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.cleanProject', async (node?: unknown) => {
			const projPath = typeof node === 'string'
				? node
				: (node as SolutionTreeNode | undefined)?.projectPath;
			return await vscode.commands.executeCommand('awacode.csharp.dotnetClean', projPath ? { target: projPath } : undefined);
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.runProject', async (node?: unknown) => {
			const argObj = (node && typeof node === 'object' ? node : undefined) as {
				projectPath?: string;
				filePath?: string;
				dryRun?: boolean;
			} | undefined;
			const projPath = typeof node === 'string'
				? resolve(node)
				: (argObj?.projectPath ? resolve(argObj.projectPath) : provider.getStartupProjectPath());

			if (!projPath) {
				await runtime.notify('warning', 'No project selected or detected to run.');
				return { ok: false, reason: 'no-project' };
			}

			const settings = runtime.getSettings();
			const tooling = detectCSharpTooling(settings);
			const savedProfile = getSavedLaunchProfile(context.workspaceState, projPath);
			const cliArgs = ['run', '--project', projPath, '-c', settings.buildConfiguration];
			if (savedProfile) {
				cliArgs.push('--launch-profile', savedProfile);
			}

			if (argObj?.dryRun) {
				return {
					ok: true,
					dryRun: true,
					command: tooling.dotnet.path ?? 'dotnet',
					args: cliArgs,
					projectPath: projPath,
					launchProfile: savedProfile,
				};
			}

			if (!tooling.dotnet.path) {
				await runtime.notify('error', 'dotnet CLI not found.');
				return { ok: false, reason: 'dotnet-not-found' };
			}

			runtime.log(`Running: dotnet ${cliArgs.join(' ')}`);
			try {
				const { stdout, stderr } = await execFileAsync(tooling.dotnet.path, cliArgs, {
					cwd: dirname(projPath),
					timeout: 120_000,
					maxBuffer: 10 * 1024 * 1024,
				});
				await runtime.notify('info', `dotnet run completed for ${basename(projPath)}.`);
				return { ok: true, exitCode: 0, projectPath: projPath, args: cliArgs, stdout, stderr };
			} catch (err) {
				const e = err as { code?: number | string; stdout?: string; stderr?: string; message?: string };
				await runtime.notify('error', `dotnet run failed for ${basename(projPath)}.`);
				return {
					ok: false,
					exitCode: typeof e.code === 'number' ? e.code : 1,
					projectPath: projPath,
					args: cliArgs,
					stdout: e.stdout ?? '',
					stderr: e.stderr ?? (e.message ?? String(err)),
				};
			}
		})
	);

	return { provider, registered: reg.registered };
}
