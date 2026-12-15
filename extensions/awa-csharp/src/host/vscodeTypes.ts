// Minimal zero-dependency TypeScript interface declarations for the VS Code / AwA.Code Extension Host API (v0.2.0).

export interface Disposable {
	dispose(): unknown;
}

export interface Event<T> {
	(listener: (e: T) => unknown, thisArgs?: unknown, disposables?: Disposable[]): Disposable;
}

export interface EventEmitter<T> extends Disposable {
	readonly event: Event<T>;
	fire(data: T): void;
}

export interface Uri {
	readonly scheme: string;
	readonly authority: string;
	readonly path: string;
	readonly query: string;
	readonly fragment: string;
	readonly fsPath: string;
	toString(skipEncoding?: boolean): string;
}

export interface Position {
	readonly line: number;
	readonly character: number;
}

export interface Range {
	readonly start: Position;
	readonly end: Position;
	readonly isEmpty?: boolean;
}

export interface Selection extends Range {
	readonly anchor: Position;
	readonly active: Position;
}

export interface TextLine {
	readonly lineNumber: number;
	readonly text: string;
	readonly range: Range;
}

export interface TextDocument {
	readonly uri: Uri;
	readonly fileName: string;
	readonly languageId: string;
	readonly version: number;
	readonly isDirty?: boolean;
	readonly lineCount: number;
	getText(range?: Range): string;
	lineAt(line: number): TextLine;
	positionAt(offset: number): Position;
	offsetAt(position: Position): number;
	save?(): Promise<boolean>;
}

export interface TextEditor {
	readonly document: TextDocument;
	selection: Selection;
	selections: readonly Selection[];
}

export interface WorkspaceFolder {
	readonly uri: Uri;
	readonly name: string;
	readonly index: number;
}

export interface WorkspaceConfiguration {
	get<T>(section: string): T | undefined;
	get<T>(section: string, defaultValue: T): T;
	has(section: string): boolean;
	update?(section: string, value: unknown, configurationTarget?: number | boolean): Promise<void>;
}

export interface QuickPickItem {
	label: string;
	description?: string;
	detail?: string;
	picked?: boolean;
	alwaysShow?: boolean;
}

export interface QuickPickOptions {
	title?: string;
	placeHolder?: string;
	canPickMany?: boolean;
	matchOnDescription?: boolean;
	matchOnDetail?: boolean;
	ignoreFocusOut?: boolean;
}

export interface QuickPick<T extends QuickPickItem> extends Disposable {
	title?: string;
	placeholder?: string;
	value: string;
	busy: boolean;
	enabled: boolean;
	ignoreFocusOut: boolean;
	matchOnDescription: boolean;
	matchOnDetail: boolean;
	items: readonly T[];
	readonly selectedItems: readonly T[];
	readonly activeItems: readonly T[];
	onDidChangeValue: Event<string>;
	onDidAccept: Event<void>;
	onDidHide: Event<void>;
	show(): void;
	hide(): void;
}

export interface InputBoxOptions {
	title?: string;
	prompt?: string;
	placeHolder?: string;
	value?: string;
	password?: boolean;
	ignoreFocusOut?: boolean;
	validateInput?(value: string): string | undefined | null | Promise<string | undefined | null>;
}

export interface OutputChannel extends Disposable {
	readonly name: string;
	append(value: string): void;
	appendLine(value: string): void;
	clear(): void;
	show(preserveFocus?: boolean): void;
}

export interface ThemeColor {
	readonly id: string;
}

export interface ThemeIcon {
	readonly id: string;
	readonly color?: ThemeColor;
}

export interface StatusBarItem extends Disposable {
	text: string;
	tooltip?: string;
	command?: string;
	color?: string | ThemeColor;
	backgroundColor?: ThemeColor;
	show(): void;
	hide(): void;
}

export interface Command {
	title: string;
	command: string;
	tooltip?: string;
	arguments?: unknown[];
}

export interface TreeItem {
	id?: string;
	label?: string;
	description?: string | boolean;
	tooltip?: string;
	collapsibleState?: number;
	contextValue?: string;
	iconPath?: ThemeIcon | string | Uri;
	resourceUri?: Uri;
	command?: Command;
}

export interface TreeDataProvider<T> {
	onDidChangeTreeData?: Event<T | undefined | null | void>;
	getTreeItem(element: T): TreeItem | Promise<TreeItem>;
	getChildren(element?: T): T[] | Promise<T[]>;
}

export interface TreeView<T> extends Disposable {
	title?: string;
	description?: string;
	message?: string;
	readonly visible: boolean;
	readonly selection: readonly T[];
}

export interface CodeLens {
	range: Range;
	command?: Command;
	readonly isResolved?: boolean;
}

export interface DocumentSelector {
	language?: string;
	scheme?: string;
	pattern?: string;
}

