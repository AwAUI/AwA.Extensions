import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, utimesSync, writeFileSync } from 'node:fs';
import http from 'node:http';
import Module, { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { packAllExtensions } from '../../../tools/pack-vsix.mjs';

const here = fileURLToPath(new URL('.', import.meta.url));
const extDir = resolve(here, '..');
const repoRoot = resolve(extDir, '..', '..');
const distEntryPath = join(extDir, 'dist', 'extension.js');
const vsixPath = join(repoRoot, 'artifacts', 'awacode.csharp-0.3.1.vsix');
const shaPath = `${vsixPath}.sha256`;
const catalogPath = join(repoRoot, 'artifacts', 'catalog.json');
const sha256SumsPath = join(repoRoot, 'artifacts', 'SHA256SUMS.txt');
const realAwaCodeRoot = resolve(repoRoot, '..', 'AwA.Code');
const realAwaCodeSlnx = join(realAwaCodeRoot, 'AwA.Code.slnx');
const realCoreAssetsPath = join(realAwaCodeRoot, 'src', 'AwA.Code.Core', 'obj', 'project.assets.json');
const realTestsAssetsPath = join(realAwaCodeRoot, 'tests', 'AwA.Code.Tests', 'obj', 'project.assets.json');

// Creates a realistic mock vscode host in one of two modes:
// - mode: 'strict-minimal' (mimics minimal AwA.Code bridge where optional UI/TreeView/StatusBar/CodeLens/Debug
//   RPCs throw "Unsupported MainThread RPC" — proving zero crashes!)
// - mode: 'full-vscode' (implements full TreeView, StatusBar, OutputChannel, CodeLens, DebugProvider,
//   createQuickPick, EventEmitter, TreeItem, ThemeIcon, ThemeColor, CodeLens — proving full C# Dev Kit UI!)
function createMockVsCodeHost(options = {}) {
	const mode = options.mode ?? 'strict-minimal';
	const isFull = mode === 'full-vscode';
	const workspaceRoot = options.workspaceRoot ?? null;
	const commands = new Map();
	const openDocs = new Map();
	const configValues = new Map(Object.entries(options.initialConfig ?? {}));
	const workspaceStateMap = new Map();
	const globalStateMap = new Map();
	const quickPickQueue = [...(options.quickPickResponses ?? [])];
	const inputBoxQueue = [...(options.inputBoxResponses ?? [])];
	const registeredTreeViews = new Map();
	const createdStatusBarItems = [];
	const registeredCodeLensProviders = [];
	const registeredDebugProviders = new Map();
	const startedDebugConfigs = [];
	const vscodeOpenCalls = [];
	let activeEditor = null;
	let appliedEditCount = 0;

	if (isFull) {
		commands.set('vscode.open', async (uri, opts) => {
			vscodeOpenCalls.push({ uri, opts });
			return true;
		});
	}

	class Position {
		constructor(line, character) {
			this.line = line;
			this.character = character;
		}
	}

	class Range {
		constructor(start, end) {
			this.start = start;
			this.end = end;
		}
	}

	class Selection extends Range {
		constructor(anchor, active) {
			super(anchor, active);
			this.anchor = anchor;
			this.active = active;
		}
	}

	class WorkspaceEdit {
		constructor() {
			this.edits = [];
		}
		replace(uri, range, newText) {
			this.edits.push({ kind: 'replace', uri, range, newText });
		}
		insert(uri, position, newText) {
			this.edits.push({ kind: 'insert', uri, range: new Range(position, position), newText });
		}
		delete(uri, range) {
			this.edits.push({ kind: 'delete', uri, range, newText: '' });
		}
	}

	class EventEmitter {
		constructor() {
			this._listeners = new Set();
			this.event = listener => {
				this._listeners.add(listener);
				return { dispose: () => this._listeners.delete(listener) };
			};
		}
		fire(data) {
			for (const fn of [...this._listeners]) fn(data);
		}
		dispose() {
			this._listeners.clear();
		}
	}

	class TreeItem {
		constructor(label, collapsibleState = 0) {
			this.label = label;
			this.collapsibleState = collapsibleState;
		}
	}

	class ThemeColor {
		constructor(id) {
			this.id = id;
		}
	}

	class ThemeIcon {
		constructor(id, color) {
			this.id = id;
			this.color = color;
		}
	}

	class CodeLens {
		constructor(range, command) {
			this.range = range;
			this.command = command;
			this.isResolved = Boolean(command);
		}
	}

	function makeUri(fsPath) {
		const normalized = fsPath.replace(/\\/g, '/');
		return {
			scheme: 'file',
			authority: '',
			path: normalized,
			query: '',
			fragment: '',
			fsPath,
			toString() {
				return `file://${normalized}`;
			},
		};
	}

	function makeDocument(filePath, content, languageId = 'csharp') {
		const uri = makeUri(filePath);
		let text = content;
		let version = 1;

		function getLines() {
			return text.split(/\r?\n/);
		}

		const doc = {
			uri,
			fileName: filePath,
			languageId,
			get version() {
				return version;
			},
			get lineCount() {
				return getLines().length;
			},
			getText(range) {
				if (!range) return text;
				const startOff = doc.offsetAt(range.start);
				const endOff = doc.offsetAt(range.end);
				return text.slice(startOff, endOff);
			},
			lineAt(line) {
				const lines = getLines();
				const lineText = lines[line] ?? '';
				return {
					lineNumber: line,
					text: lineText,
					range: new Range(new Position(line, 0), new Position(line, lineText.length)),
				};
			},
			offsetAt(position) {
				const lines = text.split('\n');
				let off = 0;
				for (let i = 0; i < position.line && i < lines.length; i++) {
					off += lines[i].length + 1;
				}
				return off + position.character;
			},
			positionAt(offset) {
				const clamped = Math.max(0, Math.min(offset, text.length));
				const before = text.slice(0, clamped);
				const parts = before.split('\n');
				return new Position(parts.length - 1, parts[parts.length - 1].length);
			},
			_setText(next) {
				text = next;
				version++;
			},
		};
		openDocs.set(uri.toString(), doc);
		return doc;
	}

	function setActiveDocument(doc, line = 0, character = 0) {
		const pos = new Position(line, character);
		const sel = new Selection(pos, pos);
		activeEditor = {
			document: doc,
			selection: sel,
			selections: [sel],
		};
		return activeEditor;
	}

	const mockVscode = {
		Uri: {
			file: makeUri,
			parse(str) {
				return makeUri(str.replace(/^file:\/\//, ''));
			},
		},
		Position,
		Range,
		Selection,
		WorkspaceEdit,
		ConfigurationTarget: { Global: 1, Workspace: 2, WorkspaceFolder: 3 },
		StatusBarAlignment: { Left: 1, Right: 2 },
		TreeItemCollapsibleState: { None: 0, Collapsed: 1, Expanded: 2 },
		...(isFull ? { EventEmitter, TreeItem, ThemeColor, ThemeIcon, CodeLens } : {}),
		commands: {
			registerCommand(id, cb) {
				commands.set(id, cb);
				return { dispose() { commands.delete(id); } };
			},
			async executeCommand(id, ...args) {
				const fn = commands.get(id);
				if (!fn) throw new Error(`Unknown command: ${id}`);
				return await fn(...args);
			},
		},
		workspace: {
			get workspaceFolders() {
				return workspaceRoot ? [{ uri: makeUri(workspaceRoot), name: 'workspace', index: 0 }] : [];
			},
			get textDocuments() {
				return [...openDocs.values()];
			},
			getConfiguration(section) {
				return {
					get(key, defaultValue) {
						const full = section ? `${section}.${key}` : key;
						return configValues.has(full) ? configValues.get(full) : defaultValue;
					},
					has(key) {
						const full = section ? `${section}.${key}` : key;
						return configValues.has(full);
					},
					async update(key, value) {
						if (!isFull) {
							throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadConfiguration.$updateConfigurationOption');
						}
						const full = section ? `${section}.${key}` : key;
						configValues.set(full, value);
					},
				};
			},
			onDidChangeConfiguration() {
				return { dispose() {} };
			},
			async openTextDocument(uriOrPath) {
				const fsPath = typeof uriOrPath === 'string' ? uriOrPath : uriOrPath.fsPath;
				const key = makeUri(fsPath).toString();
				if (openDocs.has(key)) return openDocs.get(key);
				const content = existsSync(fsPath) ? readFileSync(fsPath, 'utf8') : '';
				const lang = fsPath.endsWith('.cs') ? 'csharp' : 'xml';
				return makeDocument(fsPath, content, lang);
			},
			async applyEdit(edit) {
				for (const item of edit.edits) {
					const doc = openDocs.get(item.uri.toString());
					if (!doc) return false;
					const current = doc.getText();
					const startOff = doc.offsetAt(item.range.start);
					const endOff = doc.offsetAt(item.range.end);
					doc._setText(current.slice(0, startOff) + item.newText + current.slice(endOff));
					appliedEditCount++;
				}
				return true;
			},
		},
		window: {
			get activeTextEditor() {
				return activeEditor;
			},
			get visibleTextEditors() {
				return activeEditor ? [activeEditor] : [];
			},
			async showTextDocument(doc) {
				return setActiveDocument(doc, 0, 0);
			},
			async showQuickPick(items, opts) {
				const resolved = await items;
				if (quickPickQueue.length > 0) {
					const selector = quickPickQueue.shift();
					return typeof selector === 'function' ? selector(resolved, opts) : selector;
				}
				return opts?.canPickMany ? resolved : resolved[0];
			},
			async showInputBox(opts) {
				if (inputBoxQueue.length > 0) {
					const next = inputBoxQueue.shift();
					const val = typeof next === 'function' ? next(opts) : next;
					if (val !== undefined && typeof opts?.validateInput === 'function') {
						const err = await opts.validateInput(val);
						assert.equal(err, undefined, `Input validation rejected '${val}': ${err}`);
					}
					return val;
				}
				return opts?.value;
			},
			async showInformationMessage(msg) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadMessageService.$showMessage');
				return msg;
			},
			async showWarningMessage(msg) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadMessageService.$showMessage');
				return msg;
			},
			async showErrorMessage(msg) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadMessageService.$showMessage');
				return msg;
			},
			createOutputChannel(name) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadOutputService.$register');
				const buf = [];
				return {
					name,
					append: s => buf.push(s),
					appendLine: s => buf.push(`${s}\n`),
					clear: () => { buf.length = 0; },
					show: () => {},
					dispose: () => {},
				};
			},
			createStatusBarItem(alignment, priority) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadStatusBar.$setEntry');
				const item = {
					alignment,
					priority,
					text: '',
					tooltip: '',
					command: undefined,
					backgroundColor: undefined,
					visible: false,
					show() { this.visible = true; },
					hide() { this.visible = false; },
					dispose() { this.visible = false; },
				};
				createdStatusBarItems.push(item);
				return item;
			},
			createTreeView(viewId, opts) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadTreeViews.$registerTreeViewDataProvider');
				const view = {
					viewId,
					treeDataProvider: opts.treeDataProvider,
					visible: true,
					selection: [],
					dispose() { registeredTreeViews.delete(viewId); },
				};
				registeredTreeViews.set(viewId, view);
				return view;
			},
			registerTreeDataProvider(viewId, provider) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadTreeViews.$registerTreeViewDataProvider');
				registeredTreeViews.set(viewId, { viewId, treeDataProvider: provider });
				return { dispose() { registeredTreeViews.delete(viewId); } };
			},
		},
		languages: {
			registerCodeLensProvider(selector, provider) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadLanguageFeatures.$registerCodeLensSupport');
				registeredCodeLensProviders.push({ selector, provider });
				return { dispose() {} };
			},
		},
		debug: {
			registerDebugConfigurationProvider(debugType, provider) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadDebugService.$registerDebugConfigurationProvider');
				registeredDebugProviders.set(debugType, provider);
				return { dispose() { registeredDebugProviders.delete(debugType); } };
			},
			async startDebugging(_folder, cfg) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadDebugService.$startDebugging');
				startedDebugConfigs.push(cfg);
				return true;
			},
		},
	};

	function makeMemento(backing) {
		return {
			keys() { return [...backing.keys()]; },
			get(key, defaultValue) { return backing.has(key) ? backing.get(key) : defaultValue; },
			async update(key, value) { backing.set(key, value); },
		};
	}

	const context = {
		subscriptions: [],
		workspaceState: makeMemento(workspaceStateMap),
		globalState: makeMemento(globalStateMap),
		extensionPath: extDir,
	};

	return {
		mockVscode,
		context,
		commands,
		makeDocument,
		setActiveDocument,
		getAppliedEditCount: () => appliedEditCount,
		workspaceStateMap,
		globalStateMap,
		registeredTreeViews,
		createdStatusBarItems,
		registeredCodeLensProviders,
		registeredDebugProviders,
		startedDebugConfigs,
		vscodeOpenCalls,
	};
}

