// Real .NET TRX Test Runner & live in-memory TestRunState manager + all 7 Test Explorer commands.

import { execFile } from 'node:child_process';
import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { promisify } from 'node:util';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { Event } from '../host/vscodeTypes.ts';
import { detectCSharpTooling } from '../server/serverDetector.ts';
import type { CSharpWorkspaceModel, WorkspaceModelSnapshot } from '../solution/workspaceModel.ts';
import {
	discoverTestsInSource,
	discoverTestsInWorkspace,
	discoverTestsInWorkspaceAsync,
	parseDotnetListTestsOutput,
	reconcileWithDotnetListTests,
	type DiscoveredTestCase,
} from './testDiscovery.ts';
import {
	parseTrxXml,
	type ParsedStackFrame,
	type ParsedTrxReport,
	type TestOutcomeState,
} from './trxParser.ts';

const execFileAsync = promisify(execFile);

export interface TestCaseRunState {
	fqn: string;
	outcome: TestOutcomeState;
	durationMs: number;
	errorMessage: string | null;
	stackFrames: ParsedStackFrame[];
	lastRunAt: number;
}

export interface TrxExecutionResult {
	ok: boolean;
	exitCode: number;
	targetPath: string;
	filterFqn: string | null;
	report: ParsedTrxReport | null;
	stdout: string;
	stderr: string;
}

export class CSharpTestManager {
	private readonly runtime: HostRuntime;
	private readonly workspaceModel: CSharpWorkspaceModel;
	private readonly emitter;
	private discoveredTests: DiscoveredTestCase[] = [];
	private readonly runStates = new Map<string, TestCaseRunState>();
	private discoveryVersionCounter = 0;
	private stateVersionCounter = 0;
	private activeDiscoveryController: AbortController | null = null;
	private discoveryGeneration = 0;
	public readonly onDidChangeTests: Event<void>;

