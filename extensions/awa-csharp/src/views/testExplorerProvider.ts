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

export const AUTO_EXPAND_MAX_TESTS = 50;
export const DEFAULT_REFRESH_DEBOUNCE_MS = 75;

interface OutcomeAggregate {
	passed: number;
	failed: number;
	skipped: number;
	running: number;
	notRun: number;
	durationMs: number;
	summaryOutcome: TestOutcomeState;
}

interface IndexedClass {
	aggregateIndex: number;
	className: string;
	classFqn: string;
	filePath: string;
	classLine: number;
	methods: DiscoveredTestCase[];
}

interface IndexedNamespace {
	aggregateIndex: number;
	namespace: string;
	totalTests: number;
	classes: IndexedClass[];
	classesByName: Map<string, IndexedClass>;
}

interface IndexedProject {
	aggregateIndex: number;
	key: string;
	projectName: string;
	projectPath: string;
	totalTests: number;
	namespaces: IndexedNamespace[];
	namespacesByName: Map<string, IndexedNamespace>;
}

interface StructureIndex {
	totalTests: number;
	projects: IndexedProject[];
	projectsByKey: Map<string, IndexedProject>;
	projectsByName: Map<string, IndexedProject>;
	namespaceCount: number;
	classCount: number;
}

interface AggregateCache {
	projects: OutcomeAggregate[];
	namespaces: OutcomeAggregate[];
	classes: OutcomeAggregate[];
}

const EMPTY_STRUCTURE_INDEX: StructureIndex = {
	totalTests: 0,
	projects: [],
	projectsByKey: new Map(),
	projectsByName: new Map(),
	namespaceCount: 0,
	classCount: 0,
};

function createAggregate(
	passed: number,
	failed: number,
	skipped: number,
	running: number,
	notRun: number,
	durationMs: number
): OutcomeAggregate {
	let summaryOutcome: TestOutcomeState = 'notRun';
	if (running > 0) summaryOutcome = 'running';
	else if (failed > 0) summaryOutcome = 'failed';
	else if (passed > 0 && notRun === 0) summaryOutcome = 'passed';
	else if (skipped > 0 && passed === 0) summaryOutcome = 'skipped';

	return { passed, failed, skipped, running, notRun, durationMs, summaryOutcome };
}