function loadBuiltExtensionWithMockVsCode(mockVscode) {
	const req = createRequire(import.meta.url);
	const origLoad = Module._load;
	delete req.cache[distEntryPath];
	Module._load = function patchedLoad(request, parent, isMain) {
		if (request === 'vscode') {
			return mockVscode;
		}
		return origLoad.call(this, request, parent, isMain);
	};
	try {
		return req(distEntryPath);
	} finally {
		Module._load = origLoad;
	}
}

test('1. v0.3.1 Declarative manifest, 5 grammars, Roslyn inlayHints, views, snippets, and VSIX archive integrity', () => {
	const pkg = JSON.parse(readFileSync(join(extDir, 'package.json'), 'utf8'));
	const zhNls = JSON.parse(readFileSync(join(extDir, 'package.nls.zh.json'), 'utf8'));
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'csharp');
	assert.equal(pkg.version, '0.3.1');
	assert.equal(pkg.main, './dist/extension.js');
	assert.equal(pkg.contributes.commands.length, 50);
	const configProps = pkg.contributes.configuration.properties;
	assert.equal(Object.keys(configProps).length, 28);
	for (const inlayKey of [
		'awacode.csharp.inlayHints.enableInlayHintsForParameters',
		'awacode.csharp.inlayHints.enableInlayHintsForLiteralParameters',
		'awacode.csharp.inlayHints.enableInlayHintsForObjectCreationParameters',
		'awacode.csharp.inlayHints.enableInlayHintsForTypes',
		'awacode.csharp.inlayHints.enableInlayHintsForImplicitVariableTypes',
		'awacode.csharp.inlayHints.enableInlayHintsForLambdaParameterTypes',
	]) {
		assert.ok(configProps[inlayKey], `Missing Roslyn inlayHints setting: ${inlayKey}`);
		assert.equal(configProps[inlayKey].default, true);
	}
	assert.equal(pkg.contributes.languages.length, 5);
	assert.equal(pkg.contributes.grammars.length, 5);
	assert.equal(pkg.contributes.configurationDefaults['[csharp]']['editor.tabSize'], 4);
	assert.ok(pkg.contributes.awacode.languageServers.roslyn);
	assert.ok(pkg.contributes.awacode.languageServers['csharp-ls']);

	// Verify per-project context menu actions for viewItem == awaCSharpProject
	const projContextCommands = new Set(
		pkg.contributes.menus['view/item/context']
			.filter(m => (m.when ?? '').includes('awaCSharpProject'))
			.map(m => m.command)
	);
	for (const requiredAction of [
		'awacode.csharp.solutionExplorer.buildProject',
		'awacode.csharp.solutionExplorer.rebuildProject',
		'awacode.csharp.solutionExplorer.cleanProject',
		'awacode.csharp.solutionExplorer.runProject',
		'awacode.csharp.setStartupProject',
		'awacode.csharp.solutionExplorer.openProjectFile',
		'awacode.csharp.addPackage',
		'awacode.csharp.addProjectReference',
		'awacode.csharp.selectLaunchProfile',
	]) {
		assert.ok(projContextCommands.has(requiredAction), `Missing awaCSharpProject context action: ${requiredAction}`);
	}

	// Views & View Containers (C# Dev Kit Solution Explorer + Test Explorer)
	assert.equal(pkg.contributes.views.explorer[0].id, 'awacode.csharp.solutionExplorer');
	assert.equal(pkg.contributes.views.explorer[0].name, '%csharp.solutionExplorer.name%');
	assert.equal(pkg.contributes.viewsContainers.activitybar[0].id, 'awacode-csharp-testing');
	assert.equal(pkg.contributes.views['awacode-csharp-testing'][0].id, 'awacode.csharp.testExplorer');
	assert.equal(pkg.contributes.views['awacode-csharp-testing'][0].name, '%csharp.testExplorer.name%');
	assert.equal(zhNls['csharp.solutionExplorer.name'], 'C# 项目详细信息');
	assert.equal(zhNls['csharp.testExplorer.name'], 'C# 测试资源管理器');

	// Strict VsixPackageInspector rules: no duplicate command IDs, no F9 keybinding, no submenu in commandPalette, valid group@int
	const cmdSet = new Set(pkg.contributes.commands.map(c => c.command));
	assert.equal(cmdSet.size, pkg.contributes.commands.length, 'Duplicate command IDs found');
	for (const kb of pkg.contributes.keybindings) {
		assert.ok(!/\bf9\b/i.test(kb.key ?? ''), `Keybinding must never bind F9: ${kb.command}`);
		assert.ok(!/\bf9\b/i.test(kb.mac ?? ''), `Mac keybinding must never bind F9: ${kb.command}`);
	}
	for (const item of pkg.contributes.menus.commandPalette) {
		assert.equal(item.submenu, undefined, 'commandPalette must not contain submenu entries');
	}
	for (const [menuId, entries] of Object.entries(pkg.contributes.menus)) {
		for (const entry of entries) {
			if (entry.group) {
				assert.match(entry.group, /^[^@]+(?:@-?\d+)?$/, `Invalid menu group '${entry.group}' in '${menuId}'`);
			}
		}
	}

	// All 5 grammars & 53 snippets JSON validity
	for (const [file, scope] of [
		['csharp.tmLanguage.json', 'source.cs'],
		['csproj.tmLanguage.json', 'text.xml.msbuild'],
		['sln.tmLanguage.json', 'source.sln'],
		['razor.tmLanguage.json', 'text.html.cshtml'],
		['awaui.tmLanguage.json', 'text.html.awaui'],
	]) {
		const g = JSON.parse(readFileSync(join(extDir, 'syntaxes', file), 'utf8'));
		assert.equal(g.scopeName, scope);
	}

	const snippets = JSON.parse(readFileSync(join(extDir, 'snippets', 'csharp.code-snippets'), 'utf8'));
	assert.ok(Object.keys(snippets).length >= 50);

	// VSIX archive, SHA-256, SHA256SUMS.txt, and release catalog verification
	assert.ok(existsSync(vsixPath), `Missing packaged VSIX at ${vsixPath}`);
	assert.ok(existsSync(shaPath), `Missing .sha256 at ${shaPath}`);
	assert.ok(existsSync(sha256SumsPath), `Missing SHA256SUMS.txt at ${sha256SumsPath}`);
	assert.ok(existsSync(catalogPath), `Missing artifacts/catalog.json at ${catalogPath}`);

	const verified = packAllExtensions('verify');
	assert.equal(verified.ok, true);

	const zipEntries = execFileSync('unzip', ['-Z1', vsixPath], { encoding: 'utf8' })
		.trim()
		.split(/\r?\n/)
		.filter(Boolean);

	for (const required of [
		'[Content_Types].xml',
		'extension.vsixmanifest',
		'extension/package.json',
		'extension/dist/extension.js',
		'extension/syntaxes/csharp.tmLanguage.json',
		'extension/syntaxes/csproj.tmLanguage.json',
		'extension/syntaxes/sln.tmLanguage.json',
		'extension/syntaxes/razor.tmLanguage.json',
		'extension/syntaxes/awaui.tmLanguage.json',
		'extension/snippets/csharp.code-snippets',
		'extension/language-configuration.json',
		'extension/README.md',
		'extension/icon.svg',
	]) {
		assert.ok(zipEntries.includes(required), `VSIX missing required entry: ${required}`);
	}

	for (const entry of zipEntries) {
		assert.ok(!entry.includes('..'));
		assert.ok(!entry.startsWith('/'));
		assert.ok(!entry.startsWith('extension/src/'));
		assert.ok(!entry.startsWith('extension/test/'));
	}

	const vsixManifestXml = execFileSync('unzip', ['-p', vsixPath, 'extension.vsixmanifest'], { encoding: 'utf8' });
	assert.match(vsixManifestXml, /<Identity[^>]*Id="csharp"[^>]*Version="0\.3\.1"[^>]*Publisher="awacode"/);

	const catalog = JSON.parse(readFileSync(catalogPath, 'utf8'));
	assert.equal(catalog.schemaVersion, 2);
	assert.equal(catalog.repository, 'AwAUI/AwA.Extensions');
	assert.equal(catalog.extensions[0].version, '0.3.1');
	assert.equal(catalog.extensions[0].assetName, 'awacode.csharp-0.3.1.vsix');
	assert.equal(catalog.extensions[0].vsixRelativePath, 'artifacts/awacode.csharp-0.3.1.vsix');
	assert.match(catalog.extensions[0].downloadUrl, /^https:\/\/github\.com\/AwAUI\/AwA\.Extensions\/releases\/.*\/awacode\.csharp-0\.3\.1\.vsix$/);
	assert.match(catalog.extensions[0].iconUrl, /^https:\/\/raw\.githubusercontent\.com\/AwAUI\/AwA\.Extensions\/.*\/extensions\/awa-csharp\/icon\.svg$/);
	assert.equal(catalog.extensions[0].commandCount, 50);
	assert.equal(catalog.extensions[0].settingCount, 28);
	assert.ok(catalog.extensions[0].capabilities.includes('views'));
	assert.ok(catalog.extensions[0].capabilities.includes('viewsContainers'));
});

