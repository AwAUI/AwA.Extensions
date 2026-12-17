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
const vsixPath = join(repoRoot, 'artifacts', 'awacode.rust-0.1.0.vsix');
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

	function makeDocument(filePath, content, languageId = 'rust') {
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
				const lang = fsPath.endsWith('.rs') ? 'rust' : (fsPath.endsWith('.toml') ? 'toml' : 'json');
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

test('1. awacode.rust v0.1.0 manifest, Rust 2021/2024 & TOML grammars, lifetime-safe config, 30 snippets, rust-analyzer, VSIX & catalog', () => {
	const pkg = JSON.parse(readFileSync(join(extDir, 'package.json'), 'utf8'));
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'rust');
	assert.equal(pkg.version, '0.1.0');
	assert.equal(pkg.license, 'MIT');
	assert.equal(pkg.main, './dist/extension.js');

	// Languages & grammars
	assert.deepEqual(pkg.contributes.languages.map(l => l.id), ['rust', 'toml']);
	assert.equal(pkg.contributes.grammars.length, 2);
	assert.equal(pkg.contributes.grammars[0].scopeName, 'source.rust');
	assert.equal(pkg.contributes.grammars[1].scopeName, 'source.toml');

	// Lifetime-safe language-configuration.json: MUST NOT auto-close single quote `'`
	const langCfg = JSON.parse(readFileSync(join(extDir, 'language-configuration.json'), 'utf8'));
	assert.ok(
		!langCfg.autoClosingPairs.some(p => p.open === '\'' && p.close === '\''),
		'Rust language-configuration.json must NOT auto-close single quote so lifetimes (`\'a`) work cleanly'
	);

	// rust-analyzer LSP preset
	const ra = pkg.contributes.awacode.languageServers['rust-analyzer'];
	assert.ok(ra, 'Missing rust-analyzer preset');
	assert.equal(ra.command, 'rust-analyzer');
	assert.deepEqual(ra.args, []);
	assert.deepEqual(ra.languages, ['rust']);

	// Task definitions, debuggers, submenus, settings & commands
	assert.equal(pkg.contributes.taskDefinitions[0].type, 'awa-cargo');
	assert.equal(pkg.contributes.debuggers[0].type, 'awa-lldb');
	assert.ok(pkg.contributes.debuggers[0].configurationSnippets.length >= 3);
	assert.equal(pkg.contributes.submenus[0].label, 'Rust / Cargo 工具');
	assert.ok(Object.keys(pkg.contributes.configuration.properties).length >= 12);

	const expectedCommands = [
		'awacode.rust.check',
		'awacode.rust.build',
		'awacode.rust.testAll',
		'awacode.rust.testAtCursor',
		'awacode.rust.clippy',
		'awacode.rust.fmt',
		'awacode.rust.run',
		'awacode.rust.inspectCrate',
		'awacode.rust.deriveCommon',
		'awacode.rust.expandMacroHint',
		'awacode.rust.generateLaunchJson',
		'awacode.rust.doctor',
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
	const rustGrammar = JSON.parse(readFileSync(join(extDir, 'syntaxes', 'rust.tmLanguage.json'), 'utf8'));
	assert.equal(rustGrammar.scopeName, 'source.rust');
	const rustGrammarRaw = JSON.stringify(rustGrammar);
	assert.ok(rustGrammarRaw.includes('storage.modifier.lifetime.rust'));
	assert.ok(rustGrammarRaw.includes('string.quoted.double.raw.rust'));
	assert.ok(rustGrammarRaw.includes('support.function.macro.rust'));
	assert.ok(rustGrammarRaw.includes('meta.attribute.rust'));

	const tomlGrammar = JSON.parse(readFileSync(join(extDir, 'syntaxes', 'toml.tmLanguage.json'), 'utf8'));
	assert.equal(tomlGrammar.scopeName, 'source.toml');

	const snippets = JSON.parse(readFileSync(join(extDir, 'snippets', 'rust.code-snippets'), 'utf8'));
	const prefixes = new Set(Object.values(snippets).map(s => s.prefix));
	assert.ok(Object.keys(snippets).length >= 25, `Expected >= 25 snippets, got ${Object.keys(snippets).length}`);
	for (const reqPrefix of ['fn', 'afn', 'pubfn', 'struct', 'enum', 'impl', 'trait', 'match', 'test', 'atest', 'modtest', 'derive', 'main', 'tokio', 'result', 'option', 'cfg']) {
		assert.ok(prefixes.has(reqPrefix), `Missing required Rust snippet prefix: ${reqPrefix}`);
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
		'extension/syntaxes/rust.tmLanguage.json',
		'extension/syntaxes/toml.tmLanguage.json',
		'extension/snippets/rust.code-snippets',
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
	const catRust = catalog.extensions.find(e => e.id === 'awacode.rust');
	assert.ok(catRust, 'Missing awacode.rust in artifacts/catalog.json');
	assert.equal(catRust.version, '0.1.0');
	assert.equal(catRust.vsixRelativePath, 'artifacts/awacode.rust-0.1.0.vsix');
	assert.equal(catRust.commandCount, 12);
	assert.ok(catRust.capabilities.includes('languageServers'));
	assert.ok(catRust.capabilities.includes('debuggers'));
});

test('2. Cargo.toml workspace and crate parser (members, dependencies, dev-dependencies, features, edition)', () => {
	const tempRoot = mkdtempSync(join(tmpdir(), 'awa-rust-cargo-'));
	try {
		mkdirSync(join(tempRoot, 'crates', 'core'), { recursive: true });
		mkdirSync(join(tempRoot, 'crates', 'cli'), { recursive: true });

		writeFileSync(join(tempRoot, 'Cargo.toml'), [
			'[workspace]',
			'resolver = "2"',
			'members = [',
			'  "crates/core",',
			'  "crates/cli",',
			']',
			'exclude = ["examples/legacy"]',
			'',
			'[workspace.package]',
			'version = "0.4.0"',
			'edition = "2024"',
			'rust-version = "1.85"',
			'',
			'[workspace.dependencies]',
			'anyhow = "1.0"',
			'tokio = { version = "1.41", features = ["rt-multi-thread", "macros"] }',
		].join('\n'));

		writeFileSync(join(tempRoot, 'crates', 'cli', 'Cargo.toml'), [
			'[package]',
			'name = "acme-cli"',
			'version.workspace = true',
			'edition = "2024"',
			'description = "Acme CLI"',
			'',
			'[dependencies]',
			'acme-core = { path = "../core" }',
			'anyhow = { workspace = true }',
			'clap = { version = "4.5", features = ["derive"], optional = true }',
			'',
			'[dependencies.serde]',
			'version = "1.0"',
			'features = ["derive"]',
			'',
			'[dev-dependencies]',
			'tempfile = "3.13"',
			'',
			'[features]',
			'default = ["cli"]',
			'cli = ["dep:clap"]',
			'',
			'[[bin]]',
			'name = "acme"',
			'path = "src/main.rs"',
		].join('\n'));

		writeFileSync(join(tempRoot, 'crates', 'core', 'Cargo.toml'), [
			'[package]',
			'name = "acme-core"',
			'version = "0.4.0"',
			'edition = "2021"',
			'',
			'[lib]',
			'path = "src/lib.rs"',
		].join('\n'));

		const host = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'full-vscode' });
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);

		const snap = api.cargo.discoverCargoWorkspace([tempRoot]);
		assert.equal(snap.manifests.length, 3);
		assert.ok(snap.workspaceManifest);
		assert.deepEqual(snap.workspaceManifest.workspace.members, ['crates/core', 'crates/cli']);
		assert.deepEqual(snap.workspaceManifest.workspace.exclude, ['examples/legacy']);
		assert.equal(snap.workspaceManifest.workspace.resolver, '2');
		assert.equal(snap.workspaceManifest.workspace.packageEdition, '2024');
		assert.equal(snap.workspaceManifest.workspaceDependencies.length, 2);

		const cliCrate = snap.manifests.find(m => m.package?.name === 'acme-cli');
		assert.ok(cliCrate);
		assert.equal(cliCrate.package.edition, '2024');
		assert.equal(cliCrate.package.versionWorkspace, true);
		assert.equal(cliCrate.dependencies.length, 4);
		const serdeDep = cliCrate.dependencies.find(d => d.name === 'serde');
		assert.equal(serdeDep.version, '1.0');
		assert.deepEqual(serdeDep.features, ['derive']);
		const clapDep = cliCrate.dependencies.find(d => d.name === 'clap');
		assert.equal(clapDep.optional, true);
		assert.equal(cliCrate.devDependencies.length, 1);
		assert.equal(cliCrate.devDependencies[0].name, 'tempfile');
		assert.deepEqual(cliCrate.features.default, ['cli']);
		assert.deepEqual(cliCrate.features.cli, ['dep:clap']);
		assert.equal(cliCrate.bins[0].name, 'acme');

		const coreCrate = snap.manifests.find(m => m.package?.name === 'acme-core');
		assert.equal(coreCrate.hasLib, true);

		const enclosing = api.cargo.findEnclosingCargoManifest(join(tempRoot, 'crates', 'cli', 'src', 'main.rs'), [tempRoot]);
		assert.equal(enclosing?.package?.name, 'acme-cli');

		mod.deactivate();
	} finally {
		rmSync(tempRoot, { recursive: true, force: true });
	}
});

