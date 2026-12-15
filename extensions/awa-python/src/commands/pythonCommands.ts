// Command registrations for all 15 awacode.python.* commands.

import { execFileSync } from 'node:child_process';
import { existsSync, writeFileSync } from 'node:fs';
import { basename, join, resolve } from 'node:path';
import type { PythonDebugManager } from '../debug/pythonDebugManager.ts';
import {
	STATE_ACTIVE_INTERPRETER,
	type PythonWorkspaceModel,
} from '../env/pythonEnvironmentDetector.ts';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { QuickPickItem } from '../host/vscodeTypes.ts';
import {
	addTypeAnnotationsStubText,
	buildPyprojectTomlTemplate,
	organizePythonImportsText,
} from '../refactor/pythonRefactorEngine.ts';
import {
	buildPythonDoctorReport,
	detectPythonTooling,
	type PythonDoctorReport,
} from '../server/pythonToolingDetector.ts';
import {
	discoverPythonTestsInSource,
	findPythonTestAtLine,
	type DiscoveredPythonTest,
	type PythonTestManager,
} from '../testing/pythonTestDiscovery.ts';
import type { InterpreterNode, PythonEnvironmentsTreeProvider } from '../views/environmentsTreeProvider.ts';
import type { PyTestClassNode, PyTestFunctionNode, PythonTestExplorerProvider } from '../views/pythonTestExplorerProvider.ts';
import type { PythonStatusBarManager } from '../views/statusBarManager.ts';

