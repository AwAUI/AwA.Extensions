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
const vsixPath = join(repoRoot, 'artifacts', 'awacode.typescript-0.1.0.vsix');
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

	function makeDocument(filePath, content, languageId = 'typescript') {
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
				const lang = fsPath.endsWith('.json') ? 'json' : 'typescript';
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

test('1. awacode.typescript v0.1.0 manifest, TS 5.x/JS grammars, 30 snippets, VSIX & catalog integrity', () => {
	const pkg = JSON.parse(readFileSync(join(extDir, 'package.json'), 'utf8'));
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'typescript');
	assert.equal(pkg.version, '0.1.0');
	assert.equal(pkg.main, './dist/extension.js');

	// Languages & grammars
	assert.deepEqual(
		pkg.contributes.languages.map(l => l.id),
		['typescript', 'typescriptreact', 'javascript', 'javascriptreact']
	);
	assert.equal(pkg.contributes.grammars.length, 4);

	// LSP preset
	const lsPreset = pkg.contributes.awacode.languageServers['typescript-language-server'];
	assert.ok(lsPreset, 'Missing typescript-language-server preset');
	assert.deepEqual(lsPreset.args, ['--stdio']);
	assert.deepEqual(lsPreset.languages, ['typescript', 'typescriptreact', 'javascript', 'javascriptreact']);

	// Views, settings, commands
	assert.equal(pkg.contributes.views.explorer[0].id, 'awacode.typescript.npmScripts');
	assert.equal(pkg.contributes.views.explorer[0].name, 'NPM 脚本');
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

	// Grammars & snippets validity
	const tsGrammar = JSON.parse(readFileSync(join(extDir, 'syntaxes', 'typescript.tmLanguage.json'), 'utf8'));
	assert.equal(tsGrammar.scopeName, 'source.ts');
	assert.ok(JSON.stringify(tsGrammar).includes('satisfies'));
	assert.ok(JSON.stringify(tsGrammar).includes('using'));
	assert.ok(JSON.stringify(tsGrammar).includes('const-type-parameter'));

	const jsGrammar = JSON.parse(readFileSync(join(extDir, 'syntaxes', 'javascript.tmLanguage.json'), 'utf8'));
	assert.equal(jsGrammar.scopeName, 'source.js');

	const snippets = JSON.parse(readFileSync(join(extDir, 'snippets', 'typescript.code-snippets'), 'utf8'));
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
		'extension/syntaxes/typescript.tmLanguage.json',
		'extension/syntaxes/javascript.tmLanguage.json',
		'extension/snippets/typescript.code-snippets',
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
	const catTs = catalog.extensions.find(e => e.id === 'awacode.typescript');
	assert.ok(catTs, 'Missing awacode.typescript in artifacts/catalog.json');
	assert.equal(catTs.version, '0.1.0');
	assert.equal(catTs.vsixRelativePath, 'artifacts/awacode.typescript-0.1.0.vsix');
	assert.ok(catTs.capabilities.includes('languageServers'));
	assert.ok(catTs.capabilities.includes('views'));
});

