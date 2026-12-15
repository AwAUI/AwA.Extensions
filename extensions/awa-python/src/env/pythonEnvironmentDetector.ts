// Python Virtual Environment & Interpreter Detector + pyproject.toml / requirements.txt parser
// (zero external dependencies, read-only scanning, workspaceState active interpreter persistence).

import { execFileSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { homedir } from 'node:os';
import { basename, delimiter, join, resolve } from 'node:path';
import type { Memento } from '../host/vscodeTypes.ts';

export const STATE_ACTIVE_INTERPRETER = 'awacode.python.activeInterpreterPath';

export type PythonEnvKind = 'venv' | 'conda' | 'pyenv' | 'uv' | 'configured' | 'system';

export interface PythonInterpreterInfo {
	id: string;
	path: string;
	envName: string;
	envDir: string | null;
	kind: PythonEnvKind;
	version: string | null;
	displayLabel: string;
	isVirtualEnv: boolean;
}

export interface PythonDependencyInfo {
	name: string;
	specifier: string;
	extras: string[];
	group: string;
	sourceFile: string;
}

export interface ParsedPyprojectToml {
	filePath: string;
	projectName: string | null;
	version: string | null;
	requiresPython: string | null;
	dependencies: PythonDependencyInfo[];
	optionalDependencies: Record<string, PythonDependencyInfo[]>;
	pytestAddopts: string[];
	pytestTestpaths: string[];
	pyrightTypeCheckingMode: string | null;
}

export interface PythonWorkspaceSnapshot {
	roots: string[];
	interpreters: PythonInterpreterInfo[];
	activeInterpreter: PythonInterpreterInfo | null;
	pyproject: ParsedPyprojectToml | null;
	requirementFiles: string[];
	dependencies: PythonDependencyInfo[];
	hasPyrightConfig: boolean;
	hasPytestIni: boolean;
}

function isFile(filePath: string): boolean {
	try {
		return existsSync(filePath) && statSync(filePath).isFile();
	} catch {
		return false;
	}
}

function isDir(dirPath: string): boolean {
	try {
		return existsSync(dirPath) && statSync(dirPath).isDirectory();
	} catch {
		return false;
	}
}

export function parseRequirementSpec(rawLine: string, group: string, sourceFile: string): PythonDependencyInfo | null {
	const noComment = rawLine.replace(/\s+#.*$/, '').trim();
	if (!noComment || noComment.startsWith('#')) return null;
	if (noComment.startsWith('-r ') || noComment.startsWith('--requirement') || noComment.startsWith('-c ') || noComment.startsWith('--')) {
		return null;
	}
	const cleaned = noComment.replace(/^-e\s+/, '').trim();
	// Split optional environment marker `; python_version >= "3.11"`
	const [pkgPart] = cleaned.split(';');
	const trimmedPkg = pkgPart.trim();
	if (!trimmedPkg) return null;

	// Match PEP 508: name[extra1,extra2] specifier
	const m = trimmedPkg.match(/^([A-Za-z0-9_.-]+)(?:\[([^\]]+)\])?\s*(.*)$/);
	if (!m) return null;

	const name = m[1];
	const extras = m[2] ? m[2].split(',').map(s => s.trim()).filter(Boolean) : [];
	const specifier = m[3]?.trim() ?? '';

	return {
		name,
		specifier,
		extras,
		group,
		sourceFile,
	};
}

export function parseRequirementsTxt(raw: string, filePath: string, group = 'requirements'): PythonDependencyInfo[] {
	const deps: PythonDependencyInfo[] = [];
	const seen = new Set<string>();
	for (const line of raw.replace(/\r\n/g, '\n').split('\n')) {
		const parsed = parseRequirementSpec(line, group, filePath);
		if (parsed) {
			const key = `${parsed.name.toLowerCase()}::${parsed.group}`;
			if (!seen.has(key)) {
				seen.add(key);
				deps.push(parsed);
			}
		}
	}
	return deps;
}

function extractTomlQuotedStrings(rawArray: string): string[] {
	const out: string[] = [];
	const re = /"((?:\\.|[^"\\])*)"|'((?:\\.|[^'\\])*)'/g;
	let m: RegExpExecArray | null;
	while ((m = re.exec(rawArray)) !== null) {
		out.push(m[1] ?? m[2] ?? '');
	}
	return out;
}

