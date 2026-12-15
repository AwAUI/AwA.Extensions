// Zero-Config `awa-debugpy` DebugConfigurationProvider for Python files, modules, pytest, and remote attach.

import { basename, dirname, resolve } from 'node:path';
import type { PythonWorkspaceModel } from '../env/pythonEnvironmentDetector.ts';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type {
	DebugConfiguration,
	DebugConfigurationProvider,
	Disposable,
	WorkspaceFolder,
} from '../host/vscodeTypes.ts';

export interface ResolvedPythonDebugConfig extends DebugConfiguration {
	type: 'awa-debugpy';
	name: string;
	request: 'launch' | 'attach';
	python?: string;
	program?: string;
	module?: string;
	args?: string[];
	cwd?: string;
	env?: Record<string, string>;
	justMyCode?: boolean;
	stopOnEntry?: boolean;
	console?: string;
	redirectOutput?: boolean;
	connect?: { host: string; port: number };
}

export class PythonDebugManager implements DebugConfigurationProvider {
	private readonly runtime: HostRuntime;
	private readonly workspaceModel: PythonWorkspaceModel;

	constructor(runtime: HostRuntime, workspaceModel: PythonWorkspaceModel) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
	}

	public getActivePythonPath(): string {
		const settings = this.runtime.getSettings();
		const snap = this.workspaceModel.getSnapshot() ?? this.workspaceModel.scan(this.runtime.getWorkspaceRoots(), {
			workspaceState: this.runtime.context.workspaceState,
			defaultInterpreterPath: settings.defaultInterpreterPath,
		});
		return snap.activeInterpreter?.path ?? settings.defaultInterpreterPath ?? 'python3';
	}

	public buildFileLaunchConfiguration(filePath: string, extraArgs: string[] = []): ResolvedPythonDebugConfig {
		const absFile = resolve(filePath);
		const pythonPath = this.getActivePythonPath();
		const root = this.runtime.getWorkspaceRoots()[0] ?? dirname(absFile);
		const snap = this.workspaceModel.getSnapshot();
		const env: Record<string, string> = {};
		if (snap?.activeInterpreter?.isVirtualEnv && snap.activeInterpreter.envDir) {
			env.VIRTUAL_ENV = snap.activeInterpreter.envDir;
		}
		return {
			name: `Python: Debug ${basename(absFile)} (debugpy)`,
			type: 'awa-debugpy',
			request: 'launch',
			python: pythonPath,
			program: absFile,
			args: extraArgs,
			cwd: root,
			env,
			console: 'integratedTerminal',
			justMyCode: true,
			stopOnEntry: false,
			redirectOutput: true,
		};
	}

	public buildPytestDebugConfiguration(nodeId?: string): ResolvedPythonDebugConfig {
		const pythonPath = this.getActivePythonPath();
		const root = this.runtime.getWorkspaceRoots()[0] ?? process.cwd();
		return {
			name: nodeId ? `Python: Debug Pytest (${nodeId})` : 'Python: Debug Pytest Suite (debugpy)',
			type: 'awa-debugpy',
			request: 'launch',
			python: pythonPath,
			module: 'pytest',
			args: nodeId ? ['-s', nodeId] : ['-q'],
			cwd: root,
			console: 'integratedTerminal',
			justMyCode: true,
		};
	}

	public provideDebugConfigurations(_folder: WorkspaceFolder | undefined): DebugConfiguration[] {
		const pythonPath = this.getActivePythonPath();
		return [
			{
				name: 'Python: Current File (debugpy)',
				type: 'awa-debugpy',
				request: 'launch',
				python: pythonPath,
				program: '${file}',
				console: 'integratedTerminal',
				justMyCode: true,
			},
			this.buildPytestDebugConfiguration(),
			{
				name: 'Python: Remote Attach (debugpy)',
				type: 'awa-debugpy',
				request: 'attach',
				connect: { host: '127.0.0.1', port: 5678 },
				justMyCode: true,
			},
		];
	}

	public resolveDebugConfiguration(
		folder: WorkspaceFolder | undefined,
		debugConfiguration: DebugConfiguration
	): ResolvedPythonDebugConfig {
		const pythonPath = this.getActivePythonPath();
		const workspaceRoot = folder?.uri?.fsPath ?? this.runtime.getWorkspaceRoots()[0] ?? process.cwd();
		const activeFile = this.runtime.vscode.window?.activeTextEditor?.document?.fileName;

		const request = debugConfiguration.request === 'attach' ? 'attach' : 'launch';
		const resolved: ResolvedPythonDebugConfig = {
			...debugConfiguration,
			type: 'awa-debugpy',
			name: typeof debugConfiguration.name === 'string' && debugConfiguration.name.trim()
				? debugConfiguration.name
				: (request === 'attach' ? 'Python: Attach (debugpy)' : 'Python: Launch (debugpy)'),
			request,
			justMyCode: debugConfiguration.justMyCode !== false,
		};

		if (request === 'launch') {
			if (!resolved.python) resolved.python = pythonPath;
			if (!resolved.cwd) resolved.cwd = workspaceRoot;
			if (!resolved.console) resolved.console = 'integratedTerminal';
			if (!resolved.module && (!resolved.program || resolved.program === '${file}') && activeFile) {
				resolved.program = activeFile;
			}
		} else {
			if (!resolved.connect && !resolved.processId) {
				resolved.connect = { host: '127.0.0.1', port: 5678 };
			}
		}

		return resolved;
	}
}

export function registerPythonDebugProvider(
	runtime: HostRuntime,
	workspaceModel: PythonWorkspaceModel
): { manager: PythonDebugManager; registered: boolean; disposable?: Disposable } {
	const manager = new PythonDebugManager(runtime, workspaceModel);
	const reg = runtime.safeRegisterDebugConfigurationProvider('awa-debugpy', manager);
	return { manager, ...reg };
}
