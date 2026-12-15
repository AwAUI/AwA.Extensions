// Test Explorer TreeDataProvider ("C# 测试资源管理器"):
// Test Project -> Namespace -> Test Class -> Test Method (-> Stack Frames on failure)
// with live TRX outcome icons, failure messages, and aggregated durations per class/namespace/project.

import { basename } from 'node:path';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { Event, TreeDataProvider, TreeItem } from '../host/vscodeTypes.ts';
import type { DiscoveredTestCase } from '../testing/testDiscovery.ts';
import type { CSharpTestManager } from '../testing/testRunner.ts';
import type { ParsedStackFrame, TestOutcomeState } from '../testing/trxParser.ts';

export type TestTreeNodeKind = 'project' | 'namespace' | 'class' | 'method' | 'stackFrame' | 'info';

export interface TestTreeNode {
	id: string;
	kind: TestTreeNodeKind;
	label: string;
	description?: string;
	tooltip?: string;
	collapsible: 'none' | 'collapsed' | 'expanded';
	contextValue: string;
	iconId: string;
	projectName?: string;
	projectPath?: string;
	namespace?: string;
	className?: string;
	fqn?: string;
	filePath?: string;
	line?: number;
	testCase?: DiscoveredTestCase;
	stackFrame?: ParsedStackFrame;
}

function aggregateOutcomes(tests: DiscoveredTestCase[], testManager: CSharpTestManager): {
	passed: number;
	failed: number;
	skipped: number;
	running: number;
	notRun: number;
	durationMs: number;
	summaryOutcome: TestOutcomeState;
} {
	let passed = 0;
	let failed = 0;
	let skipped = 0;
	let running = 0;
	let notRun = 0;
	let durationMs = 0;

	for (const t of tests) {
		const st = testManager.getTestState(t.fqn);
		if (!st || st.outcome === 'notRun') notRun++;
		else if (st.outcome === 'running') running++;
		else if (st.outcome === 'failed') failed++;
		else if (st.outcome === 'passed') passed++;
		else skipped++;
		durationMs += st?.durationMs ?? 0;
	}

	let summaryOutcome: TestOutcomeState = 'notRun';
	if (running > 0) summaryOutcome = 'running';
	else if (failed > 0) summaryOutcome = 'failed';
	else if (passed > 0 && notRun === 0) summaryOutcome = 'passed';
	else if (skipped > 0 && passed === 0) summaryOutcome = 'skipped';

	return { passed, failed, skipped, running, notRun, durationMs, summaryOutcome };
}

function iconForOutcome(outcome: TestOutcomeState): string {
	switch (outcome) {
		case 'passed': return 'pass';
		case 'failed': return 'error';
		case 'skipped': return 'circle-slash';
		case 'running': return 'loading~spin';
		default: return 'beaker';
	}
}

function formatSummaryBadge(agg: ReturnType<typeof aggregateOutcomes>, total: number): string {
	const parts: string[] = [];
	if (agg.running > 0) parts.push(`⟳${agg.running}`);
	if (agg.passed > 0) parts.push(`✓${agg.passed}`);
	if (agg.failed > 0) parts.push(`✗${agg.failed}`);
	if (agg.skipped > 0) parts.push(`⊘${agg.skipped}`);
	if (parts.length === 0) return `${total} test(s)`;
	const dur = agg.durationMs > 0 ? ` • ${agg.durationMs}ms` : '';
	return `${parts.join(' ')} / ${total}${dur}`;
}

export class TestExplorerProvider implements TreeDataProvider<TestTreeNode> {
	private readonly runtime: HostRuntime;
	private readonly testManager: CSharpTestManager;
	private readonly emitter;
	public readonly onDidChangeTreeData: Event<TestTreeNode | undefined | null | void>;

	constructor(runtime: HostRuntime, testManager: CSharpTestManager) {
		this.runtime = runtime;
		this.testManager = testManager;
		this.emitter = runtime.createEventEmitter<TestTreeNode | undefined | null | void>();
		this.onDidChangeTreeData = this.emitter.event;

		testManager.onDidChangeTests(() => {
			this.emitter.fire(undefined);
		});
	}

