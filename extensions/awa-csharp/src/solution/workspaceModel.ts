// Workspace solution/project discovery, Central Package Management resolution,
// project dependency graph, owning project resolution, and workspaceState persistence.

import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { readdir, readFile, stat } from 'node:fs/promises';
import { dirname, extname, join, relative, resolve } from 'node:path';
import type { Memento } from '../host/vscodeTypes.ts';
import {
	parseCsproj,
	parseDirectoryBuildProps,
	parseDirectoryPackagesProps,
	parseGlobalJson,
	parseSln,
	parseSlnx,
	type DirectoryBuildPropsInfo,
	type DirectoryPackagesPropsInfo,
	type GlobalJsonInfo,
	type ParsedProject,
	type ParsedSolution,
} from './solutionParser.ts';

const IGNORED_DIRS = new Set([
	'bin',
	'obj',
	'node_modules',
	'.git',
	'.vs',
	'.vscode',
	'.idea',
	'artifacts',
	'packages',
	'dist',
	'out',
	'TestResults',
]);

export const STATE_ACTIVE_SOLUTION = 'awacode.csharp.activeSolution';
export const STATE_ACTIVE_CONFIGURATION = 'awacode.csharp.activeConfiguration';
export const STATE_ACTIVE_TFM = 'awacode.csharp.activeTargetFramework';

export interface WorkspaceModelSnapshot {
	workspaceRoots: string[];
	solutions: ParsedSolution[];
	activeSolution: ParsedSolution | null;
	projects: ParsedProject[];
	dependencyGraph: Record<string, string[]>;
	globalJson: GlobalJsonInfo | null;
	directoryBuildProps: DirectoryBuildPropsInfo[];
	directoryPackagesProps: DirectoryPackagesPropsInfo[];
	selectedConfiguration: 'Debug' | 'Release';
	selectedTargetFramework: string;
}

function isWorkspaceMetadataFile(fileName: string): boolean {
	const lower = fileName.toLowerCase();
	return lower.endsWith('.slnx')
		|| lower.endsWith('.sln')
		|| lower.endsWith('.csproj')
		|| lower.endsWith('.fsproj')
		|| lower.endsWith('.vbproj')
		|| lower === 'directory.build.props'
		|| lower === 'directory.packages.props'
		|| lower === 'global.json';
}

function isCSharpFileName(fileName: string): boolean {
	return fileName.toLowerCase().endsWith('.cs');
}

function walkFiles(
	rootDir: string,
	maxDepth = 6,
	fileFilter?: (name: string) => boolean,
	maxFiles = Number.POSITIVE_INFINITY
): string[] {
	const results: string[] = [];
	function visit(dir: string, depth: number): void {
		if (depth > maxDepth || results.length >= maxFiles) return;
		let dirents;
		try {
			dirents = readdirSync(dir, { withFileTypes: true });
		} catch {
			return;
		}
		dirents.sort((a, b) => (a.name < b.name ? -1 : (a.name > b.name ? 1 : 0)));
		for (const dirent of dirents) {
			if (results.length >= maxFiles) return;
			const name = dirent.name;
			if (IGNORED_DIRS.has(name) || name.startsWith('.')) {
				continue;
			}
			if (dirent.isDirectory()) {
				if (depth < maxDepth) {
					visit(join(dir, name), depth + 1);
				}
			} else if (dirent.isFile()) {
				if (!fileFilter || fileFilter(name)) {
					results.push(join(dir, name));
				}
			} else if (dirent.isSymbolicLink()) {
				const full = join(dir, name);
				let st;
				try {
					st = statSync(full);
				} catch {
					continue;
				}
				if (st.isDirectory()) {
					if (depth < maxDepth) {
						visit(full, depth + 1);
					}
				} else if (st.isFile() && (!fileFilter || fileFilter(name))) {
					results.push(full);
				}
			}
		}
	}
	if (existsSync(rootDir)) {
		visit(rootDir, 0);
	}
	return results;
}

