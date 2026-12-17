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
const vsixPath = join(repoRoot, 'artifacts', 'awacode.python-0.1.0.vsix');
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
	const quickPickQueue = [...(options.quickPickResponses ?? [])];
	const inputBoxQueue = [...(options.inputBoxResponses ?? [])];
	const registeredTreeViews = new Map();
	const createdStatusBarItems = [];
	const registeredDebugProviders = new Map();
	const startedDebugConfigs = [];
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

	function makeDocument(filePath, content, languageId = 'python') {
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
		TreeItemCollapsibleState: { None: 0, Collapsed: 1, Expanded: 2 },
		...(isFull ? { EventEmitter, TreeItem, ThemeColor, ThemeIcon } : {}),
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
				const lang = fsPath.endsWith('.py') ? 'python' : 'toml';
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
					return typeof next === 'function' ? next(opts) : next;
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
		workspaceStateMap,
		registeredTreeViews,
		createdStatusBarItems,
		registeredDebugProviders,
		startedDebugConfigs,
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

test('1. awacode.python v0.1.0 manifest, Python 3.12+ grammar, 30 snippets, views, debugpy, VSIX & catalog integrity', () => {
	const pkg = JSON.parse(readFileSync(join(extDir, 'package.json'), 'utf8'));
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'python');
	assert.equal(pkg.version, '0.1.0');
	assert.equal(pkg.main, './dist/extension.js');

	assert.deepEqual(pkg.contributes.languages.map(l => l.id), ['python']);
	assert.equal(pkg.contributes.grammars.length, 1);
	assert.equal(pkg.contributes.grammars[0].scopeName, 'source.python');

	// pyright-langserver preset
	const pyright = pkg.contributes.awacode.languageServers['pyright-langserver'];
	assert.ok(pyright, 'Missing pyright-langserver preset');
	assert.deepEqual(pyright.args, ['--stdio']);
	assert.deepEqual(pyright.languages, ['python']);

	// Views & Activity Bar beaker container
	assert.equal(pkg.contributes.viewsContainers.activitybar[0].id, 'awacode-python-testing');
	assert.equal(pkg.contributes.viewsContainers.activitybar[0].title, 'Python 测试');
	assert.equal(pkg.contributes.viewsContainers.activitybar[0].icon, 'beaker.svg');
	assert.equal(pkg.contributes.views['awacode-python-testing'][0].id, 'awacode.python.testExplorer');
	assert.equal(pkg.contributes.views['awacode-python-testing'][0].name, 'Python 测试资源管理器');
	assert.equal(pkg.contributes.views.explorer[0].id, 'awacode.python.environments');
	assert.equal(pkg.contributes.views.explorer[0].name, 'Python 环境与依赖');

	// Debugger schema
	assert.equal(pkg.contributes.debuggers[0].type, 'awa-debugpy');
	assert.ok(pkg.contributes.debuggers[0].configurationAttributes.launch);
	assert.ok(pkg.contributes.debuggers[0].configurationAttributes.attach);
	assert.ok(pkg.contributes.debuggers[0].configurationSnippets.length >= 3);

	// Settings & Commands
	assert.ok(Object.keys(pkg.contributes.configuration.properties).length >= 10);
	assert.ok(pkg.contributes.commands.length >= 14);

	// Strict VsixPackageInspector compliance
	const cmdSet = new Set(pkg.contributes.commands.map(c => c.command));
	assert.equal(cmdSet.size, pkg.contributes.commands.length, 'Duplicate command IDs found');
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

	// Python 3.12+ grammar & snippets JSON checks
	const pyGrammar = JSON.parse(readFileSync(join(extDir, 'syntaxes', 'python.tmLanguage.json'), 'utf8'));
	assert.equal(pyGrammar.scopeName, 'source.python');
	assert.ok(JSON.stringify(pyGrammar).includes('match-case'));
	assert.ok(JSON.stringify(pyGrammar).includes('type-statement'));
	assert.ok(JSON.stringify(pyGrammar).includes('fstring-interpolation'));

	const snippets = JSON.parse(readFileSync(join(extDir, 'snippets', 'python.code-snippets'), 'utf8'));
	assert.ok(Object.keys(snippets).length >= 25, `Expected >= 25 snippets, got ${Object.keys(snippets).length}`);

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
		'extension/syntaxes/python.tmLanguage.json',
		'extension/snippets/python.code-snippets',
		'extension/language-configuration.json',
		'extension/icon.svg',
		'extension/beaker.svg',
		'extension/README.md',
	]) {
		assert.ok(zipEntries.includes(reqEntry), `VSIX missing entry: ${reqEntry}`);
	}
	for (const entry of zipEntries) {
		assert.ok(!entry.startsWith('extension/src/'));
		assert.ok(!entry.startsWith('extension/test/'));
	}

	const catalog = JSON.parse(readFileSync(catalogPath, 'utf8'));
	const catPy = catalog.extensions.find(e => e.id === 'awacode.python');
	assert.ok(catPy, 'Missing awacode.python in artifacts/catalog.json');
	assert.equal(catPy.version, '0.1.0');
	assert.equal(catPy.vsixRelativePath, 'artifacts/awacode.python-0.1.0.vsix');
	assert.ok(catPy.capabilities.includes('languageServers'));
	assert.ok(catPy.capabilities.includes('debuggers'));
	assert.ok(catPy.capabilities.includes('views'));
	assert.ok(catPy.capabilities.includes('viewsContainers'));
});