test('2. Solution & MSBuild parsing: real AwA.Code.slnx (read-only) + synthetic .sln / CPM / Build.props / global.json', () => {
	const host = createMockVsCodeHost({ workspaceRoot: realAwaCodeRoot, mode: 'strict-minimal' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);

	if (existsSync(realAwaCodeSlnx)) {
		const parsedSlnx = api.parsers.parseSlnx(readFileSync(realAwaCodeSlnx, 'utf8'), realAwaCodeSlnx);
		assert.equal(parsedSlnx.format, 'slnx');
		// The real solution grows over time (e.g. AwA.Code.Extensibility, samples); its core projects stay.
		const names = parsedSlnx.projects.map(p => p.name);
		for (const required of ['AwA.Code.Core', 'AwA.Code.Desktop', 'AwA.Code.Tests']) {
			assert.ok(names.includes(required), `${required} missing from ${names.join(', ')}`);
		}
	}

	const tempRoot = mkdtempSync(join(tmpdir(), 'awa-csharp-sln-'));
	try {
		writeFileSync(join(tempRoot, 'global.json'), JSON.stringify({ sdk: { version: '11.0.100', rollForward: 'latestMinor' } }));
		writeFileSync(join(tempRoot, 'Directory.Build.props'), `<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework><LangVersion>15</LangVersion><Nullable>enable</Nullable></PropertyGroup></Project>`);
		writeFileSync(join(tempRoot, 'Directory.Packages.props'), `<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup><ItemGroup><PackageVersion Include="Serilog" Version="4.2.0" /><GlobalPackageReference Include="Nerdbank.GitVersioning" Version="3.7.115" /></ItemGroup></Project>`);

		mkdirSync(join(tempRoot, 'src', 'Acme.Core'), { recursive: true });
		mkdirSync(join(tempRoot, 'src', 'Acme.App'), { recursive: true });
		writeFileSync(join(tempRoot, 'src', 'Acme.Core', 'Acme.Core.csproj'), `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><RootNamespace>Acme.CustomCore</RootNamespace></PropertyGroup><ItemGroup><PackageReference Include="Serilog" /></ItemGroup></Project>`);
		writeFileSync(join(tempRoot, 'src', 'Acme.App', 'Acme.App.csproj'), `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup><ItemGroup><ProjectReference Include="..\\Acme.Core\\Acme.Core.csproj" /><PackageReference Include="Serilog" VersionOverride="4.3.0" /></ItemGroup></Project>`);
		writeFileSync(join(tempRoot, 'Acme.sln'), `Microsoft Visual Studio Solution File, Format Version 12.00
Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "src", "src", "{11111111-1111-1111-1111-111111111111}"
EndProject
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Acme.Core", "src\\Acme.Core\\Acme.Core.csproj", "{22222222-2222-2222-2222-222222222222}"
EndProject
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Acme.App", "src\\Acme.App\\Acme.App.csproj", "{33333333-3333-3333-3333-333333333333}"
EndProject
Global
	GlobalSection(NestedProjects) = preSolution
		{22222222-2222-2222-2222-222222222222} = {11111111-1111-1111-1111-111111111111}
		{33333333-3333-3333-3333-333333333333} = {11111111-1111-1111-1111-111111111111}
	EndGlobalSection
EndGlobal
`);

		const snap = api.workspaceModel.scan([tempRoot]);
		const core = snap.projects.find(p => p.name === 'Acme.Core');
		const app = snap.projects.find(p => p.name === 'Acme.App');
		assert.equal(core.packageReferences.find(p => p.id === 'Serilog').versionSource, 'cpm');
		assert.equal(app.packageReferences.find(p => p.id === 'Serilog').resolvedVersion, '4.3.0');
		assert.equal(
			api.namespaceResolver.resolveCSharpNamespace(join(tempRoot, 'src', 'Acme.Core', 'Services', 'v2-api', '01-event', 'Order.cs'), core),
			'Acme.CustomCore.Services.v2_api._01_event'
		);
	} finally {
		rmSync(tempRoot, { recursive: true, force: true });
		mod.deactivate();
	}
});

test('3. All 8 C# refactorings including raw strings, comments, aliases, generics, and C# 15 syntax', () => {
	const host = createMockVsCodeHost({ mode: 'strict-minimal' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);
	const { refactor } = api;

	const messyUsings = [
		'using System.Xml.Linq;',
		'using Acme.Services;',
		'using System.Text;',
		'using System.Text;',
		'using UnusedAlias = System.Guid;',
		'using UsedAlias = System.TimeSpan;',
		'using System;',
		'',
		'namespace Demo;',
		'',
		'public sealed class Worker',
		'{',
		'    private const string Raw = """',
		'        using System.IO;',
		'        XDocument fakeInsideRawString;',
		'        """;',
		'    // Comment mentioning UnusedAlias should be ignored',
		'    public StringBuilder Build(UsedAlias delay) => new StringBuilder(delay.ToString());',
		'}',
		'',
	].join('\n');

	const organized = refactor.organizeUsingsText(messyUsings, { sortSystemFirst: true, removeUnused: true });
	assert.ok(!organized.text.includes('using System.Xml.Linq;'));
	assert.ok(!organized.text.includes('using UnusedAlias = System.Guid;'));
	assert.ok(organized.text.indexOf('using System.Text;') < organized.text.indexOf('using Acme.Services;'));

	const toFile = refactor.convertNamespaceStyleText('namespace Demo.App\n{\n    public class A { }\n}\n');
	assert.equal(toFile.toStyle, 'file-scoped');
	const toBlock = refactor.convertNamespaceStyleText(toFile.text);
	assert.equal(toBlock.toStyle, 'block-scoped');

	const ctor = refactor.generateConstructorText('namespace D;\npublic class S\n{\n    private readonly IFoo _foo;\n    private readonly int _n;\n}\n', { cursorLine: 3, generateNullChecks: true });
	assert.ok(ctor.text.includes('ArgumentNullException.ThrowIfNull(foo);'));
	assert.ok(!ctor.text.includes('ThrowIfNull(n)'));

	const xmlDoc = refactor.generateXmlDocText('namespace D;\npublic class M\n{\n    [Obsolete]\n    public T Map<T>(string x) => default!;\n}\n', 4);
	assert.ok(xmlDoc.text.includes('/// <typeparam name="T">'));
	assert.ok(xmlDoc.text.includes('/// <param name="x">'));
	assert.ok(xmlDoc.text.indexOf('/// <summary>') < xmlDoc.text.indexOf('[Obsolete]'));

	const ext = refactor.extractInterfaceText('namespace D;\npublic class Gw\n{\n    public string Name { get; }\n    public void Ping() { }\n}\n', 2);
	assert.ok(ext.text.includes('public interface IGw'));
	assert.ok(ext.text.includes('public class Gw : IGw'));

	const ifaceDoc = api.parsers.parseCSharpDocument('namespace D;\npublic interface IClock { void Tick(); }\n');
	const impl = refactor.implementInterfaceText('namespace D;\npublic class Clock : IClock { }\n', 1, ifaceDoc.types);
	assert.ok(impl.text.includes('public void Tick()'));

	const added = refactor.addMissingUsingText('namespace D;\npublic class C { public string S(object o) => JsonSerializer.Serialize(o); }\n', 'JsonSerializer');
	assert.ok(added.text.includes('using System.Text.Json;'));

	const asyncRes = refactor.toggleAsyncMethodText('namespace D;\npublic class C { public int Add(int a, int b) => a + b; }\n', 1);
	assert.ok(asyncRes.text.includes('public async Task<int> Add(int a, int b)'));
	const syncRes = refactor.toggleAsyncMethodText(asyncRes.text, 3);
	assert.ok(syncRes.text.includes('public int Add(int a, int b)'));

	mod.deactivate();
});

test('4. Real C# Doctor & tooling detection (dotnet, Roslyn, csharp-ls, ~/.awacode/tools/netcoredbg + live --version)', () => {
	const host = createMockVsCodeHost({ workspaceRoot: realAwaCodeRoot, mode: 'strict-minimal' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);

	assert.equal(
		api.parsers.parseNetCoreDbgVersion('NET Core debugger 3.2.0-1 (9744e1f, Release)\n\nCopyright Samsung'),
		'3.2.0-1 (9744e1f, Release)'
	);

	const report = api.tooling.runDoctor();
	assert.ok(Array.isArray(report.summaryLines) && report.summaryLines.length > 0);
	assert.ok(['healthy', 'degraded', 'missing-sdk'].includes(report.health));
	if (report.tooling.dotnet.available) {
		assert.ok(report.tooling.dotnet.sdks.length >= 1);
	}
	if (report.tooling.netcoredbg.available) {
		assert.ok(report.tooling.netcoredbg.version && report.tooling.netcoredbg.version.length > 0, 'netcoredbg --version should be parsed');
		assert.ok(
			report.summaryLines.some(l => l.includes('netcoredbg') && l.includes(report.tooling.netcoredbg.version)),
			'Doctor summaryLines must include netcoredbg live version'
		);
	}
	if (report.tooling.dotnet.available && report.tooling.csharpLs.available && report.tooling.roslyn.available && report.tooling.netcoredbg.available) {
		assert.equal(report.health, 'healthy');
	}

	mod.deactivate();
});

test('5. Deep obj/project.assets.json parser (multi-TFM, transitive NuGet, analyzers, restore health, + real AwA.Code assets)', () => {
	const host = createMockVsCodeHost({ mode: 'strict-minimal' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);

	// 5a. Read-only parse of real AwA.Code obj/project.assets.json files if present
	if (existsSync(realCoreAssetsPath)) {
		const realCoreGraph = api.parsers.loadProjectAssetsGraph(join(realAwaCodeRoot, 'src', 'AwA.Code.Core', 'AwA.Code.Core.csproj'));
		assert.ok(['restored', 'stale'].includes(realCoreGraph.restoreStatus));
		assert.ok(realCoreGraph.targetFrameworks.includes('net11.0'));
		assert.ok(realCoreGraph.targets['net11.0'].frameworks.some(f => f.name === 'Microsoft.NETCore.App'));
	}
	if (existsSync(realTestsAssetsPath)) {
		const realTestGraph = api.parsers.loadProjectAssetsGraph(join(realAwaCodeRoot, 'tests', 'AwA.Code.Tests', 'AwA.Code.Tests.csproj'));
		const net11 = realTestGraph.targets['net11.0'];
		assert.ok(net11.directPackages.some(p => p.id.toLowerCase() === 'xunit'));
		assert.ok(net11.projectReferences.some(r => r.name === 'AwA.Code.Core' && r.isDirect));
		assert.ok(net11.analyzers.some(a => a.packageId === 'xunit.analyzers'));
	}

	// 5b. Synthetic multi-TFM project.assets.json with transitive tree + analyzers + stale detection
	const tempProjDir = mkdtempSync(join(tmpdir(), 'awa-assets-'));
	try {
		const csprojPath = join(tempProjDir, 'MultiApp.csproj');
		const objDir = join(tempProjDir, 'obj');
		mkdirSync(objDir, { recursive: true });
		const assetsPath = join(objDir, 'project.assets.json');

		const syntheticAssets = {
			version: 4,
			targets: {
				'net10.0': {
					'Serilog.AspNetCore/9.0.0': {
						type: 'package',
						dependencies: { Serilog: '4.2.0', 'Serilog.Sinks.Console': '6.0.0' },
					},
					'Serilog/4.2.0': { type: 'package' },
					'Serilog.Sinks.Console/6.0.0': { type: 'package', dependencies: { Serilog: '4.2.0' } },
					'Acme.Shared/1.0.0': { type: 'project' },
				},
				'net11.0': {
					'Serilog.AspNetCore/9.0.0': {
						type: 'package',
						dependencies: { Serilog: '4.2.0' },
					},
					'Serilog/4.2.0': { type: 'package' },
					'Roslynator.Analyzers/4.12.0': { type: 'package' },
				},
			},
			libraries: {
				'Acme.Shared/1.0.0': { type: 'project', msbuildProject: '../Acme.Shared/Acme.Shared.csproj' },
				'Roslynator.Analyzers/4.12.0': {
					type: 'package',
					path: 'roslynator.analyzers/4.12.0',
					files: ['analyzers/dotnet/cs/Roslynator.CSharp.Analyzers.dll', 'analyzers/dotnet/cs/Roslynator.Core.dll'],
				},
			},
			projectFileDependencyGroups: {
				'net10.0': ['Serilog.AspNetCore >= 9.0.0', 'Acme.Shared >= 1.0.0'],
				'net11.0': ['Serilog.AspNetCore >= 9.0.0', 'Roslynator.Analyzers >= 4.12.0'],
			},
			project: {
				restore: { SdkAnalysisLevel: '11.0.100' },
				frameworks: {
					'net10.0': { frameworkReferences: { 'Microsoft.NETCore.App': { privateAssets: 'all' } } },
					'net11.0': {
						frameworkReferences: {
							'Microsoft.NETCore.App': { privateAssets: 'all' },
							'Microsoft.AspNetCore.App': { privateAssets: 'none' },
						},
					},
				},
			},
		};

		writeFileSync(csprojPath, '<Project Sdk="Microsoft.NET.Sdk.Web" />');
		writeFileSync(assetsPath, JSON.stringify(syntheticAssets, null, 2));
		// Ensure assets mtime >= csproj mtime for 'restored'
		const now = new Date();
		utimesSync(csprojPath, now, new Date(now.getTime() - 5000));
		utimesSync(assetsPath, now, now);

		const restoredGraph = api.parsers.loadProjectAssetsGraph(csprojPath);
		assert.equal(restoredGraph.restoreStatus, 'restored');
		assert.deepEqual(restoredGraph.targetFrameworks, ['net10.0', 'net11.0']);

		const net10 = restoredGraph.targets['net10.0'];
		assert.equal(net10.directPackages.length, 1);
		assert.equal(net10.directPackages[0].id, 'Serilog.AspNetCore');
		assert.equal(net10.directPackages[0].dependencies.length, 2);
		assert.equal(net10.directPackages[0].dependencies[1].dependencies[0].id, 'Serilog');
		assert.equal(net10.projectReferences[0].name, 'Acme.Shared');

		const net11 = restoredGraph.targets['net11.0'];
		assert.equal(net11.frameworks.length, 2);
		assert.equal(net11.analyzers.length, 2);
		assert.deepEqual(
			net11.analyzers.map(a => a.assemblyName).sort(),
			['Roslynator.CSharp.Analyzers', 'Roslynator.Core'].sort()
		);

		// Bump csproj mtime to verify 'stale' detection
		utimesSync(csprojPath, now, new Date(now.getTime() + 5000));
		const staleGraph = api.parsers.loadProjectAssetsGraph(csprojPath);
		assert.equal(staleGraph.restoreStatus, 'stale');

		// Missing assets.json
		rmSync(assetsPath);
		assert.equal(api.parsers.loadProjectAssetsGraph(csprojPath).restoreStatus, 'missing');
	} finally {
		rmSync(tempProjDir, { recursive: true, force: true });
		mod.deactivate();
	}
});

test('6. Properties/launchSettings.json JSONC parser, F5 awa-coreclr DebugConfigurationProvider, Hot Reload & Tooling', async () => {
	const tempWs = mkdtempSync(join(tmpdir(), 'awa-debug-'));
	try {
		const appDir = join(tempWs, 'src', 'WebApi');
		mkdirSync(join(appDir, 'Properties'), { recursive: true });
		const csprojPath = join(appDir, 'WebApi.csproj');
		writeFileSync(csprojPath, `<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <AssemblyName>Acme.WebApi</AssemblyName>
  </PropertyGroup>
</Project>`);
		writeFileSync(join(appDir, 'Properties', 'launchSettings.json'), `{
  // JSONC comments + URLs containing // + trailing commas must parse cleanly!
  "profiles": {
    "https": {
      "commandName": "Project",
      "dotnetRunMessages": true,
      "launchBrowser": true,
      "launchUrl": "swagger",
      "applicationUrl": "https://localhost:7042;http://localhost:5042",
      "commandLineArgs": "--urls \\"https://localhost:7042\\" --verbose",
      "environmentVariables": {
        "ASPNETCORE_ENVIRONMENT": "Development",
      },
    },
    "ProductionSim": {
      "commandName": "Project",
      "applicationUrl": "http://localhost:8080",
      "environmentVariables": {
        "ASPNETCORE_ENVIRONMENT": "Production"
      }
    }
  }
}`);

		const host = createMockVsCodeHost({ workspaceRoot: tempWs, mode: 'full-vscode' });
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);

		assert.equal(host.registeredDebugProviders.has('awa-coreclr'), true);
		const parsedLs = api.parsers.loadProjectLaunchSettings(csprojPath);
		assert.equal(parsedLs.exists, true);
		assert.equal(parsedLs.error, null);
		assert.equal(parsedLs.profiles.length, 2);
		assert.deepEqual(parsedLs.profiles[0].applicationUrls, ['https://localhost:7042', 'http://localhost:5042']);

		// Select ProductionSim profile & verify F5 debug resolution merges it!
		const profRes = await host.mockVscode.commands.executeCommand('awacode.csharp.selectLaunchProfile', {
			projectPath: csprojPath,
			profileName: 'ProductionSim',
		});
		assert.equal(profRes.ok, true);

		const provider = host.registeredDebugProviders.get('awa-coreclr');
		const resolved = await provider.resolveDebugConfiguration(undefined, {
			type: 'awa-coreclr',
			name: 'F5 Launch',
			request: 'launch',
		});
		assert.ok(resolved.program.endsWith(join('bin', 'Debug', 'net11.0', 'Acme.WebApi.dll')));
		assert.equal(resolved.preLaunchTask, 'dotnet: build');
		assert.equal(resolved.env.ASPNETCORE_ENVIRONMENT, 'Production');
		assert.equal(resolved.env.ASPNETCORE_URLS, 'http://localhost:8080');
		assert.equal(resolved.launchProfile, 'ProductionSim');

		// Hot Reload command builds exact `dotnet watch run --non-interactive` invocation
		const hrRes = await host.mockVscode.commands.executeCommand('awacode.csharp.hotReload', {
			projectPath: csprojPath,
			launch: false,
		});
		assert.equal(hrRes.ok, true);
		assert.ok(hrRes.args.includes('watch'));
		assert.ok(hrRes.args.includes('--non-interactive'));
		assert.ok(hrRes.args.includes('--launch-profile'));
		assert.ok(hrRes.args.includes('ProductionSim'));

		// Tooling guide runs read-only without mutating global state
		const toolsRes = await host.mockVscode.commands.executeCommand('awacode.csharp.manageTools', { nonInteractive: true });
		assert.equal(toolsRes.ok, true);
		assert.equal(toolsRes.tools.length, 4);

		mod.deactivate();
	} finally {
		rmSync(tempWs, { recursive: true, force: true });
	}
});

test('7. Full C# Dev Kit Solution Explorer TreeDataProvider traversal (Folders -> Projects -> Dependencies -> Transitive -> Analyzers -> Files)', async () => {
	const tempWs = mkdtempSync(join(tmpdir(), 'awa-solexp-'));
	try {
		mkdirSync(join(tempWs, 'src', 'Core', 'Services'), { recursive: true });
		mkdirSync(join(tempWs, 'src', 'Core', 'obj'), { recursive: true });
		mkdirSync(join(tempWs, 'src', 'Core', 'Properties'), { recursive: true });
		mkdirSync(join(tempWs, 'src', 'Core', 'bin'), { recursive: true });

		writeFileSync(join(tempWs, 'App.slnx'), `<Solution>
  <Folder Name="/src/">
    <Project Path="src/Core/Core.csproj" />
  </Folder>
</Solution>`);
		writeFileSync(join(tempWs, 'src', 'Core', 'Core.csproj'), `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>`);
		writeFileSync(join(tempWs, 'src', 'Core', 'Services', 'Engine.cs'), 'namespace Core.Services; public class Engine {}');
		writeFileSync(join(tempWs, 'src', 'Core', 'Properties', 'launchSettings.json'), JSON.stringify({
			profiles: { CLI: { commandName: 'Project', commandLineArgs: '--serve' } },
		}));
		writeFileSync(join(tempWs, 'src', 'Core', 'obj', 'project.assets.json'), JSON.stringify({
			version: 4,
			targets: {
				'net11.0': {
					'Dapper/2.1.35': { type: 'package', dependencies: { 'System.Data.Common': '4.3.0' } },
					'System.Data.Common/4.3.0': { type: 'package' },
					'Meziantou.Analyzer/2.0.180': { type: 'package' },
				},
			},
			libraries: {
				'Meziantou.Analyzer/2.0.180': {
					type: 'package',
					files: ['analyzers/dotnet/cs/Meziantou.Analyzer.dll'],
				},
			},
			projectFileDependencyGroups: { 'net11.0': ['Dapper >= 2.1.35', 'Meziantou.Analyzer >= 2.0.180'] },
			project: { frameworks: { 'net11.0': { frameworkReferences: { 'Microsoft.NETCore.App': { privateAssets: 'all' } } } } },
		}));

		const host = createMockVsCodeHost({ workspaceRoot: tempWs, mode: 'full-vscode' });
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);

		const provider = api.solutionExplorer;
		const roots = provider.getChildren();
		assert.equal(roots.length, 1);
		assert.equal(roots[0].kind, 'solution');
		assert.ok(roots[0].description.includes('项目: 1'));

		const slnChildren = provider.getChildren(roots[0]);
		assert.equal(slnChildren[0].kind, 'solutionFolder');
		assert.equal(slnChildren[0].label, 'src');

		const folderChildren = provider.getChildren(slnChildren[0]);
		assert.equal(folderChildren[0].kind, 'project');
		assert.equal(folderChildren[0].label, 'Core');
		assert.equal(folderChildren[0].contextValue, 'awaCSharpProject');
		assert.ok(folderChildren[0].description.includes('★ 启动项'));

		// Exercise solutionExplorer.runProject dryRun on project node
		const runProjRes = await host.mockVscode.commands.executeCommand('awacode.csharp.solutionExplorer.runProject', {
			projectPath: folderChildren[0].projectPath,
			dryRun: true,
		});
		assert.equal(runProjRes.ok, true);
		assert.deepEqual(runProjRes.args.slice(0, 3), ['run', '--project', folderChildren[0].projectPath]);

		const projChildren = provider.getChildren(folderChildren[0]);
		assert.ok(projChildren.some(c => c.kind === 'dependenciesRoot'));
		assert.ok(projChildren.some(c => c.kind === 'propertiesRoot'));
		assert.ok(projChildren.some(c => c.kind === 'directory' && c.label === 'Services'));
		assert.ok(!projChildren.some(c => c.label === 'bin' || c.label === 'obj'), 'bin/ and obj/ must be excluded');

		const depRoot = projChildren.find(c => c.kind === 'dependenciesRoot');
		const depCats = provider.getChildren(depRoot);
		assert.deepEqual(depCats.map(c => c.kind), ['frameworksGroup', 'packagesGroup', 'projectRefsGroup', 'analyzersGroup']);

		// Frameworks
		const fwItems = provider.getChildren(depCats[0]);
		assert.equal(fwItems[0].label, 'Microsoft.NETCore.App');

		// Direct -> Transitive NuGet packages
		const directPkgs = provider.getChildren(depCats[1]);
		const dapperNode = directPkgs.find(p => p.label === 'Dapper');
		assert.ok(dapperNode);
		const transitive = provider.getChildren(dapperNode);
		assert.equal(transitive.length, 1);
		assert.equal(transitive[0].label, 'System.Data.Common');

		// Roslyn Analyzers
		const analyzerGroups = provider.getChildren(depCats[3]);
		assert.equal(analyzerGroups.length, 1);
		const analyzerDlls = provider.getChildren(analyzerGroups[0]);
		assert.equal(analyzerDlls[0].label, 'Meziantou.Analyzer');

		// Properties -> launchSettings profiles
		const propsNode = projChildren.find(c => c.kind === 'propertiesRoot');
		const profiles = provider.getChildren(propsNode);
		assert.equal(profiles[0].label, 'CLI');

		// Verify getTreeItem produces valid TreeItem with command for files
		const servicesDir = projChildren.find(c => c.label === 'Services');
		const serviceFiles = provider.getChildren(servicesDir);
		const engineTreeItem = provider.getTreeItem(serviceFiles[0]);
		assert.equal(engineTreeItem.command.command, 'awacode.csharp.solutionExplorer.openFile');

		mod.deactivate();
	} finally {
		rmSync(tempWs, { recursive: true, force: true });
	}
});

test('8. Multi-framework Test Discovery (xUnit/NUnit/MSTest), TRX XML Parser + Stack Frames, Test Explorer & CodeLens', async () => {
	const tempWs = mkdtempSync(join(tmpdir(), 'awa-tests-'));
	try {
		const testDir = join(tempWs, 'tests', 'Suite.Tests');
		mkdirSync(testDir, { recursive: true });
		writeFileSync(join(testDir, 'Suite.Tests.csproj'), `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework><IsTestProject>true</IsTestProject></PropertyGroup>
  <ItemGroup><PackageReference Include="xunit" Version="2.9.3" /></ItemGroup>
</Project>`);

		const xunitFile = join(testDir, 'MathTests.cs');
		const xunitSource = [
			'using Xunit;',
			'',
			'namespace Suite.Tests;',
			'',
			'public sealed class MathTests',
			'{',
			'    [Fact]',
			'    public void AddsCorrectly()',
			'    {',
			'        Assert.Equal(4, 2 + 2);',
			'    }',
			'',
			'    [Theory]',
			'    [InlineData(1, 2)]',
			'    [InlineData(3, 4)]',
			'    public void Multiplies(int a, int b)',
			'    {',
			'        Assert.True(a * b > 0);',
			'    }',
			'}',
			'',
		].join('\n');
		writeFileSync(xunitFile, xunitSource);

		const nunitFile = join(testDir, 'NUnitSampleTests.cs');
		writeFileSync(nunitFile, [
			'using NUnit.Framework;',
			'namespace Suite.Tests.Legacy;',
			'public class NUnitSampleTests',
			'{',
			'    [Test]',
			'    public void ShouldVerifyNUnit() { }',
			'    [TestCase(10)]',
			'    public void ShouldVerifyTestCase(int v) { }',
			'}',
		].join('\n'));

		const mstestFile = join(testDir, 'MsSampleTests.cs');
		writeFileSync(mstestFile, [
			'using Microsoft.VisualStudio.TestTools.UnitTesting;',
			'namespace Suite.Tests.Ms;',
			'[TestClass]',
			'public class MsSampleTests',
			'{',
			'    [TestMethod]',
			'    public void ShouldVerifyMsTest() { }',
			'}',
		].join('\n'));

		const host = createMockVsCodeHost({ workspaceRoot: tempWs, mode: 'full-vscode' });
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);
		await api.ready;

		const discovered = api.testManager.getDiscoveredTests();
		assert.equal(discovered.length, 5);
		const addsTest = discovered.find(t => t.methodName === 'AddsCorrectly');
		assert.equal(addsTest.framework, 'xunit');
		assert.equal(addsTest.line, 8);
		assert.equal(addsTest.fqn, 'Suite.Tests.MathTests.AddsCorrectly');

		const multTest = discovered.find(t => t.methodName === 'Multiplies');
		assert.equal(multTest.isParameterized, true);
		assert.equal(multTest.dataCaseCount, 2);

		assert.equal(discovered.find(t => t.methodName === 'ShouldVerifyNUnit').framework, 'nunit');
		assert.equal(discovered.find(t => t.methodName === 'ShouldVerifyMsTest').framework, 'mstest');

		// Parse realistic TRX XML (Passed, Failed with Unix & Windows stack frames, NotExecuted)
		const sampleTrx = `<?xml version="1.0" encoding="utf-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <TestDefinitions>
    <UnitTest id="id-1" name="Suite.Tests.MathTests.AddsCorrectly">
      <TestMethod className="Suite.Tests.MathTests, Suite.Tests" name="AddsCorrectly" />
    </UnitTest>
    <UnitTest id="id-2" name="Suite.Tests.MathTests.Multiplies">
      <TestMethod className="Suite.Tests.MathTests" name="Multiplies" />
    </UnitTest>
    <UnitTest id="id-3" name="Suite.Tests.Ms.MsSampleTests.ShouldVerifyMsTest">
      <TestMethod className="Suite.Tests.Ms.MsSampleTests" name="ShouldVerifyMsTest" />
    </UnitTest>
  </TestDefinitions>
  <Results>
    <UnitTestResult testId="id-1" testName="AddsCorrectly" outcome="Passed" duration="00:00:00.0150000" />
    <UnitTestResult testId="id-2" testName="Multiplies(3, 4)" outcome="Failed" duration="00:00:00.0420000">
      <Output>
        <ErrorInfo>
          <Message>Assert.True() Failure: Expected &lt;true&gt;</Message>
          <StackTrace>   at Suite.Tests.MathTests.Multiplies(Int32 a, Int32 b) in /repo/tests/MathTests.cs:line 18
   at Suite.Tests.Helper.Check() in C:\\repo\\tests\\Helper.cs:line 99</StackTrace>
        </ErrorInfo>
      </Output>
    </UnitTestResult>
    <UnitTestResult testId="id-3" testName="ShouldVerifyMsTest" outcome="NotExecuted" duration="00:00:00.0000000" />
  </Results>
  <ResultSummary outcome="Failed">
    <Counters total="3" executed="2" passed="1" failed="1" />
  </ResultSummary>
</TestRun>`;

		const trx = api.parsers.parseTrxXml(sampleTrx);
		assert.equal(trx.total, 3);
		assert.equal(trx.passed, 1);
		assert.equal(trx.failed, 1);
		assert.equal(trx.skipped, 1);
		const failedCase = trx.results.find(r => r.outcome === 'failed');
		assert.equal(failedCase.durationMs, 42);
		assert.equal(failedCase.errorMessage, 'Assert.True() Failure: Expected <true>');
		assert.equal(failedCase.stackFrames.length, 2);
		assert.equal(failedCase.stackFrames[0].filePath, '/repo/tests/MathTests.cs');
		assert.equal(failedCase.stackFrames[0].line, 18);
		assert.equal(failedCase.stackFrames[1].filePath, 'C:\\repo\\tests\\Helper.cs');
		assert.equal(failedCase.stackFrames[1].line, 99);

		// Ingest TRX into live TestManager -> verify Test Explorer TreeView & Test CodeLens update!
		api.testManager.ingestTrxReport(trx);

		const projNodes = api.testExplorer.getChildren();
		assert.equal(projNodes.length, 1);
		assert.equal(projNodes[0].label, 'Suite.Tests');
		assert.ok(projNodes[0].description.includes('✓1'));
		assert.ok(projNodes[0].description.includes('✗1'));

		const nsNodes = api.testExplorer.getChildren(projNodes[0]);
		const mainNs = nsNodes.find(n => n.label === 'Suite.Tests');
		const clsNodes = api.testExplorer.getChildren(mainNs);
		const methodNodes = api.testExplorer.getChildren(clsNodes[0]);
		assert.equal(methodNodes.length, 2);
		assert.equal(methodNodes[0].iconId, 'pass');
		assert.equal(methodNodes[1].iconId, 'error');
		assert.equal(methodNodes[1].contextValue, 'csharpTestFailedMethodNode');

		// Failed method expands into clickable stack frame nodes & openStackFrame jumps via vscode.open!
		const frameNodes = api.testExplorer.getChildren(methodNodes[1]);
		assert.equal(frameNodes.length, 2);
		assert.equal(frameNodes[0].kind, 'stackFrame');
		assert.equal(frameNodes[0].filePath, '/repo/tests/MathTests.cs');
		assert.equal(frameNodes[0].line, 18);

		const jumpRes = await host.mockVscode.commands.executeCommand('awacode.csharp.test.openStackFrame', frameNodes[0]);
		assert.equal(jumpRes.ok, true);
		assert.equal(jumpRes.openedVia, 'vscode.open');
		assert.equal(jumpRes.filePath, '/repo/tests/MathTests.cs');
		assert.equal(jumpRes.line, 18);
		assert.equal(host.vscodeOpenCalls.length, 1);
		assert.equal(host.vscodeOpenCalls[0].opts.selection.start.line, 17);

		// Verify Test CodeLens emits ▶ 运行测试 / 🐞 调试测试 (with live pass/fail badges!)
		assert.equal(host.registeredCodeLensProviders.length, 1);
		const doc = host.makeDocument(xunitFile, xunitSource, 'csharp');
		const lenses = api.testCodeLens.provideCodeLenses(doc);
		// 1 class (2 lenses) + 2 methods (4 lenses) = 6 CodeLenses
		assert.equal(lenses.length, 6);
		assert.equal(lenses[0].command.title, '▶ 运行测试');
		assert.equal(lenses[1].command.title, '🐞 调试测试');
		assert.ok(lenses[2].command.title.includes('✓ 运行测试 (15ms)'));
		assert.ok(lenses[4].command.title.includes('✗ 运行测试 (42ms)'));

		mod.deactivate();
	} finally {
		rmSync(tempWs, { recursive: true, force: true });
	}
});

test('9. Real NuGet v3 Search, Outdated Check & CPM Directory.Packages.props Add/Upgrade/Remove against loopback HTTP server', async () => {
	// Spin up real local loopback HTTP server simulating NuGet v3 Search + FlatContainer APIs
	const server = http.createServer((req, res) => {
		const url = new URL(req.url, 'http://127.0.0.1');
		res.setHeader('Content-Type', 'application/json');

		if (url.pathname === '/query') {
			const q = (url.searchParams.get('q') ?? '').toLowerCase();
			const catalog = [
				{
					id: 'Humanizer.Core',
					version: '2.14.1',
					description: 'Humanizer meets all your .NET needs for manipulating strings and dates',
					authors: ['Mehdi Khalili'],
					totalDownloads: 95_400_000,
					verified: true,
					versions: [{ version: '2.14.0' }, { version: '2.14.1' }],
				},
				{
					id: 'Serilog',
					version: '4.3.0',
					description: 'Simple .NET logging with fully-structured events',
					authors: ['Serilog Contributors'],
					totalDownloads: 1_200_000_000,
					verified: true,
					versions: [{ version: '4.2.0' }, { version: '4.3.0' }],
				},
			];
			const matched = catalog.filter(p => p.id.toLowerCase().includes(q));
			res.end(JSON.stringify({ data: matched }));
			return;
		}

		if (url.pathname === '/v3-flatcontainer/serilog/index.json') {
			res.end(JSON.stringify({ versions: ['4.1.0', '4.2.0', '4.3.0', '5.0.0-preview.1'] }));
			return;
		}
		if (url.pathname === '/v3-flatcontainer/humanizer.core/index.json') {
			res.end(JSON.stringify({ versions: ['2.13.14', '2.14.1'] }));
			return;
		}

		res.statusCode = 404;
		res.end(JSON.stringify({ error: 'Not Found' }));
	});

	await new Promise(resolveListen => server.listen(0, '127.0.0.1', resolveListen));
	const port = server.address().port;
	const searchUrl = `http://127.0.0.1:${port}/query`;
	const flatContainerUrl = `http://127.0.0.1:${port}/v3-flatcontainer`;

	const tempWs = mkdtempSync(join(tmpdir(), 'awa-nuget-cpm-'));
	try {
		const projDir = join(tempWs, 'src', 'OrderApi');
		mkdirSync(projDir, { recursive: true });
		const propsPath = join(tempWs, 'Directory.Packages.props');
		const csprojPath = join(projDir, 'OrderApi.csproj');
		const nugetConfigPath = join(tempWs, 'nuget.config');

		writeFileSync(nugetConfigPath, `<configuration>
  <packageSources>
    <clear />
    <add key="local-mirror" value="http://127.0.0.1:${port}/v3/index.json" />
  </packageSources>
</configuration>`);

		writeFileSync(propsPath, `<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="Serilog" Version="4.2.0" />
  </ItemGroup>
</Project>
`);

		writeFileSync(csprojPath, `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Serilog" />
  </ItemGroup>
</Project>
`);

		const host = createMockVsCodeHost({
			workspaceRoot: tempWs,
			mode: 'full-vscode',
			initialConfig: {
				'awacode.csharp.nuget.searchUrl': searchUrl,
				'awacode.csharp.nuget.flatContainerUrl': flatContainerUrl,
			},
		});
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);

		// 9a. nuget.config parsing
		const discoveredSources = api.nuget.discoverNuGetConfigSources([tempWs]);
		assert.equal(discoveredSources.sources.length, 1);
		assert.equal(discoveredSources.sources[0].name, 'local-mirror');

		// 9b. Live NuGet v3 Search + CPM-aware install of Humanizer.Core
		const installRes = await host.mockVscode.commands.executeCommand('awacode.csharp.nuget.searchAndInstall', {
			query: 'Humanizer',
			projectPath: csprojPath,
			workspaceRoot: tempWs,
			nonInteractive: true,
		});
		assert.equal(installRes.ok, true);
		assert.equal(installRes.mode, 'cpm-xml');
		assert.equal(installRes.packageId, 'Humanizer.Core');
		assert.equal(installRes.version, '2.14.1');

		const propsAfterAdd = readFileSync(propsPath, 'utf8');
		const csprojAfterAdd = readFileSync(csprojPath, 'utf8');
		assert.ok(propsAfterAdd.includes('<PackageVersion Include="Humanizer.Core" Version="2.14.1" />'));
		assert.ok(csprojAfterAdd.includes('<PackageReference Include="Humanizer.Core" />'), 'CPM .csproj reference must be versionless');

		// 9c. Check Outdated -> detects Serilog 4.2.0 -> 4.3.0 (ignoring 5.0.0-preview.1!) and upgrades CPM
		const outdatedRes = await host.mockVscode.commands.executeCommand('awacode.csharp.nuget.checkOutdated', {
			workspaceRoot: tempWs,
			upgradePackageId: 'Serilog',
			nonInteractive: true,
		});
		assert.equal(outdatedRes.ok, true);
		assert.equal(outdatedRes.outdatedCount, 1);
		assert.equal(outdatedRes.outdated[0].id, 'Serilog');
		assert.equal(outdatedRes.outdated[0].latestVersion, '4.3.0');
		assert.equal(outdatedRes.upgraded.length, 1);
		assert.ok(readFileSync(propsPath, 'utf8').includes('<PackageVersion Include="Serilog" Version="4.3.0" />'));

		// 9d. CPM-aware Remove -> strips from .csproj AND prunes unused <PackageVersion> from Directory.Packages.props
		const rmRes = await host.mockVscode.commands.executeCommand('awacode.csharp.nuget.removePackage', {
			projectPath: csprojPath,
			packageId: 'Humanizer.Core',
			workspaceRoot: tempWs,
		});
		assert.equal(rmRes.ok, true);
		assert.equal(rmRes.removedFromProject, true);
		assert.equal(rmRes.prunedFromCpm, true);
		assert.ok(!readFileSync(csprojPath, 'utf8').includes('Humanizer.Core'));
		assert.ok(!readFileSync(propsPath, 'utf8').includes('Humanizer.Core'));

		mod.deactivate();
	} finally {
		server.close();
		rmSync(tempWs, { recursive: true, force: true });
	}
});

