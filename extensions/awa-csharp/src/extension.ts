// Flagship AwA C# (.NET & Roslyn — Dev Kit Edition) v0.3.1 entry point (`awacode.csharp`).
// 100% open-source MIT, zero external runtime dependencies.
// Compatible with both AwA.Code (MIT Code OSS 1.150.0 Host) and Visual Studio Code.

import * as vscodeModule from 'vscode';
import { registerDoctorCommands } from './commands/doctorCommand.ts';
import { parseDotnetTestOutput, parseMsBuildOutput, registerDotnetCliCommands, validateNuGetPackageId } from './commands/dotnetCliCommands.ts';
import { registerNuGetCommands } from './commands/nugetCommands.ts';
import { ITEM_TEMPLATES, PROJECT_TEMPLATES, registerProjectCommands, renderCSharpItemTemplate } from './commands/projectCommands.ts';
import {
	addProjectToSlnxXml,
	buildEmptySlnContent,
	buildEmptySlnxXml,
	buildStandardCSharpEditorConfig,
	BUILTIN_DOTNET_TEMPLATES,
	discoverDotnetTemplates,
	parseDotnetNewListOutput,
	registerProjectWizardCommands,
	removeProjectFromSlnxXml,
	validateDotnetProjectOrSolutionName,
} from './commands/projectWizardCommands.ts';
import { registerRefactorCommands } from './commands/refactorCommands.ts';
import { buildLaunchJson, buildTasksJson, registerSolutionCommands } from './commands/solutionCommands.ts';
import { registerDebugAndToolingCommands } from './debug/dotnetDebugManager.ts';
import { CONFIG_SECTION, createHostRuntime, type HostRuntime } from './host/vscodeSafe.ts';
import type { ExtensionContext, VsCodeApi } from './host/vscodeTypes.ts';
import {
	compareNuGetVersions,
	discoverNuGetConfigSources,
	fetchNuGetPackageVersions,
	parseNuGetConfig,
	removeCpmPackageVersion,
	removeCsprojPackageReference,
	searchNuGetPackages,
	upsertCpmPackageVersion,
	upsertCsprojPackageReference,
} from './nuget/nugetClient.ts';
import {
	addMissingUsingText,
	BCL_TYPE_TO_NAMESPACE,
	convertNamespaceStyleText,
	extractInterfaceText,
	generateConstructorText,
	generateXmlDocText,
	implementInterfaceText,
	organizeUsingsText,
	toggleAsyncMethodText,
} from './refactor/csharpRefactorEngine.ts';
import { buildDoctorReport, detectCSharpTooling, parseNetCoreDbgVersion } from './server/serverDetector.ts';
import { loadProjectAssetsGraph, parseProjectAssetsJson } from './solution/assetsGraphParser.ts';
import {
	loadProjectLaunchSettings,
	parseLaunchSettingsJson,
	splitCommandLineArgs,
	stripJsonCommentsAndTrailingCommas,
} from './solution/launchSettingsParser.ts';
import {
	parseCsproj,
	parseDirectoryBuildProps,
	parseDirectoryPackagesProps,
	parseGlobalJson,
	parseSln,
	parseSlnx,
} from './solution/solutionParser.ts';
import { CSharpWorkspaceModel } from './solution/workspaceModel.ts';
import { registerTestCodeLens } from './testing/testCodeLensProvider.ts';
import {
	discoverTestsInSource,
	discoverTestsInWorkspace,
	parseDotnetListTestsOutput,
	reconcileWithDotnetListTests,
} from './testing/testDiscovery.ts';
import { CSharpTestManager, registerTestCommands } from './testing/testRunner.ts';
import { parseStackTraceFrames, parseTrxDurationMs, parseTrxXml } from './testing/trxParser.ts';
import { extractIdentifierAtPosition, maskCommentsAndStrings, parseCSharpDocument } from './utils/csharpAstLite.ts';
import { resolveCSharpNamespace, sanitizeNamespaceSegment, validateCSharpItemName } from './utils/namespaceResolver.ts';
import { registerSolutionExplorerView } from './views/solutionExplorerProvider.ts';
import { CSharpStatusBarManager } from './views/statusBarManager.ts';
import { registerTestExplorerView } from './views/testExplorerProvider.ts';

let activeRuntime: HostRuntime | null = null;
let activeCleanup: (() => void) | null = null;

