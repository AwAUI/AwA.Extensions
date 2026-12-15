// Explorer TreeView (`awacode.python.environments`, "Python 环境与依赖"):
// Displays discovered Python interpreters/virtual environments (with active marker + click-to-select)
// and project dependencies parsed from pyproject.toml & requirements*.txt.

import { basename } from 'node:path';
import type {
	PythonDependencyInfo,
	PythonInterpreterInfo,
	PythonWorkspaceModel,
	PythonWorkspaceSnapshot,
} from '../env/pythonEnvironmentDetector.ts';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { Disposable, Event, EventEmitter, TreeDataProvider, TreeItem, TreeView } from '../host/vscodeTypes.ts';

export interface EnvGroupNode {
	kind: 'group';
	id: string;
	groupKind: 'interpreters' | 'dependencies';
	label: string;
	count: number;
}

export interface InterpreterNode {
	kind: 'interpreter';
	id: string;
	interpreter: PythonInterpreterInfo;
	isActive: boolean;
}

export interface DependencyNode {
	kind: 'dependency';
	id: string;
	dependency: PythonDependencyInfo;
}

export interface EnvEmptyNode {
	kind: 'empty';
	id: string;
	message: string;
}

export type PythonEnvTreeNode = EnvGroupNode | InterpreterNode | DependencyNode | EnvEmptyNode;

export class PythonEnvironmentsTreeProvider implements TreeDataProvider<PythonEnvTreeNode> {
	private readonly runtime: HostRuntime;
	private readonly workspaceModel: PythonWorkspaceModel;
	private readonly emitter: EventEmitter<PythonEnvTreeNode | undefined | null | void>;
	public readonly onDidChangeTreeData: Event<PythonEnvTreeNode | undefined | null | void>;

	constructor(runtime: HostRuntime, workspaceModel: PythonWorkspaceModel) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.emitter = runtime.createEventEmitter<PythonEnvTreeNode | undefined | null | void>();
		this.onDidChangeTreeData = this.emitter.event;
	}

	public refresh(): PythonWorkspaceSnapshot {
		const settings = this.runtime.getSettings();
		const snap = this.workspaceModel.scan(this.runtime.getWorkspaceRoots(), {
			workspaceState: this.runtime.context.workspaceState,
			defaultInterpreterPath: settings.defaultInterpreterPath,
		});
		this.emitter.fire(undefined);
		return snap;
	}

	public getTreeItem(element: PythonEnvTreeNode): TreeItem {
		const collapsible = this.runtime.vscode.TreeItemCollapsibleState ?? { None: 0, Collapsed: 1, Expanded: 2 };

		if (element.kind === 'group') {
			const item = this.runtime.createTreeItem(element.label, collapsible.Expanded);
			item.id = element.id;
			item.description = `${element.count}`;
			item.contextValue = element.groupKind === 'interpreters' ? 'awaPythonInterpretersGroup' : 'awaPythonDependenciesGroup';
			item.iconPath = this.runtime.createThemeIcon(element.groupKind === 'interpreters' ? 'vm' : 'library');
			return item;
		}

		if (element.kind === 'interpreter') {
			const label = element.isActive ? `★ ${element.interpreter.displayLabel}` : element.interpreter.displayLabel;
			const item = this.runtime.createTreeItem(label, collapsible.None);
			item.id = element.id;
			item.description = `${element.interpreter.kind} · ${element.interpreter.path}`;
			item.tooltip = `${element.interpreter.displayLabel}\nKind: ${element.interpreter.kind}\nPath: ${element.interpreter.path}${element.isActive ? '\n(Active Interpreter)' : ''}`;
			item.contextValue = 'awaPythonInterpreter';
			item.iconPath = this.runtime.createThemeIcon(element.isActive ? 'check' : 'terminal-python');
			item.command = {
				command: 'awacode.python.selectInterpreter',
				title: 'Select Interpreter',
				arguments: [element.interpreter.path],
			};
			return item;
		}

		if (element.kind === 'dependency') {
			const extrasStr = element.dependency.extras.length > 0 ? `[${element.dependency.extras.join(',')}]` : '';
			const item = this.runtime.createTreeItem(`${element.dependency.name}${extrasStr}`, collapsible.None);
			item.id = element.id;
			item.description = `${element.dependency.specifier || '*'} · ${element.dependency.group}`;
			item.tooltip = `${element.dependency.name}${extrasStr} ${element.dependency.specifier}\nGroup: ${element.dependency.group}\nSource: ${basename(element.dependency.sourceFile)}`;
			item.contextValue = 'awaPythonDependency';
			item.iconPath = this.runtime.createThemeIcon('package');
			return item;
		}

		const item = this.runtime.createTreeItem(element.message, collapsible.None);
		item.id = element.id;
		item.contextValue = 'awaPythonEmpty';
		item.iconPath = this.runtime.createThemeIcon('info');
		return item;
	}

	public getChildren(element?: PythonEnvTreeNode): PythonEnvTreeNode[] {
		const snap = this.workspaceModel.getSnapshot() ?? this.refresh();

		if (!element) {
			return [
				{
					kind: 'group',
					id: 'group:interpreters',
					groupKind: 'interpreters',
					label: '解释器与虚拟环境 (Interpreters)',
					count: snap.interpreters.length,
				},
				{
					kind: 'group',
					id: 'group:dependencies',
					groupKind: 'dependencies',
					label: '项目依赖 (Dependencies)',
					count: snap.dependencies.length,
				},
			];
		}

		if (element.kind === 'group' && element.groupKind === 'interpreters') {
			if (snap.interpreters.length === 0) {
				return [{ kind: 'empty', id: 'empty:interpreters', message: '未检测到 Python 解释器' }];
			}
			const activePath = snap.activeInterpreter?.path ?? '';
			return snap.interpreters.map(interp => ({
				kind: 'interpreter',
				id: `interp:${interp.id}`,
				interpreter: interp,
				isActive: interp.path === activePath,
			}));
		}

		if (element.kind === 'group' && element.groupKind === 'dependencies') {
			if (snap.dependencies.length === 0) {
				return [{ kind: 'empty', id: 'empty:dependencies', message: '无 pyproject.toml 或 requirements.txt 依赖' }];
			}
			return snap.dependencies.map((dep, idx) => ({
				kind: 'dependency',
				id: `dep:${dep.group}:${dep.name}:${idx}`,
				dependency: dep,
			}));
		}

		return [];
	}
}

export function registerPythonEnvironmentsView(
	runtime: HostRuntime,
	workspaceModel: PythonWorkspaceModel
): { provider: PythonEnvironmentsTreeProvider; registered: boolean; view?: TreeView<PythonEnvTreeNode>; disposable?: Disposable } {
	const provider = new PythonEnvironmentsTreeProvider(runtime, workspaceModel);
	const reg = runtime.safeRegisterTreeView('awacode.python.environments', provider, true);
	return { provider, ...reg };
}