test('10. Dual-Host Compatibility & Live 3-Piece Status Bar (Strict Minimal AwA.Code Bridge vs Full VS Code Host)', async () => {
	const tempWs = mkdtempSync(join(tmpdir(), 'awa-dualhost-'));
	try {
		mkdirSync(join(tempWs, 'src', 'DemoApp', 'Services'), { recursive: true });
		writeFileSync(join(tempWs, 'Demo.slnx'), `<Solution><Folder Name="/src/"><Project Path="src/DemoApp/DemoApp.csproj" /></Folder></Solution>`);
		writeFileSync(join(tempWs, 'src', 'DemoApp', 'DemoApp.csproj'), `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><RootNamespace>Demo.App</RootNamespace></PropertyGroup><ItemGroup><PackageReference Include="Serilog" Version="4.2.0" /></ItemGroup></Project>`);

		// 10a. Strict Minimal AwA.Code Bridge (optional UI RPCs throw!) -> 0 crashes, all 50 commands active!
		const minHost = createMockVsCodeHost({ workspaceRoot: tempWs, mode: 'strict-minimal' });
		const minMod = loadBuiltExtensionWithMockVsCode(minHost.mockVscode);
		const minApi = minMod.activate(minHost.context);

		assert.equal(minHost.commands.size, 50);
		assert.equal(minApi.getSettings().inlayHints.enableInlayHintsForLiteralParameters, true);
		assert.equal(minApi.getSettings().inlayHints.enableInlayHintsForLambdaParameterTypes, true);
		assert.equal(minApi.capabilities.treeViews, false);
		assert.equal(minApi.capabilities.statusBar, false);
		assert.equal(minApi.capabilities.codeLens, false);
		assert.equal(minApi.capabilities.debugProvider, false);
		assert.equal(minApi.statusBar.getSnapshot().attachedCount, 0);

		const itemRes = await minHost.mockVscode.commands.executeCommand('awacode.csharp.newItem', {
			templateId: 'record',
			name: 'BillingRecord',
			directory: join(tempWs, 'src', 'DemoApp', 'Services'),
		});
		assert.equal(itemRes.ok, true);
		assert.equal(itemRes.namespaceName, 'Demo.App.Services');

		const assetsRes = await minHost.mockVscode.commands.executeCommand('awacode.csharp.generateAssets', {
			workspaceRoot: tempWs,
			nonInteractive: true,
		});
		assert.equal(assetsRes.ok, true);
		assert.equal(assetsRes.written.length, 2);
		minMod.deactivate();

		// 10b. Full VS Code-Capable Host -> all C# Dev Kit UIs register + 3-Piece Status Bar reacts live!
		const fullHost = createMockVsCodeHost({ workspaceRoot: tempWs, mode: 'full-vscode' });
		const fullMod = loadBuiltExtensionWithMockVsCode(fullHost.mockVscode);
		const fullApi = fullMod.activate(fullHost.context);
		await fullApi.ready;

		assert.equal(fullHost.commands.size, 51); // 50 extension commands + built-in mock vscode.open
		assert.equal(fullApi.capabilities.treeViews, true);
		assert.equal(fullApi.capabilities.statusBar, true);
		assert.equal(fullApi.capabilities.codeLens, true);
		assert.equal(fullApi.capabilities.debugProvider, true);
		assert.equal(fullApi.capabilities.outputChannel, true);

		assert.equal(fullHost.registeredTreeViews.has('awacode.csharp.solutionExplorer'), true);
		assert.equal(fullHost.registeredTreeViews.has('awacode.csharp.testExplorer'), true);
		assert.equal(fullHost.createdStatusBarItems.length, 3);

		// Verify 3-piece status bar initial texts matching VS Code C# Dev Kit 1:1
		let sb = fullApi.statusBar.getSnapshot();
		assert.equal(sb.attachedCount, 3);
		assert.equal(sb.configurationText, 'Debug Any CPU');
		assert.equal(sb.solutionText, '解决方案: Demo.slnx (项目: 1)');
		assert.equal(sb.doctorText, 'C# Doctor');

		// Switch configuration to Release + net11.0 -> Status Bar updates live!
		await fullHost.mockVscode.commands.executeCommand('awacode.csharp.selectConfiguration', {
			configuration: 'Release',
			targetFramework: 'net11.0',
			workspaceRoot: tempWs,
			nonInteractive: true,
		});
		sb = fullApi.statusBar.getSnapshot();
		assert.equal(sb.configurationText, 'Release Any CPU (net11.0)');

		// Build diagnostics update -> C# Doctor shows ⊗ 2 ⚠ 3
		fullApi.statusBar.updateDiagnostics(2, 3);
		assert.equal(fullApi.statusBar.getSnapshot().doctorText, 'C# Doctor ⊗ 2 ⚠ 3');

		// Doctor run updates status bar health cleanly
		const docRes = await fullHost.mockVscode.commands.executeCommand('awacode.csharp.doctor', {
			workspaceRoot: tempWs,
			nonInteractive: true,
		});
		assert.equal(docRes.ok, true);
		assert.ok(['healthy', 'degraded', 'missing-sdk'].includes(docRes.report.health));

		fullMod.deactivate();
	} finally {
		rmSync(tempWs, { recursive: true, force: true });
	}
});