test('3. Rust AST-lite: #[derive(...)] insert/merge, #[test]/#[tokio::test] testAtCursor & expandMacroHint', () => {
	const host = createMockVsCodeHost({ mode: 'strict-minimal' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);

	// A. Insert #[derive(Debug, Clone, PartialEq, Eq)] above struct with doc comment
	const bareStruct = [
		'/// User profile record.',
		'pub struct UserProfile<\'a> {',
		'    pub name: &\'a str,',
		'}',
		'',
	].join('\n');

	const inserted = api.ast.insertOrMergeDeriveTraits(bareStruct, 2);
	assert.equal(inserted.changed, true);
	assert.equal(inserted.merged, false);
	assert.equal(inserted.targetName, 'UserProfile');
	assert.equal(inserted.targetKind, 'struct');
	assert.equal(inserted.text, [
		'/// User profile record.',
		'#[derive(Debug, Clone, PartialEq, Eq)]',
		'pub struct UserProfile<\'a> {',
		'    pub name: &\'a str,',
		'}',
		'',
	].join('\n'));

	// B. Merge into existing #[derive(Debug, serde::Serialize)] without duplicating Debug
	const partialDerive = [
		'#[derive(Debug, serde::Serialize)]',
		'pub enum Status {',
		'    Active,',
		'    Inactive,',
		'}',
		'',
	].join('\n');

	const merged = api.ast.insertOrMergeDeriveTraits(partialDerive, 2);
	assert.equal(merged.changed, true);
	assert.equal(merged.merged, true);
	assert.equal(merged.targetName, 'Status');
	assert.equal(merged.targetKind, 'enum');
	assert.deepEqual(merged.addedTraits, ['Clone', 'PartialEq', 'Eq']);
	assert.ok(merged.text.startsWith('#[derive(Debug, serde::Serialize, Clone, PartialEq, Eq)]\n'));

	// Idempotent re-run
	const idempotent = api.ast.insertOrMergeDeriveTraits(merged.text, 2);
	assert.equal(idempotent.changed, false);

	// C. Discover #[test] & #[tokio::test] inside nested mod tests (with raw strings & lifetimes)
	const rustTestsSrc = [
		'pub fn parse<\'a>(input: &\'a str) -> &\'a str {',
		'    let _raw = r#"{"brace": "}"}"#;',
		'    input',
		'}',
		'',
		'#[cfg(test)]',
		'mod tests {',
		'    use super::*;',
		'',
		'    #[test]',
		'    fn parses_valid_slice() {',
		'        assert_eq!(parse("ok"), "ok");',
		'    }',
		'',
		'    #[tokio::test(flavor = "multi_thread")]',
		'    #[ignore]',
		'    async fn fetches_async_payload() {',
		'        assert_eq!(1 + 1, 2);',
		'    }',
		'}',
		'',
	].join('\n');

	const discovered = api.ast.discoverRustTests(rustTestsSrc);
	assert.equal(discovered.length, 2);
	assert.equal(discovered[0].name, 'parses_valid_slice');
	assert.equal(discovered[0].fullPath, 'tests::parses_valid_slice');
	assert.equal(discovered[0].isAsync, false);
	assert.equal(discovered[1].name, 'fetches_async_payload');
	assert.equal(discovered[1].fullPath, 'tests::fetches_async_payload');
	assert.equal(discovered[1].isAsync, true);
	assert.equal(discovered[1].ignored, true);

	const cursorSync = api.ast.findRustTestAtLine(rustTestsSrc, 11);
	assert.equal(cursorSync?.fullPath, 'tests::parses_valid_slice');

	const cursorAsync = api.ast.findRustTestAtLine(rustTestsSrc, 17);
	assert.equal(cursorAsync?.fullPath, 'tests::fetches_async_payload');

	// D. Macro expansion hint
	const macroSrc = [
		'#[derive(Debug, Clone)]',
		'struct Point { x: i32 }',
		'fn demo() {',
		'    println!("point: {:?}", Point { x: 1 });',
		'}',
	].join('\n');
	const deriveHint = api.ast.findMacroInvocationAtLine(macroSrc, 0);
	assert.equal(deriveHint.found, true);
	assert.equal(deriveHint.kind, 'derive');
	assert.equal(deriveHint.cargoExpandCommand, 'cargo expand Point');

	const fnMacroHint = api.ast.findMacroInvocationAtLine(macroSrc, 3);
	assert.equal(fnMacroHint.found, true);
	assert.equal(fnMacroHint.kind, 'function-like');
	assert.equal(fnMacroHint.name, 'println!');

	mod.deactivate();
});

test('4. Read-only Rust Doctor & awa-lldb DebugConfigurationProvider', () => {
	const host = createMockVsCodeHost({ mode: 'full-vscode' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);

	const report = api.tooling.runDoctor();
	assert.ok(['healthy', 'degraded', 'missing-rustc'].includes(report.health));
	assert.ok(report.summaryLines.some(l => l.includes('rustc:')));
	assert.ok(report.summaryLines.some(l => l.includes('cargo:')));
	assert.ok(report.summaryLines.some(l => l.includes('rust-analyzer:')));
	assert.ok(report.summaryLines.some(l => l.includes('rustfmt:')));
	assert.ok(report.summaryLines.some(l => l.includes('cargo-clippy:')));
	assert.ok(report.summaryLines.some(l => l.includes('debugger (lldb/codelldb):')));

	// awa-lldb DebugConfigurationProvider
	assert.ok(host.registeredDebugProviders.has('awa-lldb'));
	const provider = host.registeredDebugProviders.get('awa-lldb');
	const initial = provider.provideDebugConfigurations(undefined);
	assert.equal(initial.length, 2);
	assert.equal(initial[0].type, 'awa-lldb');
	const resolved = provider.resolveDebugConfiguration(undefined, { type: 'awa-lldb', name: 'Debug', request: 'launch' });
	assert.deepEqual(resolved.sourceLanguages, ['rust']);
	assert.ok(resolved.cargo);

	mod.deactivate();
});

test('5. Dual-host activation & all 12 awacode.rust commands end-to-end', async () => {
	const tempRoot = mkdtempSync(join(tmpdir(), 'awa-rust-e2e-'));
	try {
		mkdirSync(join(tempRoot, 'src'), { recursive: true });
		writeFileSync(join(tempRoot, 'Cargo.toml'), [
			'[package]',
			'name = "awa_demo_rs"',
			'version = "0.1.0"',
			'edition = "2021"',
			'',
			'[dependencies]',
		].join('\n'));

		const mainRsPath = join(tempRoot, 'src', 'main.rs');
		const mainRsSrc = [
			'struct Point {',
			'    x: i32,',
			'    y: i32,',
			'}',
			'',
			'fn add(a: i32, b: i32) -> i32 {',
			'    a + b',
			'}',
			'',
			'fn main() {',
			'    let p = Point { x: 2, y: 3 };',
			'    println!("awa-rust-ok {}", add(p.x, p.y));',
			'}',
			'',
			'#[cfg(test)]',
			'mod tests {',
			'    use super::*;',
			'',
			'    #[test]',
			'    fn test_add_works() {',
			'        assert_eq!(add(2, 3), 5);',
			'    }',
			'}',
			'',
		].join('\n');
		writeFileSync(mainRsPath, mainRsSrc);

		// A. strict-minimal host (all optional UI RPCs throw)
		const minHost = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'strict-minimal' });
		const minMod = loadBuiltExtensionWithMockVsCode(minHost.mockVscode);
		const minApi = minMod.activate(minHost.context);

		assert.equal(minApi.id, 'awacode.rust');
		assert.equal(minApi.version, '0.1.0');
		assert.equal(minApi.commands.length, 12);
		assert.equal(minHost.commands.size, 12);
		assert.equal(minApi.capabilities.statusBar, false);
		assert.equal(minApi.capabilities.debugProvider, false);
		assert.equal(minApi.capabilities.outputChannel, false);

		// Inspect crate
		const crateRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.inspectCrate');
		assert.equal(crateRes.ok, true);
		assert.equal(crateRes.snapshot.primaryCrate.package.name, 'awa_demo_rs');

		// Derive common traits
		const mainDoc = minHost.makeDocument(mainRsPath, mainRsSrc, 'rust');
		minHost.setActiveDocument(mainDoc, 1, 0);
		const deriveRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.deriveCommon');
		assert.equal(deriveRes.ok, true);
		assert.equal(deriveRes.changed, true);
		assert.equal(deriveRes.targetName, 'Point');
		assert.ok(mainDoc.getText().includes('#[derive(Debug, Clone, PartialEq, Eq)]'));

		// Expand macro hint on println! line (line shifted +1 after derive insertion -> line 12)
		const macroRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.expandMacroHint', mainRsPath, 12);
		assert.equal(macroRes.ok, true);
		assert.equal(macroRes.found, true);
		assert.equal(macroRes.name, 'println!');

		// Generate launch.json
		const launchRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.generateLaunchJson', tempRoot);
		assert.equal(launchRes.ok, true);
		assert.ok(existsSync(join(tempRoot, '.vscode', 'launch.json')));
		const parsedLaunch = JSON.parse(readFileSync(join(tempRoot, '.vscode', 'launch.json'), 'utf8'));
		assert.equal(parsedLaunch.configurations.length, 2);
		assert.equal(parsedLaunch.configurations[0].type, 'awa-lldb');

		// Doctor
		const doctorRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.doctor');
		assert.equal(doctorRes.workspace.primaryCrate, 'awa_demo_rs');

		// Format file (real rustfmt if available)
		const messyDoc = minHost.makeDocument(join(tempRoot, 'src', 'messy.rs'), 'fn   demo( ) -> i32{42}\n', 'rust');
		minHost.setActiveDocument(messyDoc, 0, 0);
		const fmtRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.fmt');

		// Cargo commands (check, build, testAll, testAtCursor, clippy, run)
		minHost.setActiveDocument(mainDoc, 21, 0);
		const checkRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.check', tempRoot);
		const buildRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.build', tempRoot);
		const testAllRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.testAll', tempRoot);
		const testCursorRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.testAtCursor', mainRsPath, 21);
		const clippyRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.clippy', tempRoot);
		const runRes = await minHost.mockVscode.commands.executeCommand('awacode.rust.run', tempRoot);

		if (doctorRes.tooling.rustfmt.available) {
			assert.equal(fmtRes.ok, true);
			assert.equal(fmtRes.changed, true);
		}
		if (doctorRes.tooling.cargo.available && doctorRes.tooling.rustc.available) {
			assert.equal(checkRes.ok, true);
			assert.equal(buildRes.ok, true);
			assert.equal(testAllRes.ok, true);
			assert.equal(testCursorRes.ok, true);
			assert.equal(testCursorRes.fullPath, 'tests::test_add_works');
			assert.equal(runRes.ok, true);
			assert.match(runRes.stdout, /awa-rust-ok 5/);
			if (doctorRes.tooling.clippy.available) {
				assert.equal(clippyRes.ok, true);
			}
		} else {
			assert.equal(checkRes.reason, 'missing-cargo');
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
		assert.match(fullApi.statusBar.getSnapshot().crateText, /Rust 2021 \(awa_demo_rs\)/);

		fullMod.deactivate();
	} finally {
		rmSync(tempRoot, { recursive: true, force: true });
	}
});
