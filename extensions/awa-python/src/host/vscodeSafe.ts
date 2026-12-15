// Dual-host compatibility wrapper ensuring awacode.python works cleanly in BOTH
// AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code without ever throwing
// "Unsupported MainThread RPC" errors for optional UI/TreeView/StatusBar/Debug/OutputChannel APIs.

import type {
	DebugConfiguration,
	DebugConfigurationProvider,
	Disposable,
	EventEmitter,
	ExtensionContext,
	OutputChannel,
	StatusBarItem,
	TextDocument,
	TextEditor,
	ThemeColor,
	ThemeIcon,
	TreeDataProvider,
	TreeItem,
	TreeView,
	VsCodeApi,
} from './vscodeTypes.ts';

export const CONFIG_SECTION = 'awacode.python';

export interface PythonExtensionSettings {
	defaultInterpreterPath: string;
	typeCheckingMode: 'off' | 'basic' | 'standard' | 'strict';
	autoImportCompletions: boolean;
	diagnosticMode: 'openFilesOnly' | 'workspace';
	pytestEnabled: boolean;
	unittestEnabled: boolean;
	pytestArgs: string[];
	testingCwd: string;
	formattingProvider: 'ruff' | 'black' | 'autopep8' | 'none';
	inlayHints: {
		variableTypes: boolean;
		functionReturnTypes: boolean;
		callArgumentNames: 'off' | 'partial' | 'all';
		pytestParameters: boolean;
	};
	serverPath: string;
}

export interface HostCapabilities {
	outputChannel: boolean;
	statusBar: boolean;
	treeViews: boolean;
	debugProvider: boolean;
}

export interface HostRuntime {
	readonly vscode: VsCodeApi;
	readonly context: ExtensionContext;
	readonly logs: string[];
	readonly capabilities: HostCapabilities;
	log(message: string): void;
	showOutput(): boolean;
	notify(level: 'info' | 'warning' | 'error', message: string): Promise<void>;
	getSettings(): PythonExtensionSettings;
	updateSetting(key: string, value: unknown, scope?: 'workspace' | 'global'): Promise<{ persistedViaConfig: boolean; persistedViaState: boolean }>;
	getWorkspaceRoots(): string[];
	getActiveDocument(targetUri?: string): Promise<{ document: TextDocument; editor?: TextEditor } | undefined>;
	applyFullDocumentEdit(document: TextDocument, newText: string): Promise<boolean>;
	openAndShowFile(filePath: string, line?: number): Promise<{ opened: boolean; shown: boolean; uri?: string }>;
	createEventEmitter<T>(): EventEmitter<T>;
	createTreeItem(label: string, collapsibleState?: number): TreeItem;
	createThemeIcon(id: string, colorId?: string): ThemeIcon;
	createThemeColor(id: string): ThemeColor | undefined;
	safeCreateStatusBarItem(alignment?: number, priority?: number): StatusBarItem | undefined;
	safeRegisterTreeView<T>(viewId: string, provider: TreeDataProvider<T>, showCollapseAll?: boolean): { registered: boolean; view?: TreeView<T>; disposable?: Disposable };
	safeRegisterDebugConfigurationProvider(debugType: string, provider: DebugConfigurationProvider): { registered: boolean; disposable?: Disposable };
	safeStartDebugging(config: DebugConfiguration): Promise<boolean>;
	dispose(): void;
}

const MAX_LOG_ENTRIES = 600;
const STATE_CONFIG_PREFIX = 'awacode.python.override.';

export function createSimpleEventEmitter<T>(): EventEmitter<T> {
	const listeners = new Set<(e: T) => unknown>();
	return {
		event(listener: (e: T) => unknown, thisArgs?: unknown): Disposable {
			const bound = thisArgs !== undefined ? listener.bind(thisArgs) : listener;
			listeners.add(bound);
			return {
				dispose() {
					listeners.delete(bound);
				},
			};
		},
		fire(data: T): void {
			for (const listener of [...listeners]) {
				try {
					listener(data);
				} catch {
					// Keep notifying remaining listeners.
				}
			}
		},
		dispose(): void {
			listeners.clear();
		},
	};
}

