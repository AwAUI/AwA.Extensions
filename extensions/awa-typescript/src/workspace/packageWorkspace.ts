// Workspace parser for package.json, tsconfig.json / jsconfig.json, lockfile package manager detection,
// and TypeScript version discovery (zero external runtime dependencies).

import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { basename, dirname, join, relative, resolve } from 'node:path';
import type { PackageManagerSetting } from '../host/vscodeSafe.ts';

export type DetectedPackageManager = 'npm' | 'pnpm' | 'yarn' | 'bun';

export interface PackageDependencyInfo {
	name: string;
	version: string;
	section: 'dependencies' | 'devDependencies' | 'peerDependencies' | 'optionalDependencies';
}

export interface ParsedPackageJson {
	filePath: string;
	dirPath: string;
	relativeDir: string;
	name: string;
	version: string;
	private: boolean;
	moduleType: 'module' | 'commonjs' | 'unspecified';
	packageManagerField: string | null;
	scripts: Record<string, string>;
	dependencies: Record<string, string>;
	devDependencies: Record<string, string>;
	peerDependencies: Record<string, string>;
	optionalDependencies: Record<string, string>;
	allDependencies: PackageDependencyInfo[];
	workspaces: string[];
	engines: Record<string, string>;
	tsconfigPath: string | null;
	jsconfigPath: string | null;
}

export interface ParsedTsConfig {
	filePath: string;
	dirPath: string;
	extends: string | string[] | null;
	compilerOptions: {
		target?: string;
		module?: string;
		moduleResolution?: string;
		strict?: boolean;
		jsx?: string;
		outDir?: string;
		rootDir?: string;
		noEmit?: boolean;
		paths?: Record<string, string[]>;
		lib?: string[];
		[key: string]: unknown;
	};
	include: string[];
	exclude: string[];
	references: string[];
}

export interface LockfileDetection {
	packageManager: DetectedPackageManager;
	source: 'setting' | 'lockfile' | 'packageManager-field' | 'default';
	lockfilePath: string | null;
}

export interface TsWorkspaceSnapshot {
	roots: string[];
	packages: ParsedPackageJson[];
	tsconfigs: ParsedTsConfig[];
	packageManager: LockfileDetection;
	typescriptVersion: string | null;
	typescriptSource: 'tsdk' | 'local-node-modules' | 'package-json' | 'none';
}

const SKIP_DIRS = new Set([
	'node_modules',
	'.git',
	'.hg',
	'.svn',
	'dist',
	'build',
	'out',
	'.next',
	'.nuxt',
	'.turbo',
	'.cache',
	'coverage',
	'__pycache__',
	'.venv',
	'artifacts',
]);

// Strip single-line comments, block comments, and trailing commas for JSONC (tsconfig.json / jsconfig.json).
export function stripJsonCommentsAndTrailingCommas(raw: string): string {
	let out = '';
	let i = 0;
	const len = raw.length;
	let inString = false;
	while (i < len) {
		const ch = raw[i];
		if (inString) {
			out += ch;
			if (ch === '\\' && i + 1 < len) {
				out += raw[i + 1];
				i += 2;
				continue;
			}
			if (ch === '"') {
				inString = false;
			}
			i++;
			continue;
		}
		if (ch === '"') {
			inString = true;
			out += ch;
			i++;
			continue;
		}
		if (ch === '/' && raw[i + 1] === '/') {
			i += 2;
			while (i < len && raw[i] !== '\n') i++;
			continue;
		}
		if (ch === '/' && raw[i + 1] === '*') {
			i += 2;
			while (i < len && !(raw[i] === '*' && raw[i + 1] === '/')) i++;
			i = Math.min(len, i + 2);
			continue;
		}
		out += ch;
		i++;
	}

	// Remove trailing commas before } or ] outside strings
	let cleaned = '';
	inString = false;
	for (let k = 0; k < out.length; k++) {
		const c = out[k];
		if (inString) {
			cleaned += c;
			if (c === '\\' && k + 1 < out.length) {
				cleaned += out[k + 1];
				k++;
				continue;
			}
			if (c === '"') inString = false;
			continue;
		}
		if (c === '"') {
			inString = true;
			cleaned += c;
			continue;
		}
		if (c === ',') {
			let look = k + 1;
			while (look < out.length && /\s/.test(out[look])) look++;
			if (out[look] === '}' || out[look] === ']') {
				continue;
			}
		}
		cleaned += c;
	}
	return cleaned;
}