	constructor(runtime: HostRuntime, workspaceModel: CSharpWorkspaceModel) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.emitter = runtime.createEventEmitter<void>();
		this.onDidChangeTests = this.emitter.event;
	}

	public get discoveryVersion(): number {
		return this.discoveryVersionCounter;
	}

	public get stateVersion(): number {
		return this.stateVersionCounter;
	}

	public get hasRunStates(): boolean {
		return this.runStates.size > 0;
	}

	public getDiscoveredTests(): DiscoveredTestCase[] {
		return [...this.discoveredTests];
	}

	public getDiscoveredTestsReadonly(): readonly DiscoveredTestCase[] {
		return this.discoveredTests;
	}

	public getTestState(fqn: string): TestCaseRunState | undefined {
		return this.runStates.get(fqn);
	}

	public getAllStates(): Record<string, TestCaseRunState> {
		const out: Record<string, TestCaseRunState> = Object.create(null);
		for (const [k, v] of this.runStates.entries()) {
			out[k] = v;
		}
		return out;
	}

	public setDiscoveredTests(tests: readonly DiscoveredTestCase[]): void {
		this.discoveredTests = [...tests];
		this.discoveryVersionCounter++;
		this.emitter.fire(undefined);
	}

	public setTestState(state: TestCaseRunState): void {
		this.runStates.set(state.fqn, state);
		this.stateVersionCounter++;
		this.emitter.fire(undefined);
	}

	public discoverWorkspaceTests(
		explicitRoots?: string[],
		existingSnapshot?: WorkspaceModelSnapshot | null
	): DiscoveredTestCase[] {
		const gen = ++this.discoveryGeneration;
		const snap = existingSnapshot ?? (() => {
			const settings = this.runtime.getSettings();
			const roots = explicitRoots ?? this.runtime.getWorkspaceRoots();
			return this.workspaceModel.scan(roots, {
				workspaceState: this.runtime.context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
				defaultConfiguration: settings.buildConfiguration,
				defaultTargetFramework: settings.targetFramework,
			});
		})();
		const found = discoverTestsInWorkspace(this.workspaceModel, snap);
		if (gen >= this.discoveryGeneration) {
			this.discoveredTests = found;
			this.discoveryVersionCounter++;
			this.emitter.fire(undefined);
		}
		return this.getDiscoveredTests();
	}

	public async discoverWorkspaceTestsAsync(
		explicitRoots?: string[],
		existingSnapshot?: WorkspaceModelSnapshot | null,
		signal?: AbortSignal
	): Promise<DiscoveredTestCase[]> {
		this.activeDiscoveryController?.abort();
		const controller = new AbortController();
		this.activeDiscoveryController = controller;
		const gen = ++this.discoveryGeneration;

		const onExternalAbort = () => controller.abort();
		if (signal) {
			if (signal.aborted) {
				controller.abort();
			} else {
				signal.addEventListener('abort', onExternalAbort, { once: true });
			}
		}

		try {
			const activeSignal = controller.signal;
			let snap: WorkspaceModelSnapshot | null = existingSnapshot ?? null;
			if (!snap) {
				const settings = this.runtime.getSettings();
				const roots = explicitRoots ?? this.runtime.getWorkspaceRoots();
				snap = await this.workspaceModel.scanAsync(roots, {
					workspaceState: this.runtime.context.workspaceState,
					defaultSolutionSetting: settings.defaultSolution,
					defaultConfiguration: settings.buildConfiguration,
					defaultTargetFramework: settings.targetFramework,
					signal: activeSignal,
				});
			}
			if (!snap || activeSignal.aborted) {
				return this.getDiscoveredTests();
			}
			const found = await discoverTestsInWorkspaceAsync(this.workspaceModel, snap, activeSignal);
			if (found !== null && !activeSignal.aborted && gen === this.discoveryGeneration) {
				this.discoveredTests = found;
				this.discoveryVersionCounter++;
				this.emitter.fire(undefined);
			}
			return this.getDiscoveredTests();
		} finally {
			signal?.removeEventListener('abort', onExternalAbort);
			if (this.activeDiscoveryController === controller) {
				this.activeDiscoveryController = null;
			}
		}
	}

	public dispose(): void {
		this.discoveryGeneration++;
		this.activeDiscoveryController?.abort();
		this.activeDiscoveryController = null;
	}

	public async reconcileWithDotnetList(projectOrSlnPath: string): Promise<{
		ok: boolean;
		listedCount: number;
		matchedCount: number;
		extraFromDotnet: string[];
	}> {
		const settings = this.runtime.getSettings();
		const tooling = detectCSharpTooling(settings);
		if (!tooling.dotnet.path) {
			return { ok: false, listedCount: 0, matchedCount: 0, extraFromDotnet: [] };
		}
		try {
			const { stdout } = await execFileAsync(
				tooling.dotnet.path,
				['test', projectOrSlnPath, '--no-build', '--list-tests', '--nologo'],
				{ cwd: dirname(projectOrSlnPath), timeout: 60_000, maxBuffer: 8 * 1024 * 1024 }
			);
			const listed = parseDotnetListTestsOutput(stdout);
			const rec = reconcileWithDotnetListTests(this.discoveredTests, listed);
			return {
				ok: true,
				listedCount: listed.length,
				matchedCount: rec.matchedCount,
				extraFromDotnet: rec.extraFromDotnet,
			};
		} catch {
			return { ok: false, listedCount: 0, matchedCount: 0, extraFromDotnet: [] };
		}
	}

	public async runTestsWithTrx(options: {
		targetPath: string;
		filterFqn?: string | null;
		configuration?: 'Debug' | 'Release';
		framework?: string;
		noBuild?: boolean;
	}): Promise<TrxExecutionResult> {
		const settings = this.runtime.getSettings();
		const tooling = detectCSharpTooling(settings);
		if (!tooling.dotnet.path) {
			return {
				ok: false,
				exitCode: 1,
				targetPath: options.targetPath,
				filterFqn: options.filterFqn ?? null,
				report: null,
				stdout: '',
				stderr: 'dotnet CLI not found.',
			};
		}

		// Mark matching tests as running
		const now = Date.now();
		for (const t of this.discoveredTests) {
			if (!options.filterFqn || t.fqn.includes(options.filterFqn)) {
				this.runStates.set(t.fqn, {
					fqn: t.fqn,
					outcome: 'running',
					durationMs: 0,
					errorMessage: null,
					stackFrames: [],
					lastRunAt: now,
				});
			}
		}
		this.stateVersionCounter++;
		this.emitter.fire(undefined);

		const tempTrxDir = mkdtempSync(join(tmpdir(), 'awa-csharp-trx-'));
		const trxFileName = 'results.trx';
		const args = [
			'test',
			options.targetPath,
			'-c',
			options.configuration ?? settings.buildConfiguration,
			'--nologo',
			'--results-directory',
			tempTrxDir,
			'--logger',
			`trx;LogFileName=${trxFileName}`,
		];
		if (options.framework) args.push('-f', options.framework);
		if (options.noBuild) args.push('--no-build');
		if (options.filterFqn) args.push('--filter', `FullyQualifiedName~${options.filterFqn}`);

		let stdout = '';
		let stderr = '';
		let exitCode = 0;

		try {
			const res = await execFileAsync(tooling.dotnet.path, args, {
				cwd: dirname(options.targetPath),
				timeout: 180_000,
				maxBuffer: 16 * 1024 * 1024,
			});
			stdout = res.stdout;
			stderr = res.stderr;
		} catch (err) {
			const e = err as { code?: number | string; stdout?: string; stderr?: string; message?: string };
			exitCode = typeof e.code === 'number' ? e.code : 1;
			stdout = typeof e.stdout === 'string' ? e.stdout : '';
			stderr = typeof e.stderr === 'string' ? e.stderr : (e.message ?? String(err));
		}

		let report: ParsedTrxReport | null = null;
		try {
			const candidateTrx = join(tempTrxDir, trxFileName);
			let trxPath: string | null = existsSync(candidateTrx) ? candidateTrx : null;
			if (!trxPath && existsSync(tempTrxDir)) {
				const files = readdirSync(tempTrxDir).filter(f => f.toLowerCase().endsWith('.trx'));
				if (files.length > 0) trxPath = join(tempTrxDir, files[0]);
			}
			if (trxPath) {
				const xml = readFileSync(trxPath, 'utf8');
				report = parseTrxXml(xml);
				this.ingestTrxReport(report);
			}
		} finally {
			try {
				rmSync(tempTrxDir, { recursive: true, force: true });
			} catch {
				// Best-effort temp cleanup.
			}
		}

		return {
			ok: exitCode === 0,
			exitCode,
			targetPath: options.targetPath,
			filterFqn: options.filterFqn ?? null,
			report,
			stdout,
			stderr,
		};
	}

	public ingestTrxReport(report: ParsedTrxReport): void {
		const now = Date.now();
		for (const item of report.results) {
			const baseFqn = item.fqn.replace(/\(.*\)$/, '');
			const existing = this.runStates.get(baseFqn);
			// For parameterized theories with multiple cases, any failure overrides pass
			const outcome: TestOutcomeState = existing && existing.lastRunAt === now && existing.outcome === 'failed'
				? 'failed'
				: item.outcome;
			this.runStates.set(baseFqn, {
				fqn: baseFqn,
				outcome,
				durationMs: (existing && existing.lastRunAt === now ? existing.durationMs : 0) + item.durationMs,
				errorMessage: item.errorMessage ?? existing?.errorMessage ?? null,
				stackFrames: item.stackFrames.length > 0 ? item.stackFrames : (existing?.stackFrames ?? []),
				lastRunAt: now,
			});
		}
		this.stateVersionCounter++;
		this.emitter.fire(undefined);
	}

	public findTestAtCursor(source: string, filePath: string, cursorLineZero: number): DiscoveredTestCase | null {
		const owning = this.workspaceModel.findOwningProject(filePath);
		const testsInFile = discoverTestsInSource(source, filePath, owning?.name ?? 'Workspace', owning?.filePath ?? '');
		if (testsInFile.length === 0) return null;
		const oneBased = cursorLineZero + 1;
		// Prefer test whose declaration is closest at or above cursor
		const aboveOrAt = testsInFile.filter(t => t.line <= oneBased);
		if (aboveOrAt.length > 0) {
			return aboveOrAt[aboveOrAt.length - 1];
		}
		return testsInFile[0];
	}
}