test('2. Virtual env / interpreter detection, pyproject.toml & requirements.txt parsing & Environments TreeView', async () => {
	const tempRoot = mkdtempSync(join(tmpdir(), 'awa-py-env-'));
	try {
		// Create synthetic .venv with pyvenv.cfg & fake bin/python
		const venvDir = join(tempRoot, '.venv');
		mkdirSync(join(venvDir, 'bin'), { recursive: true });
		writeFileSync(join(venvDir, 'pyvenv.cfg'), [
			'home = /usr/local/bin',
			'include-system-site-packages = false',
			'version = 3.12.7',
			'prompt = acme-api',
		].join('\n'));
		writeFileSync(join(venvDir, 'bin', 'python'), '#!/bin/sh\necho Python 3.12.7\n');

		writeFileSync(join(tempRoot, 'pyproject.toml'), [
			'[project]',
			'name = "acme-api"',
			'version = "0.5.0"',
			'requires-python = ">=3.12"',
			'dependencies = [',
			'  "fastapi[standard]>=0.115.0",',
			'  "pydantic>=2.9.0",',
			']',
			'',
			'[project.optional-dependencies]',
			'dev = [',
			'  "pytest>=8.3.0",',
			'  "ruff>=0.7.0",',
			']',
			'',
			'[tool.pytest.ini_options]',
			'addopts = "-ra -q"',
			'testpaths = ["tests"]',
			'',
			'[tool.pyright]',
			'typeCheckingMode = "strict"',
		].join('\n'));

		writeFileSync(join(tempRoot, 'requirements.txt'), [
			'# Core extras',
			'httpx>=0.27.0',
			'uvicorn[standard]==0.32.0 ; python_version >= "3.11"',
		].join('\n'));

		const host = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'full-vscode' });
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);

		const snap = api.workspaceModel.getSnapshot();
		assert.ok(snap.interpreters.length >= 1);
		assert.equal(snap.activeInterpreter.kind, 'venv');
		assert.equal(snap.activeInterpreter.version, '3.12.7');
		assert.equal(snap.activeInterpreter.envName, 'acme-api');
		assert.equal(snap.activeInterpreter.displayLabel, 'Python 3.12.7 (acme-api)');

		assert.equal(snap.pyproject.projectName, 'acme-api');
		assert.equal(snap.pyproject.requiresPython, '>=3.12');
		assert.equal(snap.pyproject.pyrightTypeCheckingMode, 'strict');
		assert.equal(snap.dependencies.length, 6);
		assert.ok(snap.dependencies.some(d => d.name === 'fastapi' && d.extras.includes('standard')));
		assert.ok(snap.dependencies.some(d => d.name === 'httpx' && d.group === 'requirements'));

		// Status bar displays active Python venv
		const sb = api.statusBar.getSnapshot();
		assert.equal(sb.attachedCount, 2);
		assert.equal(sb.interpreterText, 'Python 3.12.7 (acme-api)');

		// Environments TreeView groups & items
		assert.ok(host.registeredTreeViews.has('awacode.python.environments'));
		const groups = api.environmentsProvider.getChildren();
		assert.equal(groups.length, 2);
		const interpNodes = api.environmentsProvider.getChildren(groups[0]);
		assert.ok(interpNodes.length >= 1);
		assert.equal(interpNodes[0].isActive, true);
		const activeItem = api.environmentsProvider.getTreeItem(interpNodes[0]);
		assert.match(String(activeItem.label), /^★ Python 3\.12\.7/);
		assert.equal(activeItem.command.command, 'awacode.python.selectInterpreter');

		const depNodes = api.environmentsProvider.getChildren(groups[1]);
		assert.equal(depNodes.length, 6);

		// Persist active interpreter selection into workspaceState
		const systemInterp = snap.interpreters.find(i => i.kind === 'system');
		if (systemInterp) {
			const selRes = await host.mockVscode.commands.executeCommand('awacode.python.selectInterpreter', systemInterp.path);
			assert.equal(selRes.ok, true);
			assert.equal(host.workspaceStateMap.get(api.env.STATE_ACTIVE_INTERPRETER), systemInterp.path);
			assert.equal(api.workspaceModel.getSnapshot().activeInterpreter.path, systemInterp.path);
		}

		mod.deactivate();
	} finally {
		rmSync(tempRoot, { recursive: true, force: true });
	}
});