	public refresh(): void {
		this.testManager.discoverWorkspaceTests();
		this.emitter.fire(undefined);
	}

	public getTreeItem(element: TestTreeNode): TreeItem {
		const stateMap = this.runtime.vscode.TreeItemCollapsibleState ?? { None: 0, Collapsed: 1, Expanded: 2 };
		const collapsibleState = element.collapsible === 'expanded'
			? stateMap.Expanded
			: (element.collapsible === 'collapsed' ? stateMap.Collapsed : stateMap.None);

		const item = this.runtime.createTreeItem(element.label, collapsibleState);
		item.id = element.id;
		item.description = element.description;
		item.tooltip = element.tooltip ?? element.label;
		item.contextValue = element.contextValue;
		item.iconPath = this.runtime.createThemeIcon(element.iconId);

		if (element.filePath && element.kind === 'stackFrame') {
			item.command = {
				title: 'Open Stack Frame',
				command: 'awacode.csharp.test.openStackFrame',
				arguments: [{ filePath: element.filePath, line: element.line ?? 1, fqn: element.fqn }],
			};
		} else if (element.filePath && (element.kind === 'method' || element.kind === 'class')) {
			item.command = {
				title: 'Go to Test',
				command: 'awacode.csharp.test.goToTest',
				arguments: [{ filePath: element.filePath, line: element.line ?? 1 }],
			};
		}

		return item;
	}