// Lightweight zero-dep TOML subset parser for PEP 621 / Poetry / Pytest / Pyright pyproject.toml.
export function parsePyprojectToml(raw: string, filePath: string): ParsedPyprojectToml {
	const absPath = resolve(filePath);
	const lines = raw.replace(/\r\n/g, '\n').split('\n');

	let section = '';
	let projectName: string | null = null;
	let version: string | null = null;
	let requiresPython: string | null = null;
	const dependencies: PythonDependencyInfo[] = [];
	const optionalDependencies: Record<string, PythonDependencyInfo[]> = {};
	const pytestAddopts: string[] = [];
	const pytestTestpaths: string[] = [];
	let pyrightTypeCheckingMode: string | null = null;

	for (let i = 0; i < lines.length; i++) {
		const rawLine = lines[i];
		const trimmed = rawLine.trim();
		if (!trimmed || trimmed.startsWith('#')) continue;

		const headerMatch = trimmed.match(/^\[([^\]]+)\]$/);
		if (headerMatch) {
			section = headerMatch[1].trim();
			continue;
		}

		// Accumulate multi-line array values `key = [ ... ]`
		const eqIdx = trimmed.indexOf('=');
		if (eqIdx < 0) continue;
		const key = trimmed.slice(0, eqIdx).trim().replace(/^['"]|['"]$/g, '');
		let valuePart = trimmed.slice(eqIdx + 1).trim();

		if (valuePart.startsWith('[')) {
			let bracketBalance = (valuePart.match(/\[/g)?.length ?? 0) - (valuePart.match(/\]/g)?.length ?? 0);
			while (bracketBalance > 0 && i + 1 < lines.length) {
				i++;
				const next = lines[i].replace(/#.*$/, '');
				valuePart += '\n' + next;
				bracketBalance += (next.match(/\[/g)?.length ?? 0) - (next.match(/\]/g)?.length ?? 0);
			}
		} else {
			valuePart = valuePart.replace(/\s+#.*$/, '').trim();
		}

		const unquote = (val: string) => {
			const m = val.match(/^["']([\s\S]*)["']$/);
			return m ? m[1] : val;
		};

		if (section === 'project') {
			if (key === 'name') projectName = unquote(valuePart);
			else if (key === 'version') version = unquote(valuePart);
			else if (key === 'requires-python') requiresPython = unquote(valuePart);
			else if (key === 'dependencies' && valuePart.startsWith('[')) {
				for (const item of extractTomlQuotedStrings(valuePart)) {
					const parsed = parseRequirementSpec(item, 'main', absPath);
					if (parsed) dependencies.push(parsed);
				}
			}
		} else if (section === 'project.optional-dependencies' && valuePart.startsWith('[')) {
			const groupList: PythonDependencyInfo[] = [];
			for (const item of extractTomlQuotedStrings(valuePart)) {
				const parsed = parseRequirementSpec(item, key, absPath);
				if (parsed) groupList.push(parsed);
			}
			optionalDependencies[key] = groupList;
		} else if (section === 'tool.poetry') {
			if (key === 'name' && !projectName) projectName = unquote(valuePart);
			else if (key === 'version' && !version) version = unquote(valuePart);
		} else if (section === 'tool.poetry.dependencies') {
			if (key.toLowerCase() === 'python') {
				if (!requiresPython) requiresPython = unquote(valuePart);
			} else {
				const spec = unquote(valuePart);
				dependencies.push({ name: key, specifier: spec, extras: [], group: 'poetry', sourceFile: absPath });
			}
		} else if (section === 'tool.pytest.ini_options') {
			if (key === 'addopts') {
				const rawOpts = unquote(valuePart).split(/\s+/).filter(Boolean);
				pytestAddopts.push(...rawOpts);
			} else if (key === 'testpaths' && valuePart.startsWith('[')) {
				pytestTestpaths.push(...extractTomlQuotedStrings(valuePart));
			}
		} else if (section === 'tool.pyright') {
			if (key === 'typeCheckingMode') {
				pyrightTypeCheckingMode = unquote(valuePart);
			}
		}
	}

	return {
		filePath: absPath,
		projectName,
		version,
		requiresPython,
		dependencies,
		optionalDependencies,
		pytestAddopts,
		pytestTestpaths,
		pyrightTypeCheckingMode,
	};
}

export function parsePyvenvCfg(raw: string): { version: string | null; prompt: string | null; home: string | null } {
	let version: string | null = null;
	let prompt: string | null = null;
	let home: string | null = null;
	for (const line of raw.replace(/\r\n/g, '\n').split('\n')) {
		const m = line.match(/^\s*([A-Za-z0-9_.-]+)\s*=\s*(.+?)\s*$/);
		if (!m) continue;
		const key = m[1].toLowerCase();
		const val = m[2].trim();
		if (key === 'version' || key === 'version_info') {
			const verMatch = val.match(/(\d+\.\d+(?:\.\d+)?)/);
			if (verMatch && !version) version = verMatch[1];
		} else if (key === 'prompt') {
			prompt = val.replace(/^['"]|['"]$/g, '');
		} else if (key === 'home') {
			home = val;
		}
	}
	return { version, prompt, home };
}

function probePythonVersion(pythonPath: string): string | null {
	try {
		const out = execFileSync(pythonPath, ['--version'], {
			encoding: 'utf8',
			timeout: 3000,
			stdio: ['ignore', 'pipe', 'pipe'],
		}).trim();
		const m = out.match(/Python\s+(\d+\.\d+(?:\.\d+)?)/i);
		return m ? m[1] : (out || null);
	} catch {
		return null;
	}
}

function resolveVenvPythonExecutable(venvDir: string): string | null {
	const candidates = process.platform === 'win32'
		? [join(venvDir, 'Scripts', 'python.exe'), join(venvDir, 'python.exe')]
		: [join(venvDir, 'bin', 'python3'), join(venvDir, 'bin', 'python')];
	for (const c of candidates) {
		if (isFile(c)) return c;
	}
	return null;
}

function makeInterpreterEntry(
	pythonPath: string,
	kind: PythonEnvKind,
	envName: string,
	envDir: string | null,
	knownVersion?: string | null
): PythonInterpreterInfo {
	const abs = resolve(pythonPath);
	const version = knownVersion ?? probePythonVersion(abs);
	const shortVer = version ? version.split('.').slice(0, 3).join('.') : '3.x';
	const displayLabel = envName ? `Python ${shortVer} (${envName})` : `Python ${shortVer}`;
	return {
		id: `${kind}:${abs}`,
		path: abs,
		envName,
		envDir,
		kind,
		version,
		displayLabel,
		isVirtualEnv: kind === 'venv' || kind === 'conda',
	};
}

export function detectPythonInterpreters(
	roots: string[],
	options?: { defaultInterpreterPath?: string; probeSystem?: boolean }
): PythonInterpreterInfo[] {
	const found: PythonInterpreterInfo[] = [];
	const seenPaths = new Set<string>();

	const pushIfNew = (info: PythonInterpreterInfo) => {
		const norm = info.path.toLowerCase();
		if (seenPaths.has(norm)) return;
		seenPaths.add(norm);
		found.push(info);
	};

	// 1. Workspace local virtual environments (.venv, venv, env, .env)
	const localVenvNames = ['.venv', 'venv', 'env', '.env'];
	for (const root of roots) {
		const absRoot = resolve(root);
		for (const folderName of localVenvNames) {
			const venvDir = join(absRoot, folderName);
			if (!isDir(venvDir)) continue;
			const pyExe = resolveVenvPythonExecutable(venvDir);
			const cfgPath = join(venvDir, 'pyvenv.cfg');
			let cfgVersion: string | null = null;
			let cfgPrompt: string | null = null;
			if (isFile(cfgPath)) {
				try {
					const parsed = parsePyvenvCfg(readFileSync(cfgPath, 'utf8'));
					cfgVersion = parsed.version;
					cfgPrompt = parsed.prompt;
				} catch {
					// Ignore malformed pyvenv.cfg.
				}
			}
			if (pyExe) {
				pushIfNew(makeInterpreterEntry(pyExe, 'venv', cfgPrompt || folderName, venvDir, cfgVersion));
			} else if (isFile(cfgPath)) {
				// Synthetic or minimal venv layout with pyvenv.cfg present
				const fallbackExe = process.platform === 'win32'
					? join(venvDir, 'Scripts', 'python.exe')
					: join(venvDir, 'bin', 'python');
				pushIfNew({
					id: `venv:${resolve(fallbackExe)}`,
					path: resolve(fallbackExe),
					envName: cfgPrompt || folderName,
					envDir: venvDir,
					kind: 'venv',
					version: cfgVersion,
					displayLabel: `Python ${cfgVersion ?? '3.x'} (${cfgPrompt || folderName})`,
					isVirtualEnv: true,
				});
			}
		}
	}

	// 2. Active VIRTUAL_ENV or CONDA_PREFIX environment variables
	if (process.env.VIRTUAL_ENV && isDir(process.env.VIRTUAL_ENV)) {
		const pyExe = resolveVenvPythonExecutable(process.env.VIRTUAL_ENV);
		if (pyExe) {
			pushIfNew(makeInterpreterEntry(pyExe, 'venv', basename(process.env.VIRTUAL_ENV), process.env.VIRTUAL_ENV));
		}
	}
	if (process.env.CONDA_PREFIX && isDir(process.env.CONDA_PREFIX)) {
		const pyExe = resolveVenvPythonExecutable(process.env.CONDA_PREFIX);
		if (pyExe) {
			pushIfNew(makeInterpreterEntry(pyExe, 'conda', `conda:${basename(process.env.CONDA_PREFIX)}`, process.env.CONDA_PREFIX));
		}
	}

	// 3. Configured defaultInterpreterPath (if absolute path)
	const cfgPath = options?.defaultInterpreterPath?.trim();
	if (cfgPath && cfgPath !== 'python3' && cfgPath !== 'python' && isFile(resolve(cfgPath))) {
		pushIfNew(makeInterpreterEntry(resolve(cfgPath), 'configured', 'configured', null));
	}

	// 4. pyenv & uv & conda standard home installations
	const home = homedir();
	const pyenvRoot = process.env.PYENV_ROOT || join(home, '.pyenv');
	const pyenvVersionsDir = join(pyenvRoot, 'versions');
	if (isDir(pyenvVersionsDir)) {
		try {
			for (const ver of readdirSync(pyenvVersionsDir).sort()) {
				const verDir = join(pyenvVersionsDir, ver);
				const pyExe = resolveVenvPythonExecutable(verDir);
				if (pyExe) {
					pushIfNew(makeInterpreterEntry(pyExe, 'pyenv', `pyenv:${ver}`, verDir, ver.match(/^\d+\.\d+/) ? ver : null));
				}
			}
		} catch {
			// Skip unreadable dir.
		}
	}

	const uvPythonDir = join(home, '.local', 'share', 'uv', 'python');
	if (isDir(uvPythonDir)) {
		try {
			for (const entry of readdirSync(uvPythonDir).sort()) {
				const dir = join(uvPythonDir, entry);
				const pyExe = resolveVenvPythonExecutable(dir);
				if (pyExe) {
					const verMatch = entry.match(/(\d+\.\d+\.\d+)/);
					pushIfNew(makeInterpreterEntry(pyExe, 'uv', `uv:${entry}`, dir, verMatch?.[1] ?? null));
				}
			}
		} catch {
			// Skip.
		}
	}

	// 5. System python3 / python on PATH
	if (options?.probeSystem !== false) {
		const names = process.platform === 'win32' ? ['python.exe', 'python3.exe'] : ['python3', 'python'];
		for (const dir of (process.env.PATH ?? '').split(delimiter).filter(Boolean)) {
			for (const name of names) {
				const candidate = join(dir, name);
				if (isFile(candidate)) {
					pushIfNew(makeInterpreterEntry(candidate, 'system', 'system', null));
					break;
				}
			}
		}
	}

	return found;
}

export class PythonWorkspaceModel {
	private snapshot: PythonWorkspaceSnapshot | null = null;

	public getSnapshot(): PythonWorkspaceSnapshot | null {
		return this.snapshot;
	}

	public scan(
		roots: string[],
		options?: {
			workspaceState?: Memento;
			defaultInterpreterPath?: string;
		}
	): PythonWorkspaceSnapshot {
		const normalizedRoots = roots.map(r => resolve(r)).filter(r => existsSync(r));
		const interpreters = detectPythonInterpreters(normalizedRoots, {
			defaultInterpreterPath: options?.defaultInterpreterPath,
		});

		const persistedPath = options?.workspaceState?.get<string>(STATE_ACTIVE_INTERPRETER);
		let activeInterpreter: PythonInterpreterInfo | null = null;
		if (persistedPath) {
			activeInterpreter = interpreters.find(i => resolve(i.path) === resolve(persistedPath)) ?? null;
			if (!activeInterpreter && isFile(persistedPath)) {
				activeInterpreter = makeInterpreterEntry(persistedPath, 'configured', 'selected', null);
				interpreters.unshift(activeInterpreter);
			}
		}
		if (!activeInterpreter) {
			activeInterpreter = interpreters[0] ?? null;
		}

		let pyproject: ParsedPyprojectToml | null = null;
		const requirementFiles: string[] = [];
		const allDependencies: PythonDependencyInfo[] = [];
		let hasPyrightConfig = false;
		let hasPytestIni = false;

		for (const root of normalizedRoots) {
			const pyprojPath = join(root, 'pyproject.toml');
			if (!pyproject && isFile(pyprojPath)) {
				try {
					pyproject = parsePyprojectToml(readFileSync(pyprojPath, 'utf8'), pyprojPath);
					allDependencies.push(...pyproject.dependencies);
					for (const groupDeps of Object.values(pyproject.optionalDependencies)) {
						allDependencies.push(...groupDeps);
					}
				} catch {
					// Ignore malformed pyproject.toml.
				}
			}

			for (const reqName of ['requirements.txt', 'requirements-dev.txt', 'requirements-test.txt']) {
				const reqPath = join(root, reqName);
				if (isFile(reqPath)) {
					requirementFiles.push(reqPath);
					try {
						const group = reqName === 'requirements.txt' ? 'requirements' : reqName.replace(/\.txt$/, '');
						allDependencies.push(...parseRequirementsTxt(readFileSync(reqPath, 'utf8'), reqPath, group));
					} catch {
						// Ignore.
					}
				}
			}

			if (isFile(join(root, 'pyrightconfig.json'))) hasPyrightConfig = true;
			if (isFile(join(root, 'pytest.ini'))) hasPytestIni = true;
		}

		this.snapshot = {
			roots: normalizedRoots,
			interpreters,
			activeInterpreter,
			pyproject,
			requirementFiles,
			dependencies: allDependencies,
			hasPyrightConfig,
			hasPytestIni,
		};
		return this.snapshot;
	}
}