async function walkFilesAsync(
	rootDir: string,
	maxDepth = 6,
	fileFilter?: (name: string) => boolean,
	maxFiles = Number.POSITIVE_INFINITY,
	signal?: AbortSignal
): Promise<string[]> {
	const results: string[] = [];
	async function visit(dir: string, depth: number): Promise<void> {
		if (signal?.aborted || depth > maxDepth || results.length >= maxFiles) return;
		let dirents;
		try {
			dirents = await readdir(dir, { withFileTypes: true });
		} catch {
			return;
		}
		if (signal?.aborted) return;
		dirents.sort((a, b) => (a.name < b.name ? -1 : (a.name > b.name ? 1 : 0)));
		for (const dirent of dirents) {
			if (signal?.aborted || results.length >= maxFiles) return;
			const name = dirent.name;
			if (IGNORED_DIRS.has(name) || name.startsWith('.')) {
				continue;
			}
			if (dirent.isDirectory()) {
				if (depth < maxDepth) {
					await visit(join(dir, name), depth + 1);
				}
			} else if (dirent.isFile()) {
				if (!fileFilter || fileFilter(name)) {
					results.push(join(dir, name));
				}
			} else if (dirent.isSymbolicLink()) {
				const full = join(dir, name);
				let st;
				try {
					st = await stat(full);
				} catch {
					continue;
				}
				if (st.isDirectory()) {
					if (depth < maxDepth) {
						await visit(full, depth + 1);
					}
				} else if (st.isFile() && (!fileFilter || fileFilter(name))) {
					results.push(full);
				}
			}
		}
	}
	if (existsSync(rootDir)) {
		await visit(rootDir, 0);
	}
	return results;
}

function findNearestUpwardFile(
	startDir: string,
	fileName: string,
	boundaryRoot?: string
): string | null {
	let current = resolve(startDir);
	const boundary = boundaryRoot ? resolve(boundaryRoot) : null;
	for (let step = 0; step < 32; step++) {
		const candidate = join(current, fileName);
		if (existsSync(candidate)) {
			return candidate;
		}
		if (boundary && current === boundary) {
			break;
		}
		const parent = dirname(current);
		if (parent === current) {
			break;
		}
		current = parent;
	}
	return null;
}

function isUnderDir(filePath: string, dirPath: string): boolean {
	const rel = relative(resolve(dirPath), resolve(filePath));
	return rel === '' || (!rel.startsWith('..') && !rel.startsWith('/'));
}

export class CSharpWorkspaceModel {
	private snapshot: WorkspaceModelSnapshot | null = null;
	private activeScanController: AbortController | null = null;
	private scanGeneration = 0;