test('3. Pytest & Unittest multi-framework discovery, Test Explorer TreeView & awa-debugpy provider', () => {
	const tempRoot = mkdtempSync(join(tmpdir(), 'awa-py-tests-'));
	try {
		mkdirSync(join(tempRoot, 'tests'), { recursive: true });
		const testFile = join(tempRoot, 'tests', 'test_math.py');
		writeFileSync(testFile, [
			'import unittest',
			'import pytest',
			'',
			'def test_addition():',
			'    assert 1 + 1 == 2',
			'',
			'@pytest.mark.parametrize("x,expected", [(1, 2), (2, 4)])',
			'async def test_double_async(x, expected):',
			'    assert x * 2 == expected',
			'',
			'class TestCalculator:',
			'    def test_multiply(self):',
			'        assert 3 * 4 == 12',
			'',
			'class MathUnitTests(unittest.TestCase):',
			'    def test_subtract(self):',
			'        self.assertEqual(5 - 2, 3)',
			'',
		].join('\n'));

		const host = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'full-vscode' });
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);

		const discovery = api.testManager.getDiscovery();
		assert.equal(discovery.files.length, 1);
		assert.equal(discovery.totalTests, 4);

		const f = discovery.files[0];
		assert.equal(f.topLevelTests.length, 2);
		assert.equal(f.topLevelTests[0].name, 'test_addition');
		assert.equal(f.topLevelTests[0].line, 4);
		assert.equal(f.topLevelTests[1].name, 'test_double_async');
		assert.equal(f.topLevelTests[1].line, 8);
		assert.equal(f.topLevelTests[1].isAsync, true);
		assert.equal(f.topLevelTests[1].isParametrized, true);
		assert.deepEqual(f.topLevelTests[1].parametrizeArgs, ['x,expected']);

		assert.equal(f.classes.length, 2);
		assert.equal(f.classes[0].name, 'TestCalculator');
		assert.equal(f.classes[0].framework, 'pytest');
		assert.equal(f.classes[0].tests[0].line, 12);
		assert.equal(f.classes[1].name, 'MathUnitTests');
		assert.equal(f.classes[1].framework, 'unittest');
		assert.equal(f.classes[1].tests[0].line, 16);

		// Test Explorer TreeView nodes & outcome updates
		assert.ok(host.registeredTreeViews.has('awacode.python.testExplorer'));
		api.testManager.setOutcome(f.topLevelTests[0].nodeId, 'passed');
		api.testManager.setOutcome(f.topLevelTests[1].nodeId, 'failed');
		assert.deepEqual(api.testManager.getFailedNodeIds(), [f.topLevelTests[1].nodeId]);

		const fileNodes = api.testExplorerProvider.getChildren();
		assert.equal(fileNodes.length, 1);
		const fileChildren = api.testExplorerProvider.getChildren(fileNodes[0]);
		assert.equal(fileChildren.length, 4); // 2 classes + 2 top-level tests
		const passedItem = api.testExplorerProvider.getTreeItem(fileChildren[2]);
		assert.equal(passedItem.iconPath.id, 'pass');
		const failedItem = api.testExplorerProvider.getTreeItem(fileChildren[3]);
		assert.equal(failedItem.iconPath.id, 'error');
		assert.match(String(failedItem.description), /parametrize/);

		// Pytest & unittest output parsers
		const pytestParsed = api.testing.parsePytestOutput(
			'tests/test_math.py::test_addition PASSED\ntests/test_math.py::test_double_async[1-2] FAILED\n=== 1 passed, 1 failed in 0.12s ==='
		);
		assert.equal(pytestParsed.passed, 1);
		assert.equal(pytestParsed.failed, 1);
		assert.equal(pytestParsed.nodeOutcomes.get('tests/test_math.py::test_double_async'), 'failed');

		const unittestParsed = api.testing.parseUnittestOutput('Ran 3 tests in 0.002s\n\nFAILED (failures=1, skipped=1)');
		assert.equal(unittestParsed.passed, 1);
		assert.equal(unittestParsed.failed, 1);
		assert.equal(unittestParsed.skipped, 1);

		// awa-debugpy DebugConfigurationProvider
		assert.ok(host.registeredDebugProviders.has('awa-debugpy'));
		const provider = host.registeredDebugProviders.get('awa-debugpy');
		const initialCfgs = provider.provideDebugConfigurations(undefined);
		assert.equal(initialCfgs.length, 3);
		assert.equal(initialCfgs[0].type, 'awa-debugpy');
		assert.ok(initialCfgs[0].python);

		const resolvedAttach = provider.resolveDebugConfiguration(undefined, { type: 'awa-debugpy', name: 'Attach', request: 'attach' });
		assert.deepEqual(resolvedAttach.connect, { host: '127.0.0.1', port: 5678 });

		mod.deactivate();
	} finally {
		rmSync(tempRoot, { recursive: true, force: true });
	}
});

