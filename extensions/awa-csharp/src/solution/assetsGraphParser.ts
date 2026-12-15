// Deep MSBuild obj/project.assets.json dependency graph & analyzer parser.
// Extracts per-TFM Frameworks, Direct & Transitive NuGet Package dependency trees,
// Project References, Roslyn Analyzers, and restore health status.

import { existsSync, readFileSync, statSync } from 'node:fs';
import { basename, dirname, join, resolve } from 'node:path';

export interface FrameworkDependencyInfo {
	name: string;
	privateAssets: string | null;
}

export interface PackageDependencyNode {
	id: string;
	version: string;
	isDirect: boolean;
	requestedRange: string | null;
	dependencies: PackageDependencyNode[];
	analyzerCount: number;
}

export interface ProjectGraphReference {
	name: string;
	version: string;
	isDirect: boolean;
	msbuildProject: string | null;
	fullPath: string | null;
}

export interface AnalyzerReferenceInfo {
	packageId: string;
	packageVersion: string;
	assemblyName: string;
	relativePath: string;
	fullPath: string | null;
}

export interface TargetFrameworkAssetsGraph {
	targetFramework: string;
	frameworks: FrameworkDependencyInfo[];
	directPackages: PackageDependencyNode[];
	allPackages: Array<{ id: string; version: string; isDirect: boolean; dependencyIds: string[] }>;
	projectReferences: ProjectGraphReference[];
	analyzers: AnalyzerReferenceInfo[];
}

export type RestoreHealthStatus = 'restored' | 'stale' | 'missing' | 'corrupt';

export interface ProjectAssetsGraph {
	projectFilePath: string;
	assetsFilePath: string;
	restoreStatus: RestoreHealthStatus;
	restoreMessage: string;
	formatVersion: number | null;
	sdkAnalysisLevel: string | null;
	packageFolders: string[];
	sources: string[];
	targets: Record<string, TargetFrameworkAssetsGraph>;
	targetFrameworks: string[];
}

interface RawAssetsTargetEntry {
	type?: string;
	dependencies?: Record<string, string>;
	framework?: string;
}

interface RawAssetsLibraryEntry {
	type?: string;
	path?: string;
	msbuildProject?: string;
	files?: string[];
}

interface RawAssetsDocument {
	version?: number;
	targets?: Record<string, Record<string, RawAssetsTargetEntry>>;
	libraries?: Record<string, RawAssetsLibraryEntry>;
	projectFileDependencyGroups?: Record<string, string[]>;
	packageFolders?: Record<string, unknown>;
	project?: {
		restore?: {
			sources?: Record<string, unknown>;
			SdkAnalysisLevel?: string;
		};
		frameworks?: Record<string, {
			frameworkReferences?: Record<string, { privateAssets?: string }>;
			dependencies?: Record<string, { target?: string; version?: string }>;
		}>;
	};
}

function splitPackageKey(key: string): { id: string; version: string } {
	const slash = key.indexOf('/');
	if (slash < 0) return { id: key, version: '' };
	return { id: key.slice(0, slash), version: key.slice(slash + 1) };
}

function parseDirectDependencyIds(groupEntries: string[] | undefined): Map<string, string | null> {
	const direct = new Map<string, string | null>();
	for (const raw of groupEntries ?? []) {
		const trimmed = raw.trim();
		if (!trimmed) continue;
		const m = trimmed.match(/^([^\s>=<]+)(?:\s+(.+))?$/);
		if (m) {
			direct.set(m[1].toLowerCase(), m[2]?.trim() ?? null);
		}
	}
	return direct;
}

function extractAnalyzersForLibrary(
	id: string,
	version: string,
	lib: RawAssetsLibraryEntry | undefined,
	packageFolders: string[]
): AnalyzerReferenceInfo[] {
	if (!lib || !Array.isArray(lib.files)) return [];
	const results: AnalyzerReferenceInfo[] = [];
	const pkgRel = lib.path ?? `${id.toLowerCase()}/${version.toLowerCase()}`;

	for (const rawFile of lib.files) {
		const normalized = rawFile.replace(/\\/g, '/');
		const lower = normalized.toLowerCase();
		if (!lower.endsWith('.dll')) continue;
		const isCSharpOrCommonAnalyzer =
			lower.startsWith('analyzers/dotnet/cs/')
			|| /^analyzers\/dotnet\/[^/]+\.dll$/.test(lower)
			|| /^analyzers\/[^/]+\.dll$/.test(lower);
		if (!isCSharpOrCommonAnalyzer) continue;

		let fullPath: string | null = null;
		for (const folder of packageFolders) {
			const candidate = join(folder, pkgRel, normalized);
			if (existsSync(candidate)) {
				fullPath = candidate;
				break;
			}
		}

		results.push({
			packageId: id,
			packageVersion: version,
			assemblyName: basename(normalized, '.dll'),
			relativePath: normalized,
			fullPath,
		});
	}

	return results;
}

