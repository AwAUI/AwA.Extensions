// Explorer TreeView (`awacode.typescript.npmScripts`, "NPM 脚本") displaying detected workspace
// packages and runnable NPM scripts with ThemeIcons and click-to-run commands.

import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { Disposable, Event, EventEmitter, TreeDataProvider, TreeItem, TreeView } from '../host/vscodeTypes.ts';
import type {
	DetectedPackageManager,
	ParsedPackageJson,
	TsWorkspaceModel,
	TsWorkspaceSnapshot,
} from '../workspace/packageWorkspace.ts';

export interface NpmPackageNode {
	kind: 'package';
	id: string;
	pkg: ParsedPackageJson;
	packageManager: DetectedPackageManager;
}

export interface NpmScriptNode {
	kind: 'script';
	id: string;
	pkg: ParsedPackageJson;
	scriptName: string;
	scriptCommand: string;
	packageManager: DetectedPackageManager;
}

export interface NpmEmptyNode {
	kind: 'empty';
	id: string;
	message: string;
}

export type NpmTreeNode = NpmPackageNode | NpmScriptNode | NpmEmptyNode;

export class NpmScriptsTreeProvider implements TreeDataProvider<NpmTreeNode> {
	private readonly runtime: HostRuntime;
	private readonly workspaceModel: TsWorkspaceModel;
	private readonly emitter: EventEmitter<NpmTreeNode | undefined | null | void>;
	public readonly onDidChangeTreeData: Event<NpmTreeNode | undefined | null | void>;

	constructor(runtime: HostRuntime, workspaceModel: TsWorkspaceModel) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.emitter = runtime.createEventEmitter<NpmTreeNode | undefined | null | void>();
		this.onDidChangeTreeData = this.emitter.event;
	}

	public refresh(): TsWorkspaceSnapshot {
		const settings = this.runtime.getSettings();
		const snap = this.workspaceModel.scan(this.runtime.getWorkspaceRoots(), {
			packageManagerSetting: settings.packageManager,
			tsdk: settings.tsdk,
		});
		this.emitter.fire(undefined);
		return snap;
	}

	public getTreeItem(element: NpmTreeNode): TreeItem {
		const collapsible = this.runtime.vscode.TreeItemCollapsibleState ?? { None: 0, Collapsed: 1, Expanded: 2 };

		if (element.kind === 'empty') {
			const item = this.runtime.createTreeItem(element.message, collapsible.None);
			item.id = element.id;
			item.contextValue = 'awaNpmEmpty';
			item.iconPath = this.runtime.createThemeIcon('info');
			return item;
		}

		if (element.kind === 'package') {
			const scriptCount = Object.keys(element.pkg.scripts).length;
			const state = scriptCount > 0 ? collapsible.Expanded : collapsible.None;
			const label = element.pkg.relativeDir === '.'
				? element.pkg.name
				: `${element.pkg.name} (${element.pkg.relativeDir})`;
			const item = this.runtime.createTreeItem(label, state);
			item.id = element.id;
			item.description = `v${element.pkg.version} · ${element.packageManager} · ${scriptCount} scripts`;
			item.tooltip = `${element.pkg.filePath}\nPackage Manager: ${element.packageManager}\nScripts: ${scriptCount}\nDependencies: ${element.pkg.allDependencies.length}`;
			item.contextValue = 'awaNpmPackage';
			item.iconPath = this.runtime.createThemeIcon('package');
			return item;
		}

		const item = this.runtime.createTreeItem(element.scriptName, collapsible.None);
		item.id = element.id;
		item.description = element.scriptCommand;
		item.tooltip = `Run: ${element.packageManager} run ${element.scriptName}\nCommand: ${element.scriptCommand}\nDir: ${element.pkg.dirPath}`;
		item.contextValue = 'awaNpmScript';
		item.iconPath = this.runtime.createThemeIcon(pickScriptIcon(element.scriptName));
		item.command = {
			command: 'awacode.typescript.runNpmScript',
			title: `Run ${element.scriptName}`,
			arguments: [element],
		};
		return item;
	}

	public getChildren(element?: NpmTreeNode): NpmTreeNode[] {
		const snap = this.workspaceModel.getSnapshot() ?? this.refresh();
		const pm = snap.packageManager.packageManager;

		if (!element) {
			if (snap.packages.length === 0) {
				return [
					{
						kind: 'empty',
						id: 'awa-npm-empty',
						message: '未检测到 package.json (No package.json found)',
					},
				];
			}
			return snap.packages.map(pkg => ({
				kind: 'package',
				id: `pkg:${pkg.filePath}`,
				pkg,
				packageManager: pm,
			}));
		}

		if (element.kind === 'package') {
			const entries = Object.entries(element.pkg.scripts).sort(([a], [b]) => a.localeCompare(b));
			if (entries.length === 0) {
				return [
					{
						kind: 'empty',
						id: `empty:${element.pkg.filePath}`,
						message: '无脚本 (No scripts defined)',
					},
				];
			}
			return entries.map(([scriptName, scriptCommand]) => ({
				kind: 'script',
				id: `script:${element.pkg.filePath}:${scriptName}`,
				pkg: element.pkg,
				scriptName,
				scriptCommand,
				packageManager: element.packageManager,
			}));
		}

		return [];
	}
}

function pickScriptIcon(scriptName: string): string {
	const lower = scriptName.toLowerCase();
	if (lower.includes('test') || lower.includes('spec')) return 'beaker';
	if (lower.includes('build') || lower.includes('compile') || lower.includes('pack')) return 'tools';
	if (lower.includes('lint') || lower.includes('check') || lower.includes('type')) return 'checklist';
	if (lower.includes('dev') || lower.includes('start') || lower.includes('serve') || lower.includes('watch')) return 'debug-start';
	if (lower.includes('clean')) return 'trash';
	return 'play';
}

export function registerNpmScriptsView(
	runtime: HostRuntime,
	workspaceModel: TsWorkspaceModel
): { provider: NpmScriptsTreeProvider; registered: boolean; view?: TreeView<NpmTreeNode>; disposable?: Disposable } {
	const provider = new NpmScriptsTreeProvider(runtime, workspaceModel);
	const reg = runtime.safeRegisterTreeView('awacode.typescript.npmScripts', provider, true);
	return { provider, ...reg };
}
