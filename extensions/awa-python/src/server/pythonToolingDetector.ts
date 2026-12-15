// Read-only Python tooling detector (python3, active venv, pyright-langserver, debugpy, pytest, ruff, black).
// Never modifies user environments or global packages.

import { execFileSync } from 'node:child_process';
import { existsSync, statSync } from 'node:fs';
import { homedir } from 'node:os';
import { delimiter, dirname, join, resolve } from 'node:path';
import type { PythonWorkspaceSnapshot } from '../env/pythonEnvironmentDetector.ts';
import type { PythonExtensionSettings } from '../host/vscodeSafe.ts';

export interface DetectedPythonTool {
	available: boolean;
	path: string | null;
	version: string | null;
	source: 'active-venv' | 'config' | 'path' | 'awacode-tools' | 'python-module' | 'not-found';
}

export interface PythonToolingStatus {
	platform: NodeJS.Platform;
	arch: string;
	python: DetectedPythonTool;
	activeVenv: {
		active: boolean;
		name: string | null;
		path: string | null;
	};
	pyright: DetectedPythonTool;
	debugpy: DetectedPythonTool;
	pytest: DetectedPythonTool;
	ruff: DetectedPythonTool;
	black: DetectedPythonTool;
}

export interface PythonDoctorReport {
	health: 'healthy' | 'degraded' | 'missing-python';
	tooling: PythonToolingStatus;
	workspace: {
		roots: string[];
		interpreterCount: number;
		activeInterpreter: string | null;
		dependencyCount: number;
		hasPyproject: boolean;
		requirementFiles: number;
	};
	recommendations: string[];
	summaryLines: string[];
}

function isFile(filePath: string): boolean {
	try {
		return existsSync(filePath) && statSync(filePath).isFile();
	} catch {
		return false;
	}
}

function searchPath(executableNames: string[]): string | null {
	for (const dir of (process.env.PATH ?? '').split(delimiter).filter(Boolean)) {
		for (const name of executableNames) {
			const candidate = join(dir, name);
			if (isFile(candidate)) return candidate;
		}
	}
	return null;
}

function safeExecFirstLine(exe: string, args: string[], timeoutMs = 4000): string | null {
	try {
		const out = execFileSync(exe, args, {
			encoding: 'utf8',
			timeout: timeoutMs,
			stdio: ['ignore', 'pipe', 'pipe'],
		}).trim();
		const first = out.split(/\r?\n/)[0]?.trim() ?? '';
		return first || null;
	} catch {
		return null;
	}
}

function exeNames(base: string): string[] {
	return process.platform === 'win32' ? [`${base}.exe`, `${base}.cmd`, base] : [base];
}

function detectCliTool(
	baseName: string,
	versionArgs: string[],
	options?: { configuredPath?: string; venvBinDir?: string | null; checkAwaTools?: boolean }
): DetectedPythonTool {
	if (options?.configuredPath && options.configuredPath.trim()) {
		const abs = resolve(options.configuredPath.trim());
		if (isFile(abs)) {
			return {
				available: true,
				path: abs,
				version: safeExecFirstLine(abs, versionArgs),
				source: 'config',
			};
		}
	}

	const names = exeNames(baseName);
	if (options?.venvBinDir) {
		for (const name of names) {
			const venvCandidate = join(options.venvBinDir, name);
			if (isFile(venvCandidate)) {
				return {
					available: true,
					path: venvCandidate,
					version: safeExecFirstLine(venvCandidate, versionArgs),
					source: 'active-venv',
				};
			}
		}
	}

	const fromPath = searchPath(names);
	if (fromPath) {
		return {
			available: true,
			path: fromPath,
			version: safeExecFirstLine(fromPath, versionArgs),
			source: 'path',
		};
	}

	if (options?.checkAwaTools) {
		const home = homedir();
		for (const name of names) {
			const candidate = join(home, '.awacode', 'tools', baseName, name);
			if (isFile(candidate)) {
				return {
					available: true,
					path: candidate,
					version: safeExecFirstLine(candidate, versionArgs),
					source: 'awacode-tools',
				};
			}
		}
	}

	return {
		available: false,
		path: null,
		version: null,
		source: 'not-found',
	};
}

function detectPythonModule(pythonPath: string | null, moduleName: string): DetectedPythonTool {
	if (!pythonPath || !isFile(pythonPath)) {
		return { available: false, path: null, version: null, source: 'not-found' };
	}
	const out = safeExecFirstLine(pythonPath, [
		'-c',
		`import ${moduleName}; print(getattr(${moduleName}, '__version__', 'installed'))`,
	]);
	if (out) {
		return {
			available: true,
			path: pythonPath,
			version: out,
			source: 'python-module',
		};
	}
	return { available: false, path: null, version: null, source: 'not-found' };
}

