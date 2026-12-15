// Flagship AwA C# (.NET & Roslyn — Dev Kit Edition) v0.3.0 entry point (`awacode.csharp`).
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

	const refreshWorkspaceViews = () => {
		const snap = solutionExplorer.provider.refresh();
		statusBar.updateFromWorkspace(snap);
	};

	// Register Zero-Config Debug Provider (awa-coreclr / netcoredbg), Hot Reload & Tooling Manager
	const debugSetup = registerDebugAndToolingCommands(runtime, workspaceModel, refreshWorkspaceViews);

	// Register Test Explorer TreeView, TRX Runner & Test CodeLens
	const testManager = new CSharpTestManager(runtime, workspaceModel);
	const testExplorer = registerTestExplorerView(runtime, testManager);
	const testCodeLens = registerTestCodeLens(runtime, workspaceModel, testManager);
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
		solutionExplorer.provider.refresh();
	});
	registerDotnetCliCommands(runtime, workspaceModel, (errors, warnings) => {
		statusBar.updateDiagnostics(errors, warnings);
	});
	registerDoctorCommands(runtime, workspaceModel, report => {
		statusBar.updateFromDoctor(report);
	});

	// React cleanly to configuration changes
	try {
		if (typeof vscode.workspace?.onDidChangeConfiguration === 'function') {
			context.subscriptions.push(
				vscode.workspace.onDidChangeConfiguration(evt => {
					if (evt.affectsConfiguration(CONFIG_SECTION)) {
						const settings = runtime.getSettings();
						runtime.log(`Configuration updated: backend=${settings.serverBackend}, config=${settings.buildConfiguration}`);
						refreshWorkspaceViews();
					}
				})
			);
		}
	} catch {
		// Guard optional config listener transport differences.
	}

	// Initial non-blocking workspace scan + status bar hydration + fast test discovery
	const initialSnap = solutionExplorer.provider.refresh();
	statusBar.updateFromWorkspace(initialSnap);
	if (initialSnap.projects.length > 0) {
		testManager.discoverWorkspaceTests();
	}

	runtime.log(
		`Activated awacode.csharp v0.3.0 (${REGISTERED_COMMANDS.length} commands, ${initialSnap.projects.length} projects, capabilities=${JSON.stringify(runtime.capabilities)}).`
	);

	context.subscriptions.push({
		dispose: () => runtime.dispose(),
	});

	// Rich public API exported to peer extensions and integration tests
	return {
		id: 'awacode.csharp',
		version: '0.3.0',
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
	if (activeRuntime) {
		activeRuntime.dispose();
		activeRuntime = null;
	}
}
