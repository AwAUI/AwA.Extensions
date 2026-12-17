import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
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
const vsixPath = join(repoRoot, 'artifacts', 'awacode.go-0.1.0.vsix');
const shaPath = `${vsixPath}.sha256`;
const catalogPath = join(repoRoot, 'artifacts', 'catalog.json');

function createMockVsCodeHost(options = {}) {
	const mode = options.mode ?? 'strict-minimal';
	const isFull = mode === 'full-vscode';
	const workspaceRoot = options.workspaceRoot ?? null;
	const commands = new Map();
	const openDocs = new Map();
	const configValues = new Map(Object.entries(options.initialConfig ?? {}));
	const workspaceStateMap = new Map();
	const globalStateMap = new Map();
	const createdStatusBarItems = [];
	const registeredDebugProviders = new Map();
	let activeEditor = null;
	let appliedEditCount = 0;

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

	class ThemeColor {
		constructor(id) {
			this.id = id;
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

	function makeDocument(filePath, content, languageId = 'go') {
		const uri = makeUri(filePath);
		let text = content;
		let version = 1;
		const getLines = () => text.split(/\r?\n/);

		const doc = {
			uri,
			fileName: filePath,
			languageId,
			get version() { return version; },
			get lineCount() { return getLines().length; },
			getText(range) {
				if (!range) return text;
				return text.slice(doc.offsetAt(range.start), doc.offsetAt(range.end));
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
				const parts = text.slice(0, clamped).split('\n');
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
		activeEditor = { document: doc, selection: sel, selections: [sel] };
		return activeEditor;
	}

	const mockVscode = {
		Uri: {
			file: makeUri,
			parse(str) { return makeUri(str.replace(/^file:\/\//, '')); },
		},
		Position,
		Range,
		Selection,
		WorkspaceEdit,
		ConfigurationTarget: { Global: 1, Workspace: 2, WorkspaceFolder: 3 },
		StatusBarAlignment: { Left: 1, Right: 2 },
		...(isFull ? { ThemeColor } : {}),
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
						if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadConfiguration.$updateConfigurationOption');
						const full = section ? `${section}.${key}` : key;
						configValues.set(full, value);
					},
				};
			},
			onDidChangeConfiguration() { return { dispose() {} }; },
			async openTextDocument(uriOrPath) {
				const fsPath = typeof uriOrPath === 'string' ? uriOrPath : uriOrPath.fsPath;
				const key = makeUri(fsPath).toString();
				if (openDocs.has(key)) return openDocs.get(key);
				const content = existsSync(fsPath) ? readFileSync(fsPath, 'utf8') : '';
				const lang = fsPath.endsWith('.go') ? 'go' : (fsPath.endsWith('go.mod') ? 'gomod' : 'json');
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
			get activeTextEditor() { return activeEditor; },
			get visibleTextEditors() { return activeEditor ? [activeEditor] : []; },
			async showTextDocument(doc) { return setActiveDocument(doc, 0, 0); },
			async showQuickPick(items) {
				const resolved = await items;
				return resolved[0];
			},
			async showInputBox(opts) {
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
		},
		debug: {
			registerDebugConfigurationProvider(debugType, provider) {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadDebugService.$registerDebugConfigurationProvider');
				registeredDebugProviders.set(debugType, provider);
				return { dispose() { registeredDebugProviders.delete(debugType); } };
			},
			async startDebugging() {
				if (!isFull) throw new Error('[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadDebugService.$startDebugging');
				return true;
			},
		},
	};

	const makeMemento = backing => ({
		keys: () => [...backing.keys()],
		get: (key, defaultValue) => (backing.has(key) ? backing.get(key) : defaultValue),
		update: async (key, value) => { backing.set(key, value); },
	});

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
		createdStatusBarItems,
		registeredDebugProviders,
	};
}

function loadBuiltExtensionWithMockVsCode(mockVscode) {
	const req = createRequire(import.meta.url);
	const origLoad = Module._load;
	delete req.cache[distEntryPath];
	Module._load = function patchedLoad(request, parent, isMain) {
		if (request === 'vscode') return mockVscode;
		return origLoad.call(this, request, parent, isMain);
	};
	try {
		return req(distEntryPath);
	} finally {
		Module._load = origLoad;
	}
}

test('1. awacode.go v0.1.0 manifest, Go/gomod grammars, 30 snippets, gopls LSP, awa-delve, VSIX & catalog integrity', () => {
	const pkg = JSON.parse(readFileSync(join(extDir, 'package.json'), 'utf8'));
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'go');
	assert.equal(pkg.version, '0.1.0');
	assert.equal(pkg.license, 'MIT');
	assert.equal(pkg.main, './dist/extension.js');

	// Languages & grammars
	assert.deepEqual(pkg.contributes.languages.map(l => l.id), ['go', 'gomod', 'gosum']);
	assert.equal(pkg.contributes.grammars.length, 2);
	assert.equal(pkg.contributes.grammars[0].scopeName, 'source.go');
	assert.equal(pkg.contributes.grammars[1].scopeName, 'go.mod');

	// gopls LSP preset
	const gopls = pkg.contributes.awacode.languageServers.gopls;
	assert.ok(gopls, 'Missing gopls preset');
	assert.equal(gopls.command, 'gopls');
	assert.deepEqual(gopls.args, ['serve']);
	assert.deepEqual(gopls.languages, ['go', 'gomod']);

	// Task definitions, debuggers, submenus, settings & commands
	assert.equal(pkg.contributes.taskDefinitions[0].type, 'awa-go');
	assert.equal(pkg.contributes.debuggers[0].type, 'awa-delve');
	assert.ok(pkg.contributes.debuggers[0].configurationSnippets.length >= 3);
	assert.equal(pkg.contributes.submenus[0].label, 'Go 工具与测试');
	assert.ok(Object.keys(pkg.contributes.configuration.properties).length >= 12);

	const expectedCommands = [
		'awacode.go.testAll',
		'awacode.go.testPackage',
		'awacode.go.testAtCursor',
		'awacode.go.build',
		'awacode.go.run',
		'awacode.go.vet',
		'awacode.go.modTidy',
		'awacode.go.formatFile',
		'awacode.go.addStructTags',
		'awacode.go.inspectModule',
		'awacode.go.generateLaunchJson',
		'awacode.go.doctor',
	];
	assert.deepEqual(pkg.contributes.commands.map(c => c.command), expectedCommands);

	// Strict VsixPackageInspector compliance
	for (const kb of pkg.contributes.keybindings) {
		assert.ok(!/\bf9\b/i.test(kb.key ?? ''), `Keybinding must not bind F9: ${kb.command}`);
		assert.ok(!/\bf9\b/i.test(kb.mac ?? ''), `Mac keybinding must not bind F9: ${kb.command}`);
	}
	for (const item of pkg.contributes.menus.commandPalette) {
		assert.equal(item.submenu, undefined, 'commandPalette must not contain submenu');
	}
	for (const [menuId, entries] of Object.entries(pkg.contributes.menus)) {
		for (const entry of entries) {
			if (entry.group) {
				assert.match(entry.group, /^[^@]+(?:@-?\d+)?$/, `Invalid group '${entry.group}' in '${menuId}'`);
			}
		}
	}

	// Grammars & snippets checks
	const goGrammar = JSON.parse(readFileSync(join(extDir, 'syntaxes', 'go.tmLanguage.json'), 'utf8'));
	assert.equal(goGrammar.scopeName, 'source.go');
	assert.ok(JSON.stringify(goGrammar).includes('meta.struct-tag.go'));

	const gomodGrammar = JSON.parse(readFileSync(join(extDir, 'syntaxes', 'gomod.tmLanguage.json'), 'utf8'));
	assert.equal(gomodGrammar.scopeName, 'go.mod');

	const snippets = JSON.parse(readFileSync(join(extDir, 'snippets', 'go.code-snippets'), 'utf8'));
	const prefixes = new Set(Object.values(snippets).map(s => s.prefix));
	assert.ok(Object.keys(snippets).length >= 25, `Expected >= 25 snippets, got ${Object.keys(snippets).length}`);
	for (const reqPrefix of ['func', 'meth', 'iferr', 'errw', 'struct', 'iface', 'test', 'tbench', 'ttable', 'goroutine', 'select', 'defer', 'http', 'main', 'ctx']) {
		assert.ok(prefixes.has(reqPrefix), `Missing required Go snippet prefix: ${reqPrefix}`);
	}

	// Deterministic VSIX & catalog verification
	assert.ok(existsSync(vsixPath), `Missing VSIX: ${vsixPath}`);
	assert.ok(existsSync(shaPath), `Missing SHA-256: ${shaPath}`);
	const verified = packAllExtensions('verify');
	assert.equal(verified.ok, true);

	const zipEntries = execFileSync('unzip', ['-Z1', vsixPath], { encoding: 'utf8' })
		.trim()
		.split(/\r?\n/)
		.filter(Boolean);
	for (const reqEntry of [
		'[Content_Types].xml',
		'extension.vsixmanifest',
		'extension/package.json',
		'extension/dist/extension.js',
		'extension/syntaxes/go.tmLanguage.json',
		'extension/syntaxes/gomod.tmLanguage.json',
		'extension/snippets/go.code-snippets',
		'extension/language-configuration.json',
		'extension/icon.svg',
		'extension/README.md',
	]) {
		assert.ok(zipEntries.includes(reqEntry), `VSIX missing entry: ${reqEntry}`);
	}
	for (const entry of zipEntries) {
		assert.ok(!entry.startsWith('extension/src/'));
		assert.ok(!entry.startsWith('extension/test/'));
	}

	const catalog = JSON.parse(readFileSync(catalogPath, 'utf8'));
	const catGo = catalog.extensions.find(e => e.id === 'awacode.go');
	assert.ok(catGo, 'Missing awacode.go in artifacts/catalog.json');
	assert.equal(catGo.version, '0.1.0');
	assert.equal(catGo.vsixRelativePath, 'artifacts/awacode.go-0.1.0.vsix');
	assert.equal(catGo.commandCount, 12);
	assert.ok(catGo.capabilities.includes('languageServers'));
	assert.ok(catGo.capabilities.includes('debuggers'));
});

test('2. go.mod and go.work parser + workspace discovery', () => {
	const tempRoot = mkdtempSync(join(tmpdir(), 'awa-go-mod-'));
	try {
		mkdirSync(join(tempRoot, 'svc-a'), { recursive: true });
		mkdirSync(join(tempRoot, 'pkg-shared'), { recursive: true });

		writeFileSync(join(tempRoot, 'go.work'), [
			'go 1.23.2',
			'toolchain go1.23.2',
			'',
			'use (',
			'    ./svc-a',
			'    ./pkg-shared',
			')',
			'',
			'replace example.com/legacy => ./pkg-shared',
		].join('\n'));

		writeFileSync(join(tempRoot, 'svc-a', 'go.mod'), [
			'module github.com/acme/svc-a',
			'',
			'go 1.23.2',
			'toolchain go1.23.2',
			'',
			'require (',
			'    github.com/acme/pkg-shared v0.2.0',
			'    golang.org/x/sync v0.8.0 // indirect',
			')',
			'',
			'require github.com/google/uuid v1.6.0',
			'',
			'replace (',
			'    github.com/acme/pkg-shared => ../pkg-shared',
			'    example.com/old v1.0.0 => example.com/new v1.1.0',
			')',
			'',
			'exclude github.com/bad/dep v0.0.1',
			'',
			'retract [v0.1.0, v0.1.2] // accidental publish',
		].join('\n'));

		writeFileSync(join(tempRoot, 'pkg-shared', 'go.mod'), 'module github.com/acme/pkg-shared\n\ngo 1.23\n');

		const host = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'full-vscode' });
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);

		const snap = api.mod.discoverGoWorkspace([tempRoot]);
		assert.equal(snap.workFiles.length, 1);
		assert.equal(snap.workFiles[0].goVersion, '1.23.2');
		assert.equal(snap.workFiles[0].toolchain, 'go1.23.2');
		assert.deepEqual(snap.workFiles[0].uses.map(u => u.dir), ['./svc-a', './pkg-shared']);
		assert.equal(snap.workFiles[0].replaces.length, 1);

		assert.equal(snap.modules.length, 2);
		const svcMod = snap.modules.find(m => m.modulePath === 'github.com/acme/svc-a');
		assert.ok(svcMod);
		assert.equal(svcMod.goVersion, '1.23.2');
		assert.equal(svcMod.toolchain, 'go1.23.2');
		assert.equal(svcMod.requires.length, 3);
		assert.equal(svcMod.requires.filter(r => r.indirect).length, 1);
		assert.equal(svcMod.requires.find(r => r.path === 'golang.org/x/sync').indirect, true);
		assert.equal(svcMod.replaces.length, 2);
		assert.equal(svcMod.replaces[0].isLocal, true);
		assert.equal(svcMod.replaces[1].oldVersion, 'v1.0.0');
		assert.equal(svcMod.replaces[1].newVersion, 'v1.1.0');
		assert.equal(svcMod.excludes.length, 1);
		assert.equal(svcMod.retracts.length, 1);
		assert.equal(svcMod.retracts[0].low, 'v0.1.0');
		assert.equal(svcMod.retracts[0].high, 'v0.1.2');

		const enclosing = api.mod.findEnclosingGoModule(join(tempRoot, 'svc-a', 'internal', 'handler.go'), [tempRoot]);
		assert.equal(enclosing?.modulePath, 'github.com/acme/svc-a');

		mod.deactivate();
	} finally {
		rmSync(tempRoot, { recursive: true, force: true });
	}
});