export function parseProjectAssetsJson(
	rawJson: string,
	projectFilePath: string,
	assetsFilePath?: string,
	restoreStatus: RestoreHealthStatus = 'restored',
	restoreMessage = 'Restored'
): ProjectAssetsGraph {
	const projDir = dirname(resolve(projectFilePath));
	const resolvedAssets = assetsFilePath ?? join(projDir, 'obj', 'project.assets.json');

	let parsed: RawAssetsDocument;
	try {
		parsed = JSON.parse(rawJson) as RawAssetsDocument;
	} catch (err) {
		return {
			projectFilePath,
			assetsFilePath: resolvedAssets,
			restoreStatus: 'corrupt',
			restoreMessage: `Malformed project.assets.json: ${String(err)}`,
			formatVersion: null,
			sdkAnalysisLevel: null,
			packageFolders: [],
			sources: [],
			targets: {},
			targetFrameworks: [],
		};
	}

	const packageFolders = Object.keys(parsed.packageFolders ?? {});
	const sources = Object.keys(parsed.project?.restore?.sources ?? {});
	const libraries = parsed.libraries ?? {};
	const rawTargets = parsed.targets ?? {};
	const rawFrameworks = parsed.project?.frameworks ?? {};
	const depGroups = parsed.projectFileDependencyGroups ?? {};

	const targets: Record<string, TargetFrameworkAssetsGraph> = Object.create(null);

	for (const [tfmKey, targetEntries] of Object.entries(rawTargets)) {
		// Strip RID suffix (e.g. "net11.0/osx-arm64") when looking up frameworkReferences/depGroups
		const baseTfm = tfmKey.split('/')[0];
		const directMap = parseDirectDependencyIds(depGroups[tfmKey] ?? depGroups[baseTfm]);
		const fwCfg = rawFrameworks[tfmKey] ?? rawFrameworks[baseTfm];

		// Also include explicit project.frameworks[tfm].dependencies as direct
		if (fwCfg?.dependencies) {
			for (const [depId, depMeta] of Object.entries(fwCfg.dependencies)) {
				if (!directMap.has(depId.toLowerCase())) {
					directMap.set(depId.toLowerCase(), depMeta?.version ?? null);
				}
			}
		}

		const frameworks: FrameworkDependencyInfo[] = Object.entries(fwCfg?.frameworkReferences ?? {})
			.map(([name, meta]) => ({
				name,
				privateAssets: typeof meta?.privateAssets === 'string' ? meta.privateAssets : null,
			}))
			.sort((a, b) => a.name.localeCompare(b.name));

		// Index all packages & projects in this target by lowercase ID
		const packageByLowerId = new Map<string, { key: string; id: string; version: string; entry: RawAssetsTargetEntry }>();
		const projectReferences: ProjectGraphReference[] = [];
		const allAnalyzers: AnalyzerReferenceInfo[] = [];

		for (const [entryKey, entryVal] of Object.entries(targetEntries ?? {})) {
			const { id, version } = splitPackageKey(entryKey);
			const lower = id.toLowerCase();
			if (entryVal?.type === 'project') {
				const lib = libraries[entryKey];
				const msbuildProject = lib?.msbuildProject ?? null;
				const fullPath = msbuildProject ? resolve(projDir, msbuildProject.replace(/\\/g, '/')) : null;
				projectReferences.push({
					name: id,
					version,
					isDirect: directMap.has(lower),
					msbuildProject,
					fullPath,
				});
			} else {
				packageByLowerId.set(lower, { key: entryKey, id, version, entry: entryVal ?? {} });
				const analyzers = extractAnalyzersForLibrary(id, version, libraries[entryKey], packageFolders);
				allAnalyzers.push(...analyzers);
			}
		}

		const analyzerCountByPkg = new Map<string, number>();
		for (const a of allAnalyzers) {
			const key = a.packageId.toLowerCase();
			analyzerCountByPkg.set(key, (analyzerCountByPkg.get(key) ?? 0) + 1);
		}

		// Build cycle-safe recursive transitive dependency tree for any package ID
		function buildPackageTree(lowerId: string, requestedRange: string | null, isDirect: boolean, ancestors: Set<string>, maxDepth = 6): PackageDependencyNode | null {
			const rec = packageByLowerId.get(lowerId);
			if (!rec) return null;
			const children: PackageDependencyNode[] = [];
			if (maxDepth > 0 && !ancestors.has(lowerId)) {
				const nextAncestors = new Set(ancestors);
				nextAncestors.add(lowerId);
				const deps = rec.entry.dependencies ?? {};
				for (const [depId, depVerRange] of Object.entries(deps).sort(([a], [b]) => a.localeCompare(b))) {
					const child = buildPackageTree(depId.toLowerCase(), depVerRange, false, nextAncestors, maxDepth - 1);
					if (child) children.push(child);
				}
			}
			return {
				id: rec.id,
				version: rec.version,
				isDirect,
				requestedRange,
				dependencies: children,
				analyzerCount: analyzerCountByPkg.get(lowerId) ?? 0,
			};
		}

		const directPackages: PackageDependencyNode[] = [];
		for (const [lowerId, rec] of [...packageByLowerId.entries()].sort(([, a], [, b]) => a.id.localeCompare(b.id))) {
			if (directMap.has(lowerId)) {
				const tree = buildPackageTree(lowerId, directMap.get(lowerId) ?? null, true, new Set());
				if (tree) directPackages.push(tree);
			}
		}

		// Fallback if projectFileDependencyGroups was omitted in synthetic assets.json
		if (directPackages.length === 0 && packageByLowerId.size > 0) {
			const referencedAsChild = new Set<string>();
			for (const rec of packageByLowerId.values()) {
				for (const depId of Object.keys(rec.entry.dependencies ?? {})) {
					referencedAsChild.add(depId.toLowerCase());
				}
			}
			for (const [lowerId, rec] of [...packageByLowerId.entries()].sort(([, a], [, b]) => a.id.localeCompare(b.id))) {
				if (!referencedAsChild.has(lowerId)) {
					const tree = buildPackageTree(lowerId, null, true, new Set());
					if (tree) directPackages.push(tree);
				}
			}
		}

		const allPackages = [...packageByLowerId.values()]
			.map(rec => ({
				id: rec.id,
				version: rec.version,
				isDirect: directMap.has(rec.id.toLowerCase()),
				dependencyIds: Object.keys(rec.entry.dependencies ?? {}).sort(),
			}))
			.sort((a, b) => a.id.localeCompare(b.id));

		projectReferences.sort((a, b) => Number(b.isDirect) - Number(a.isDirect) || a.name.localeCompare(b.name));
		allAnalyzers.sort((a, b) => a.packageId.localeCompare(b.packageId) || a.assemblyName.localeCompare(b.assemblyName));

		targets[tfmKey] = {
			targetFramework: tfmKey,
			frameworks,
			directPackages,
			allPackages,
			projectReferences,
			analyzers: allAnalyzers,
		};
	}

	return {
		projectFilePath,
		assetsFilePath: resolvedAssets,
		restoreStatus,
		restoreMessage,
		formatVersion: typeof parsed.version === 'number' ? parsed.version : null,
		sdkAnalysisLevel: parsed.project?.restore?.SdkAnalysisLevel ?? null,
		packageFolders,
		sources,
		targets,
		targetFrameworks: Object.keys(targets),
	};
}