	public scan(
		workspaceRoots: string[],
		options?: {
			workspaceState?: Memento;
			defaultSolutionSetting?: string;
			defaultConfiguration?: 'Debug' | 'Release';
			defaultTargetFramework?: string;
		}
	): WorkspaceModelSnapshot {
		const gen = ++this.scanGeneration;
		const normalizedRoots = workspaceRoots.map(r => resolve(r)).filter(r => existsSync(r));
		const solutionPaths = new Set<string>();
		const standaloneProjectPaths = new Set<string>();
		const buildPropsCache = new Map<string, DirectoryBuildPropsInfo>();
		const packagesPropsCache = new Map<string, DirectoryPackagesPropsInfo>();
		let globalJson: GlobalJsonInfo | null = null;

		for (const root of normalizedRoots) {
			const files = walkFiles(root, 6, isWorkspaceMetadataFile);
			for (const file of files) {
				const ext = extname(file).toLowerCase();
				const lowerBase = file.slice(file.lastIndexOf('/') + 1).toLowerCase();
				if (ext === '.slnx' || ext === '.sln') {
					solutionPaths.add(file);
				} else if (ext === '.csproj' || ext === '.fsproj' || ext === '.vbproj') {
					standaloneProjectPaths.add(file);
				} else if (lowerBase === 'directory.build.props') {
					try {
						buildPropsCache.set(file, parseDirectoryBuildProps(readFileSync(file, 'utf8'), file));
					} catch {
						// Ignore unreadable props file.
					}
				} else if (lowerBase === 'directory.packages.props') {
					try {
						packagesPropsCache.set(file, parseDirectoryPackagesProps(readFileSync(file, 'utf8'), file));
					} catch {
						// Ignore unreadable packages props.
					}
				} else if (lowerBase === 'global.json' && !globalJson) {
					try {
						globalJson = parseGlobalJson(readFileSync(file, 'utf8'), file);
					} catch {
						// Ignore malformed global.json.
					}
				}
			}
		}

		// Parse all discovered solutions (.slnx preferred over .sln when sorting)
		const solutions: ParsedSolution[] = [];
		const sortedSolutionPaths = [...solutionPaths].sort((a, b) => {
			const aSlnx = a.toLowerCase().endsWith('.slnx') ? 0 : 1;
			const bSlnx = b.toLowerCase().endsWith('.slnx') ? 0 : 1;
			if (aSlnx !== bSlnx) return aSlnx - bSlnx;
			return a.localeCompare(b);
		});

		for (const slnPath of sortedSolutionPaths) {
			try {
				const raw = readFileSync(slnPath, 'utf8');
				const parsed = slnPath.toLowerCase().endsWith('.slnx')
					? parseSlnx(raw, slnPath)
					: parseSln(raw, slnPath);
				solutions.push(parsed);
			} catch {
				// Skip unreadable solution file.
			}
		}

		// Determine active solution from workspaceState -> defaultSolutionSetting -> first discovered
		const savedSln = options?.workspaceState?.get<string>(STATE_ACTIVE_SOLUTION);
		let activeSolution: ParsedSolution | null = null;
		const preferredPath = savedSln || options?.defaultSolutionSetting || '';
		if (preferredPath) {
			const resolvedPref = normalizedRoots.length > 0 && !preferredPath.startsWith('/')
				? resolve(normalizedRoots[0], preferredPath)
				: resolve(preferredPath);
			activeSolution = solutions.find(s => resolve(s.filePath) === resolvedPref) ?? null;
		}
		if (!activeSolution && solutions.length > 0) {
			activeSolution = solutions[0];
		}

		// Collect all unique projects from active/all solutions + standalone discovery
		const allProjectPaths = new Set<string>(standaloneProjectPaths);
		for (const sln of solutions) {
			for (const p of sln.projects) {
				if (existsSync(p.fullPath)) {
					allProjectPaths.add(p.fullPath);
				}
			}
		}

		const projects: ParsedProject[] = [];
		for (const projPath of [...allProjectPaths].sort()) {
			const owningRoot = normalizedRoots.find(r => isUnderDir(projPath, r));
			const projDir = dirname(projPath);

			const nearestBuildPropsPath = findNearestUpwardFile(projDir, 'Directory.Build.props', owningRoot);
			let buildProps: DirectoryBuildPropsInfo | null = null;
			if (nearestBuildPropsPath) {
				buildProps = buildPropsCache.get(nearestBuildPropsPath) ?? null;
				if (!buildProps) {
					try {
						buildProps = parseDirectoryBuildProps(readFileSync(nearestBuildPropsPath, 'utf8'), nearestBuildPropsPath);
						buildPropsCache.set(nearestBuildPropsPath, buildProps);
					} catch {
						buildProps = null;
					}
				}
			}

			const nearestPkgPropsPath = findNearestUpwardFile(projDir, 'Directory.Packages.props', owningRoot);
			let pkgProps: DirectoryPackagesPropsInfo | null = null;
			if (nearestPkgPropsPath) {
				pkgProps = packagesPropsCache.get(nearestPkgPropsPath) ?? null;
				if (!pkgProps) {
					try {
						pkgProps = parseDirectoryPackagesProps(readFileSync(nearestPkgPropsPath, 'utf8'), nearestPkgPropsPath);
						packagesPropsCache.set(nearestPkgPropsPath, pkgProps);
					} catch {
						pkgProps = null;
					}
				}
			}

			try {
				const raw = readFileSync(projPath, 'utf8');
				projects.push(parseCsproj(raw, projPath, buildProps, pkgProps));
			} catch {
				// Skip unreadable project.
			}
		}

		// Build project dependency graph (project name -> referenced project names)
		const dependencyGraph: Record<string, string[]> = Object.create(null);
		for (const proj of projects) {
			dependencyGraph[proj.name] = proj.projectReferences.map(r => r.name);
		}

		const savedConfig = options?.workspaceState?.get<string>(STATE_ACTIVE_CONFIGURATION);
		const selectedConfiguration: 'Debug' | 'Release' =
			savedConfig === 'Release' || (!savedConfig && options?.defaultConfiguration === 'Release')
				? 'Release'
				: 'Debug';
		const selectedTargetFramework =
			options?.workspaceState?.get<string>(STATE_ACTIVE_TFM)
			?? options?.defaultTargetFramework
			?? '';

		const computed: WorkspaceModelSnapshot = {
			workspaceRoots: normalizedRoots,
			solutions,
			activeSolution,
			projects,
			dependencyGraph,
			globalJson,
			directoryBuildProps: [...buildPropsCache.values()],
			directoryPackagesProps: [...packagesPropsCache.values()],
			selectedConfiguration,
			selectedTargetFramework,
		};

		if (gen >= this.scanGeneration) {
			this.snapshot = computed;
		}
		return computed;
	}

