// Test CodeLens Provider: emits clickable "▶ 运行测试" and "🐞 调试测试" CodeLenses
// above every discovered xUnit, NUnit, and MSTest test class & test method.

import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { CodeLens, CodeLensProvider, Event, TextDocument } from '../host/vscodeTypes.ts';
import type { CSharpWorkspaceModel } from '../solution/workspaceModel.ts';
import { discoverTestsInSource } from './testDiscovery.ts';
import type { CSharpTestManager } from './testRunner.ts';

export class CSharpTestCodeLensProvider implements CodeLensProvider {
	private readonly runtime: HostRuntime;
	private readonly workspaceModel: CSharpWorkspaceModel;
	private readonly testManager: CSharpTestManager;
	private readonly emitter;
	private readonly refreshDebounceMs: number;
	private readonly subscription;
	private refreshTimer: ReturnType<typeof setTimeout> | null = null;
	private disposed = false;
	public readonly onDidChangeCodeLenses: Event<void>;

	constructor(runtime: HostRuntime, workspaceModel: CSharpWorkspaceModel, testManager: CSharpTestManager, refreshDebounceMs = 75) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.testManager = testManager;
		this.refreshDebounceMs = refreshDebounceMs;
		this.emitter = runtime.createEventEmitter<void>();
		this.onDidChangeCodeLenses = this.emitter.event;

		this.subscription = testManager.onDidChangeTests(() => {
			this.scheduleRefresh();
		});
	}

	private scheduleRefresh(): void {
		if (this.disposed) return;
		if (this.refreshDebounceMs <= 0) {
			this.emitter.fire(undefined);
			return;
		}
		if (this.refreshTimer) {
			clearTimeout(this.refreshTimer);
		}
		this.refreshTimer = setTimeout(() => {
			this.refreshTimer = null;
			if (!this.disposed) {
				this.emitter.fire(undefined);
			}
		}, this.refreshDebounceMs);
		if (typeof this.refreshTimer === 'object' && 'unref' in this.refreshTimer && typeof this.refreshTimer.unref === 'function') {
			this.refreshTimer.unref();
		}
	}

	public dispose(): void {
		this.disposed = true;
		if (this.refreshTimer) {
			clearTimeout(this.refreshTimer);
			this.refreshTimer = null;
		}
		this.subscription?.dispose();
	}

	public provideCodeLenses(document: TextDocument): CodeLens[] {
		if (document.languageId !== 'csharp') return [];
		if (!this.runtime.getSettings().enableTestCodeLens) return [];

		const owning = this.workspaceModel.findOwningProject(document.fileName);
		const discovered = discoverTestsInSource(
			document.getText(),
			document.fileName,
			owning?.name ?? 'Workspace',
			owning?.filePath ?? ''
		);
		if (discovered.length === 0) return [];

		const { Position, Range } = this.runtime.vscode;
		const lenses: CodeLens[] = [];

		// Group by class to emit class-level Run/Debug All Tests CodeLenses
		const seenClasses = new Set<string>();
		for (const t of discovered) {
			const classKey = `${t.namespace}.${t.className}@${t.classLine}`;
			if (!seenClasses.has(classKey)) {
				seenClasses.add(classKey);
				const clsLineZero = Math.max(0, t.classLine - 1);
				const clsRange = new Range(new Position(clsLineZero, 0), new Position(clsLineZero, 0));
				const classFqn = t.namespace && t.namespace !== '(global)'
					? `${t.namespace}.${t.className}`
					: t.className;

				lenses.push(
					this.runtime.createCodeLens(clsRange, {
						title: '▶ 运行测试',
						tooltip: `Run all tests in ${t.className}`,
						command: 'awacode.csharp.test.runAtCursor',
						arguments: [{ fqn: classFqn, projectPath: t.projectPath, filePath: t.filePath }],
					})
				);
				lenses.push(
					this.runtime.createCodeLens(clsRange, {
						title: '🐞 调试测试',
						tooltip: `Debug all tests in ${t.className}`,
						command: 'awacode.csharp.test.debugAtCursor',
						arguments: [{ fqn: classFqn, projectPath: t.projectPath, filePath: t.filePath }],
					})
				);
			}

			// Method-level Run & Debug CodeLenses (reflecting live outcome badge when available)
			const lineZero = Math.max(0, t.line - 1);
			const range = new Range(new Position(lineZero, 0), new Position(lineZero, 0));
			const state = this.testManager.getTestState(t.fqn);
			let runTitle = '▶ 运行测试';
			if (state?.outcome === 'passed') {
				runTitle = `✓ 运行测试 (${state.durationMs}ms)`;
			} else if (state?.outcome === 'failed') {
				runTitle = `✗ 运行测试 (${state.durationMs}ms)`;
			} else if (state?.outcome === 'running') {
				runTitle = '⟳ 运行中...';
			}

			lenses.push(
				this.runtime.createCodeLens(range, {
					title: runTitle,
					tooltip: `Run ${t.fqn}`,
					command: 'awacode.csharp.test.runAtCursor',
					arguments: [{ fqn: t.fqn, projectPath: t.projectPath, filePath: t.filePath }],
				})
			);
			lenses.push(
				this.runtime.createCodeLens(range, {
					title: '🐞 调试测试',
					tooltip: `Debug ${t.fqn}`,
					command: 'awacode.csharp.test.debugAtCursor',
					arguments: [{ fqn: t.fqn, projectPath: t.projectPath, filePath: t.filePath }],
				})
			);
		}

		return lenses;
	}
}

export function registerTestCodeLens(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel,
	testManager: CSharpTestManager
): { provider: CSharpTestCodeLensProvider; registered: boolean } {
	const provider = new CSharpTestCodeLensProvider(runtime, workspaceModel, testManager);
	runtime.context.subscriptions.push({ dispose: () => provider.dispose() });
	const reg = runtime.safeRegisterCodeLensProvider({ language: 'csharp' }, provider);
	return { provider, registered: reg.registered };
}