export function loadProjectAssetsGraph(
	projectFilePath: string,
	directoryPackagesPropsPath?: string | null
): ProjectAssetsGraph {
	const absProj = resolve(projectFilePath);
	const assetsPath = join(dirname(absProj), 'obj', 'project.assets.json');

	if (!existsSync(assetsPath)) {
		return {
			projectFilePath: absProj,
			assetsFilePath: assetsPath,
			restoreStatus: 'missing',
			restoreMessage: 'obj/project.assets.json not found. Run `dotnet restore` to populate dependencies.',
			formatVersion: null,
			sdkAnalysisLevel: null,
			packageFolders: [],
			sources: [],
			targets: {},
			targetFrameworks: [],
		};
	}

	let restoreStatus: RestoreHealthStatus = 'restored';
	let restoreMessage = 'Restored (up to date)';
	try {
		const assetsMtime = statSync(assetsPath).mtimeMs;
		if (existsSync(absProj) && statSync(absProj).mtimeMs > assetsMtime + 1000) {
			restoreStatus = 'stale';
			restoreMessage = 'Project file modified after last restore. Run `dotnet restore`.';
		} else if (
			directoryPackagesPropsPath
			&& existsSync(directoryPackagesPropsPath)
			&& statSync(directoryPackagesPropsPath).mtimeMs > assetsMtime + 1000
		) {
			restoreStatus = 'stale';
			restoreMessage = 'Directory.Packages.props modified after last restore. Run `dotnet restore`.';
		}
	} catch {
		// Best-effort staleness check.
	}

	try {
		const raw = readFileSync(assetsPath, 'utf8');
		return parseProjectAssetsJson(raw, absProj, assetsPath, restoreStatus, restoreMessage);
	} catch (err) {
		return {
			projectFilePath: absProj,
			assetsFilePath: assetsPath,
			restoreStatus: 'corrupt',
			restoreMessage: `Unable to read project.assets.json: ${String(err)}`,
			formatVersion: null,
			sdkAnalysisLevel: null,
			packageFolders: [],
			sources: [],
			targets: {},
			targetFrameworks: [],
		};
	}
}