function toStringRecord(obj: unknown): Record<string, string> {
	if (!obj || typeof obj !== 'object' || Array.isArray(obj)) {
		return {};
	}
	const result: Record<string, string> = {};
	for (const [k, v] of Object.entries(obj as Record<string, unknown>)) {
		if (typeof v === 'string') {
			result[k] = v;
		}
	}
	return result;
}

export function parsePackageJsonContent(raw: string, filePath: string, workspaceRoot?: string): ParsedPackageJson {
	const parsed = JSON.parse(raw) as Record<string, unknown>;
	const absPath = resolve(filePath);
	const dirPath = dirname(absPath);
	const relDir = workspaceRoot ? (relative(resolve(workspaceRoot), dirPath).replace(/\\/g, '/') || '.') : basename(dirPath);

	const dependencies = toStringRecord(parsed.dependencies);
	const devDependencies = toStringRecord(parsed.devDependencies);
	const peerDependencies = toStringRecord(parsed.peerDependencies);
	const optionalDependencies = toStringRecord(parsed.optionalDependencies);

	const allDependencies: PackageDependencyInfo[] = [];
	const pushSection = (rec: Record<string, string>, section: PackageDependencyInfo['section']) => {
		for (const name of Object.keys(rec).sort()) {
			allDependencies.push({ name, version: rec[name], section });
		}
	};
	pushSection(dependencies, 'dependencies');
	pushSection(devDependencies, 'devDependencies');
	pushSection(peerDependencies, 'peerDependencies');
	pushSection(optionalDependencies, 'optionalDependencies');

	let workspaces: string[] = [];
	if (Array.isArray(parsed.workspaces)) {
		workspaces = parsed.workspaces.filter((w): w is string => typeof w === 'string');
	} else if (parsed.workspaces && typeof parsed.workspaces === 'object') {
		const pkgs = (parsed.workspaces as { packages?: unknown }).packages;
		if (Array.isArray(pkgs)) {
			workspaces = pkgs.filter((w): w is string => typeof w === 'string');
		}
	}

	const tsconfigCandidate = join(dirPath, 'tsconfig.json');
	const jsconfigCandidate = join(dirPath, 'jsconfig.json');

	return {
		filePath: absPath,
		dirPath,
		relativeDir: relDir,
		name: typeof parsed.name === 'string' && parsed.name.trim() ? parsed.name.trim() : basename(dirPath),
		version: typeof parsed.version === 'string' ? parsed.version : '0.0.0',
		private: Boolean(parsed.private),
		moduleType: parsed.type === 'module' ? 'module' : (parsed.type === 'commonjs' ? 'commonjs' : 'unspecified'),
		packageManagerField: typeof parsed.packageManager === 'string' ? parsed.packageManager : null,
		scripts: toStringRecord(parsed.scripts),
		dependencies,
		devDependencies,
		peerDependencies,
		optionalDependencies,
		allDependencies,
		workspaces,
		engines: toStringRecord(parsed.engines),
		tsconfigPath: existsSync(tsconfigCandidate) ? tsconfigCandidate : null,
		jsconfigPath: existsSync(jsconfigCandidate) ? jsconfigCandidate : null,
	};
}