export interface CodeLensProvider {
	onDidChangeCodeLenses?: Event<void>;
	provideCodeLenses(document: TextDocument, token?: unknown): CodeLens[] | Promise<CodeLens[]>;
	resolveCodeLens?(codeLens: CodeLens, token?: unknown): CodeLens | Promise<CodeLens>;
}

export interface DebugConfiguration {
	type: string;
	name: string;
	request: string;
	[key: string]: unknown;
}

export interface DebugConfigurationProvider {
	provideDebugConfigurations?(folder: WorkspaceFolder | undefined, token?: unknown): DebugConfiguration[] | Promise<DebugConfiguration[]>;
	resolveDebugConfiguration?(folder: WorkspaceFolder | undefined, debugConfiguration: DebugConfiguration, token?: unknown): DebugConfiguration | undefined | null | Promise<DebugConfiguration | undefined | null>;
}

export interface Memento {
	keys(): readonly string[];
	get<T>(key: string): T | undefined;
	get<T>(key: string, defaultValue: T): T;
	update(key: string, value: unknown): Promise<void>;
}

export interface ExtensionContext {
	subscriptions: Disposable[];
	workspaceState: Memento;
	globalState: Memento;
	extensionPath?: string;
	extensionUri?: Uri;
}

export interface WorkspaceEdit {
	replace(uri: Uri, range: Range, newText: string): void;
	insert(uri: Uri, position: Position, newText: string): void;
	delete(uri: Uri, range: Range): void;
}

export interface VsCodeApi {
	Uri: {
		file(path: string): Uri;
		parse(value: string): Uri;
	};
	Position: new (line: number, character: number) => Position;
	Range: new (start: Position, end: Position) => Range;
	Selection: new (anchor: Position, active: Position) => Selection;
	WorkspaceEdit: new () => WorkspaceEdit;
	EventEmitter?: new <T>() => EventEmitter<T>;
	TreeItem?: new (label: string, collapsibleState?: number) => TreeItem;
	TreeItemCollapsibleState?: {
		None: number;
		Collapsed: number;
		Expanded: number;
	};
	ThemeIcon?: new (id: string, color?: ThemeColor) => ThemeIcon;
	ThemeColor?: new (id: string) => ThemeColor;
	CodeLens?: new (range: Range, command?: Command) => CodeLens;
	ConfigurationTarget?: {
		Global: number;
		Workspace: number;
		WorkspaceFolder: number;
	};
	StatusBarAlignment?: {
		Left: number;
		Right: number;
	};
	commands: {
		registerCommand(command: string, callback: (...args: unknown[]) => unknown): Disposable;
		executeCommand<T = unknown>(command: string, ...rest: unknown[]): Promise<T | undefined>;
	};
	workspace: {
		readonly workspaceFolders?: readonly WorkspaceFolder[];
		readonly textDocuments?: readonly TextDocument[];
		getConfiguration(section?: string, scope?: unknown): WorkspaceConfiguration;
		onDidChangeConfiguration?(listener: (e: { affectsConfiguration(section: string): boolean }) => unknown): Disposable;
		openTextDocument(uriOrPath: Uri | string): Promise<TextDocument>;
		applyEdit(edit: WorkspaceEdit): Promise<boolean>;
	};
	window: {
		readonly activeTextEditor?: TextEditor;
		readonly visibleTextEditors?: readonly TextEditor[];
		showTextDocument(document: TextDocument, options?: Record<string, unknown>): Promise<TextEditor>;
		showQuickPick<T extends QuickPickItem>(items: readonly T[] | Promise<readonly T[]>, options?: QuickPickOptions): Promise<T | undefined>;
		showQuickPick<T extends QuickPickItem>(items: readonly T[] | Promise<readonly T[]>, options: QuickPickOptions & { canPickMany: true }): Promise<T[] | undefined>;
		createQuickPick?<T extends QuickPickItem>(): QuickPick<T>;
		showInputBox(options?: InputBoxOptions): Promise<string | undefined>;
		showInformationMessage?(message: string, ...items: string[]): Promise<string | undefined>;
		showWarningMessage?(message: string, ...items: string[]): Promise<string | undefined>;
		showErrorMessage?(message: string, ...items: string[]): Promise<string | undefined>;
		createOutputChannel?(name: string): OutputChannel;
		createStatusBarItem?(alignment?: number, priority?: number): StatusBarItem;
		registerTreeDataProvider?<T>(viewId: string, treeDataProvider: TreeDataProvider<T>): Disposable;
		createTreeView?<T>(viewId: string, options: { treeDataProvider: TreeDataProvider<T>; showCollapseAll?: boolean }): TreeView<T>;
	};
	languages?: {
		registerCodeLensProvider?(selector: DocumentSelector | DocumentSelector[], provider: CodeLensProvider): Disposable;
	};
	debug?: {
		registerDebugConfigurationProvider?(debugType: string, provider: DebugConfigurationProvider): Disposable;
		startDebugging?(folder: WorkspaceFolder | undefined, nameOrConfiguration: string | DebugConfiguration): Promise<boolean>;
	};
}