export function detectPythonTooling(
	settings?: Partial<PythonExtensionSettings>,
	workspace?: PythonWorkspaceSnapshot | null
): PythonToolingStatus {
	const active = workspace?.activeInterpreter ?? null;
	const activeExe = active?.path && isFile(active.path) ? active.path : null;
	const systemPython = activeExe
		? {
			available: true,
			path: activeExe,
			version: active?.version ?? safeExecFirstLine(activeExe, ['--version']),
			source: (active?.isVirtualEnv ? 'active-venv' : 'path') as DetectedPythonTool['source'],
		}
		: detectCliTool('python3', ['--version'], { configuredPath: settings?.defaultInterpreterPath !== 'python3' ? settings?.defaultInterpreterPath : undefined });

	const venvBinDir = active?.isVirtualEnv && activeExe ? dirname(activeExe) : null;

	const pyright = detectCliTool('pyright-langserver', ['--version'], {
		configuredPath: settings?.serverPath,
		venvBinDir,
		checkAwaTools: true,
	});

	const pytestCli = detectCliTool('pytest', ['--version'], { venvBinDir });
	const pytest = pytestCli.available ? pytestCli : detectPythonModule(systemPython.path, 'pytest');
	const debugpy = detectPythonModule(systemPython.path, 'debugpy');
	const ruff = detectCliTool('ruff', ['--version'], { venvBinDir });
	const black = detectCliTool('black', ['--version'], { venvBinDir });

	return {
		platform: process.platform,
		arch: process.arch,
		python: systemPython,
		activeVenv: {
			active: Boolean(active?.isVirtualEnv),
			name: active?.isVirtualEnv ? active.envName : null,
			path: active?.isVirtualEnv ? active.envDir : null,
		},
		pyright,
		debugpy,
		pytest,
		ruff,
		black,
	};
}

export function buildPythonDoctorReport(
	tooling: PythonToolingStatus,
	workspace: PythonWorkspaceSnapshot | null
): PythonDoctorReport {
	const recommendations: string[] = [];

	if (!tooling.python.available) {
		recommendations.push('Install Python 3.12+ (https://www.python.org) or configure awacode.python.defaultInterpreterPath.');
	}
	if (!tooling.activeVenv.active) {
		recommendations.push('Create a project virtual environment (`.venv`) via "Create Virtual Environment" to isolate dependencies.');
	}
	if (!tooling.pyright.available) {
		recommendations.push('Install `pyright` (`npm i -g pyright` or `pip install pyright`) so `pyright-langserver --stdio` provides full LSP IntelliSense.');
	}
	if (!tooling.pytest.available) {
		recommendations.push('Install `pytest` (`pip install pytest`) for rich test discovery & execution.');
	}
	if (!tooling.debugpy.available) {
		recommendations.push('Install `debugpy` (`pip install debugpy`) to enable `awa-debugpy` interactive debugging.');
	}
	if (!tooling.ruff.available && !tooling.black.available) {
		recommendations.push('Install `ruff` (`pip install ruff`) or `black` for fast linting and formatting.');
	}

	const health: PythonDoctorReport['health'] = !tooling.python.available
		? 'missing-python'
		: (!tooling.pyright.available || !tooling.pytest.available)
			? 'degraded'
			: 'healthy';

	const summaryLines: string[] = [
		`AwA Python Doctor — status: ${health.toUpperCase()} (${tooling.platform}/${tooling.arch})`,
		`  python: ${tooling.python.available ? `${tooling.python.version ?? 'ok'} (${tooling.python.path})` : 'not found'}`,
		`  active venv: ${tooling.activeVenv.active ? `${tooling.activeVenv.name} (${tooling.activeVenv.path})` : 'none (using system interpreter)'}`,
		`  pyright-langserver: ${tooling.pyright.available ? `${tooling.pyright.version ?? 'ok'} (${tooling.pyright.path})` : 'not found'}`,
		`  debugpy: ${tooling.debugpy.available ? `${tooling.debugpy.version ?? 'ok'} (${tooling.debugpy.path})` : 'not found'}`,
		`  pytest: ${tooling.pytest.available ? `${tooling.pytest.version ?? 'ok'} (${tooling.pytest.path})` : 'not found'}`,
		`  ruff: ${tooling.ruff.available ? `${tooling.ruff.version ?? 'ok'} (${tooling.ruff.path})` : 'not found'}`,
		`  black: ${tooling.black.available ? `${tooling.black.version ?? 'ok'} (${tooling.black.path})` : 'not found'}`,
		`  workspace: ${(workspace?.interpreters.length ?? 0)} interpreter(s), ${(workspace?.dependencies.length ?? 0)} dependency(ies), pyproject=${workspace?.pyproject ? 'yes' : 'no'}`,
	];

	if (recommendations.length > 0) {
		summaryLines.push('Recommendations:');
		for (const rec of recommendations) {
			summaryLines.push(`  - ${rec}`);
		}
	}

	return {
		health,
		tooling,
		workspace: {
			roots: workspace?.roots ?? [],
			interpreterCount: workspace?.interpreters.length ?? 0,
			activeInterpreter: workspace?.activeInterpreter?.path ?? null,
			dependencyCount: workspace?.dependencies.length ?? 0,
			hasPyproject: Boolean(workspace?.pyproject),
			requirementFiles: workspace?.requirementFiles.length ?? 0,
		},
		recommendations,
		summaryLines,
	};
}
