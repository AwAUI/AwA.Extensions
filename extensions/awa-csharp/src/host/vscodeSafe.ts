// Cross-host compatibility wrapper ensuring every v0.2.0 C# Dev Kit feature works seamlessly in BOTH
// AwA.Code (MIT Code OSS 1.150.0 Bridge) and original Visual Studio Code without ever throwing
// "Unsupported MainThread RPC" errors for optional UI/TreeView/StatusBar/CodeLens/Debug APIs.

import type {
	CodeLens,
	CodeLensProvider,
	Command,
	DebugConfiguration,
	DebugConfigurationProvider,
	Disposable,
	DocumentSelector,
	EventEmitter,
	ExtensionContext,
	OutputChannel,
	Range,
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

export const CONFIG_SECTION = 'awacode.csharp';

export interface ExtensionSettings {
	serverBackend: 'auto' | 'roslyn' | 'csharp-ls' | 'custom';
	serverPath: string;
	serverTrace: 'off' | 'messages' | 'verbose';
	defaultSolution: string;
	startupProject: string;
	buildConfiguration: 'Debug' | 'Release';
	targetFramework: string;
	useFileScopedNamespaces: boolean;
	sortSystemUsingsFirst: boolean;
	removeUnusedUsingsOnOrganize: boolean;
	insertXmlDocHeaders: boolean;
	generateNullChecksInConstructors: boolean;
	enableCodeLensReferences: boolean;
	enableTestCodeLens: boolean;
	enableInlayHintsForParameters: boolean;
	enableInlayHintsForTypes: boolean;
	inlayHints: {
		enableInlayHintsForParameters: boolean;
		enableInlayHintsForLiteralParameters: boolean;
		enableInlayHintsForObjectCreationParameters: boolean;
		enableInlayHintsForTypes: boolean;
		enableInlayHintsForImplicitVariableTypes: boolean;
		enableInlayHintsForLambdaParameterTypes: boolean;
	};
	enableRoslynAnalyzers: boolean;
	formatOnSave: boolean;
	dotnetPath: string;
	netcoredbgPath: string;
	nugetSearchUrl: string;
	nugetFlatContainerUrl: string;
}

export interface HostCapabilities {
	outputChannel: boolean;
	statusBar: boolean;
	treeViews: boolean;
	codeLens: boolean;
	debugProvider: boolean;
}

export interface HostRuntime {
	readonly vscode: VsCodeApi;
	readonly context: ExtensionContext;
	readonly logs: string[];
	readonly capabilities: HostCapabilities;
	log(message: string): void;
	notify(level: 'info' | 'warning' | 'error', message: string): Promise<void>;
	getSettings(): ExtensionSettings;
	updateSetting(key: string, value: unknown, scope?: 'workspace' | 'global'): Promise<{ persistedViaConfig: boolean; persistedViaState: boolean }>;
	getWorkspaceRoots(): string[];
	getActiveDocument(targetUri?: string): Promise<{ document: TextDocument; editor?: TextEditor } | undefined>;
	applyFullDocumentEdit(document: TextDocument, newText: string): Promise<boolean>;
	openAndShowFile(filePath: string, line?: number): Promise<{ opened: boolean; shown: boolean; uri?: string }>;
	createEventEmitter<T>(): EventEmitter<T>;
	createTreeItem(label: string, collapsibleState?: number): TreeItem;
	createThemeIcon(id: string, colorId?: string): ThemeIcon;
	createThemeColor(id: string): ThemeColor | undefined;
	createCodeLens(range: Range, command?: Command): CodeLens;
	safeCreateStatusBarItem(alignment?: number, priority?: number): StatusBarItem | undefined;
	safeRegisterTreeView<T>(viewId: string, provider: TreeDataProvider<T>, showCollapseAll?: boolean): { registered: boolean; view?: TreeView<T>; disposable?: Disposable };
	safeRegisterCodeLensProvider(selector: DocumentSelector | DocumentSelector[], provider: CodeLensProvider): { registered: boolean; disposable?: Disposable };
	safeRegisterDebugConfigurationProvider(debugType: string, provider: DebugConfigurationProvider): { registered: boolean; disposable?: Disposable };
	safeStartDebugging(config: DebugConfiguration): Promise<boolean>;
	dispose(): void;
}

const MAX_LOG_ENTRIES = 600;
const STATE_CONFIG_PREFIX = 'awacode.csharp.override.';

// Zero-dep fallback EventEmitter when running in hosts without vscode.EventEmitter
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
					// Keep firing remaining listeners.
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
		codeLens: false,
		debugProvider: false,
	};

	let outputChannel: OutputChannel | undefined;
	try {
		if (typeof vscode.window?.createOutputChannel === 'function') {
			outputChannel = vscode.window.createOutputChannel('AwA C# (.NET & Roslyn)');
			capabilities.outputChannel = true;
		}
	} catch {
		outputChannel = undefined;
	}

	function log(message: string): void {
		const line = `[AwA C#] ${message}`;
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
			// AwA.Code bridge may not implement MainThreadMessageService; log buffer preserves output.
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

	function getSettings(): ExtensionSettings {
		const rawBackend = readConfigOrState<string>('server.backend', 'auto', 'workspace');
		const serverBackend = (rawBackend === 'roslyn' || rawBackend === 'csharp-ls' || rawBackend === 'custom')
			? rawBackend
			: 'auto';
		const rawTrace = readConfigOrState<string>('server.trace', 'off', 'workspace');
		const serverTrace = (rawTrace === 'messages' || rawTrace === 'verbose') ? rawTrace : 'off';
		const rawBuildConfig = readConfigOrState<string>('buildConfiguration', 'Debug', 'workspace');
		const buildConfiguration = rawBuildConfig === 'Release' ? 'Release' : 'Debug';

		return {
			serverBackend,
			serverPath: readConfigOrState<string>('server.path', '', 'global'),
			serverTrace,
			defaultSolution: readConfigOrState<string>('defaultSolution', '', 'workspace'),
			startupProject: readConfigOrState<string>('startupProject', '', 'workspace'),
			buildConfiguration,
			targetFramework: readConfigOrState<string>('targetFramework', '', 'workspace'),
			useFileScopedNamespaces: Boolean(readConfigOrState<boolean>('useFileScopedNamespaces', true, 'workspace')),
			sortSystemUsingsFirst: Boolean(readConfigOrState<boolean>('sortSystemUsingsFirst', true, 'workspace')),
			removeUnusedUsingsOnOrganize: Boolean(readConfigOrState<boolean>('removeUnusedUsingsOnOrganize', true, 'workspace')),
			insertXmlDocHeaders: Boolean(readConfigOrState<boolean>('insertXmlDocHeaders', true, 'workspace')),
			generateNullChecksInConstructors: Boolean(readConfigOrState<boolean>('generateNullChecksInConstructors', true, 'workspace')),
			enableCodeLensReferences: Boolean(readConfigOrState<boolean>('enableCodeLensReferences', true, 'workspace')),
			enableTestCodeLens: Boolean(readConfigOrState<boolean>('testing.enableCodeLens', true, 'workspace')),
			enableInlayHintsForParameters: Boolean(readConfigOrState<boolean>('enableInlayHintsForParameters', true, 'workspace')),
			enableInlayHintsForTypes: Boolean(readConfigOrState<boolean>('enableInlayHintsForTypes', true, 'workspace')),
			inlayHints: {
				enableInlayHintsForParameters: Boolean(readConfigOrState<boolean>('inlayHints.enableInlayHintsForParameters', true, 'workspace')),
				enableInlayHintsForLiteralParameters: Boolean(readConfigOrState<boolean>('inlayHints.enableInlayHintsForLiteralParameters', true, 'workspace')),
				enableInlayHintsForObjectCreationParameters: Boolean(readConfigOrState<boolean>('inlayHints.enableInlayHintsForObjectCreationParameters', true, 'workspace')),
				enableInlayHintsForTypes: Boolean(readConfigOrState<boolean>('inlayHints.enableInlayHintsForTypes', true, 'workspace')),
				enableInlayHintsForImplicitVariableTypes: Boolean(readConfigOrState<boolean>('inlayHints.enableInlayHintsForImplicitVariableTypes', true, 'workspace')),
				enableInlayHintsForLambdaParameterTypes: Boolean(readConfigOrState<boolean>('inlayHints.enableInlayHintsForLambdaParameterTypes', true, 'workspace')),
			},
			enableRoslynAnalyzers: Boolean(readConfigOrState<boolean>('enableRoslynAnalyzers', true, 'workspace')),
			formatOnSave: Boolean(readConfigOrState<boolean>('formatOnSave', false, 'workspace')),
			dotnetPath: readConfigOrState<string>('dotnetPath', '', 'global'),
			netcoredbgPath: readConfigOrState<string>('netcoredbgPath', '', 'global'),
			nugetSearchUrl: readConfigOrState<string>('nuget.searchUrl', '', 'workspace'),
			nugetFlatContainerUrl: readConfigOrState<string>('nuget.flatContainerUrl', '', 'workspace'),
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

		const firstCSharp = (vscode.workspace?.textDocuments ?? []).find(d => d.languageId === 'csharp');
		if (firstCSharp) {
			return { document: firstCSharp };
		}
		return undefined;
	}

	async function applyFullDocumentEdit(document: TextDocument, newText: string): Promise<boolean> {
		const currentText = document.getText();
		if (currentText === newText) {
			return true;
		}
		const lastLineIdx = Math.max(0, document.lineCount - 1);
		const lastLine = document.lineAt(lastLineIdx);
		const start = new vscode.Position(0, 0);
		const end = new vscode.Position(lastLineIdx, lastLine.text.length);
		const fullRange = new vscode.Range(start, end);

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
			// Fall back to plain object matching TreeItem shape.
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

	function createCodeLens(range: Range, command?: Command): CodeLens {
		try {
			if (typeof vscode.CodeLens === 'function') {
				return new vscode.CodeLens(range, command);
			}
		} catch {
			// Fallback.
		}
		return { range, command, isResolved: Boolean(command) };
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
			// Gracefully skip on hosts without MainThreadStatusBar.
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
			// Try registerTreeDataProvider fallback below.
		}
		try {
			if (typeof vscode.window?.registerTreeDataProvider === 'function') {
				const disp = vscode.window.registerTreeDataProvider(viewId, provider);
				capabilities.treeViews = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not support MainThreadTreeViews yet; provider still works via public API.
		}
		return { registered: false };
	}

	function safeRegisterCodeLensProvider(
		selector: DocumentSelector | DocumentSelector[],
		provider: CodeLensProvider
	): { registered: boolean; disposable?: Disposable } {
		try {
			if (typeof vscode.languages?.registerCodeLensProvider === 'function') {
				const disp = vscode.languages.registerCodeLensProvider(selector, provider);
				capabilities.codeLens = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not support MainThreadLanguageFeatures.$registerCodeLensSupport yet.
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
		createCodeLens,
		safeCreateStatusBarItem,
		safeRegisterTreeView,
		safeRegisterCodeLensProvider,
		safeRegisterDebugConfigurationProvider,
		safeStartDebugging,
		dispose,
	};
}