test('3. Go AST-lite: Add Struct Tags (snake_case, existing tags, comments) & testAtCursor detection', () => {
	const host = createMockVsCodeHost({ mode: 'strict-minimal' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);

	// Acronym-aware snake_case conversion
	assert.equal(api.ast.toSnakeCase('UserID'), 'user_id');
	assert.equal(api.ast.toSnakeCase('HTTPServerURL'), 'http_server_url');
	assert.equal(api.ast.toSnakeCase('FirstName'), 'first_name');
	assert.equal(api.ast.convertFieldName('UserID', 'camelCase'), 'userId');
	assert.equal(api.ast.convertFieldName('UserID', 'kebab-case'), 'user-id');

	const goStructSrc = [
		'package models',
		'',
		'import "sync"',
		'',
		'type Account struct {',
		'\tsync.Mutex',
		'\tUserID        int64',
		'\tHTTPServerURL string // primary endpoint',
		'\tEmail         string `db:"email"`',
		'\tCustomName    string `json:"custom_name"`',
		'\tsecretToken   string',
		'}',
		'',
		'type Other struct {',
		'\tItemCount int',
		'}',
		'',
	].join('\n');

	// Cursor inside Account struct (line 6) should tag only Account exported untagged / non-json fields
	const tagged = api.ast.addStructTagsToText(goStructSrc, { cursorLine: 6 });
	assert.equal(tagged.changed, true);
	assert.equal(tagged.updatedFields, 3);
	assert.deepEqual(tagged.structsUpdated, ['Account']);
	assert.ok(tagged.text.includes('\tUserID        int64 `json:"user_id"`'));
	assert.ok(tagged.text.includes('\tHTTPServerURL string `json:"http_server_url"` // primary endpoint'));
	assert.ok(tagged.text.includes('\tEmail         string `db:"email" json:"email"`'));
	assert.ok(tagged.text.includes('\tCustomName    string `json:"custom_name"`'));
	assert.ok(!tagged.text.includes('secret_token'));
	assert.ok(!tagged.text.includes('item_count'));

	// Re-running on Account is idempotent
	const secondPass = api.ast.addStructTagsToText(tagged.text, { cursorLine: 6 });
	assert.equal(secondPass.changed, false);
	assert.equal(secondPass.updatedFields, 0);

	// Test & subtest & benchmark discovery for testAtCursor
	const goTestSrc = [
		'package calc',
		'',
		'import "testing"',
		'',
		'func TestCalculator(t *testing.T) {',
		'\tt.Run("add numbers", func(t *testing.T) {',
		'\t\tif 1+2 != 3 {',
		'\t\t\tt.Fatal("bad math")',
		'\t\t}',
		'\t})',
		'}',
		'',
		'func BenchmarkHash(b *testing.B) {',
		'\tfor i := 0; i < b.N; i++ {',
		'\t\t_ = i * 2',
		'\t}',
		'}',
		'',
	].join('\n');

	const discovered = api.ast.discoverGoTests(goTestSrc);
	assert.equal(discovered.length, 2);
	assert.equal(discovered[0].name, 'TestCalculator');
	assert.equal(discovered[0].subtests.length, 1);
	assert.equal(discovered[0].subtests[0].name, 'add numbers');
	assert.equal(discovered[1].name, 'BenchmarkHash');
	assert.equal(discovered[1].kind, 'benchmark');

	const atSubtest = api.ast.findGoTestAtLine(goTestSrc, 7);
	assert.ok(atSubtest);
	assert.equal(atSubtest.test.name, 'TestCalculator');
	assert.equal(atSubtest.subtest.name, 'add numbers');
	assert.equal(atSubtest.runPattern, '^TestCalculator$/^add_numbers$');

	const atBench = api.ast.findGoTestAtLine(goTestSrc, 14);
	assert.ok(atBench);
	assert.equal(atBench.test.name, 'BenchmarkHash');
	assert.equal(atBench.test.kind, 'benchmark');
	assert.equal(atBench.runPattern, '^BenchmarkHash$');

	mod.deactivate();
});

test('4. Read-only Go Doctor & awa-delve DebugConfigurationProvider', () => {
	const host = createMockVsCodeHost({ mode: 'full-vscode' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);

	const report = api.tooling.runDoctor();
	assert.ok(['healthy', 'degraded', 'missing-go'].includes(report.health));
	assert.ok(report.summaryLines.some(l => l.includes('go:')));
	assert.ok(report.summaryLines.some(l => l.includes('gopls:')));
	assert.ok(report.summaryLines.some(l => l.includes('dlv:')));
	assert.ok(report.summaryLines.some(l => l.includes('staticcheck:')));
	assert.ok(report.summaryLines.some(l => l.includes('golangci-lint:')));

	// awa-delve DebugConfigurationProvider
	assert.ok(host.registeredDebugProviders.has('awa-delve'));
	const provider = host.registeredDebugProviders.get('awa-delve');
	const initial = provider.provideDebugConfigurations(undefined);
	assert.equal(initial.length, 3);
	assert.equal(initial[0].type, 'awa-delve');
	const resolvedAttach = provider.resolveDebugConfiguration(undefined, { type: 'awa-delve', name: 'Attach', request: 'attach' });
	assert.equal(resolvedAttach.mode, 'remote');
	assert.equal(resolvedAttach.port, 2345);

	mod.deactivate();
});

test('5. Dual-host activation & all 12 awacode.go commands end-to-end', async () => {
	const tempRoot = mkdtempSync(join(tmpdir(), 'awa-go-e2e-'));
	try {
		writeFileSync(join(tempRoot, 'go.mod'), 'module example.com/awademo\n\ngo 1.22\n');
		const mainPath = join(tempRoot, 'main.go');
		writeFileSync(mainPath, [
			'package main',
			'',
			'import "fmt"',
			'',
			'type Greeting struct {',
			'\tUserID int',
			'\tTitle  string',
			'}',
			'',
			'func Add(a, b int) int { return a + b }',
			'',
			'func main() {',
			'\tfmt.Println("awa-go-ok", Add(2, 3))',
			'}',
			'',
		].join('\n'));

		const testPath = join(tempRoot, 'main_test.go');
		const testSrc = [
			'package main',
			'',
			'import "testing"',
			'',
			'func TestAdd(t *testing.T) {',
			'\tif got := Add(2, 3); got != 5 {',
			'\t\tt.Fatalf("got %d, want 5", got)',
			'\t}',
			'}',
			'',
		].join('\n');
		writeFileSync(testPath, testSrc);

		// A. strict-minimal host (all optional UI RPCs throw)
		const minHost = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'strict-minimal' });
		const minMod = loadBuiltExtensionWithMockVsCode(minHost.mockVscode);
		const minApi = minMod.activate(minHost.context);

		assert.equal(minApi.id, 'awacode.go');
		assert.equal(minApi.version, '0.1.0');
		assert.equal(minApi.commands.length, 12);
		assert.equal(minHost.commands.size, 12);
		assert.equal(minApi.capabilities.statusBar, false);
		assert.equal(minApi.capabilities.debugProvider, false);
		assert.equal(minApi.capabilities.outputChannel, false);

		// Inspect module
		const modRes = await minHost.mockVscode.commands.executeCommand('awacode.go.inspectModule');
		assert.equal(modRes.ok, true);
		assert.equal(modRes.snapshot.primaryModule.modulePath, 'example.com/awademo');

		// Add struct tags on active document
		const mainDoc = minHost.makeDocument(mainPath, readFileSync(mainPath, 'utf8'), 'go');
		minHost.setActiveDocument(mainDoc, 5, 0);
		const tagRes = await minHost.mockVscode.commands.executeCommand('awacode.go.addStructTags');
		assert.equal(tagRes.ok, true);
		assert.equal(tagRes.changed, true);
		assert.equal(tagRes.updatedFields, 2);
		assert.ok(mainDoc.getText().includes('`json:"user_id"`'));

		// Generate launch.json
		const launchRes = await minHost.mockVscode.commands.executeCommand('awacode.go.generateLaunchJson', tempRoot);
		assert.equal(launchRes.ok, true);
		assert.ok(existsSync(join(tempRoot, '.vscode', 'launch.json')));
		const parsedLaunch = JSON.parse(readFileSync(join(tempRoot, '.vscode', 'launch.json'), 'utf8'));
		assert.equal(parsedLaunch.configurations.length, 3);
		assert.equal(parsedLaunch.configurations[0].type, 'awa-delve');

		// Doctor
		const doctorRes = await minHost.mockVscode.commands.executeCommand('awacode.go.doctor');
		assert.equal(doctorRes.workspace.primaryModule, 'example.com/awademo');

		// Format file (real gofmt if available)
		const messyDoc = minHost.makeDocument(join(tempRoot, 'fmt_check.go'), 'package main\nfunc   foo( ) int{return 1}\n', 'go');
		minHost.setActiveDocument(messyDoc, 0, 0);
		const fmtRes = await minHost.mockVscode.commands.executeCommand('awacode.go.formatFile');

		// Run remaining toolchain commands (testAll, testPackage, testAtCursor, build, run, vet, modTidy)
		const testDoc = minHost.makeDocument(testPath, testSrc, 'go');
		minHost.setActiveDocument(testDoc, 5, 0);

		const testCursorRes = await minHost.mockVscode.commands.executeCommand('awacode.go.testAtCursor');
		const testPkgRes = await minHost.mockVscode.commands.executeCommand('awacode.go.testPackage', tempRoot);
		const testAllRes = await minHost.mockVscode.commands.executeCommand('awacode.go.testAll', tempRoot);
		const vetRes = await minHost.mockVscode.commands.executeCommand('awacode.go.vet', tempRoot);
		const buildRes = await minHost.mockVscode.commands.executeCommand('awacode.go.build', tempRoot);
		const runRes = await minHost.mockVscode.commands.executeCommand('awacode.go.run', tempRoot);
		const tidyRes = await minHost.mockVscode.commands.executeCommand('awacode.go.modTidy', tempRoot);

		if (doctorRes.tooling.go.available) {
			assert.equal(fmtRes.ok, true);
			assert.equal(fmtRes.changed, true);
			assert.equal(testCursorRes.ok, true);
			assert.equal(testCursorRes.testName, 'TestAdd');
			assert.equal(testPkgRes.ok, true);
			assert.equal(testAllRes.ok, true);
			assert.equal(vetRes.ok, true);
			assert.equal(buildRes.ok, true);
			assert.equal(runRes.ok, true);
			assert.match(runRes.stdout, /awa-go-ok 5/);
			assert.equal(tidyRes.ok, true);
		} else {
			assert.equal(testAllRes.reason, 'missing-go');
		}

		minMod.deactivate();

		// B. full-vscode host
		const fullHost = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'full-vscode' });
		const fullMod = loadBuiltExtensionWithMockVsCode(fullHost.mockVscode);
		const fullApi = fullMod.activate(fullHost.context);

		assert.equal(fullApi.capabilities.statusBar, true);
		assert.equal(fullApi.capabilities.debugProvider, true);
		assert.equal(fullApi.capabilities.outputChannel, true);
		assert.equal(fullHost.createdStatusBarItems.length, 2);
		assert.match(fullApi.statusBar.getSnapshot().moduleText, /Go 1\.22 \(awademo\)/);

		fullMod.deactivate();
	} finally {
		rmSync(tempRoot, { recursive: true, force: true });
	}
});