	public async scanAsync(
		workspaceRoots: string[],
		options?: {
			workspaceState?: Memento;
			defaultSolutionSetting?: string;
			defaultConfiguration?: 'Debug' | 'Release';
			defaultTargetFramework?: string;
			signal?: AbortSignal;
		}
	): Promise<WorkspaceModelSnapshot | null> {
		this.activeScanController?.abort();
		const controller = new AbortController();
		this.activeScanController = controller;
		const gen = ++this.scanGeneration;

		const onExternalAbort = () => controller.abort();
		if (options?.signal) {
			if (options.signal.aborted) {
				controller.abort();
			} else {
				options.signal.addEventListener('abort', onExternalAbort, { once: true });
			}
		}

		try {
			const signal = controller.signal;
			const normalizedRoots = workspaceRoots.map(r => resolve(r)).filter(r => existsSync(r));
			const solutionPaths = new Set<string>();
			const standaloneProjectPaths = new Set<string>();
			const buildPropsCache = new Map<string, DirectoryBuildPropsInfo>();
			const packagesPropsCache = new Map<string, DirectoryPackagesPropsInfo>();
			let globalJson: GlobalJsonInfo | null = null;

			for (const root of normalizedRoots) {
				if (signal.aborted) return null;
				const files = await walkFilesAsync(root, 6, isWorkspaceMetadataFile, Number.POSITIVE_INFINITY, signal);
				if (signal.aborted) return null;
				for (const file of files) {
					if (signal.aborted) return null;
					const ext = extname(file).toLowerCase();
					const lowerBase = file.slice(file.lastIndexOf('/') + 1).toLowerCase();
					if (ext === '.slnx' || ext === '.sln') {
						solutionPaths.add(file);
					} else if (ext === '.csproj' || ext === '.fsproj' || ext === '.vbproj') {
						standaloneProjectPaths.add(file);
					} else if (lowerBase === 'directory.build.props') {
						try {
							buildPropsCache.set(file, parseDirectoryBuildProps(await readFile(file, 'utf8'), file));
						} catch {
							// Ignore unreadable props file.
						}
					} else if (lowerBase === 'directory.packages.props') {
						try {
							packagesPropsCache.set(file, parseDirectoryPackagesProps(await readFile(file, 'utf8'), file));
						} catch {
							// Ignore unreadable packages props.
						}
					} else if (lowerBase === 'global.json' && !globalJson) {
						try {
							globalJson = parseGlobalJson(await readFile(file, 'utf8'), file);
						} catch {
							// Ignore malformed global.json.
						}
					}
				}
			}

			const solutions: ParsedSolution[] = [];
			const sortedSolutionPaths = [...solutionPaths].sort((a, b) => {
				const aSlnx = a.toLowerCase().endsWith('.slnx') ? 0 : 1;
				const bSlnx = b.toLowerCase().endsWith('.slnx') ? 0 : 1;
				if (aSlnx !== bSlnx) return aSlnx - bSlnx;
				return a.localeCompare(b);
			});

			for (const slnPath of sortedSolutionPaths) {
				if (signal.aborted) return null;
				try {
					const raw = await readFile(slnPath, 'utf8');
					const parsed = slnPath.toLowerCase().endsWith('.slnx')
						? parseSlnx(raw, slnPath)
						: parseSln(raw, slnPath);
					solutions.push(parsed);
				} catch {
					// Skip unreadable solution file.
				}
			}

			const savedSln = options?.workspaceState?.get<string>(STATE_ACTIVE_SOLUTION);
			let activeSolution: ParsedSolution | null = null;
			const preferredPath = savedSln || options?.defaultSolutionSetting || '';
			if (preferredPath) {
				const resolvedPref = normalizedRoots.length > 0 && !preferredPath.startsWith('/')
					? resolve(normalizedRoots[0], preferredPath)
					: resolve(preferredPath);
				activeSolution = solutions.find(s => resolve(s.filePath) === resolvedPref) ?? null;
			}
			if (!activeSolution && solutions.length > 0) {
				activeSolution = solutions[0];
			}

			const allProjectPaths = new Set<string>(standaloneProjectPaths);
			for (const sln of solutions) {
				for (const p of sln.projects) {
					if (existsSync(p.fullPath)) {
						allProjectPaths.add(p.fullPath);
					}
				}
			}

			const projects: ParsedProject[] = [];
			for (const projPath of [...allProjectPaths].sort()) {
				if (signal.aborted) return null;
				const owningRoot = normalizedRoots.find(r => isUnderDir(projPath, r));
				const projDir = dirname(projPath);

				const nearestBuildPropsPath = findNearestUpwardFile(projDir, 'Directory.Build.props', owningRoot);
				let buildProps: DirectoryBuildPropsInfo | null = null;
				if (nearestBuildPropsPath) {
					buildProps = buildPropsCache.get(nearestBuildPropsPath) ?? null;
					if (!buildProps) {
						try {
							buildProps = parseDirectoryBuildProps(await readFile(nearestBuildPropsPath, 'utf8'), nearestBuildPropsPath);
							buildPropsCache.set(nearestBuildPropsPath, buildProps);
						} catch {
							buildProps = null;
						}
					}
				}

				const nearestPkgPropsPath = findNearestUpwardFile(projDir, 'Directory.Packages.props', owningRoot);
				let pkgProps: DirectoryPackagesPropsInfo | null = null;
				if (nearestPkgPropsPath) {
					pkgProps = packagesPropsCache.get(nearestPkgPropsPath) ?? null;
					if (!pkgProps) {
						try {
							pkgProps = parseDirectoryPackagesProps(await readFile(nearestPkgPropsPath, 'utf8'), nearestPkgPropsPath);
							packagesPropsCache.set(nearestPkgPropsPath, pkgProps);
						} catch {
							pkgProps = null;
						}
					}
				}

				try {
					const raw = await readFile(projPath, 'utf8');
					projects.push(parseCsproj(raw, projPath, buildProps, pkgProps));
				} catch {
					// Skip unreadable project.
				}
			}

			if (signal.aborted || gen !== this.scanGeneration) return null;

			const dependencyGraph: Record<string, string[]> = Object.create(null);
			for (const proj of projects) {
				dependencyGraph[proj.name] = proj.projectReferences.map(r => r.name);
			}

			const savedConfig = options?.workspaceState?.get<string>(STATE_ACTIVE_CONFIGURATION);
			const selectedConfiguration: 'Debug' | 'Release' =
				savedConfig === 'Release' || (!savedConfig && options?.defaultConfiguration === 'Release')
					? 'Release'
					: 'Debug';
			const selectedTargetFramework =
				options?.workspaceState?.get<string>(STATE_ACTIVE_TFM)
				?? options?.defaultTargetFramework
				?? '';

			const computed: WorkspaceModelSnapshot = {
				workspaceRoots: normalizedRoots,
				solutions,
				activeSolution,
				projects,
				dependencyGraph,
				globalJson,
				directoryBuildProps: [...buildPropsCache.values()],
				directoryPackagesProps: [...packagesPropsCache.values()],
				selectedConfiguration,
				selectedTargetFramework,
			};

			if (gen === this.scanGeneration) {
				this.snapshot = computed;
			}
			return computed;
		} finally {
			options?.signal?.removeEventListener('abort', onExternalAbort);
			if (this.activeScanController === controller) {
				this.activeScanController = null;
			}
		}
	}

	public getSnapshot(): WorkspaceModelSnapshot | null {
		return this.snapshot;
	}

	public findOwningProject(filePath: string, snapshot?: WorkspaceModelSnapshot | null): ParsedProject | null {
		const snap = snapshot ?? this.snapshot;
		if (!snap) return null;
		const absFile = resolve(filePath);
		let best: ParsedProject | null = null;
		let bestDirLen = -1;
		for (const proj of snap.projects) {
			const projDir = dirname(resolve(proj.filePath));
			if (isUnderDir(absFile, projDir) && projDir.length > bestDirLen) {
				best = proj;
				bestDirLen = projDir.length;
			}
		}
		return best;
	}

	public findAllCSharpFiles(workspaceRoots: string[], maxFiles = 500): string[] {
		const files: string[] = [];
		for (const root of workspaceRoots) {
			const remaining = maxFiles - files.length;
			if (remaining <= 0) return files;
			const found = walkFiles(resolve(root), 8, isCSharpFileName, remaining);
			files.push(...found);
			if (files.length >= maxFiles) return files;
		}
		return files;
	}
}