	public getChildren(element?: TestTreeNode): TestTreeNode[] {
		const allTests = this.testManager.getDiscoveredTests();

		if (!element) {
			if (allTests.length === 0) {
				return [
					{
						id: 'tests:empty',
						kind: 'info',
						label: '未发现 C# 测试 (xUnit / NUnit / MSTest)',
						description: '点击刷新扫描测试项目',
						collapsible: 'none',
						contextValue: 'csharpTestInfo',
						iconId: 'info',
					},
				];
			}

			const byProject = new Map<string, DiscoveredTestCase[]>();
			for (const t of allTests) {
				const key = `${t.projectName}||${t.projectPath}`;
				let list = byProject.get(key);
				if (!list) {
					list = [];
					byProject.set(key, list);
				}
				list.push(t);
			}

			return [...byProject.entries()].map(([key, tests]) => {
				const first = tests[0];
				const agg = aggregateOutcomes(tests, this.testManager);
				return {
					id: `testproj:${key}`,
					kind: 'project',
					label: first.projectName,
					description: formatSummaryBadge(agg, tests.length),
					tooltip: first.projectPath || first.projectName,
					collapsible: 'expanded',
					contextValue: 'csharpTestProjectNode',
					iconId: iconForOutcome(agg.summaryOutcome),
					projectName: first.projectName,
					projectPath: first.projectPath,
				};
			});
		}

		if (element.kind === 'project') {
			const projTests = allTests.filter(t => t.projectName === element.projectName && t.projectPath === element.projectPath);
			const byNs = new Map<string, DiscoveredTestCase[]>();
			for (const t of projTests) {
				let list = byNs.get(t.namespace);
				if (!list) {
					list = [];
					byNs.set(t.namespace, list);
				}
				list.push(t);
			}
			return [...byNs.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([ns, tests]) => {
				const agg = aggregateOutcomes(tests, this.testManager);
				return {
					id: `testns:${element.projectName}:${ns}`,
					kind: 'namespace',
					label: ns,
					description: formatSummaryBadge(agg, tests.length),
					collapsible: 'expanded',
					contextValue: 'csharpTestNamespaceNode',
					iconId: agg.summaryOutcome === 'notRun' ? 'symbol-namespace' : iconForOutcome(agg.summaryOutcome),
					projectName: element.projectName,
					projectPath: element.projectPath,
					namespace: ns,
					fqn: ns === '(global)' ? undefined : ns,
				};
			});
		}

		if (element.kind === 'namespace') {
			const nsTests = allTests.filter(
				t => t.projectName === element.projectName && t.namespace === element.namespace
			);
			const byClass = new Map<string, DiscoveredTestCase[]>();
			for (const t of nsTests) {
				let list = byClass.get(t.className);
				if (!list) {
					list = [];
					byClass.set(t.className, list);
				}
				list.push(t);
			}
			return [...byClass.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([cls, tests]) => {
				const first = tests[0];
				const agg = aggregateOutcomes(tests, this.testManager);
				const classFqn = element.namespace && element.namespace !== '(global)'
					? `${element.namespace}.${cls}`
					: cls;
				return {
					id: `testcls:${element.projectName}:${classFqn}`,
					kind: 'class',
					label: cls,
					description: formatSummaryBadge(agg, tests.length),
					tooltip: `${first.filePath}:${first.classLine}`,
					collapsible: 'expanded',
					contextValue: 'csharpTestClassNode',
					iconId: agg.summaryOutcome === 'notRun' ? 'symbol-class' : iconForOutcome(agg.summaryOutcome),
					projectName: element.projectName,
					projectPath: element.projectPath,
					namespace: element.namespace,
					className: cls,
					fqn: classFqn,
					filePath: first.filePath,
					line: first.classLine,
				};
			});
		}

		if (element.kind === 'class') {
			const clsTests = allTests.filter(
				t => t.projectName === element.projectName
					&& t.namespace === element.namespace
					&& t.className === element.className
			);
			return clsTests.sort((a, b) => a.line - b.line).map(t => {
				const st = this.testManager.getTestState(t.fqn);
				const outcome = st?.outcome ?? 'notRun';
				const descParts: string[] = [t.framework];
				if (t.isParameterized) descParts.push(t.dataCaseCount > 0 ? `${t.dataCaseCount} cases` : 'theory');
				if (st && st.durationMs > 0) descParts.push(`${st.durationMs}ms`);
				if (st?.errorMessage) descParts.push(`— ${st.errorMessage.slice(0, 60)}`);

				const tooltipLines = [
					`${t.fqn} (${t.framework})`,
					`${t.filePath}:${t.line}`,
					`Outcome: ${outcome}`,
				];
				if (st?.errorMessage) tooltipLines.push(`Error: ${st.errorMessage}`);
				if (st?.stackFrames && st.stackFrames.length > 0) {
					tooltipLines.push(`At: ${st.stackFrames[0].filePath}:${st.stackFrames[0].line}`);
				}

				const hasStackFrames = outcome === 'failed' && Boolean(st?.stackFrames && st.stackFrames.length > 0);
				return {
					id: `testmethod:${t.id}`,
					kind: 'method',
					label: t.methodName,
					description: descParts.join(' • '),
					tooltip: tooltipLines.join('\n'),
					collapsible: hasStackFrames ? 'collapsed' : 'none',
					contextValue: hasStackFrames ? 'csharpTestFailedMethodNode' : 'csharpTestMethodNode',
					iconId: outcome === 'notRun' ? 'circle-outline' : iconForOutcome(outcome),
					projectName: t.projectName,
					projectPath: t.projectPath,
					namespace: t.namespace,
					className: t.className,
					fqn: t.fqn,
					filePath: t.filePath,
					line: t.line,
					testCase: t,
				};
			});
		}

		if (element.kind === 'method' && element.fqn) {
			const st = this.testManager.getTestState(element.fqn);
			const frames = st?.stackFrames ?? [];
			return frames.map((frame, idx) => ({
				id: `stackframe:${element.fqn}:${idx}`,
				kind: 'stackFrame',
				label: `at ${frame.method}`,
				description: `${basename(frame.filePath.replace(/\\/g, '/'))}:${frame.line}`,
				tooltip: `${frame.filePath}:${frame.line}\n${frame.raw}`,
				collapsible: 'none',
				contextValue: 'csharpTestStackFrameNode',
				iconId: 'debug-stackframe',
				fqn: element.fqn,
				filePath: frame.filePath,
				line: frame.line,
				stackFrame: frame,
			}));
		}

		return [];
	}
}

export function registerTestExplorerView(
	runtime: HostRuntime,
	testManager: CSharpTestManager
): { provider: TestExplorerProvider; registered: boolean } {
	const provider = new TestExplorerProvider(runtime, testManager);
	const reg = runtime.safeRegisterTreeView('awacode.csharp.testExplorer', provider, true);
	return { provider, registered: reg.registered };
}
