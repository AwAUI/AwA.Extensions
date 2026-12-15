// Dual-host compatibility wrapper ensuring awacode.go runs cleanly in BOTH
// AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code without ever throwing
// "Unsupported MainThread RPC" errors for optional UI/StatusBar/Debug/OutputChannel APIs.

import type {
	DebugConfiguration,
	DebugConfigurationProvider,
	Disposable,
	ExtensionContext,
	OutputChannel,
	StatusBarItem,
	TextDocument,
	TextEditor,
	ThemeColor,
	VsCodeApi,
} from './vscodeTypes.ts';

export const CONFIG_SECTION = 'awacode.go';

export type StructTagCaseStyle = 'snake_case' | 'camelCase' | 'pascalCase' | 'kebab-case';

export interface GoExtensionSettings {
	goPath: string;
	goroot: string;
	gopath: string;
	goplsPath: string;
	goplsStaticcheck: boolean;
	goplsUsePlaceholders: boolean;
	inlayHints: {
		parameterNames: boolean;
		assignVariableTypes: boolean;
	};
	testFlags: string[];
	testRace: boolean;
	testTimeout: string;
	lintTool: 'go-vet' | 'staticcheck' | 'golangci-lint';
	formatTool: 'gofmt' | 'goimports';
	structTagsDefaultStyle: StructTagCaseStyle;
}

export interface HostCapabilities {
	outputChannel: boolean;
	statusBar: boolean;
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
	getSettings(): GoExtensionSettings;
	updateSetting(key: string, value: unknown, scope?: 'workspace' | 'global'): Promise<{ persistedViaConfig: boolean; persistedViaState: boolean }>;
	getWorkspaceRoots(): string[];
	getActiveDocument(targetUri?: string): Promise<{ document: TextDocument; editor?: TextEditor } | undefined>;
	applyFullDocumentEdit(document: TextDocument, newText: string): Promise<boolean>;
	openAndShowFile(filePath: string, line?: number): Promise<{ opened: boolean; shown: boolean; uri?: string }>;
	createThemeColor(id: string): ThemeColor | undefined;
	safeCreateStatusBarItem(alignment?: number, priority?: number): StatusBarItem | undefined;
	safeRegisterDebugConfigurationProvider(debugType: string, provider: DebugConfigurationProvider): { registered: boolean; disposable?: Disposable };
	safeStartDebugging(config: DebugConfiguration): Promise<boolean>;
	dispose(): void;
}

const MAX_LOG_ENTRIES = 600;
const STATE_CONFIG_PREFIX = 'awacode.go.override.';

export function createHostRuntime(vscode: VsCodeApi, context: ExtensionContext): HostRuntime {
	const logs: string[] = [];
	const ownedDisposables: Disposable[] = [];
	const capabilities: HostCapabilities = {
		outputChannel: false,
		statusBar: false,
		debugProvider: false,
	};

	let outputChannel: OutputChannel | undefined;
	try {
		if (typeof vscode.window?.createOutputChannel === 'function') {
			outputChannel = vscode.window.createOutputChannel('AwA Go');
			capabilities.outputChannel = true;
		}
	} catch {
		outputChannel = undefined;
	}

	function log(message: string): void {
		const line = `[AwA Go] ${message}`;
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

	function getSettings(): GoExtensionSettings {
		const rawFlags = readConfigOrState<unknown>('test.flags', ['-v'], 'workspace');
		const testFlags = Array.isArray(rawFlags)
			? rawFlags.filter((f): f is string => typeof f === 'string' && f.trim().length > 0)
			: ['-v'];

		const rawLint = readConfigOrState<string>('lint.tool', 'go-vet', 'workspace');
		const lintTool = (rawLint === 'staticcheck' || rawLint === 'golangci-lint') ? rawLint : 'go-vet';

		const rawFmt = readConfigOrState<string>('format.tool', 'gofmt', 'workspace');
		const formatTool = rawFmt === 'goimports' ? 'goimports' : 'gofmt';

		const rawStyle = readConfigOrState<string>('structTags.defaultStyle', 'snake_case', 'workspace');
		const structTagsDefaultStyle: StructTagCaseStyle = (
			rawStyle === 'camelCase' || rawStyle === 'pascalCase' || rawStyle === 'kebab-case'
		) ? rawStyle : 'snake_case';

		return {
			goPath: readConfigOrState<string>('goPath', '', 'global'),
			goroot: readConfigOrState<string>('goroot', '', 'workspace'),
			gopath: readConfigOrState<string>('gopath', '', 'workspace'),
			goplsPath: readConfigOrState<string>('gopls.path', '', 'global'),
			goplsStaticcheck: Boolean(readConfigOrState<boolean>('gopls.staticcheck', true, 'workspace')),
			goplsUsePlaceholders: Boolean(readConfigOrState<boolean>('gopls.usePlaceholders', true, 'workspace')),
			inlayHints: {
				parameterNames: Boolean(readConfigOrState<boolean>('gopls.inlayHints.parameterNames', true, 'workspace')),
				assignVariableTypes: Boolean(readConfigOrState<boolean>('gopls.inlayHints.assignVariableTypes', true, 'workspace')),
			},
			testFlags,
			testRace: Boolean(readConfigOrState<boolean>('test.race', false, 'workspace')),
			testTimeout: readConfigOrState<string>('test.timeout', '30s', 'workspace') || '30s',
			lintTool,
			formatTool,
			structTagsDefaultStyle,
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

		const firstGo = (vscode.workspace?.textDocuments ?? []).find(d => d.languageId === 'go' || d.fileName.endsWith('.go'));
		if (firstGo) {
			return { document: firstGo };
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
		createThemeColor,
		safeCreateStatusBarItem,
		safeRegisterDebugConfigurationProvider,
		safeStartDebugging,
		dispose,
	};
}