test('11. .NET Project & Solution Scaffolding Wizard (newProject, newSolution, add/remove project, generateEditorConfig)', async () => {
	const tempWs = mkdtempSync(join(tmpdir(), 'awa-wizard-'));
	try {
		mkdirSync(join(tempWs, 'src', 'Payments'), { recursive: true });
		mkdirSync(join(tempWs, 'tests', 'Payments.Tests'), { recursive: true });
		const paymentsCsproj = join(tempWs, 'src', 'Payments', 'Payments.csproj');
		const testsCsproj = join(tempWs, 'tests', 'Payments.Tests', 'Payments.Tests.csproj');
		writeFileSync(paymentsCsproj, '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>\n');
		writeFileSync(testsCsproj, '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><IsTestProject>true</IsTestProject></PropertyGroup></Project>\n');

		const host = createMockVsCodeHost({ workspaceRoot: tempWs, mode: 'full-vscode' });
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);

		// 11a. Parse tabular `dotnet new list` output + live template discovery
		const sampleListOutput = [
			'These templates matched your input:',
			'',
			'Template Name                                 Short Name       Language    Tags',
			'--------------------------------------------  ---------------  ----------  -------------------',
			'Console App                                   console          [C#],F#,VB  Common/Console',
			'Class Library                                 classlib         [C#],F#,VB  Common/Library',
			'ASP.NET Core Web API                          webapi           [C#]        Web/WebAPI',
			'F# Only Template                              fsdemo           F#          Common/FSharp',
			'xUnit Test Project                            xunit            [C#],F#,VB  Test/xUnit',
		].join('\n');
		const parsedList = api.parsers.parseDotnetNewListOutput(sampleListOutput);
		assert.equal(parsedList.length, 4);
		assert.deepEqual(parsedList.map(t => t.shortName), ['console', 'classlib', 'webapi', 'xunit']);
		assert.equal(parsedList[3].isTestTemplate, true);

		// Real live `dotnet new list` discovery when dotnet SDK is installed on this host
		const detectedDotnet = api.tooling.detectCSharpTooling().dotnet;
		if (detectedDotnet.available && detectedDotnet.path) {
			const liveTemplates = await api.scaffolding.discoverDotnetTemplates(detectedDotnet.path);
			assert.ok(liveTemplates.templates.length >= 9);
			assert.ok(liveTemplates.templates.some(t => t.shortName === 'console'));
			assert.ok(liveTemplates.templates.some(t => t.shortName === 'webapi'));
		}

		// 11b. Create new .slnx solution cleanly
		const newSlnRes = await host.mockVscode.commands.executeCommand('awacode.csharp.newSolution', {
			name: 'Commerce',
			format: 'slnx',
			directory: tempWs,
			includeWorkspaceProjects: false,
		});
		assert.equal(newSlnRes.ok, true);
		assert.equal(newSlnRes.filePath, join(tempWs, 'Commerce.slnx'));
		assert.ok(existsSync(newSlnRes.filePath));
		assert.equal(api.statusBar.getSnapshot().solutionText, '解决方案: Commerce.slnx (项目: 0)');

		// Also verify .sln creation works cleanly
		const newClassicSln = await host.mockVscode.commands.executeCommand('awacode.csharp.newSolution', {
			name: 'LegacyCommerce',
			format: 'sln',
			directory: tempWs,
		});
		assert.equal(newClassicSln.ok, true);
		assert.ok(readFileSync(newClassicSln.filePath, 'utf8').includes('Microsoft Visual Studio Solution File'));

		// Switch back to Commerce.slnx & exercise addProjectToSolution + removeProjectFromSolution!
		await host.mockVscode.commands.executeCommand('awacode.csharp.selectSolution', {
			solutionPath: newSlnRes.filePath,
			workspaceRoot: tempWs,
		});

		const addRes1 = await host.mockVscode.commands.executeCommand('awacode.csharp.addProjectToSolution', {
			solutionPath: newSlnRes.filePath,
			projectPath: paymentsCsproj,
			workspaceRoot: tempWs,
		});
		assert.equal(addRes1.ok, true);
		assert.equal(addRes1.method, 'slnx-xml');

		const addRes2 = await host.mockVscode.commands.executeCommand('awacode.csharp.addProjectToSolution', {
			solutionPath: newSlnRes.filePath,
			projectPath: testsCsproj,
			workspaceRoot: tempWs,
		});
		assert.equal(addRes2.ok, true);
		const slnxAfterAdd = readFileSync(newSlnRes.filePath, 'utf8');
		assert.ok(slnxAfterAdd.includes('src/Payments/Payments.csproj'));
		assert.ok(slnxAfterAdd.includes('tests/Payments.Tests/Payments.Tests.csproj'));
		assert.equal(api.statusBar.getSnapshot().solutionText, '解决方案: Commerce.slnx (项目: 2)');

		const rmRes = await host.mockVscode.commands.executeCommand('awacode.csharp.removeProjectFromSolution', {
			solutionPath: newSlnRes.filePath,
			projectPath: testsCsproj,
			workspaceRoot: tempWs,
		});
		assert.equal(rmRes.ok, true);
		assert.ok(!readFileSync(newSlnRes.filePath, 'utf8').includes('Payments.Tests.csproj'));
		assert.equal(api.statusBar.getSnapshot().solutionText, '解决方案: Commerce.slnx (项目: 1)');

		// 11c. newProject wizard dryRun verifies smart src/ vs tests/ placement + template resolution
		const newProjDry = await host.mockVscode.commands.executeCommand('awacode.csharp.newProject', {
			template: 'webapi',
			name: 'Payments.Api',
			workspaceRoot: tempWs,
			dryRun: true,
		});
		assert.equal(newProjDry.ok, true);
		assert.equal(newProjDry.projectDirectory, join(tempWs, 'src', 'Payments.Api'));

		const newTestDry = await host.mockVscode.commands.executeCommand('awacode.csharp.newProject', {
			template: 'xunit',
			name: 'Payments.Api.Tests',
			workspaceRoot: tempWs,
			dryRun: true,
			skipTemplateDiscovery: true,
		});
		assert.equal(newTestDry.ok, true);
		assert.equal(newTestDry.projectDirectory, join(tempWs, 'tests', 'Payments.Api.Tests'));

		// 11d. generateEditorConfig creates comprehensive Roslyn .editorconfig and skips overwrite unless requested
		const ecRes = await host.mockVscode.commands.executeCommand('awacode.csharp.generateEditorConfig', {
			workspaceRoot: tempWs,
			nonInteractive: true,
		});
		assert.equal(ecRes.ok, true);
		assert.equal(ecRes.written, true);
		const ecPath = join(tempWs, '.editorconfig');
		assert.ok(existsSync(ecPath));
		const ecContent = readFileSync(ecPath, 'utf8');
		assert.ok(ecContent.includes('root = true'));
		assert.ok(ecContent.includes('csharp_style_namespace_declarations = file_scoped:suggestion'));
		assert.ok(ecContent.includes('dotnet_sort_system_directives_first = true'));
		assert.ok(ecContent.includes('dotnet_naming_rule.interfaces_begin_with_i.severity = suggestion'));

		const ecSkip = await host.mockVscode.commands.executeCommand('awacode.csharp.generateEditorConfig', {
			workspaceRoot: tempWs,
			nonInteractive: true,
		});
		assert.equal(ecSkip.ok, true);
		assert.equal(ecSkip.written, false);
		assert.equal(ecSkip.skipped, true);

		mod.deactivate();
	} finally {
		rmSync(tempWs, { recursive: true, force: true });
	}
});