test('4. Python PEP 8 Import Organizer, Type Annotation Stubs, pyproject.toml generator & real Python Doctor', () => {
	const host = createMockVsCodeHost({ mode: 'full-vscode' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);

	// PEP 8 / isort import organizer: __future__, stdlib, third-party, local/relative + merge & dedup
	const messyPy = [
		'#!/usr/bin/env python3',
		'"""Module docstring."""',
		'from .utils import helper',
		'import pytest',
		'from pathlib import Path',
		'import os',
		'from typing import Optional',
		'from typing import Any',
		'from __future__ import annotations',
		'import fastapi',
		'from mypkg.core import Engine',
		'import os',
		'',
		'def run():',
		'    return Path(os.getcwd())',
		'',
	].join('\n');

	const organized = api.refactor.organizePythonImportsText(messyPy, { localPackages: ['mypkg'] });
	const expected = [
		'#!/usr/bin/env python3',
		'"""Module docstring."""',
		'',
		'from __future__ import annotations',
		'',
		'import os',
		'from pathlib import Path',
		'from typing import Any, Optional',
		'',
		'import fastapi',
		'import pytest',
		'',
		'from .utils import helper',
		'from mypkg.core import Engine',
		'',
		'def run():',
		'    return Path(os.getcwd())',
		'',
	].join('\n');
	assert.equal(organized, expected);

	// Type annotation stub generator
	const unannotated = [
		'def compute(name, retries=3, active=True):',
		'    return f"{name}:{retries}:{active}"',
		'',
	].join('\n');
	const stubRes = api.refactor.addTypeAnnotationsStubText(unannotated, 0);
	assert.equal(stubRes.changed, true);
	assert.equal(stubRes.functionName, 'compute');
	assert.equal(stubRes.usedAny, true);
	assert.ok(stubRes.text.includes('from typing import Any'));
	assert.ok(stubRes.text.includes('def compute(name: Any, retries: int = 3, active: bool = True) -> str:'));

	// pyproject.toml template roundtrip through parser
	const toml = api.refactor.buildPyprojectTomlTemplate({ name: 'DemoApp' });
	const parsedToml = api.env.parsePyprojectToml(toml, '/tmp/pyproject.toml');
	assert.equal(parsedToml.projectName, 'demoapp');
	assert.equal(parsedToml.requiresPython, '>=3.12');
	assert.equal(parsedToml.pyrightTypeCheckingMode, 'standard');

	// Real read-only Python Doctor on host machine
	const report = api.tooling.runDoctor();
	assert.equal(report.tooling.python.available, true, 'Expected real python3 to be detected on host');
	assert.ok(['healthy', 'degraded'].includes(report.health));
	assert.ok(report.summaryLines.some(l => l.includes('pyright-langserver:')));
	assert.ok(report.summaryLines.some(l => l.includes('debugpy:')));

	mod.deactivate();
});

test('5. Dual-host activation (strict-minimal AwA.Code & full-vscode) and end-to-end Python commands + real unittest execution', async () => {
	const tempRoot = mkdtempSync(join(tmpdir(), 'awa-py-e2e-'));
	try {
		writeFileSync(join(tempRoot, 'test_sample.py'), [
			'import unittest',
			'',
			'class TestSample(unittest.TestCase):',
			'    def test_truth(self):',
			'        self.assertEqual(2 + 2, 4)',
			'',
		].join('\n'));

		// A. strict-minimal host (all optional UI/TreeView/StatusBar/Debug RPCs throw) — zero crashes!
		const minHost = createMockVsCodeHost({
			workspaceRoot: tempRoot,
			mode: 'strict-minimal',
			initialConfig: {
				'awacode.python.testing.pytestEnabled': false,
				'awacode.python.testing.unittestEnabled': true,
			},
		});
		const minMod = loadBuiltExtensionWithMockVsCode(minHost.mockVscode);
		const minApi = minMod.activate(minHost.context);

		assert.equal(minApi.id, 'awacode.python');
		assert.equal(minApi.version, '0.1.0');
		assert.equal(minApi.capabilities.treeViews, false);
		assert.equal(minApi.capabilities.statusBar, false);
		assert.equal(minApi.capabilities.debugProvider, false);
		assert.equal(minHost.commands.size, minApi.commands.length);

		// Execute commands safely
		const pyprojRes = await minHost.mockVscode.commands.executeCommand('awacode.python.generatePyprojectToml', 'sample-py', tempRoot);
		assert.equal(pyprojRes.ok, true);
		assert.ok(existsSync(join(tempRoot, 'pyproject.toml')));

		const depsRes = await minHost.mockVscode.commands.executeCommand('awacode.python.inspectDependencies');
		assert.equal(depsRes.ok, true);
		assert.equal(depsRes.projectName, 'sample-py');
		assert.ok(depsRes.total >= 4);

		const discRes = await minHost.mockVscode.commands.executeCommand('awacode.python.discoverTests');
		assert.equal(discRes.totalTests, 1);

		// Real python3 -m unittest execution!
		const runRes = await minHost.mockVscode.commands.executeCommand('awacode.python.runAllTests');
		assert.equal(runRes.ok, true);
		assert.equal(runRes.framework, 'unittest');
		assert.equal(runRes.passed, 1);
		assert.equal(runRes.failed, 0);

		const doc = minHost.makeDocument(
			join(tempRoot, 'app.py'),
			'import requests\nimport sys\n\ndef greet(user, count=1):\n    return f"hi {user}"\n',
			'python'
		);
		minHost.setActiveDocument(doc, 3, 0);

		const orgRes = await minHost.mockVscode.commands.executeCommand('awacode.python.organizeImports');
		assert.equal(orgRes.ok, true);
		assert.equal(orgRes.changed, true);

		const stubRes = await minHost.mockVscode.commands.executeCommand('awacode.python.addTypeAnnotationsStub', undefined, 4);
		assert.equal(stubRes.ok, true);
		assert.equal(stubRes.functionName, 'greet');

		const dbgRes = await minHost.mockVscode.commands.executeCommand('awacode.python.debugCurrentFile');
		assert.equal(dbgRes.ok, true);
		assert.equal(dbgRes.started, false); // minimal host gracefully skips startDebugging
		assert.equal(dbgRes.config.type, 'awa-debugpy');

		const doctorRes = await minHost.mockVscode.commands.executeCommand('awacode.python.doctor');
		assert.equal(doctorRes.tooling.python.available, true);

		minMod.deactivate();

		// B. full-vscode host — verify TreeViews, StatusBar, OutputChannel, DebugProvider & startDebugging all light up!
		const fullHost = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'full-vscode' });
		const fullMod = loadBuiltExtensionWithMockVsCode(fullHost.mockVscode);
		const fullApi = fullMod.activate(fullHost.context);

		assert.equal(fullApi.capabilities.treeViews, true);
		assert.equal(fullApi.capabilities.statusBar, true);
		assert.equal(fullApi.capabilities.outputChannel, true);
		assert.equal(fullApi.capabilities.debugProvider, true);
		assert.ok(fullHost.registeredTreeViews.has('awacode.python.environments'));
		assert.ok(fullHost.registeredTreeViews.has('awacode.python.testExplorer'));
		assert.ok(fullHost.registeredDebugProviders.has('awa-debugpy'));

		const fullDoc = fullHost.makeDocument(join(tempRoot, 'main.py'), 'print("ok")\n', 'python');
		fullHost.setActiveDocument(fullDoc, 0, 0);
		const fullDbg = await fullHost.mockVscode.commands.executeCommand('awacode.python.debugCurrentFile');
		assert.equal(fullDbg.ok, true);
		assert.equal(fullDbg.started, true);
		assert.equal(fullHost.startedDebugConfigs.length, 1);
		assert.equal(fullHost.startedDebugConfigs[0].type, 'awa-debugpy');

		const outRes = await fullHost.mockVscode.commands.executeCommand('awacode.python.showOutput');
		assert.equal(outRes.ok, true);
		assert.equal(outRes.shown, true);

		fullMod.deactivate();
	} finally {
		rmSync(tempRoot, { recursive: true, force: true });
	}
});