test('2. package.json, JSONC tsconfig.json, lockfile PM detection & NPM Scripts TreeView', () => {
	const tempRoot = mkdtempSync(join(tmpdir(), 'awa-ts-ws-'));
	try {
		writeFileSync(join(tempRoot, 'pnpm-lock.yaml'), 'lockfileVersion: 9.0\n');
		writeFileSync(join(tempRoot, 'package.json'), JSON.stringify({
			name: 'acme-monorepo',
			version: '1.2.3',
			private: true,
			type: 'module',
			workspaces: ['packages/*'],
			scripts: {
				build: 'tsc -b',
				test: 'vitest run',
				lint: 'eslint .',
			},
			dependencies: { zod: '^3.24.0' },
			devDependencies: { typescript: '^5.8.2', vitest: '^3.0.0' },
		}, null, 2));
		writeFileSync(join(tempRoot, 'tsconfig.json'), `{
  // JSONC comment allowed
  "compilerOptions": {
    "target": "ES2024",
    "strict": true, /* trailing comma */
  },
  "include": ["src/**/*.ts",],
}`);
		mkdirSync(join(tempRoot, 'packages', 'web'), { recursive: true });
		writeFileSync(join(tempRoot, 'packages', 'web', 'package.json'), JSON.stringify({
			name: '@acme/web',
			version: '0.4.0',
			scripts: { dev: 'vite', preview: 'vite preview' },
			dependencies: { react: '^19.0.0' },
		}, null, 2));

		const host = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'full-vscode' });
		const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
		const api = mod.activate(host.context);

		const snap = api.workspaceModel.getSnapshot();
		assert.equal(snap.packages.length, 2);
		assert.equal(snap.packages[0].name, 'acme-monorepo');
		assert.equal(snap.packages[1].name, '@acme/web');
		assert.equal(snap.packageManager.packageManager, 'pnpm');
		assert.equal(snap.packageManager.source, 'lockfile');
		assert.equal(snap.typescriptVersion, '5.8.2');
		assert.equal(snap.tsconfigs.length, 1);
		assert.equal(snap.tsconfigs[0].compilerOptions.strict, true);

		// Lockfile detection unit checks for yarn / bun / npm
		const yarnDir = join(tempRoot, 'pm-yarn');
		const bunDir = join(tempRoot, 'pm-bun');
		const npmDir = join(tempRoot, 'pm-npm');
		mkdirSync(yarnDir); writeFileSync(join(yarnDir, 'yarn.lock'), '');
		mkdirSync(bunDir); writeFileSync(join(bunDir, 'bun.lockb'), '');
		mkdirSync(npmDir); writeFileSync(join(npmDir, 'package-lock.json'), '{}');
		assert.equal(api.parsers.detectPackageManagerForRoot(yarnDir, 'auto').packageManager, 'yarn');
		assert.equal(api.parsers.detectPackageManagerForRoot(bunDir, 'auto').packageManager, 'bun');
		assert.equal(api.parsers.detectPackageManagerForRoot(npmDir, 'auto').packageManager, 'npm');

		// NPM Scripts TreeView hierarchy & click-to-run command binding
		assert.ok(host.registeredTreeViews.has('awacode.typescript.npmScripts'));
		const rootNodes = api.npmScriptsProvider.getChildren();
		assert.equal(rootNodes.length, 2);
		const rootItem = api.npmScriptsProvider.getTreeItem(rootNodes[0]);
		assert.equal(rootItem.contextValue, 'awaNpmPackage');
		assert.match(String(rootItem.description), /pnpm/);

		const scriptNodes = api.npmScriptsProvider.getChildren(rootNodes[0]);
		assert.deepEqual(scriptNodes.map(n => n.scriptName), ['build', 'lint', 'test']);
		const testItem = api.npmScriptsProvider.getTreeItem(scriptNodes[2]);
		assert.equal(testItem.contextValue, 'awaNpmScript');
		assert.equal(testItem.command.command, 'awacode.typescript.runNpmScript');
		assert.equal(testItem.iconPath.id, 'beaker');

		// Live Status Bar reflects TS version & package manager
		const sb = api.statusBar.getSnapshot();
		assert.equal(sb.attachedCount, 2);
		assert.equal(sb.runtimeText, 'TS 5.8.2 (pnpm)');

		mod.deactivate();
	} finally {
		rmSync(tempRoot, { recursive: true, force: true });
	}
});

