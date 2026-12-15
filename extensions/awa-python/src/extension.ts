// AwA Python & Pytest (`awacode.python`) v0.1.0 entry point.
// 100% open-source MIT, zero external runtime dependencies.
// Compatible with both AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code.

import * as vscodeModule from 'vscode';
import { registerPythonCommands } from './commands/pythonCommands.ts';
import { registerPythonDebugProvider } from './debug/pythonDebugManager.ts';
import {
	detectPythonInterpreters,
	parsePyprojectToml,
	parsePyvenvCfg,
	parseRequirementsTxt,
	parseRequirementSpec,
	PythonWorkspaceModel,
	STATE_ACTIVE_INTERPRETER,
} from './env/pythonEnvironmentDetector.ts';
import { CONFIG_SECTION, createHostRuntime, type HostRuntime } from './host/vscodeSafe.ts';
import type { ExtensionContext, VsCodeApi } from './host/vscodeTypes.ts';
import {
	addTypeAnnotationsStubText,
	buildPyprojectTomlTemplate,
	organizePythonImportsText,
	PYTHON_STDLIB_MODULES,
} from './refactor/pythonRefactorEngine.ts';
import { buildPythonDoctorReport, detectPythonTooling } from './server/pythonToolingDetector.ts';
import {
	discoverPythonTestsInSource,
	discoverPythonTestsInWorkspace,
	findPythonTestAtLine,
	parsePytestOutput,
	parseUnittestOutput,
	PythonTestManager,
} from './testing/pythonTestDiscovery.ts';
import { registerPythonEnvironmentsView } from './views/environmentsTreeProvider.ts';
import { registerPythonTestExplorerView } from './views/pythonTestExplorerProvider.ts';
import { PythonStatusBarManager } from './views/statusBarManager.ts';

let activeRuntime: HostRuntime | null = null;

export const REGISTERED_COMMANDS = [
	'awacode.python.doctor',
	'awacode.python.selectInterpreter',
	'awacode.python.refreshEnvironments',
	'awacode.python.discoverTests',
	'awacode.python.runAllTests',
	'awacode.python.runTestAtCursor',
	'awacode.python.runFailedTests',
	'awacode.python.debugCurrentFile',
	'awacode.python.organizeImports',
	'awacode.python.addTypeAnnotationsStub',
	'awacode.python.createVirtualEnv',
	'awacode.python.inspectDependencies',
	'awacode.python.generatePyprojectToml',
	'awacode.python.showOutput',
	'awacode.python.goToTest',
] as const;

export function activate(context: ExtensionContext) {
	const vscode = vscodeModule as unknown as VsCodeApi;
	const runtime = createHostRuntime(vscode, context);
	activeRuntime = runtime;

	const workspaceModel = new PythonWorkspaceModel();
	const statusBar = new PythonStatusBarManager(runtime);
	context.subscriptions.push({ dispose: () => statusBar.dispose() });

	const environmentsView = registerPythonEnvironmentsView(runtime, workspaceModel);
	const debugSetup = registerPythonDebugProvider(runtime, workspaceModel);

	const testManager = new PythonTestManager(runtime, workspaceModel);
	const testExplorerView = registerPythonTestExplorerView(runtime, testManager);

	registerPythonCommands(
		runtime,
		workspaceModel,
		environmentsView.provider,
		testManager,
		testExplorerView.provider,
		statusBar,
		debugSetup.manager
	);

	try {
		if (typeof vscode.workspace?.onDidChangeConfiguration === 'function') {
			context.subscriptions.push(
				vscode.workspace.onDidChangeConfiguration(evt => {
					if (evt.affectsConfiguration(CONFIG_SECTION)) {
						const snap = environmentsView.provider.refresh();
						statusBar.updateFromWorkspace(snap);
					}
				})
			);
		}
	} catch {
		// Guard optional configuration listener differences.
	}

	const initialSnap = environmentsView.provider.refresh();
	statusBar.updateFromWorkspace(initialSnap);
	if (initialSnap.roots.length > 0) {
		testManager.discoverWorkspaceTests();
	}

	runtime.log(
		`Activated awacode.python v0.1.0 (${REGISTERED_COMMANDS.length} commands, ${initialSnap.interpreters.length} interpreters, ${initialSnap.dependencies.length} dependencies, capabilities=${JSON.stringify(runtime.capabilities)}).`
	);

	context.subscriptions.push({
		dispose: () => runtime.dispose(),
	});

	return {
		id: 'awacode.python',
		version: '0.1.0',
		commands: [...REGISTERED_COMMANDS],
		capabilities: { ...runtime.capabilities },
		workspaceModel,
		environmentsProvider: environmentsView.provider,
		testExplorerProvider: testExplorerView.provider,
		testManager,
		statusBar,
		debugManager: debugSetup.manager,
		getSettings: () => runtime.getSettings(),
		getLogs: () => [...runtime.logs],
		env: {
			STATE_ACTIVE_INTERPRETER,
			detectPythonInterpreters,
			parsePyprojectToml,
			parseRequirementsTxt,
			parseRequirementSpec,
			parsePyvenvCfg,
		},
		refactor: {
			organizePythonImportsText,
			addTypeAnnotationsStubText,
			buildPyprojectTomlTemplate,
			PYTHON_STDLIB_MODULES,
		},
		testing: {
			discoverPythonTestsInSource,
			discoverPythonTestsInWorkspace,
			findPythonTestAtLine,
			parsePytestOutput,
			parseUnittestOutput,
		},
		tooling: {
			detectPythonTooling: () => detectPythonTooling(runtime.getSettings(), workspaceModel.getSnapshot()),
			runDoctor: () => {
				const settings = runtime.getSettings();
				const snap = environmentsView.provider.refresh();
				const report = buildPythonDoctorReport(detectPythonTooling(settings, snap), snap);
				statusBar.updateFromWorkspace(snap);
				statusBar.updateFromDoctor(report);
				return report;
			},
		},
	};
}

export function deactivate(): void {
	if (activeRuntime) {
		activeRuntime.dispose();
		activeRuntime = null;
	}
}