function notRunAggregate(count: number): OutcomeAggregate {
	return { passed: 0, failed: 0, skipped: 0, running: 0, notRun: count, durationMs: 0, summaryOutcome: 'notRun' };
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

function formatSummaryBadge(agg: OutcomeAggregate, total: number): string {
	const parts: string[] = [];
	if (agg.running > 0) parts.push(`⟳${agg.running}`);
	if (agg.passed > 0) parts.push(`✓${agg.passed}`);
	if (agg.failed > 0) parts.push(`✗${agg.failed}`);
	if (agg.skipped > 0) parts.push(`⊘${agg.skipped}`);
	if (parts.length === 0) return `${total} test(s)`;
	const dur = agg.durationMs > 0 ? ` • ${agg.durationMs}ms` : '';
	return `${parts.join(' ')} / ${total}${dur}`;
}

function buildStructureIndex(allTests: readonly DiscoveredTestCase[]): StructureIndex {
	if (allTests.length === 0) return EMPTY_STRUCTURE_INDEX;

	interface ClassBuilder {
		className: string;
		classFqn: string;
		filePath: string;
		classLine: number;
		methods: DiscoveredTestCase[];
	}
	interface NamespaceBuilder {
		namespace: string;
		totalTests: number;
		classesByName: Map<string, ClassBuilder>;
	}
	interface ProjectBuilder {
		key: string;
		projectName: string;
		projectPath: string;
		totalTests: number;
		namespacesByName: Map<string, NamespaceBuilder>;
	}

	const projectBuilders: ProjectBuilder[] = [];
	const projectsByKeyBuilder = new Map<string, ProjectBuilder>();

	for (const t of allTests) {
		const projKey = `${t.projectName}||${t.projectPath}`;
		let proj = projectsByKeyBuilder.get(projKey);
		if (!proj) {
			proj = {
				key: projKey,
				projectName: t.projectName,
				projectPath: t.projectPath,
				totalTests: 0,
				namespacesByName: new Map(),
			};
			projectsByKeyBuilder.set(projKey, proj);
			projectBuilders.push(proj);
		}
		proj.totalTests++;

		let ns = proj.namespacesByName.get(t.namespace);
		if (!ns) {
			ns = {
				namespace: t.namespace,
				totalTests: 0,
				classesByName: new Map(),
			};
			proj.namespacesByName.set(t.namespace, ns);
		}
		ns.totalTests++;

		let cls = ns.classesByName.get(t.className);
		if (!cls) {
			const classFqn = t.namespace && t.namespace !== '(global)'
				? `${t.namespace}.${t.className}`
				: t.className;
			cls = {
				className: t.className,
				classFqn,
				filePath: t.filePath,
				classLine: t.classLine,
				methods: [],
			};
			ns.classesByName.set(t.className, cls);
		}
		cls.methods.push(t);
	}

	const projects: IndexedProject[] = [];
	const projectsByKey = new Map<string, IndexedProject>();
	const projectsByName = new Map<string, IndexedProject>();
	let nsCursor = 0;
	let clsCursor = 0;

	for (let pIdx = 0; pIdx < projectBuilders.length; pIdx++) {
		const pb = projectBuilders[pIdx];
		const sortedNsNames = [...pb.namespacesByName.keys()].sort((a, b) => a.localeCompare(b));
		const namespaces: IndexedNamespace[] = [];
		const namespacesByName = new Map<string, IndexedNamespace>();

		for (const nsName of sortedNsNames) {
			const nb = pb.namespacesByName.get(nsName)!;
			const sortedClsNames = [...nb.classesByName.keys()].sort((a, b) => a.localeCompare(b));
			const classes: IndexedClass[] = [];
			const classesByName = new Map<string, IndexedClass>();

			for (const clsName of sortedClsNames) {
				const cb = nb.classesByName.get(clsName)!;
				cb.methods.sort((a, b) => a.line - b.line);
				const indexedCls: IndexedClass = {
					aggregateIndex: clsCursor++,
					className: cb.className,
					classFqn: cb.classFqn,
					filePath: cb.filePath,
					classLine: cb.classLine,
					methods: cb.methods,
				};
				classes.push(indexedCls);
				classesByName.set(clsName, indexedCls);
			}

			const indexedNs: IndexedNamespace = {
				aggregateIndex: nsCursor++,
				namespace: nb.namespace,
				totalTests: nb.totalTests,
				classes,
				classesByName,
			};
			namespaces.push(indexedNs);
			namespacesByName.set(nsName, indexedNs);
		}

		const indexedProj: IndexedProject = {
			aggregateIndex: pIdx,
			key: pb.key,
			projectName: pb.projectName,
			projectPath: pb.projectPath,
			totalTests: pb.totalTests,
			namespaces,
			namespacesByName,
		};
		projects.push(indexedProj);
		projectsByKey.set(pb.key, indexedProj);
		if (!projectsByName.has(pb.projectName)) {
			projectsByName.set(pb.projectName, indexedProj);
		}
	}

	return {
		totalTests: allTests.length,
		projects,
		projectsByKey,
		projectsByName,
		namespaceCount: nsCursor,
		classCount: clsCursor,
	};
}

function buildAggregateCache(index: StructureIndex, testManager: CSharpTestManager): AggregateCache {
	const projAggs: OutcomeAggregate[] = new Array(index.projects.length);
	const nsAggs: OutcomeAggregate[] = new Array(index.namespaceCount);
	const clsAggs: OutcomeAggregate[] = new Array(index.classCount);

	for (const proj of index.projects) {
		let pPassed = 0;
		let pFailed = 0;
		let pSkipped = 0;
		let pRunning = 0;
		let pNotRun = 0;
		let pDuration = 0;

		for (const ns of proj.namespaces) {
			let nPassed = 0;
			let nFailed = 0;
			let nSkipped = 0;
			let nRunning = 0;
			let nNotRun = 0;
			let nDuration = 0;

			for (const cls of ns.classes) {
				let cPassed = 0;
				let cFailed = 0;
				let cSkipped = 0;
				let cRunning = 0;
				let cNotRun = 0;
				let cDuration = 0;

				for (const m of cls.methods) {
					const st = testManager.getTestState(m.fqn);
					if (!st || st.outcome === 'notRun') cNotRun++;
					else if (st.outcome === 'running') cRunning++;
					else if (st.outcome === 'failed') cFailed++;
					else if (st.outcome === 'passed') cPassed++;
					else cSkipped++;
					cDuration += st?.durationMs ?? 0;
				}

				clsAggs[cls.aggregateIndex] = createAggregate(cPassed, cFailed, cSkipped, cRunning, cNotRun, cDuration);
				nPassed += cPassed;
				nFailed += cFailed;
				nSkipped += cSkipped;
				nRunning += cRunning;
				nNotRun += cNotRun;
				nDuration += cDuration;
			}

			nsAggs[ns.aggregateIndex] = createAggregate(nPassed, nFailed, nSkipped, nRunning, nNotRun, nDuration);
			pPassed += nPassed;
			pFailed += nFailed;
			pSkipped += nSkipped;
			pRunning += nRunning;
			pNotRun += nNotRun;
			pDuration += nDuration;
		}

		projAggs[proj.aggregateIndex] = createAggregate(pPassed, pFailed, pSkipped, pRunning, pNotRun, pDuration);
	}

	return { projects: projAggs, namespaces: nsAggs, classes: clsAggs };
}

export class TestExplorerProvider implements TreeDataProvider<TestTreeNode> {
	private readonly runtime: HostRuntime;
	private readonly testManager: CSharpTestManager;
	private readonly emitter;
	private readonly refreshDebounceMs: number;
	private readonly subscription;
	private refreshTimer: ReturnType<typeof setTimeout> | null = null;
	private disposed = false;
	private cachedDiscoveryVersion = -1;
	private cachedStructure: StructureIndex | null = null;
	private cachedAggregateDiscoveryVersion = -1;
	private cachedAggregateStateVersion = -1;
	private cachedAggregates: AggregateCache | null = null;
	public indexBuildCount = 0;
	public readonly onDidChangeTreeData: Event<TestTreeNode | undefined | null | void>;

	constructor(runtime: HostRuntime, testManager: CSharpTestManager, refreshDebounceMs = DEFAULT_REFRESH_DEBOUNCE_MS) {
		this.runtime = runtime;
		this.testManager = testManager;
		this.refreshDebounceMs = refreshDebounceMs;
		this.emitter = runtime.createEventEmitter<TestTreeNode | undefined | null | void>();
		this.onDidChangeTreeData = this.emitter.event;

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

	public flushPendingRefresh(): void {
		if (this.disposed) return;
		if (this.refreshTimer) {
			clearTimeout(this.refreshTimer);
			this.refreshTimer = null;
		}
		this.emitter.fire(undefined);
	}

	public refresh(): void {
		this.testManager.discoverWorkspaceTests();
		this.flushPendingRefresh();
	}

	public async refreshAsync(signal?: AbortSignal): Promise<void> {
		await this.testManager.discoverWorkspaceTestsAsync(undefined, undefined, signal);
		this.flushPendingRefresh();
	}

	public dispose(): void {
		this.disposed = true;
		if (this.refreshTimer) {
			clearTimeout(this.refreshTimer);
			this.refreshTimer = null;
		}
		this.subscription?.dispose();
	}

	private getCachedIndex(): { structure: StructureIndex; aggregates: AggregateCache | null } {
		const discVer = this.testManager.discoveryVersion;
		const stateVer = this.testManager.stateVersion;

		if (!this.cachedStructure || this.cachedDiscoveryVersion !== discVer) {
			this.cachedStructure = buildStructureIndex(this.testManager.getDiscoveredTestsReadonly());
			this.cachedDiscoveryVersion = discVer;
			this.cachedAggregates = null;
			this.cachedAggregateDiscoveryVersion = -1;
			this.cachedAggregateStateVersion = -1;
			this.indexBuildCount++;
		}

		if (!this.testManager.hasRunStates) {
			return { structure: this.cachedStructure, aggregates: null };
		}

		if (
			!this.cachedAggregates
			|| this.cachedAggregateDiscoveryVersion !== discVer
			|| this.cachedAggregateStateVersion !== stateVer
		) {
			this.cachedAggregates = buildAggregateCache(this.cachedStructure, this.testManager);
			this.cachedAggregateDiscoveryVersion = discVer;
			this.cachedAggregateStateVersion = stateVer;
		}

		return { structure: this.cachedStructure, aggregates: this.cachedAggregates };
	}

	private findProject(index: StructureIndex, element: TestTreeNode): IndexedProject | undefined {
		if (!element.projectName) return undefined;
		if (element.projectPath !== undefined) {
			const byKey = index.projectsByKey.get(`${element.projectName}||${element.projectPath}`);
			if (byKey) return byKey;
		}
		return index.projectsByName.get(element.projectName);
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
		if (element?.kind === 'method' && element.fqn) {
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

		const { structure, aggregates } = this.getCachedIndex();

		if (!element) {
			if (structure.totalTests === 0) {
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

			const projectCollapsible: 'expanded' | 'collapsed' =
				structure.projects.length === 1 && structure.totalTests <= AUTO_EXPAND_MAX_TESTS
					? 'expanded'
					: 'collapsed';

			return structure.projects.map(proj => {
				const agg = aggregates ? aggregates.projects[proj.aggregateIndex] : notRunAggregate(proj.totalTests);
				return {
					id: `testproj:${proj.key}`,
					kind: 'project',
					label: proj.projectName,
					description: formatSummaryBadge(agg, proj.totalTests),
					tooltip: proj.projectPath || proj.projectName,
					collapsible: projectCollapsible,
					contextValue: 'csharpTestProjectNode',
					iconId: iconForOutcome(agg.summaryOutcome),
					projectName: proj.projectName,
					projectPath: proj.projectPath,
				};
			});
		}

		if (element.kind === 'project') {
			const proj = this.findProject(structure, element);
			if (!proj) return [];

			const nsCollapsible: 'expanded' | 'collapsed' =
				proj.namespaces.length === 1 && proj.totalTests <= AUTO_EXPAND_MAX_TESTS
					? 'expanded'
					: 'collapsed';

			return proj.namespaces.map(ns => {
				const agg = aggregates ? aggregates.namespaces[ns.aggregateIndex] : notRunAggregate(ns.totalTests);
				return {
					id: `testns:${proj.projectName}:${ns.namespace}`,
					kind: 'namespace',
					label: ns.namespace,
					description: formatSummaryBadge(agg, ns.totalTests),
					collapsible: nsCollapsible,
					contextValue: 'csharpTestNamespaceNode',
					iconId: agg.summaryOutcome === 'notRun' ? 'symbol-namespace' : iconForOutcome(agg.summaryOutcome),
					projectName: proj.projectName,
					projectPath: proj.projectPath,
					namespace: ns.namespace,
					fqn: ns.namespace === '(global)' ? undefined : ns.namespace,
				};
			});
		}

		if (element.kind === 'namespace') {
			const proj = this.findProject(structure, element);
			const ns = proj && element.namespace ? proj.namespacesByName.get(element.namespace) : undefined;
			if (!proj || !ns) return [];

			return ns.classes.map(cls => {
				const agg = aggregates ? aggregates.classes[cls.aggregateIndex] : notRunAggregate(cls.methods.length);
				return {
					id: `testcls:${proj.projectName}:${cls.classFqn}`,
					kind: 'class',
					label: cls.className,
					description: formatSummaryBadge(agg, cls.methods.length),
					tooltip: `${cls.filePath}:${cls.classLine}`,
					collapsible: 'collapsed',
					contextValue: 'csharpTestClassNode',
					iconId: agg.summaryOutcome === 'notRun' ? 'symbol-class' : iconForOutcome(agg.summaryOutcome),
					projectName: proj.projectName,
					projectPath: proj.projectPath,
					namespace: ns.namespace,
					className: cls.className,
					fqn: cls.classFqn,
					filePath: cls.filePath,
					line: cls.classLine,
				};
			});
		}

		if (element.kind === 'class') {
			const proj = this.findProject(structure, element);
			const ns = proj && element.namespace ? proj.namespacesByName.get(element.namespace) : undefined;
			const cls = ns && element.className ? ns.classesByName.get(element.className) : undefined;
			if (!cls) return [];

			return cls.methods.map(t => {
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

		return [];
	}
}

export function registerTestExplorerView(
	runtime: HostRuntime,
	testManager: CSharpTestManager
): { provider: TestExplorerProvider; registered: boolean } {
	const provider = new TestExplorerProvider(runtime, testManager);
	runtime.context.subscriptions.push({ dispose: () => provider.dispose() });
	const reg = runtime.safeRegisterTreeView('awacode.csharp.testExplorer', provider, true);
	return { provider, registered: reg.registered };
}
