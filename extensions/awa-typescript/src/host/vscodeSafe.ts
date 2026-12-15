// Dual-host compatibility wrapper ensuring awacode.typescript runs cleanly in BOTH
// AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code without ever throwing
// "Unsupported MainThread RPC" errors for optional UI/TreeView/StatusBar/OutputChannel APIs.

import type {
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

export const CONFIG_SECTION = 'awacode.typescript';

export const TS_LANGUAGE_IDS = new Set([
	'typescript',
	'typescriptreact',
	'javascript',
	'javascriptreact',
]);

export type PackageManagerSetting = 'auto' | 'npm' | 'pnpm' | 'yarn' | 'bun';
export type TestRunnerSetting = 'auto' | 'vitest' | 'jest' | 'node';

export interface TypeScriptExtensionSettings {
	tsdk: string;
	packageManager: PackageManagerSetting;
	serverPath: string;
	serverTrace: 'off' | 'messages' | 'verbose';
	inlayHints: {
		parameterNames: 'none' | 'literals' | 'all';
		parameterTypes: boolean;
		variableTypes: boolean;
		functionLikeReturnTypes: boolean;
		propertyDeclarationTypes: boolean;
	};
	formatSemicolons: 'ignore' | 'insert' | 'remove';
	formatSingleQuote: boolean;
	importModuleSpecifier: 'shortest' | 'relative' | 'non-relative' | 'project-relative';
	testRunner: TestRunnerSetting;
	organizeImportsOnSave: boolean;
}

export interface HostCapabilities {
	outputChannel: boolean;
	statusBar: boolean;
	treeViews: boolean;
}

export interface HostRuntime {
	readonly vscode: VsCodeApi;
	readonly context: ExtensionContext;
	readonly logs: string[];
	readonly capabilities: HostCapabilities;
	log(message: string): void;
	showOutput(): boolean;
	notify(level: 'info' | 'warning' | 'error', message: string): Promise<void>;
	getSettings(): TypeScriptExtensionSettings;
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
	dispose(): void;
}

const MAX_LOG_ENTRIES = 600;
const STATE_CONFIG_PREFIX = 'awacode.typescript.override.';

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
	};

	let outputChannel: OutputChannel | undefined;
	try {
		if (typeof vscode.window?.createOutputChannel === 'function') {
			outputChannel = vscode.window.createOutputChannel('AwA TypeScript & JavaScript');
			capabilities.outputChannel = true;
		}
	} catch {
		outputChannel = undefined;
	}

	function log(message: string): void {
		const line = `[AwA TypeScript] ${message}`;
		logs.push(line);
		if (logs.length > MAX_LOG_ENTRIES) {
			logs.shift();
		}
		if (outputChannel) {
			try {
				outputChannel.appendLine(line);
			} catch {
				// Swallow optional UI transport failures cleanly.
			}
		}
	}

	function showOutput(): boolean {
		if (!outputChannel) {
			return false;
		}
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
			// Minimal hosts may not implement MainThreadMessageService; log buffer retains output.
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
			// Fallback to default.
		}
		return defaultValue;
	}

	function getSettings(): TypeScriptExtensionSettings {
		const rawPm = readConfigOrState<string>('packageManager', 'auto', 'workspace');
		const packageManager: PackageManagerSetting = (
			rawPm === 'npm' || rawPm === 'pnpm' || rawPm === 'yarn' || rawPm === 'bun'
		) ? rawPm : 'auto';

		const rawTrace = readConfigOrState<string>('server.trace', 'off', 'workspace');
		const serverTrace = (rawTrace === 'messages' || rawTrace === 'verbose') ? rawTrace : 'off';

		const rawParamNames = readConfigOrState<string>('inlayHints.parameterNames.enabled', 'literals', 'workspace');
		const parameterNames = (rawParamNames === 'none' || rawParamNames === 'all') ? rawParamNames : 'literals';

		const rawSemicolons = readConfigOrState<string>('format.semicolons', 'insert', 'workspace');
		const formatSemicolons = (rawSemicolons === 'ignore' || rawSemicolons === 'remove') ? rawSemicolons : 'insert';

		const rawImportSpec = readConfigOrState<string>('preferences.importModuleSpecifier', 'shortest', 'workspace');
		const importModuleSpecifier = (
			rawImportSpec === 'relative' || rawImportSpec === 'non-relative' || rawImportSpec === 'project-relative'
		) ? rawImportSpec : 'shortest';

		const rawRunner = readConfigOrState<string>('testRunner', 'auto', 'workspace');
		const testRunner: TestRunnerSetting = (
			rawRunner === 'vitest' || rawRunner === 'jest' || rawRunner === 'node'
		) ? rawRunner : 'auto';

		return {
			tsdk: readConfigOrState<string>('tsdk', '', 'workspace'),
			packageManager,
			serverPath: readConfigOrState<string>('server.path', '', 'global'),
			serverTrace,
			inlayHints: {
				parameterNames,
				parameterTypes: Boolean(readConfigOrState<boolean>('inlayHints.parameterTypes.enabled', true, 'workspace')),
				variableTypes: Boolean(readConfigOrState<boolean>('inlayHints.variableTypes.enabled', true, 'workspace')),
				functionLikeReturnTypes: Boolean(readConfigOrState<boolean>('inlayHints.functionLikeReturnTypes.enabled', true, 'workspace')),
				propertyDeclarationTypes: Boolean(readConfigOrState<boolean>('inlayHints.propertyDeclarationTypes.enabled', false, 'workspace')),
			},
			formatSemicolons,
			formatSingleQuote: Boolean(readConfigOrState<boolean>('format.singleQuote', true, 'workspace')),
			importModuleSpecifier,
			testRunner,
			organizeImportsOnSave: Boolean(readConfigOrState<boolean>('organizeImportsOnSave', false, 'workspace')),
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

		const firstTs = (vscode.workspace?.textDocuments ?? []).find(d => TS_LANGUAGE_IDS.has(d.languageId));
		if (firstTs) {
			return { document: firstTs };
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
			// Fall back to pure JS emitter.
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
			// Fall back to plain object.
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
			// Try registerTreeDataProvider fallback.
		}
		try {
			if (typeof vscode.window?.registerTreeDataProvider === 'function') {
				const disp = vscode.window.registerTreeDataProvider(viewId, provider);
				capabilities.treeViews = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not implement MainThreadTreeViews; provider remains callable via public API.
		}
		return { registered: false };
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
		dispose,
	};
}