test('12. Large-workspace Performance: Default-Collapsed Test Explorer, Indexed O(1) Lookups (5,000 tests / 200 classes), Debounced Refreshes & Non-Test Project Skipping', async () => {
	const tempWs = mkdtempSync(join(tmpdir(), 'awa-perf-'));
	try {
		// Non-test project containing a [Fact]-like method must be skipped during test discovery.
		mkdirSync(join(tempWs, 'src', 'HugeLib'), { recursive: true });
		writeFileSync(
			join(tempWs, 'src', 'HugeLib', 'HugeLib.csproj'),
			'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>'
		);
		writeFileSync(
			join(tempWs, 'src', 'HugeLib', 'NotTests.cs'),
			'using Xunit;\nnamespace HugeLib;\npublic class NotTests { [Fact] public void ShouldBeSkipped() {} }\n'
		);

		const host = createMockVsCodeHost({ workspaceRoot: tempWs, mode: 'full-vscode' });
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);
		await api.ready;

		// Only production project exists -> 0 tests discovered (did not scan non-test project!)
		assert.equal(api.testManager.getDiscoveredTests().length, 0);

		// Populate 5,000 synthetic tests across 2 projects, 20 namespaces, 200 classes
		const synthetic = [];
		for (let p = 0; p < 2; p++) {
			const projectName = `BigSuite.P${p}.Tests`;
			const projectPath = join(tempWs, 'tests', projectName, `${projectName}.csproj`);
			for (let n = 0; n < 10; n++) {
				const ns = `${projectName}.Area${String(n).padStart(2, '0')}`;
				for (let c = 0; c < 10; c++) {
					const className = `Feature${String(c).padStart(3, '0')}Tests`;
					const filePath = join(tempWs, 'tests', projectName, `${className}.cs`);
					for (let m = 0; m < 25; m++) {
						const methodName = `Case_${String(m).padStart(2, '0')}`;
						const fqn = `${ns}.${className}.${methodName}`;
						synthetic.push({
							id: `${projectPath}::${fqn}`,
							fqn,
							projectName,
							projectPath,
							filePath,
							line: 10 + m * 4,
							classLine: 5,
							namespace: ns,
							className,
							methodName,
							framework: 'xunit',
							isParameterized: false,
							dataCaseCount: 0,
							attributes: ['Fact'],
						});
					}
				}
			}
		}
		assert.equal(synthetic.length, 5000);

		// Verify rapid state updates coalesce into a single debounced tree refresh
		let refreshEvents = 0;
		api.testExplorer.onDidChangeTreeData(() => {
			refreshEvents++;
		});

		api.testManager.setDiscoveredTests(synthetic);
		for (let i = 0; i < 40; i++) {
			api.testManager.setTestState({
				fqn: synthetic[i].fqn,
				outcome: i % 5 === 0 ? 'failed' : 'passed',
				durationMs: 3,
				errorMessage: null,
				stackFrames: [],
				lastRunAt: 1,
			});
		}
		await new Promise(r => setTimeout(r, 150));
		assert.equal(refreshEvents, 1, 'Rapid discovery + 40 state updates must coalesce into 1 debounced tree refresh');

		const buildCountBefore = api.testExplorer.indexBuildCount;
		const startMs = performance.now();
		const projNodes = api.testExplorer.getChildren();
		assert.equal(projNodes.length, 2);
		assert.ok(projNodes.every(p => p.collapsible === 'collapsed'), 'Large multi-project suite must default Project nodes to collapsed');
		assert.ok(projNodes[0].description.includes('✓32'));
		assert.ok(projNodes[0].description.includes('✗8'));

		let visitedMethods = 0;
		for (const p of projNodes) {
			const nsNodes = api.testExplorer.getChildren(p);
			assert.equal(nsNodes.length, 10);
			assert.ok(nsNodes.every(ns => ns.collapsible === 'collapsed'), 'Large suite must default Namespace nodes to collapsed');
			for (const ns of nsNodes) {
				const clsNodes = api.testExplorer.getChildren(ns);
				assert.equal(clsNodes.length, 10);
				assert.ok(clsNodes.every(c => c.collapsible === 'collapsed'), 'Class nodes must default to collapsed');
				for (const cls of clsNodes) {
					const methods = api.testExplorer.getChildren(cls);
					assert.equal(methods.length, 25);
					visitedMethods += methods.length;
				}
			}
		}
		const elapsedMs = performance.now() - startMs;
		assert.equal(visitedMethods, 5000);
		assert.equal(api.testExplorer.indexBuildCount - buildCountBefore, 1, 'Hierarchy index must be built once across full traversal');
		assert.ok(elapsedMs < 1000, `Full 5,000-test tree traversal took ${elapsedMs.toFixed(1)}ms`);

		mod.deactivate();
	} finally {
		rmSync(tempWs, { recursive: true, force: true });
	}
});