export function registerTestCommands(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel,
	testManager: CSharpTestManager,
	debugBuilder?: (projectPath: string, testFilterFqn: string) => Record<string, unknown>
): void {
	const { vscode, context } = runtime;

	function resolveTargetFromArg(rawArg?: unknown): { projectPath?: string; fqn?: string; filePath?: string; line?: number } {
		if (!rawArg || typeof rawArg !== 'object') return {};
		const obj = rawArg as Record<string, unknown>;
		return {
			projectPath: typeof obj.projectPath === 'string' ? obj.projectPath : undefined,
			fqn: typeof obj.fqn === 'string' ? obj.fqn : undefined,
			filePath: typeof obj.filePath === 'string' ? obj.filePath : undefined,
			line: typeof obj.line === 'number' ? obj.line : undefined,
		};
	}

	// 1. Discover tests
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.discover', async (rawArg?: unknown) => {
			const args = (rawArg && typeof rawArg === 'object' ? rawArg : undefined) as { workspaceRoot?: string; listTests?: boolean } | undefined;
			const tests = await testManager.discoverWorkspaceTestsAsync(args?.workspaceRoot ? [resolve(args.workspaceRoot)] : undefined);
			let reconciled = null;
			if (args?.listTests) {
				const snap = workspaceModel.getSnapshot();
				const target = snap?.activeSolution?.filePath ?? snap?.projects.find(p => p.isTestProject)?.filePath;
				if (target) {
					reconciled = await testManager.reconcileWithDotnetList(target);
				}
			}
			runtime.log(`Discovered ${tests.length} C# test method(s).`);
			return { ok: true, count: tests.length, tests, reconciled };
		})
	);

	// 2. Run all tests
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.runAll', async (rawArg?: unknown) => {
			const args = (rawArg && typeof rawArg === 'object' ? rawArg : undefined) as { workspaceRoot?: string; dryRun?: boolean } | undefined;
			const tests = await testManager.discoverWorkspaceTestsAsync(args?.workspaceRoot ? [resolve(args.workspaceRoot)] : undefined);
			const snap = workspaceModel.getSnapshot();
			const target = snap?.activeSolution?.filePath ?? snap?.projects.find(p => p.isTestProject)?.filePath;
			if (!target) {
				await runtime.notify('warning', 'No C# solution or test project found.');
				return { ok: false, reason: 'no-test-target', discoveredCount: tests.length };
			}
			if (args?.dryRun) {
				return { ok: true, dryRun: true, targetPath: target, discoveredCount: tests.length };
			}
			const res = await testManager.runTestsWithTrx({ targetPath: target });
			await runtime.notify(
				res.ok ? 'info' : 'error',
				res.report
					? `C# Tests: ${res.report.passed} passed, ${res.report.failed} failed, ${res.report.skipped} skipped.`
					: `C# Tests finished with exit code ${res.exitCode}.`
			);
			return res;
		})
	);

	// 3. Run project / node tests
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.runProject', async (rawArg?: unknown) => {
			const arg = resolveTargetFromArg(rawArg);
			const snap = workspaceModel.getSnapshot() ?? workspaceModel.scan(runtime.getWorkspaceRoots());
			let projectPath = arg.projectPath;
			if (!projectPath) {
				const testProjs = snap.projects.filter(p => p.isTestProject);
				const list = testProjs.length > 0 ? testProjs : snap.projects;
				if (list.length === 0) return { ok: false, reason: 'no-test-projects' };
				if (list.length === 1) {
					projectPath = list[0].filePath;
				} else {
					const picked = await vscode.window.showQuickPick(
						list.map(p => ({ label: p.name, detail: p.filePath, filePath: p.filePath })),
						{ title: 'Run Project Tests (运行项目测试)', placeHolder: 'Select test project' }
					);
					if (!picked) return { ok: false, cancelled: true };
					projectPath = picked.filePath;
				}
			}
			return await testManager.runTestsWithTrx({ targetPath: projectPath, filterFqn: arg.fqn ?? null });
		})
	);

	// 4. Run test at cursor (or specified FQN from CodeLens / Test Explorer)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.runAtCursor', async (rawArg?: unknown) => {
			const arg = resolveTargetFromArg(rawArg);
			const dryRun = Boolean((rawArg as { dryRun?: boolean } | undefined)?.dryRun);
			let targetFqn = arg.fqn;
			let projectPath = arg.projectPath;

			if (!targetFqn) {
				const active = await runtime.getActiveDocument(arg.filePath);
				if (!active) {
					await runtime.notify('warning', 'Open a C# test file to run test at cursor.');
					return { ok: false, reason: 'no-active-document' };
				}
				const line = active.editor?.selection?.active?.line ?? 0;
				const found = testManager.findTestAtCursor(active.document.getText(), active.document.fileName, line);
				if (!found) {
					await runtime.notify('warning', 'No xUnit/NUnit/MSTest test method found in current file.');
					return { ok: false, reason: 'no-test-at-cursor' };
				}
				targetFqn = found.fqn;
				projectPath = projectPath || found.projectPath;
			}

			const snap = workspaceModel.getSnapshot() ?? workspaceModel.scan(runtime.getWorkspaceRoots());
			const resolvedTarget = projectPath || snap.activeSolution?.filePath || snap.projects.find(p => p.isTestProject)?.filePath;
			if (!resolvedTarget) {
				return { ok: false, reason: 'no-test-target', fqn: targetFqn };
			}
			if (dryRun) {
				return { ok: true, dryRun: true, targetPath: resolvedTarget, filterFqn: targetFqn };
			}
			return await testManager.runTestsWithTrx({ targetPath: resolvedTarget, filterFqn: targetFqn });
		})
	);

	// 5. Run failed tests
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.runFailed', async (rawArg?: unknown) => {
			const dryRun = Boolean((rawArg as { dryRun?: boolean } | undefined)?.dryRun);
			const states = testManager.getAllStates();
			const failedFqns = Object.values(states).filter(s => s.outcome === 'failed').map(s => s.fqn);
			if (failedFqns.length === 0) {
				await runtime.notify('info', 'No failed tests recorded to re-run.');
				return { ok: true, failedCount: 0, ran: false };
			}
			const snap = workspaceModel.getSnapshot() ?? workspaceModel.scan(runtime.getWorkspaceRoots());
			const target = snap.activeSolution?.filePath ?? snap.projects.find(p => p.isTestProject)?.filePath;
			if (!target) {
				return { ok: false, reason: 'no-test-target', failedFqns };
			}
			if (dryRun) {
				return { ok: true, dryRun: true, failedCount: failedFqns.length, failedFqns, targetPath: target };
			}
			const results: TrxExecutionResult[] = [];
			for (const fqn of failedFqns) {
				results.push(await testManager.runTestsWithTrx({ targetPath: target, filterFqn: fqn }));
			}
			return { ok: results.every(r => r.ok), failedCount: failedFqns.length, results };
		})
	);

	// 6. Debug test at cursor (or from CodeLens / Test Explorer)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.debugAtCursor', async (rawArg?: unknown) => {
			const arg = resolveTargetFromArg(rawArg);
			let targetFqn = arg.fqn;
			let projectPath = arg.projectPath;

			if (!targetFqn) {
				const active = await runtime.getActiveDocument(arg.filePath);
				if (active) {
					const line = active.editor?.selection?.active?.line ?? 0;
					const found = testManager.findTestAtCursor(active.document.getText(), active.document.fileName, line);
					if (found) {
						targetFqn = found.fqn;
						projectPath = projectPath || found.projectPath;
					}
				}
			}

			if (!targetFqn) {
				await runtime.notify('warning', 'No test method found at cursor to debug.');
				return { ok: false, reason: 'no-test-at-cursor' };
			}

			const snap = workspaceModel.getSnapshot() ?? workspaceModel.scan(runtime.getWorkspaceRoots());
			const resolvedProject = projectPath || snap.projects.find(p => p.isTestProject)?.filePath || '';
			const debugConfig = debugBuilder
				? debugBuilder(resolvedProject, targetFqn)
				: {
					name: `Debug Test: ${targetFqn.split('.').pop()}`,
					type: 'awa-coreclr',
					request: 'launch',
					program: 'dotnet',
					args: ['test', resolvedProject, '--filter', `FullyQualifiedName~${targetFqn}`],
					cwd: resolvedProject ? dirname(resolvedProject) : (runtime.getWorkspaceRoots()[0] ?? process.cwd()),
				};

			const started = await runtime.safeStartDebugging(debugConfig as { type: string; name: string; request: string });
			runtime.log(`Debug test '${targetFqn}': started=${started}`);
			return { ok: true, started, fqn: targetFqn, debugConfig };
		})
	);

	// 7. Go to test source location
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.goToTest', async (rawArg?: unknown) => {
			const arg = resolveTargetFromArg(rawArg);
			if (!arg.filePath) return { ok: false, reason: 'no-file-path' };
			const opened = await runtime.openAndShowFile(arg.filePath, arg.line ?? 1);
			return { ok: opened.opened, filePath: arg.filePath, line: arg.line ?? 1, ...opened };
		})
	);

	// 8. Jump directly to failed test stack-trace file:line via vscode.open
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.openStackFrame', async (rawArg?: unknown) => {
			const obj = (rawArg && typeof rawArg === 'object' ? rawArg : undefined) as {
				filePath?: string;
				line?: number;
				fqn?: string;
				stackFrame?: { filePath: string; line: number };
			} | undefined;

			let filePath = obj?.stackFrame?.filePath ?? obj?.filePath;
			let line = obj?.stackFrame?.line ?? obj?.line;

			// If invoked on a failed TestTreeNode (method) or with an FQN, pick its top stack frame
			if ((!filePath || !line) && obj?.fqn) {
				const st = testManager.getTestState(obj.fqn);
				const topFrame = st?.stackFrames[0];
				if (topFrame) {
					filePath = topFrame.filePath;
					line = topFrame.line;
				}
			}

			// If invoked from command palette without args, pick from all failed test stack frames
			if (!filePath) {
				const failedWithFrames = Object.values(testManager.getAllStates())
					.filter(s => s.outcome === 'failed' && s.stackFrames.length > 0);
				if (failedWithFrames.length === 0) {
					await runtime.notify('info', 'No failed test stack frames available.');
					return { ok: false, reason: 'no-stack-frames' };
				}
				const flatFrames = failedWithFrames.flatMap(s =>
					s.stackFrames.map(f => ({
						label: `${f.method}`,
						description: `${f.filePath}:${f.line}`,
						detail: s.errorMessage ?? s.fqn,
						frame: f,
					}))
				);
				if (flatFrames.length === 1) {
					filePath = flatFrames[0].frame.filePath;
					line = flatFrames[0].frame.line;
				} else {
					const picked = await vscode.window.showQuickPick(flatFrames, {
						title: 'Jump to Failed Test Stack Frame (跳转到失败堆栈帧)',
						placeHolder: 'Select stack frame to open',
						matchOnDescription: true,
					});
					if (!picked) return { ok: false, cancelled: true };
					filePath = picked.frame.filePath;
					line = picked.frame.line;
				}
			}

			const targetLine = Math.max(1, line ?? 1);
			const zeroLine = targetLine - 1;
			const uri = vscode.Uri.file(filePath);
			const pos = new vscode.Position(zeroLine, 0);
			const selection = new vscode.Range(pos, pos);

			let openedVia = 'vscode.open';
			let ok = false;
			try {
				await vscode.commands.executeCommand('vscode.open', uri, { selection });
				ok = true;
			} catch {
				const fallback = await runtime.openAndShowFile(filePath, targetLine);
				openedVia = 'openTextDocument';
				ok = fallback.opened;
			}

			runtime.log(`Open stack frame: ${filePath}:${targetLine} via ${openedVia} (ok=${ok})`);
			return { ok, filePath, line: targetLine, uri: uri.toString(), openedVia };
		})
	);
}