test('3. Pure TS/JS AST-lite refactorings & Vitest/Jest/Node test discovery with exact line numbers', () => {
	const host = createMockVsCodeHost({ mode: 'strict-minimal' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);

	// Organize Imports: dedup, merge, directives, node:*, external, aliased, relative, import type
	const messyTs = [
		"'use strict';",
		"import { z, a } from './local';",
		"import { b } from './local';",
		"import React from 'react';",
		"import { useState } from 'react';",
		"import { readFileSync } from 'node:fs';",
		"import type { Config } from '@/types';",
		"import 'reflect-metadata';",
		"import 'reflect-metadata';",
		'',
		'export const x = readFileSync;',
		'',
	].join('\n');

	const organized = api.refactor.organizeImportsText(messyTs);
	const expectedOrganized = [
		"'use strict';",
		'',
		"import 'reflect-metadata';",
		'',
		"import { readFileSync } from 'node:fs';",
		'',
		"import React, { useState } from 'react';",
		'',
		"import type { Config } from '@/types';",
		'',
		"import { a, b, z } from './local';",
		'',
		'export const x = readFileSync;',
		'',
	].join('\n');
	assert.equal(organized, expectedOrganized);

	// Convert to Arrow Function
	const fnCode = [
		'export async function computeTotal<T>(items: T[], tax: number): Promise<number> {',
		'  return items.length * tax;',
		'}',
	].join('\n');
	const arrowRes = api.refactor.convertToArrowFunctionText(fnCode, 0);
	assert.equal(arrowRes.changed, true);
	assert.equal(arrowRes.functionName, 'computeTotal');
	assert.ok(arrowRes.text.startsWith('export const computeTotal = async <T>(items: T[], tax: number): Promise<number> => {'));
	assert.ok(arrowRes.text.trimEnd().endsWith('};'));

	// Toggle Async/Await (adds async + wraps Promise<T>, then unwraps back)
	const syncCode = 'export function loadUser(id: string): User {\n  return { id };\n}';
	const toAsync = api.refactor.toggleAsyncAwaitText(syncCode, 0);
	assert.equal(toAsync.changed, true);
	assert.equal(toAsync.isAsync, true);
	assert.ok(toAsync.text.startsWith('export async function loadUser(id: string): Promise<User> {'));

	const backSync = api.refactor.toggleAsyncAwaitText(toAsync.text, 0);
	assert.equal(backSync.changed, true);
	assert.equal(backSync.isAsync, false);
	assert.ok(backSync.text.startsWith('export function loadUser(id: string): User {'));

	// Vitest / Jest / Node test discovery with nested suites & exact 1-based line numbers
	const testFileSrc = [
		"import { describe, it, test } from 'vitest';",
		'',
		"describe('Calculator', () => {",
		"  describe('addition', () => {",
		"    it('adds positive numbers', () => {",
		'      expect(1 + 2).toBe(3);',
		'    });',
		"    it.skip('handles BigInt', () => {});",
		'  });',
		"  test.concurrent('multiplies asynchronously', async () => {",
		'    expect(2 * 3).toBe(6);',
		'  });',
		'});',
	].join('\n');

	const discovered = api.testing.discoverTestsInTsSource(testFileSrc, '/repo/src/calc.test.ts', '/repo', 'vitest');
	assert.equal(discovered.suites.length, 2);
	assert.equal(discovered.tests.length, 3);
	assert.equal(discovered.tests[0].line, 5);
	assert.equal(discovered.tests[0].fullName, 'Calculator > addition > adds positive numbers');
	assert.equal(discovered.tests[1].line, 8);
	assert.equal(discovered.tests[1].modifier, 'skip');
	assert.equal(discovered.tests[2].line, 10);
	assert.equal(discovered.tests[2].fullName, 'Calculator > multiplies asynchronously');
	assert.equal(discovered.tests[2].modifier, 'concurrent');

	const atCursor = api.testing.findTestAtLine(discovered, 6);
	assert.equal(atCursor.name, 'adds positive numbers');

	const vitestCmd = api.testing.buildTestRunCommand('vitest', { filePath: '/repo/src/calc.test.ts', testName: 'adds positive numbers' });
	assert.ok(vitestCmd.args.includes('-t'));
	assert.ok(vitestCmd.args.includes('adds positive numbers'));

	mod.deactivate();
});

test('4. Real read-only TypeScript Doctor & tsconfig scaffolding presets', () => {
	const host = createMockVsCodeHost({ mode: 'full-vscode' });
	const mod = loadBuiltExtensionWithMockVsCode(host.mockVscode);
	const api = mod.activate(host.context);

	const report = api.tooling.runDoctor();
	assert.equal(report.tooling.node.available, true, 'Expected real node runtime to be detected');
	assert.ok(report.tooling.node.version?.startsWith('v'), `Unexpected node version: ${report.tooling.node.version}`);
	assert.equal(report.tooling.npm.available, true, 'Expected real npm to be detected');
	assert.ok(['healthy', 'degraded'].includes(report.health));
	assert.ok(report.summaryLines.some(l => l.includes('node:')));
	assert.ok(report.summaryLines.some(l => l.includes('typescript-language-server:')));

	// Verify all 4 tsconfig templates emit valid JSON
	for (const preset of ['node-esm', 'react-app', 'library', 'strict-ts5']) {
		const raw = api.refactor.buildTsConfigTemplate(preset);
		const parsed = JSON.parse(raw);
		assert.equal(parsed.compilerOptions.strict, true);
	}

	mod.deactivate();
});

test('5. Dual-host activation (strict-minimal AwA.Code & full-vscode) and end-to-end command execution', async () => {
	const tempRoot = mkdtempSync(join(tmpdir(), 'awa-ts-e2e-'));
	try {
		writeFileSync(join(tempRoot, 'package.json'), JSON.stringify({
			name: 'sample-ts-app',
			version: '0.1.0',
			scripts: {
				hello: 'node -e "console.log(\'hello-from-script\')"',
			},
			dependencies: { lodash: '^4.17.21' },
			devDependencies: { typescript: '^5.8.0' },
		}, null, 2));

		// A. strict-minimal host (all optional UI RPCs throw) — MUST activate & run commands with ZERO crashes!
		const minimalHost = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'strict-minimal' });
		const minimalMod = loadBuiltExtensionWithMockVsCode(minimalHost.mockVscode);
		const minimalApi = minimalMod.activate(minimalHost.context);

		assert.equal(minimalApi.id, 'awacode.typescript');
		assert.equal(minimalApi.version, '0.1.0');
		assert.equal(minimalApi.capabilities.treeViews, false);
		assert.equal(minimalApi.capabilities.statusBar, false);
		assert.equal(minimalApi.capabilities.outputChannel, false);
		assert.equal(minimalHost.commands.size, minimalApi.commands.length);

		// Run commands safely in strict-minimal mode
		const doc = minimalHost.makeDocument(
			join(tempRoot, 'index.ts'),
			"import { b } from './x';\nimport { a } from 'node:path';\n\nexport function greet(name: string): string {\n  return name;\n}\n",
			'typescript'
		);
		minimalHost.setActiveDocument(doc, 3, 0);

		const orgRes = await minimalHost.mockVscode.commands.executeCommand('awacode.typescript.organizeImports');
		assert.equal(orgRes.ok, true);
		assert.equal(orgRes.changed, true);

		const arrowRes = await minimalHost.mockVscode.commands.executeCommand('awacode.typescript.convertToArrowFunction', undefined, 5);
		assert.equal(arrowRes.ok, true);
		assert.equal(arrowRes.functionName, 'greet');

		const asyncRes = await minimalHost.mockVscode.commands.executeCommand('awacode.typescript.toggleAsyncAwait', undefined, 5);
		assert.equal(asyncRes.ok, true);
		assert.equal(asyncRes.isAsync, true);

		const scaffoldRes = await minimalHost.mockVscode.commands.executeCommand('awacode.typescript.scaffoldTsConfig', 'strict-ts5', tempRoot);
		assert.equal(scaffoldRes.ok, true);
		assert.ok(existsSync(join(tempRoot, 'tsconfig.json')));

		const pmRes = await minimalHost.mockVscode.commands.executeCommand('awacode.typescript.selectPackageManager', 'pnpm');
		assert.equal(pmRes.ok, true);
		assert.equal(pmRes.active, 'pnpm');
		assert.equal(pmRes.persisted.persistedViaState, true);

		const depRes = await minimalHost.mockVscode.commands.executeCommand('awacode.typescript.inspectDependencies');
		assert.equal(depRes.ok, true);
		assert.equal(depRes.counts.total, 2);

		const openTsRes = await minimalHost.mockVscode.commands.executeCommand('awacode.typescript.openTsConfig');
		assert.equal(openTsRes.ok, true);

		// Switch back to npm and run real script!
		await minimalHost.mockVscode.commands.executeCommand('awacode.typescript.selectPackageManager', 'npm');
		const runRes = await minimalHost.mockVscode.commands.executeCommand('awacode.typescript.runNpmScript', 'hello');
		assert.equal(runRes.ok, true);
		assert.match(runRes.stdout, /hello-from-script/);

		const doctorRes = await minimalHost.mockVscode.commands.executeCommand('awacode.typescript.doctor');
		assert.equal(doctorRes.tooling.node.available, true);

		minimalMod.deactivate();

		// B. full-vscode host — verify TreeView, StatusBar, OutputChannel capabilities all light up!
		const fullHost = createMockVsCodeHost({ workspaceRoot: tempRoot, mode: 'full-vscode' });
		const fullMod = loadBuiltExtensionWithMockVsCode(fullHost.mockVscode);
		const fullApi = fullMod.activate(fullHost.context);

		assert.equal(fullApi.capabilities.treeViews, true);
		assert.equal(fullApi.capabilities.statusBar, true);
		assert.equal(fullApi.capabilities.outputChannel, true);
		assert.equal(fullHost.createdStatusBarItems.length, 2);
		assert.ok(fullHost.registeredTreeViews.has('awacode.typescript.npmScripts'));

		const outRes = await fullHost.mockVscode.commands.executeCommand('awacode.typescript.showOutput');
		assert.equal(outRes.ok, true);
		assert.equal(outRes.shown, true);

		fullMod.deactivate();
	} finally {
		rmSync(tempRoot, { recursive: true, force: true });
	}
});