export function createHostRuntime(vscode: VsCodeApi, context: ExtensionContext): HostRuntime {
	const logs: string[] = [];
	const ownedDisposables: Disposable[] = [];
	const capabilities: HostCapabilities = {
		outputChannel: false,
		statusBar: false,
		treeViews: false,
		debugProvider: false,
	};

	let outputChannel: OutputChannel | undefined;
	try {
		if (typeof vscode.window?.createOutputChannel === 'function') {
			outputChannel = vscode.window.createOutputChannel('AwA Python & Pytest');
			capabilities.outputChannel = true;
		}
	} catch {
		outputChannel = undefined;
	}

	function log(message: string): void {
		const line = `[AwA Python] ${message}`;
		logs.push(line);
		if (logs.length > MAX_LOG_ENTRIES) {
			logs.shift();
		}
		if (outputChannel) {
			try {
				outputChannel.appendLine(line);
			} catch {
				// Swallow optional UI transport failures.
			}
		}
	}

	function showOutput(): boolean {
		if (!outputChannel) return false;
		try {
			outputChannel.show(true);
			return true;
		} catch {
			return false;
		}
	}

	async function notify(level: 'info' | 'warning' | 'error', message: string): Promise<void> {
		log(`[${level.toUpperCase()}] ${message}`);
		try {
			if (level === 'error' && typeof vscode.window?.showErrorMessage === 'function') {
				await vscode.window.showErrorMessage(message);
			} else if (level === 'warning' && typeof vscode.window?.showWarningMessage === 'function') {
				await vscode.window.showWarningMessage(message);
			} else if (typeof vscode.window?.showInformationMessage === 'function') {
				await vscode.window.showInformationMessage(message);
			}
		} catch {
			// Minimal hosts may not implement MainThreadMessageService.
		}
	}

	function readConfigOrState<T>(key: string, defaultValue: T, scope: 'workspace' | 'global' = 'workspace'): T {
		const stateStore = scope === 'global' ? context.globalState : context.workspaceState;
		const overrideVal = stateStore?.get<T>(`${STATE_CONFIG_PREFIX}${key}`);
		if (overrideVal !== undefined) {
			return overrideVal;
		}
		try {
			const cfg = vscode.workspace?.getConfiguration?.(CONFIG_SECTION);
			const val = cfg?.get<T>(key);
			if (val !== undefined) {
				return val;
			}
		} catch {
			// Fallback.
		}
		return defaultValue;
	}

	function getSettings(): PythonExtensionSettings {
		const rawCheck = readConfigOrState<string>('analysis.typeCheckingMode', 'basic', 'workspace');
		const typeCheckingMode = (rawCheck === 'off' || rawCheck === 'standard' || rawCheck === 'strict') ? rawCheck : 'basic';

		const rawDiag = readConfigOrState<string>('analysis.diagnosticMode', 'openFilesOnly', 'workspace');
		const diagnosticMode = rawDiag === 'workspace' ? 'workspace' : 'openFilesOnly';

		const rawFmt = readConfigOrState<string>('formatting.provider', 'ruff', 'workspace');
		const formattingProvider = (rawFmt === 'black' || rawFmt === 'autopep8' || rawFmt === 'none') ? rawFmt : 'ruff';

		const rawCallArgs = readConfigOrState<string>('inlayHints.callArgumentNames', 'partial', 'workspace');
		const callArgumentNames = (rawCallArgs === 'off' || rawCallArgs === 'all') ? rawCallArgs : 'partial';

		const rawPytestArgs = readConfigOrState<unknown>('testing.pytestArgs', [], 'workspace');
		const pytestArgs = Array.isArray(rawPytestArgs)
			? rawPytestArgs.filter((a): a is string => typeof a === 'string')
			: [];

		return {
			defaultInterpreterPath: readConfigOrState<string>('defaultInterpreterPath', 'python3', 'workspace'),
			typeCheckingMode,
			autoImportCompletions: Boolean(readConfigOrState<boolean>('analysis.autoImportCompletions', true, 'workspace')),
			diagnosticMode,
			pytestEnabled: Boolean(readConfigOrState<boolean>('testing.pytestEnabled', true, 'workspace')),
			unittestEnabled: Boolean(readConfigOrState<boolean>('testing.unittestEnabled', false, 'workspace')),
			pytestArgs,
			testingCwd: readConfigOrState<string>('testing.cwd', '', 'workspace'),
			formattingProvider,
			inlayHints: {
				variableTypes: Boolean(readConfigOrState<boolean>('inlayHints.variableTypes', true, 'workspace')),
				functionReturnTypes: Boolean(readConfigOrState<boolean>('inlayHints.functionReturnTypes', true, 'workspace')),
				callArgumentNames,
				pytestParameters: Boolean(readConfigOrState<boolean>('inlayHints.pytestParameters', true, 'workspace')),
			},
			serverPath: readConfigOrState<string>('server.path', '', 'global'),
		};
	}

	async function updateSetting(
		key: string,
		value: unknown,
		scope: 'workspace' | 'global' = 'workspace'
	): Promise<{ persistedViaConfig: boolean; persistedViaState: boolean }> {
		let persistedViaConfig = false;
		let persistedViaState = false;

		const stateStore = scope === 'global' ? context.globalState : context.workspaceState;
		try {
			await stateStore?.update(`${STATE_CONFIG_PREFIX}${key}`, value);
			persistedViaState = true;
		} catch {
			persistedViaState = false;
		}

		try {
			const cfg = vscode.workspace?.getConfiguration?.(CONFIG_SECTION);
			if (typeof cfg?.update === 'function') {
				const target = scope === 'global'
					? (vscode.ConfigurationTarget?.Global ?? 1)
					: (vscode.ConfigurationTarget?.Workspace ?? 2);
				await cfg.update(key, value, target);
				persistedViaConfig = true;
			}
		} catch {
			persistedViaConfig = false;
		}

		return { persistedViaConfig, persistedViaState };
	}

	function getWorkspaceRoots(): string[] {
		const folders = vscode.workspace?.workspaceFolders ?? [];
		const roots: string[] = [];
		for (const f of folders) {
			const fsPath = f?.uri?.fsPath || f?.uri?.path;
			if (fsPath && !roots.includes(fsPath)) {
				roots.push(fsPath);
			}
		}
		return roots;
	}

	async function getActiveDocument(targetUri?: string): Promise<{ document: TextDocument; editor?: TextEditor } | undefined> {
		if (targetUri) {
			const openDocs = vscode.workspace?.textDocuments ?? [];
			const found = openDocs.find(
				d => d.uri.toString() === targetUri || d.fileName === targetUri || d.uri.fsPath === targetUri
			);
			if (found) {
				const editor = vscode.window?.activeTextEditor?.document.uri.toString() === found.uri.toString()
					? vscode.window.activeTextEditor
					: undefined;
				return { document: found, editor };
			}
			try {
				const uri = targetUri.includes('://') ? vscode.Uri.parse(targetUri) : vscode.Uri.file(targetUri);
				const doc = await vscode.workspace.openTextDocument(uri);
				return { document: doc };
			} catch {
				return undefined;
			}
		}

		const activeEditor = vscode.window?.activeTextEditor;
		if (activeEditor?.document) {
			return { document: activeEditor.document, editor: activeEditor };
		}

		const firstPy = (vscode.workspace?.textDocuments ?? []).find(d => d.languageId === 'python');
		if (firstPy) {
			return { document: firstPy };
		}
		return undefined;
	}

	async function applyFullDocumentEdit(document: TextDocument, newText: string): Promise<boolean> {
		if (document.getText() === newText) {
			return true;
		}
		const lastLineIdx = Math.max(0, document.lineCount - 1);
		const lastLine = document.lineAt(lastLineIdx);
		const fullRange = new vscode.Range(new vscode.Position(0, 0), new vscode.Position(lastLineIdx, lastLine.text.length));
		const edit = new vscode.WorkspaceEdit();
		edit.replace(document.uri, fullRange, newText);
		return await vscode.workspace.applyEdit(edit);
	}

	async function openAndShowFile(filePath: string, line?: number): Promise<{ opened: boolean; shown: boolean; uri?: string }> {
		try {
			const uri = vscode.Uri.file(filePath);
			const doc = await vscode.workspace.openTextDocument(uri);
			let shown = false;
			try {
				const showOptions: Record<string, unknown> = {};
				if (typeof line === 'number' && line >= 1) {
					const zeroLine = Math.max(0, line - 1);
					const pos = new vscode.Position(zeroLine, 0);
					showOptions.selection = new vscode.Range(pos, pos);
				}
				await vscode.window.showTextDocument(doc, showOptions);
				shown = true;
			} catch {
				shown = false;
			}
			return { opened: true, shown, uri: uri.toString() };
		} catch {
			return { opened: false, shown: false };
		}
	}

	function createEventEmitter<T>(): EventEmitter<T> {
		try {
			if (typeof vscode.EventEmitter === 'function') {
				const emitter = new vscode.EventEmitter<T>();
				ownedDisposables.push(emitter);
				return emitter;
			}
		} catch {
			// Fallback.
		}
		const fallback = createSimpleEventEmitter<T>();
		ownedDisposables.push(fallback);
		return fallback;
	}

	function createTreeItem(label: string, collapsibleState = 0): TreeItem {
		try {
			if (typeof vscode.TreeItem === 'function') {
				return new vscode.TreeItem(label, collapsibleState);
			}
		} catch {
			// Fallback.
		}
		return { label, collapsibleState };
	}

	function createThemeColor(id: string): ThemeColor | undefined {
		try {
			if (typeof vscode.ThemeColor === 'function') {
				return new vscode.ThemeColor(id);
			}
		} catch {
			// Fallback.
		}
		return { id };
	}

	function createThemeIcon(id: string, colorId?: string): ThemeIcon {
		const color = colorId ? createThemeColor(colorId) : undefined;
		try {
			if (typeof vscode.ThemeIcon === 'function') {
				return new vscode.ThemeIcon(id, color);
			}
		} catch {
			// Fallback.
		}
		return color ? { id, color } : { id };
	}

	function safeCreateStatusBarItem(alignment?: number, priority?: number): StatusBarItem | undefined {
		try {
			if (typeof vscode.window?.createStatusBarItem === 'function') {
				const item = vscode.window.createStatusBarItem(alignment ?? (vscode.StatusBarAlignment?.Left ?? 1), priority);
				capabilities.statusBar = true;
				ownedDisposables.push(item);
				return item;
			}
		} catch {
			// Gracefully skip on minimal hosts.
		}
		return undefined;
	}

	function safeRegisterTreeView<T>(
		viewId: string,
		provider: TreeDataProvider<T>,
		showCollapseAll = true
	): { registered: boolean; view?: TreeView<T>; disposable?: Disposable } {
		try {
			if (typeof vscode.window?.createTreeView === 'function') {
				const view = vscode.window.createTreeView(viewId, { treeDataProvider: provider, showCollapseAll });
				capabilities.treeViews = true;
				ownedDisposables.push(view);
				return { registered: true, view, disposable: view };
			}
		} catch {
			// Try fallback below.
		}
		try {
			if (typeof vscode.window?.registerTreeDataProvider === 'function') {
				const disp = vscode.window.registerTreeDataProvider(viewId, provider);
				capabilities.treeViews = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not support TreeViews yet.
		}
		return { registered: false };
	}

	function safeRegisterDebugConfigurationProvider(
		debugType: string,
		provider: DebugConfigurationProvider
	): { registered: boolean; disposable?: Disposable } {
		try {
			if (typeof vscode.debug?.registerDebugConfigurationProvider === 'function') {
				const disp = vscode.debug.registerDebugConfigurationProvider(debugType, provider);
				capabilities.debugProvider = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not support debug provider registration yet.
		}
		return { registered: false };
	}

	async function safeStartDebugging(config: DebugConfiguration): Promise<boolean> {
		try {
			if (typeof vscode.debug?.startDebugging === 'function') {
				const folder = vscode.workspace.workspaceFolders?.[0];
				return Boolean(await vscode.debug.startDebugging(folder, config));
			}
		} catch {
			// Host does not support MainThreadDebugService.$startDebugging.
		}
		return false;
	}

	function dispose(): void {
		for (const d of ownedDisposables) {
			try {
				d.dispose();
			} catch {
				// Ignore cleanup errors.
			}
		}
		ownedDisposables.length = 0;
		try {
			outputChannel?.dispose();
		} catch {
			// Ignore.
		}
	}

	return {
		vscode,
		context,
		logs,
		capabilities,
		log,
		showOutput,
		notify,
		getSettings,
		updateSetting,
		getWorkspaceRoots,
		getActiveDocument,
		applyFullDocumentEdit,
		openAndShowFile,
		createEventEmitter,
		createTreeItem,
		createThemeIcon,
		createThemeColor,
		safeCreateStatusBarItem,
		safeRegisterTreeView,
		safeRegisterDebugConfigurationProvider,
		safeStartDebugging,
		dispose,
	};
}