export function parseTsConfigContent(raw: string, filePath: string): ParsedTsConfig {
	const cleaned = stripJsonCommentsAndTrailingCommas(raw);
	const parsed = JSON.parse(cleaned) as Record<string, unknown>;
	const absPath = resolve(filePath);
	const compilerOptions = (parsed.compilerOptions && typeof parsed.compilerOptions === 'object' && !Array.isArray(parsed.compilerOptions))
		? (parsed.compilerOptions as ParsedTsConfig['compilerOptions'])
		: {};

	let ext: string | string[] | null = null;
	if (typeof parsed.extends === 'string') {
		ext = parsed.extends;
	} else if (Array.isArray(parsed.extends)) {
		ext = parsed.extends.filter((x): x is string => typeof x === 'string');
	}

	const include = Array.isArray(parsed.include)
		? parsed.include.filter((x): x is string => typeof x === 'string')
		: [];
	const exclude = Array.isArray(parsed.exclude)
		? parsed.exclude.filter((x): x is string => typeof x === 'string')
		: [];
	const references = Array.isArray(parsed.references)
		? parsed.references
			.map(r => (r && typeof r === 'object' && typeof (r as { path?: unknown }).path === 'string' ? (r as { path: string }).path : null))
			.filter((x): x is string => x !== null)
		: [];

	return {
		filePath: absPath,
		dirPath: dirname(absPath),
		extends: ext,
		compilerOptions,
		include,
		exclude,
		references,
	};
}

export function detectPackageManagerForRoot(
	rootDir: string,
	configured: PackageManagerSetting = 'auto',
	rootPackage?: ParsedPackageJson | null
): LockfileDetection {
	if (configured !== 'auto') {
		return {
			packageManager: configured,
			source: 'setting',
			lockfilePath: null,
		};
	}

	const resolvedRoot = resolve(rootDir);
	const lockfileChecks: Array<{ file: string; pm: DetectedPackageManager }> = [
		{ file: 'pnpm-lock.yaml', pm: 'pnpm' },
		{ file: 'yarn.lock', pm: 'yarn' },
		{ file: 'bun.lockb', pm: 'bun' },
		{ file: 'bun.lock', pm: 'bun' },
		{ file: 'package-lock.json', pm: 'npm' },
		{ file: 'npm-shrinkwrap.json', pm: 'npm' },
	];

	for (const check of lockfileChecks) {
		const candidate = join(resolvedRoot, check.file);
		if (existsSync(candidate)) {
			return {
				packageManager: check.pm,
				source: 'lockfile',
				lockfilePath: candidate,
			};
		}
	}

	if (rootPackage?.packageManagerField) {
		const lower = rootPackage.packageManagerField.toLowerCase();
		if (lower.startsWith('pnpm')) return { packageManager: 'pnpm', source: 'packageManager-field', lockfilePath: null };
		if (lower.startsWith('yarn')) return { packageManager: 'yarn', source: 'packageManager-field', lockfilePath: null };
		if (lower.startsWith('bun')) return { packageManager: 'bun', source: 'packageManager-field', lockfilePath: null };
		if (lower.startsWith('npm')) return { packageManager: 'npm', source: 'packageManager-field', lockfilePath: null };
	}

	return {
		packageManager: 'npm',
		source: 'default',
		lockfilePath: null,
	};
}

export function buildScriptCommandArgs(pm: DetectedPackageManager, scriptName: string, extraArgs: string[] = []): { executable: string; args: string[] } {
	if (pm === 'yarn') {
		return { executable: 'yarn', args: ['run', scriptName, ...extraArgs] };
	}
	if (pm === 'pnpm') {
		return { executable: 'pnpm', args: ['run', scriptName, ...extraArgs] };
	}
	if (pm === 'bun') {
		return { executable: 'bun', args: ['run', scriptName, ...extraArgs] };
	}
	const tail = extraArgs.length > 0 ? ['--', ...extraArgs] : [];
	return { executable: 'npm', args: ['run', scriptName, ...tail] };
}

function walkForManifests(
	root: string,
	dir: string,
	depth: number,
	maxDepth: number,
	pkgFiles: string[],
	tsConfigFiles: string[]
): void {
	if (depth > maxDepth) return;
	let entries: string[];
	try {
		entries = readdirSync(dir).sort();
	} catch {
		return;
	}

	for (const name of entries) {
		if (name === 'package.json') {
			pkgFiles.push(join(dir, name));
			continue;
		}
		if (name === 'tsconfig.json') {
			tsConfigFiles.push(join(dir, name));
			continue;
		}
		if (SKIP_DIRS.has(name) || name.startsWith('.')) {
			continue;
		}
		const full = join(dir, name);
		try {
			if (statSync(full).isDirectory()) {
				walkForManifests(root, full, depth + 1, maxDepth, pkgFiles, tsConfigFiles);
			}
		} catch {
			// Skip unreadable entries.
		}
	}
}