function isWorkspaceStructureFilePath(filePath: string): boolean {
	if (!filePath) return false;
	const slash = Math.max(filePath.lastIndexOf('/'), filePath.lastIndexOf('\\'));
	const lower = (slash >= 0 ? filePath.slice(slash + 1) : filePath).toLowerCase();
	return lower.endsWith('.slnx')
		|| lower.endsWith('.sln')
		|| lower.endsWith('.csproj')
		|| lower.endsWith('.fsproj')
		|| lower.endsWith('.vbproj')
		|| lower === 'directory.build.props'
		|| lower === 'directory.packages.props'
		|| lower === 'global.json';
}

export const REGISTERED_COMMANDS = [
	'awacode.csharp.organizeUsings',
	'awacode.csharp.convertNamespaceStyle',
	'awacode.csharp.generateConstructor',
	'awacode.csharp.generateXmlDoc',
	'awacode.csharp.extractInterface',
	'awacode.csharp.implementInterface',
	'awacode.csharp.addMissingUsing',
	'awacode.csharp.toggleAsyncMethod',
	'awacode.csharp.newItem',
	'awacode.csharp.newProject',
	'awacode.csharp.newSolution',
	'awacode.csharp.addProjectToSolution',
	'awacode.csharp.removeProjectFromSolution',
	'awacode.csharp.generateEditorConfig',
	'awacode.csharp.selectSolution',
	'awacode.csharp.inspectSolution',
	'awacode.csharp.selectConfiguration',
	'awacode.csharp.generateAssets',
	'awacode.csharp.dotnetBuild',
	'awacode.csharp.dotnetTest',
	'awacode.csharp.dotnetRestore',
	'awacode.csharp.dotnetClean',
	'awacode.csharp.dotnetFormat',
	'awacode.csharp.addPackage',
	'awacode.csharp.addProjectReference',
	'awacode.csharp.doctor',
	'awacode.csharp.selectLanguageServer',
	'awacode.csharp.inspectPackages',
	'awacode.csharp.solutionExplorer.refresh',
	'awacode.csharp.solutionExplorer.openFile',
	'awacode.csharp.solutionExplorer.openProjectFile',
	'awacode.csharp.solutionExplorer.buildProject',
	'awacode.csharp.solutionExplorer.rebuildProject',
	'awacode.csharp.solutionExplorer.cleanProject',
	'awacode.csharp.solutionExplorer.runProject',
	'awacode.csharp.test.discover',
	'awacode.csharp.test.runAll',
	'awacode.csharp.test.runProject',
	'awacode.csharp.test.runAtCursor',
	'awacode.csharp.test.runFailed',
	'awacode.csharp.test.debugAtCursor',
	'awacode.csharp.test.goToTest',
	'awacode.csharp.test.openStackFrame',
	'awacode.csharp.nuget.searchAndInstall',
	'awacode.csharp.nuget.checkOutdated',
	'awacode.csharp.nuget.removePackage',
	'awacode.csharp.setStartupProject',
	'awacode.csharp.selectLaunchProfile',
	'awacode.csharp.hotReload',
	'awacode.csharp.manageTools',
] as const;

