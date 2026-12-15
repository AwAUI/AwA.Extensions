// AwA TypeScript & JavaScript (`awacode.typescript`) v0.1.0 entry point.
// 100% open-source MIT, zero external runtime dependencies.
// Compatible with both AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code.

import * as vscodeModule from 'vscode';
import { registerTypeScriptCommands } from './commands/tsCommands.ts';
import { CONFIG_SECTION, createHostRuntime, type HostRuntime } from './host/vscodeSafe.ts';
import type { ExtensionContext, VsCodeApi } from './host/vscodeTypes.ts';
import {
	buildTsConfigTemplate,
	convertToArrowFunctionText,
	organizeImportsText,
	toggleAsyncAwaitText,
} from './refactor/tsRefactorEngine.ts';
import { buildTypeScriptDoctorReport, detectTypeScriptTooling } from './server/tsToolingDetector.ts';
import {
	buildTestRunCommand,
	detectTestRunner,
	discoverTestsInTsSource,
	discoverTestsInTsWorkspace,
	findTestAtLine,
} from './testing/tsTestDiscovery.ts';
import { registerNpmScriptsView } from './views/npmScriptsTreeProvider.ts';
import { TypeScriptStatusBarManager } from './views/statusBarManager.ts';
import {
	buildScriptCommandArgs,
	detectPackageManagerForRoot,
	detectWorkspaceTypeScriptVersion,
	parsePackageJsonContent,
	parseTsConfigContent,
	stripJsonCommentsAndTrailingCommas,
	TsWorkspaceModel,
} from './workspace/packageWorkspace.ts';

let activeRuntime: HostRuntime | null = null;

export const REGISTERED_COMMANDS = [
	'awacode.typescript.doctor',
	'awacode.typescript.refreshScripts',
	'awacode.typescript.runNpmScript',
	'awacode.typescript.typecheck',
	'awacode.typescript.organizeImports',
	'awacode.typescript.convertToArrowFunction',
	'awacode.typescript.toggleAsyncAwait',
	'awacode.typescript.scaffoldTsConfig',
	'awacode.typescript.discoverTests',
	'awacode.typescript.runAllTests',
	'awacode.typescript.runTestAtCursor',
	'awacode.typescript.selectPackageManager',
	'awacode.typescript.inspectDependencies',
	'awacode.typescript.openTsConfig',
	'awacode.typescript.showOutput',
] as const;

export function activate(context: ExtensionContext) {
	const vscode = vscodeModule as unknown as VsCodeApi;
	const runtime = createHostRuntime(vscode, context);
	activeRuntime = runtime;

	const workspaceModel = new TsWorkspaceModel();
	const statusBar = new TypeScriptStatusBarManager(runtime);
	context.subscriptions.push({ dispose: () => statusBar.dispose() });

	const npmScripts = registerNpmScriptsView(runtime, workspaceModel);
	registerTypeScriptCommands(runtime, workspaceModel, npmScripts.provider, statusBar);

	try {
		if (typeof vscode.workspace?.onDidChangeConfiguration === 'function') {
			context.subscriptions.push(
				vscode.workspace.onDidChangeConfiguration(evt => {
					if (evt.affectsConfiguration(CONFIG_SECTION)) {
						const snap = npmScripts.provider.refresh();
						statusBar.updateFromWorkspace(snap);
					}
				})
			);
		}
	} catch {
		// Guard optional configuration listener transport differences.
	}

	const initialSnap = npmScripts.provider.refresh();
	statusBar.updateFromWorkspace(initialSnap);

	runtime.log(
		`Activated awacode.typescript v0.1.0 (${REGISTERED_COMMANDS.length} commands, ${initialSnap.packages.length} packages, pm=${initialSnap.packageManager.packageManager}, capabilities=${JSON.stringify(runtime.capabilities)}).`
	);

	context.subscriptions.push({
		dispose: () => runtime.dispose(),
	});

	return {
		id: 'awacode.typescript',
		version: '0.1.0',
		commands: [...REGISTERED_COMMANDS],
		capabilities: { ...runtime.capabilities },
		workspaceModel,
		npmScriptsProvider: npmScripts.provider,
		statusBar,
		getSettings: () => runtime.getSettings(),
		getLogs: () => [...runtime.logs],
		parsers: {
			stripJsonCommentsAndTrailingCommas,
			parsePackageJsonContent,
			parseTsConfigContent,
			detectPackageManagerForRoot,
			detectWorkspaceTypeScriptVersion,
			buildScriptCommandArgs,
		},
		refactor: {
			organizeImportsText,
			convertToArrowFunctionText,
			toggleAsyncAwaitText,
			buildTsConfigTemplate,
		},
		testing: {
			detectTestRunner,
			discoverTestsInTsSource,
			discoverTestsInTsWorkspace,
			findTestAtLine,
			buildTestRunCommand,
		},
		tooling: {
			detectTypeScriptTooling: () => detectTypeScriptTooling(runtime.getSettings(), runtime.getWorkspaceRoots()),
			runDoctor: () => {
				const settings = runtime.getSettings();
				const snap = npmScripts.provider.refresh();
				const report = buildTypeScriptDoctorReport(detectTypeScriptTooling(settings, snap.roots), snap);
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