export function detectWorkspaceTypeScriptVersion(
	roots: string[],
	packages: ParsedPackageJson[],
	tsdkSetting?: string
): { version: string | null; source: TsWorkspaceSnapshot['typescriptSource'] } {
	if (tsdkSetting && tsdkSetting.trim()) {
		const tsdkPkg = resolve(tsdkSetting.trim(), '..', 'package.json');
		if (existsSync(tsdkPkg)) {
			try {
				const parsed = JSON.parse(readFileSync(tsdkPkg, 'utf8')) as { version?: string };
				if (parsed.version) {
					return { version: parsed.version, source: 'tsdk' };
				}
			} catch {
				// Ignore malformed file.
			}
		}
	}

	for (const root of roots) {
		const localTsPkg = join(resolve(root), 'node_modules', 'typescript', 'package.json');
		if (existsSync(localTsPkg)) {
			try {
				const parsed = JSON.parse(readFileSync(localTsPkg, 'utf8')) as { version?: string };
				if (parsed.version) {
					return { version: parsed.version, source: 'local-node-modules' };
				}
			} catch {
				// Ignore.
			}
		}
	}

	for (const pkg of packages) {
		const spec = pkg.devDependencies.typescript ?? pkg.dependencies.typescript;
		if (spec) {
			return { version: spec.replace(/^[^\d]*/, '') || spec, source: 'package-json' };
		}
	}

	return { version: null, source: 'none' };
}

export class TsWorkspaceModel {
	private snapshot: TsWorkspaceSnapshot | null = null;

	public getSnapshot(): TsWorkspaceSnapshot | null {
		return this.snapshot;
	}

	public scan(
		roots: string[],
		options?: { packageManagerSetting?: PackageManagerSetting; tsdk?: string; maxDepth?: number }
	): TsWorkspaceSnapshot {
		const normalizedRoots = roots.map(r => resolve(r)).filter(r => existsSync(r));
		const maxDepth = options?.maxDepth ?? 3;
		const packages: ParsedPackageJson[] = [];
		const tsconfigs: ParsedTsConfig[] = [];

		for (const root of normalizedRoots) {
			const pkgFiles: string[] = [];
			const tsFiles: string[] = [];
			walkForManifests(root, root, 0, maxDepth, pkgFiles, tsFiles);

			for (const pkgPath of pkgFiles) {
				try {
					packages.push(parsePackageJsonContent(readFileSync(pkgPath, 'utf8'), pkgPath, root));
				} catch {
					// Skip invalid package.json cleanly.
				}
			}

			for (const tsPath of tsFiles) {
				try {
					tsconfigs.push(parseTsConfigContent(readFileSync(tsPath, 'utf8'), tsPath));
				} catch {
					// Skip malformed tsconfig.json cleanly.
				}
			}
		}

		// Ensure root package comes first, then lexicographical by relativeDir
		packages.sort((a, b) => {
			if (a.relativeDir === '.' && b.relativeDir !== '.') return -1;
			if (b.relativeDir === '.' && a.relativeDir !== '.') return 1;
			return a.relativeDir.localeCompare(b.relativeDir);
		});

		const primaryRoot = normalizedRoots[0];
		const rootPkg = packages.find(p => p.relativeDir === '.') ?? packages[0] ?? null;
		const packageManager = primaryRoot
			? detectPackageManagerForRoot(primaryRoot, options?.packageManagerSetting ?? 'auto', rootPkg)
			: {
				packageManager: (options?.packageManagerSetting && options.packageManagerSetting !== 'auto'
					? options.packageManagerSetting
					: 'npm') as DetectedPackageManager,
				source: (options?.packageManagerSetting && options.packageManagerSetting !== 'auto' ? 'setting' : 'default') as LockfileDetection['source'],
				lockfilePath: null,
			};

		const tsVer = detectWorkspaceTypeScriptVersion(normalizedRoots, packages, options?.tsdk);

		this.snapshot = {
			roots: normalizedRoots,
			packages,
			tsconfigs,
			packageManager,
			typescriptVersion: tsVer.version,
			typescriptSource: tsVer.source,
		};
		return this.snapshot;
	}
}