export function activate(context: ExtensionContext) {
	const vscode = vscodeModule as unknown as VsCodeApi;
	const runtime = createHostRuntime(vscode, context);
	activeRuntime = runtime;

	const workspaceModel = new CSharpWorkspaceModel();
	const statusBar = new CSharpStatusBarManager(runtime);
	context.subscriptions.push({ dispose: () => statusBar.dispose() });

	// Register Solution Explorer TreeView ("C# 项目详细信息")
	const solutionExplorer = registerSolutionExplorerView(runtime, workspaceModel);

	// Register Test Explorer TreeView, TRX runner & Test CodeLens
	const testManager = new CSharpTestManager(runtime, workspaceModel);
	const testExplorer = registerTestExplorerView(runtime, testManager);
	const testCodeLens = registerTestCodeLens(runtime, workspaceModel, testManager);

	let disposed = false;
	let activeRefreshController: AbortController | null = null;
	let debounceTimer: ReturnType<typeof setTimeout> | null = null;
	let pendingWorkspaceScan = false;
	let pendingTestDiscovery = false;

	const runCoalescedRefreshAsync = async (scanWorkspace: boolean, discoverTests: boolean): Promise<void> => {
		if (disposed) return;
		activeRefreshController?.abort();
		const controller = new AbortController();
		activeRefreshController = controller;
		const signal = controller.signal;

		try {
			let snap = workspaceModel.getSnapshot();
			if (scanWorkspace || !snap) {
				snap = await solutionExplorer.provider.refreshAsync(undefined, signal);
				if (signal.aborted || disposed) return;
				if (snap) {
					statusBar.updateFromWorkspace(snap);
				}
			}

			if (discoverTests && snap && !signal.aborted && !disposed) {
				await testManager.discoverWorkspaceTestsAsync(undefined, snap, signal);
			}
		} catch (err) {
			if (!signal.aborted && !disposed) {
				runtime.log(`Background workspace refresh failed: ${err instanceof Error ? err.message : String(err)}`);
			}
		} finally {
			if (activeRefreshController === controller) {
				activeRefreshController = null;
			}
		}
	};

	const scheduleBackgroundRefresh = (scanWorkspace: boolean, discoverTests: boolean, debounceMs: number): void => {
		if (disposed) return;
		pendingWorkspaceScan = pendingWorkspaceScan || scanWorkspace;
		pendingTestDiscovery = pendingTestDiscovery || discoverTests;

		if (debounceTimer) {
			clearTimeout(debounceTimer);
		}
		debounceTimer = setTimeout(() => {
			debounceTimer = null;
			if (disposed) return;
			const doScan = pendingWorkspaceScan;
			const doDiscover = pendingTestDiscovery;
			pendingWorkspaceScan = false;
			pendingTestDiscovery = false;
			void runCoalescedRefreshAsync(doScan, doDiscover);
		}, debounceMs);
		if (typeof debounceTimer === 'object' && 'unref' in debounceTimer && typeof debounceTimer.unref === 'function') {
			debounceTimer.unref();
		}
	};

	const cleanup = () => {
		if (disposed) return;
		disposed = true;
		if (debounceTimer) {
			clearTimeout(debounceTimer);
			debounceTimer = null;
		}
		activeRefreshController?.abort();
		activeRefreshController = null;
		testExplorer.provider.dispose();
		testCodeLens.provider.dispose();
		testManager.dispose();
	};
	activeCleanup = cleanup;
	context.subscriptions.push({ dispose: cleanup });

	const refreshWorkspaceViews = () => {
		const snap = solutionExplorer.provider.refresh();
		statusBar.updateFromWorkspace(snap);
	};

	// Register Zero-Config Debug Provider (awa-coreclr / netcoredbg), Hot Reload & Tooling Manager
	const debugSetup = registerDebugAndToolingCommands(runtime, workspaceModel, refreshWorkspaceViews);

	registerTestCommands(runtime, workspaceModel, testManager, (proj, fqn) =>
		debugSetup.manager.buildTestDebugConfiguration(proj, fqn)
	);

	// Register NuGet v3 Search/Outdated/CPM-Aware Package Manager
	registerNuGetCommands(runtime, workspaceModel, refreshWorkspaceViews);

	// Register .NET Project & Solution Scaffolding Wizard + .editorconfig generator
	registerProjectWizardCommands(runtime, workspaceModel, refreshWorkspaceViews);

	// Register core refactoring, item scaffolding, solution, CLI, and Doctor commands
	registerRefactorCommands(runtime, workspaceModel);
	registerProjectCommands(runtime, workspaceModel);
	registerSolutionCommands(runtime, workspaceModel, snap => {
		statusBar.updateFromWorkspace(snap);
		solutionExplorer.provider.applySnapshot(snap);
	});
	registerDotnetCliCommands(runtime, workspaceModel, (errors, warnings) => {
		statusBar.updateDiagnostics(errors, warnings);
	});
	registerDoctorCommands(runtime, workspaceModel, report => {
		statusBar.updateFromDoctor(report);
	});

	// React cleanly to configuration changes (debounced background refresh)
	try {
		if (typeof vscode.workspace?.onDidChangeConfiguration === 'function') {
			context.subscriptions.push(
				vscode.workspace.onDidChangeConfiguration(evt => {
					if (evt.affectsConfiguration(CONFIG_SECTION)) {
						const settings = runtime.getSettings();
						runtime.log(`Configuration updated: backend=${settings.serverBackend}, config=${settings.buildConfiguration}`);
						scheduleBackgroundRefresh(true, false, 200);
					}
				})
			);
		}
	} catch {
		// Guard optional config listener transport differences.
	}

	// Debounced file-save watcher for project/solution/test edits
	try {
		const wsAny = vscode.workspace as unknown as {
			onDidSaveTextDocument?: (listener: (doc: { fileName: string }) => void) => { dispose(): void };
		};
		if (typeof wsAny?.onDidSaveTextDocument === 'function') {
			context.subscriptions.push(
				wsAny.onDidSaveTextDocument(doc => {
					const filePath = doc?.fileName ?? '';
					if (isWorkspaceStructureFilePath(filePath)) {
						scheduleBackgroundRefresh(true, true, 300);
						return;
					}
					if (filePath.toLowerCase().endsWith('.cs')) {
						const snap = workspaceModel.getSnapshot();
						if (!snap || snap.projects.length === 0) {
							scheduleBackgroundRefresh(false, true, 300);
						} else if (workspaceModel.findOwningProject(filePath, snap)?.isTestProject) {
							scheduleBackgroundRefresh(false, true, 300);
						}
					}
				})
			);
		}
	} catch {
		// Guard optional save listener transport differences.
	}

	// Non-blocking initial workspace scan + status bar hydration + background test discovery
	const ready = runCoalescedRefreshAsync(true, true);

	runtime.log(
		`Activated awacode.csharp v0.3.1 (${REGISTERED_COMMANDS.length} commands, background scan started, capabilities=${JSON.stringify(runtime.capabilities)}).`
	);

	context.subscriptions.push({
		dispose: () => runtime.dispose(),
	});

	// Rich public API exported to peer extensions and integration tests
	return {
		id: 'awacode.csharp',
		version: '0.3.1',
		ready,
		commands: [...REGISTERED_COMMANDS],
		capabilities: { ...runtime.capabilities },
		workspaceModel,
		statusBar,
		solutionExplorer: solutionExplorer.provider,
		testExplorer: testExplorer.provider,
		testManager,
		testCodeLens: testCodeLens.provider,
		debugManager: debugSetup.manager,
		getSettings: () => runtime.getSettings(),
		getLogs: () => [...runtime.logs],
		parsers: {
			parseSlnx,
			parseSln,
			parseCsproj,
			parseDirectoryBuildProps,
			parseDirectoryPackagesProps,
			parseGlobalJson,
			parseProjectAssetsJson,
			loadProjectAssetsGraph,
			parseLaunchSettingsJson,
			loadProjectLaunchSettings,
			stripJsonCommentsAndTrailingCommas,
			splitCommandLineArgs,
			parseCSharpDocument,
			maskCommentsAndStrings,
			extractIdentifierAtPosition,
			parseMsBuildOutput,
			parseDotnetTestOutput,
			parseTrxXml,
			parseTrxDurationMs,
			parseStackTraceFrames,
			parseDotnetNewListOutput,
			parseNetCoreDbgVersion,
		},
		namespaceResolver: {
			resolveCSharpNamespace,
			sanitizeNamespaceSegment,
			validateCSharpItemName,
			validateNuGetPackageId,
			validateDotnetProjectOrSolutionName,
		},
		refactor: {
			organizeUsingsText,
			convertNamespaceStyleText,
			generateConstructorText,
			generateXmlDocText,
			extractInterfaceText,
			implementInterfaceText,
			addMissingUsingText,
			toggleAsyncMethodText,
			BCL_TYPE_TO_NAMESPACE,
		},
		testing: {
			discoverTestsInSource,
			discoverTestsInWorkspace,
			parseDotnetListTestsOutput,
			reconcileWithDotnetListTests,
		},
		nuget: {
			parseNuGetConfig,
			discoverNuGetConfigSources,
			searchNuGetPackages,
			fetchNuGetPackageVersions,
			compareNuGetVersions,
			upsertCpmPackageVersion,
			upsertCsprojPackageReference,
			removeCsprojPackageReference,
			removeCpmPackageVersion,
		},
		scaffolding: {
			ITEM_TEMPLATES,
			PROJECT_TEMPLATES,
			BUILTIN_DOTNET_TEMPLATES,
			discoverDotnetTemplates,
			renderCSharpItemTemplate,
			buildTasksJson,
			buildLaunchJson,
			buildEmptySlnxXml,
			buildEmptySlnContent,
			addProjectToSlnxXml,
			removeProjectFromSlnxXml,
			buildStandardCSharpEditorConfig,
		},
		tooling: {
			detectCSharpTooling: () => detectCSharpTooling(runtime.getSettings()),
			runDoctor: () => {
				const settings = runtime.getSettings();
				const snap = workspaceModel.scan(runtime.getWorkspaceRoots(), {
					workspaceState: context.workspaceState,
					defaultSolutionSetting: settings.defaultSolution,
					defaultConfiguration: settings.buildConfiguration,
					defaultTargetFramework: settings.targetFramework,
				});
				const report = buildDoctorReport(detectCSharpTooling(settings), snap);
				statusBar.updateFromDoctor(report);
				return report;
			},
		},
	};
}

export function deactivate(): void {
	if (activeCleanup) {
		activeCleanup();
		activeCleanup = null;
	}
	if (activeRuntime) {
		activeRuntime.dispose();
		activeRuntime = null;
	}
}
