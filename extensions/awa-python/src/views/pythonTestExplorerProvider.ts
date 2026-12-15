// Activity Bar Test Explorer (`awacode.python.testExplorer`, "Python 测试资源管理器"):
// Displays File -> Class (optional) -> Test Function/Method with parametrize badges,
// live pass/fail/unrun ThemeIcons, and click-to-jump navigation.

import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { Disposable, Event, EventEmitter, TreeDataProvider, TreeItem, TreeView } from '../host/vscodeTypes.ts';
import type {
	DiscoveredPythonTest,
	DiscoveredPythonTestClass,
	DiscoveredPythonTestFile,
	PythonTestManager,
	PythonTestOutcome,
} from '../testing/pythonTestDiscovery.ts';

export interface PyTestFileNode {
	kind: 'file';
	id: string;
	file: DiscoveredPythonTestFile;
}

export interface PyTestClassNode {
	kind: 'class';
	id: string;
	cls: DiscoveredPythonTestClass;
}

export interface PyTestFunctionNode {
	kind: 'test';
	id: string;
	test: DiscoveredPythonTest;
	outcome: PythonTestOutcome;
}

export interface PyTestEmptyNode {
	kind: 'empty';
	id: string;
	message: string;
}

export type PythonTestTreeNode = PyTestFileNode | PyTestClassNode | PyTestFunctionNode | PyTestEmptyNode;

export class PythonTestExplorerProvider implements TreeDataProvider<PythonTestTreeNode> {
	private readonly runtime: HostRuntime;
	private readonly testManager: PythonTestManager;
	private readonly emitter: EventEmitter<PythonTestTreeNode | undefined | null | void>;
	public readonly onDidChangeTreeData: Event<PythonTestTreeNode | undefined | null | void>;

	constructor(runtime: HostRuntime, testManager: PythonTestManager) {
		this.runtime = runtime;
		this.testManager = testManager;
		this.emitter = runtime.createEventEmitter<PythonTestTreeNode | undefined | null | void>();
		this.onDidChangeTreeData = this.emitter.event;

		const sub = this.testManager.onDidChangeTests(() => {
			this.emitter.fire(undefined);
		});
		runtime.context.subscriptions.push(sub);
	}

	public refresh(): void {
		this.testManager.discoverWorkspaceTests();
		this.emitter.fire(undefined);
	}

	public getTreeItem(element: PythonTestTreeNode): TreeItem {
		const collapsible = this.runtime.vscode.TreeItemCollapsibleState ?? { None: 0, Collapsed: 1, Expanded: 2 };

		if (element.kind === 'empty') {
			const item = this.runtime.createTreeItem(element.message, collapsible.None);
			item.id = element.id;
			item.contextValue = 'awaPythonTestEmpty';
			item.iconPath = this.runtime.createThemeIcon('beaker');
			return item;
		}

		if (element.kind === 'file') {
			const item = this.runtime.createTreeItem(element.file.relativePath, collapsible.Expanded);
			item.id = element.id;
			item.description = `${element.file.allTests.length} tests`;
			item.tooltip = element.file.filePath;
			item.contextValue = 'awaPythonTestFile';
			item.iconPath = this.runtime.createThemeIcon('file-code');
			return item;
		}

		if (element.kind === 'class') {
			const item = this.runtime.createTreeItem(element.cls.name, collapsible.Expanded);
			item.id = element.id;
			item.description = `${element.cls.framework} · ${element.cls.tests.length} tests`;
			item.tooltip = `${element.cls.relativePath}:${element.cls.line}`;
			item.contextValue = 'awaPythonTestClass';
			item.iconPath = this.runtime.createThemeIcon('symbol-class');
			item.command = {
				command: 'awacode.python.goToTest',
				title: 'Go to Test Class',
				arguments: [{ filePath: element.cls.filePath, line: element.cls.line }],
			};
			return item;
		}

		const t = element.test;
		const badges: string[] = [];
		if (t.isAsync) badges.push('async');
		if (t.isParametrized) badges.push(`parametrize(${t.parametrizeArgs.join(', ')})`);
		badges.push(`L${t.line}`);

		const item = this.runtime.createTreeItem(t.name, collapsible.None);
		item.id = element.id;
		item.description = badges.join(' · ');
		item.tooltip = `${t.nodeId}\nFramework: ${t.framework}\nLine: ${t.line}\nStatus: ${element.outcome}`;
		item.contextValue = 'awaPythonTestFunction';
		item.iconPath = this.pickOutcomeIcon(element.outcome);
		item.command = {
			command: 'awacode.python.goToTest',
			title: 'Go to Test',
			arguments: [t],
		};
		return item;
	}

	private pickOutcomeIcon(outcome: PythonTestOutcome) {
		if (outcome === 'passed') return this.runtime.createThemeIcon('pass', 'testing.iconPassed');
		if (outcome === 'failed') return this.runtime.createThemeIcon('error', 'testing.iconFailed');
		if (outcome === 'skipped') return this.runtime.createThemeIcon('debug-step-over', 'testing.iconSkipped');
		return this.runtime.createThemeIcon('beaker');
	}

	public getChildren(element?: PythonTestTreeNode): PythonTestTreeNode[] {
		const discovery = this.testManager.getDiscovery();

		if (!element) {
			if (discovery.files.length === 0) {
				return [
					{
						kind: 'empty',
						id: 'empty:python-tests',
						message: '未发现 Python 测试 (No pytest/unittest tests found)',
					},
				];
			}
			return discovery.files.map(file => ({
				kind: 'file',
				id: `pyfile:${file.filePath}`,
				file,
			}));
		}

		if (element.kind === 'file') {
			const nodes: PythonTestTreeNode[] = [];
			for (const cls of element.file.classes) {
				nodes.push({
					kind: 'class',
					id: `pycls:${cls.filePath}:${cls.name}`,
					cls,
				});
			}
			for (const t of element.file.topLevelTests) {
				nodes.push({
					kind: 'test',
					id: `pytest:${t.nodeId}`,
					test: t,
					outcome: this.testManager.getOutcome(t.nodeId),
				});
			}
			return nodes;
		}

		if (element.kind === 'class') {
			return element.cls.tests.map(t => ({
				kind: 'test',
				id: `pytest:${t.nodeId}`,
				test: t,
				outcome: this.testManager.getOutcome(t.nodeId),
			}));
		}

		return [];
	}
}

export function registerPythonTestExplorerView(
	runtime: HostRuntime,
	testManager: PythonTestManager
): { provider: PythonTestExplorerProvider; registered: boolean; view?: TreeView<PythonTestTreeNode>; disposable?: Disposable } {
	const provider = new PythonTestExplorerProvider(runtime, testManager);
	const reg = runtime.safeRegisterTreeView('awacode.python.testExplorer', provider, true);
	return { provider, ...reg };
}