export function registerPythonCommands(
	runtime: HostRuntime,
	workspaceModel: PythonWorkspaceModel,
	environmentsProvider: PythonEnvironmentsTreeProvider,
	testManager: PythonTestManager,
	testExplorerProvider: PythonTestExplorerProvider,
	statusBar: PythonStatusBarManager,
	debugManager: PythonDebugManager
): void {
	const register = (id: string, cb: (...args: unknown[]) => unknown) => {
		runtime.context.subscriptions.push(runtime.vscode.commands.registerCommand(id, cb));
	};

	const refreshAll = () => {
		const snap = environmentsProvider.refresh();
		statusBar.updateFromWorkspace(snap);
		return snap;
	};

	// 1. doctor
	register('awacode.python.doctor', async (): Promise<PythonDoctorReport> => {
		const settings = runtime.getSettings();
		const snap = refreshAll();
		const tooling = detectPythonTooling(settings, snap);
		const report = buildPythonDoctorReport(tooling, snap);
		statusBar.updateFromDoctor(report);
		for (const line of report.summaryLines) {
			runtime.log(line);
		}
		await runtime.notify(
			report.health === 'missing-python' ? 'error' : (report.health === 'degraded' ? 'warning' : 'info'),
			`Python Doctor: ${report.health} (python=${tooling.python.version ?? 'missing'}, venv=${tooling.activeVenv.name ?? 'none'}, deps=${report.workspace.dependencyCount})`
		);
		return report;
	});

	// 2. selectInterpreter
	register('awacode.python.selectInterpreter', async (arg?: unknown) => {
		const snap = refreshAll();
		let selectedPath: string | undefined;

		if (typeof arg === 'string' && arg.trim()) {
			selectedPath = resolve(arg.trim());
		} else if (arg && typeof arg === 'object' && 'interpreter' in arg) {
			selectedPath = (arg as InterpreterNode).interpreter.path;
		} else {
			const picks: Array<QuickPickItem & { path: string }> = snap.interpreters.map(interp => ({
				label: interp.displayLabel,
				description: interp.kind,
				detail: interp.path,
				picked: interp.path === snap.activeInterpreter?.path,
				path: interp.path,
			}));
			if (picks.length === 0) {
				await runtime.notify('warning', 'No Python interpreters found. Install Python 3.12+ or create a .venv.');
				return { ok: false, reason: 'no-interpreters' };
			}
			const chosen = await runtime.vscode.window.showQuickPick(picks, {
				title: 'Select Python Interpreter',
				placeHolder: 'Choose Python interpreter / virtual environment for this workspace',
			});
			selectedPath = chosen?.path;
		}

		if (!selectedPath) {
			return { ok: false, cancelled: true };
		}

		await runtime.context.workspaceState.update(STATE_ACTIVE_INTERPRETER, selectedPath);
		const nextSnap = refreshAll();
		await runtime.notify('info', `Active Python interpreter: ${nextSnap.activeInterpreter?.displayLabel ?? selectedPath}`);
		return {
			ok: true,
			interpreterPath: selectedPath,
			activeInterpreter: nextSnap.activeInterpreter,
		};
	});

	// 3. refreshEnvironments
	register('awacode.python.refreshEnvironments', () => {
		const snap = refreshAll();
		runtime.log(`Refreshed Python environments: ${snap.interpreters.length} interpreter(s), ${snap.dependencies.length} dependency(ies)`);
		return snap;
	});

	// 4. discoverTests
	register('awacode.python.discoverTests', async () => {
		const discovery = testManager.discoverWorkspaceTests();
		runtime.log(`Discovered ${discovery.totalTests} Python test(s) in ${discovery.files.length} file(s).`);
		await runtime.notify('info', `Discovered ${discovery.totalTests} Python test(s) across ${discovery.files.length} file(s).`);
		return discovery;
	});

	// 5. runAllTests
	register('awacode.python.runAllTests', async () => {
		testManager.discoverWorkspaceTests();
		const summary = testManager.runTests();
		runtime.log(`Ran all Python tests (${summary.framework}): passed=${summary.passed}, failed=${summary.failed}, skipped=${summary.skipped}`);
		await runtime.notify(
			summary.ok ? 'info' : 'error',
			summary.ok
				? `Python tests passed (${summary.passed} passed, ${summary.skipped} skipped).`
				: `Python tests failed (passed=${summary.passed}, failed=${summary.failed}, exit=${summary.exitCode}).`
		);
		return summary;
	});

	// 6. runTestAtCursor
	register('awacode.python.runTestAtCursor', async (arg?: unknown, explicitLine?: unknown) => {
		let targetNodeId: string | undefined;
		let targetTest: DiscoveredPythonTest | null = null;

		if (arg && typeof arg === 'object' && 'kind' in arg) {
			const node = arg as PyTestFunctionNode | PyTestClassNode;
			if (node.kind === 'test') {
				targetNodeId = node.test.nodeId;
				targetTest = node.test;
			} else if (node.kind === 'class') {
				targetNodeId = `${node.cls.relativePath}::${node.cls.name}`;
			}
		} else {
			const active = await runtime.getActiveDocument(typeof arg === 'string' ? arg : undefined);
			if (!active) {
				await runtime.notify('warning', 'No active Python test file.');
				return { ok: false, reason: 'no-document' };
			}
			const oneBasedLine = (typeof explicitLine === 'number' ? explicitLine : (active.editor?.selection?.active?.line ?? 0)) + 1;
			const parsed = discoverPythonTestsInSource(active.document.getText(), active.document.fileName, runtime.getWorkspaceRoots()[0]);
			targetTest = findPythonTestAtLine(parsed, oneBasedLine);
			if (!targetTest) {
				await runtime.notify('warning', `No test function found in ${active.document.fileName}.`);
				return { ok: false, reason: 'no-test-found' };
			}
			targetNodeId = targetTest.nodeId;
		}

		const summary = testManager.runTests({
			nodeIds: targetNodeId ? [targetNodeId] : undefined,
			framework: targetTest?.framework,
		});
		return { ...summary, nodeId: targetNodeId, test: targetTest };
	});

	// 7. runFailedTests
	register('awacode.python.runFailedTests', async () => {
		const failedIds = testManager.getFailedNodeIds();
		if (failedIds.length === 0) {
			await runtime.notify('info', 'No failed Python tests recorded to re-run.');
			return { ok: true, skipped: true, failedIds: [] };
		}
		const summary = testManager.runTests({ nodeIds: failedIds });
		await runtime.notify(
			summary.ok ? 'info' : 'error',
			summary.ok ? `All ${failedIds.length} previously failed test(s) passed.` : `Re-run still has ${summary.failed} failure(s).`
		);
		return { ...summary, retriedIds: failedIds };
	});

	// 8. debugCurrentFile
	register('awacode.python.debugCurrentFile', async (targetUri?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'No active Python file to debug.');
			return { ok: false, started: false, reason: 'no-document' };
		}
		const config = debugManager.buildFileLaunchConfiguration(active.document.fileName);
		const started = await runtime.safeStartDebugging(config);
		runtime.log(`Debug current file '${active.document.fileName}' with awa-debugpy (started=${started})`);
		if (!started) {
			await runtime.notify('info', `Prepared awa-debugpy launch config for ${basename(active.document.fileName)} (python=${config.python}).`);
		}
		return { ok: true, started, config };
	});

	// 9. organizeImports
	register('awacode.python.organizeImports', async (targetUri?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'No active Python document to organize imports.');
			return { ok: false, changed: false };
		}
		const snap = workspaceModel.getSnapshot();
		const localPackages: string[] = [];
		if (snap?.pyproject?.projectName) {
			localPackages.push(snap.pyproject.projectName.replace(/-/g, '_'));
		}
		const original = active.document.getText();
		const organized = organizePythonImportsText(original, { localPackages });
		if (organized === original) {
			return { ok: true, changed: false };
		}
		const applied = await runtime.applyFullDocumentEdit(active.document, organized);
		runtime.log(`Organized Python imports in ${active.document.fileName} (applied=${applied})`);
		return { ok: applied, changed: applied };
	});

	// 10. addTypeAnnotationsStub
	register('awacode.python.addTypeAnnotationsStub', async (targetUri?: unknown, explicitLine?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'No active Python document.');
			return { ok: false, changed: false };
		}
		const line = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const res = addTypeAnnotationsStubText(active.document.getText(), line);
		if (!res.changed) {
			await runtime.notify('info', 'No unannotated Python function found near cursor.');
			return { ok: false, changed: false };
		}
		const applied = await runtime.applyFullDocumentEdit(active.document, res.text);
		runtime.log(`Added type annotation stubs to '${res.functionName}' (applied=${applied})`);
		return { ok: applied, changed: applied, functionName: res.functionName, usedAny: res.usedAny };
	});

	// 11. createVirtualEnv
	register('awacode.python.createVirtualEnv', async (venvNameArg?: unknown, targetRootArg?: unknown) => {
		const snap = refreshAll();
		const root = typeof targetRootArg === 'string' && targetRootArg.trim()
			? resolve(targetRootArg.trim())
			: (snap.roots[0] ?? process.cwd());

		let venvName = typeof venvNameArg === 'string' && venvNameArg.trim() ? venvNameArg.trim() : undefined;
		if (!venvName) {
			venvName = await runtime.vscode.window.showInputBox({
				title: 'Create Python Virtual Environment',
				prompt: 'Directory name for the virtual environment',
				value: '.venv',
				validateInput: val => (!val || /[\\/\s]/.test(val) ? 'Provide a valid single folder name such as .venv' : undefined),
			});
		}
		if (!venvName) {
			return { ok: false, cancelled: true };
		}

		const venvPath = join(root, venvName);
		const pythonExe = debugManager.getActivePythonPath();
		try {
			execFileSync(pythonExe, ['-m', 'venv', venvPath], {
				cwd: root,
				encoding: 'utf8',
				timeout: 60_000,
				stdio: ['ignore', 'pipe', 'pipe'],
			});
		} catch (err) {
			const msg = err instanceof Error ? err.message : String(err);
			await runtime.notify('error', `Failed to create virtual environment at ${venvPath}: ${msg}`);
			return { ok: false, venvPath, error: msg };
		}

		const nextSnap = refreshAll();
		const createdInterp = nextSnap.interpreters.find(i => i.envDir && resolve(i.envDir) === resolve(venvPath));
		if (createdInterp) {
			await runtime.context.workspaceState.update(STATE_ACTIVE_INTERPRETER, createdInterp.path);
			refreshAll();
		}
		await runtime.notify('info', `Created virtual environment at ${venvPath}.`);
		return { ok: true, venvPath, interpreter: createdInterp ?? null };
	});

	// 12. inspectDependencies
	register('awacode.python.inspectDependencies', async () => {
		const snap = refreshAll();
		const byGroup: Record<string, number> = {};
		for (const dep of snap.dependencies) {
			byGroup[dep.group] = (byGroup[dep.group] ?? 0) + 1;
		}
		runtime.log(`Python dependencies: ${snap.dependencies.length} total (${JSON.stringify(byGroup)})`);
		await runtime.notify(
			'info',
			`Found ${snap.dependencies.length} Python dependency(ies) across ${Object.keys(byGroup).length} group(s).`
		);
		return {
			ok: true,
			projectName: snap.pyproject?.projectName ?? null,
			requiresPython: snap.pyproject?.requiresPython ?? null,
			total: snap.dependencies.length,
			byGroup,
			dependencies: snap.dependencies,
		};
	});

	// 13. generatePyprojectToml
	register('awacode.python.generatePyprojectToml', async (nameArg?: unknown, targetDirArg?: unknown) => {
		const snap = refreshAll();
		const targetDir = typeof targetDirArg === 'string' && targetDirArg.trim()
			? resolve(targetDirArg.trim())
			: (snap.roots[0] ?? process.cwd());

		let projectName = typeof nameArg === 'string' && nameArg.trim() ? nameArg.trim() : undefined;
		if (!projectName) {
			projectName = await runtime.vscode.window.showInputBox({
				title: 'Generate pyproject.toml',
				prompt: 'Python project name (PEP 621)',
				value: basename(targetDir),
			});
		}
		if (!projectName) {
			return { ok: false, cancelled: true };
		}

		const outPath = join(targetDir, 'pyproject.toml');
		const content = buildPyprojectTomlTemplate({ name: projectName });
		writeFileSync(outPath, content, 'utf8');
		refreshAll();
		await runtime.openAndShowFile(outPath);
		await runtime.notify('info', `Generated pyproject.toml at ${outPath}`);
		return { ok: true, filePath: outPath, projectName };
	});

	// 14. showOutput
	register('awacode.python.showOutput', () => {
		const shown = runtime.showOutput();
		return { ok: true, shown, logCount: runtime.logs.length };
	});

	// 15. goToTest
	register('awacode.python.goToTest', async (arg?: unknown) => {
		let filePath: string | undefined;
		let line: number | undefined;
		if (arg && typeof arg === 'object') {
			const obj = arg as { filePath?: string; line?: number; test?: DiscoveredPythonTest; cls?: { filePath: string; line: number } };
			if (obj.test) {
				filePath = obj.test.filePath;
				line = obj.test.line;
			} else if (obj.cls) {
				filePath = obj.cls.filePath;
				line = obj.cls.line;
			} else if (obj.filePath) {
				filePath = obj.filePath;
				line = obj.line;
			}
		}
		if (!filePath || !existsSync(filePath)) {
			return { ok: false, opened: false };
		}
		const res = await runtime.openAndShowFile(filePath, line);
		testExplorerProvider.refresh();
		return { ok: res.opened, filePath, line, ...res };
	});
}
