// Declarative checks for awacode.awaui: manifest, NLS keys, grammar, language configuration, the native (C# NativeAOT)
// entry point, POSIX executable zip attributes and the packed VSIX / catalog. Behaviour (agent protocol, session
// discovery, tool resolution, diagnostic catalog, project scaffolding) is covered by the xUnit tests in native/tests
// (run them with `node tools/test-native.mjs --extension awa-awaui`).
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { createDeterministicZip, packAllExtensions, packNativeExtension } from '../../../tools/pack-vsix.mjs';

const here = fileURLToPath(new URL('.', import.meta.url));
const extDir = resolve(here, '..');
const repoRoot = resolve(extDir, '..', '..');
const pkg = JSON.parse(readFileSync(join(extDir, 'package.json'), 'utf8'));
const nlsEn = JSON.parse(readFileSync(join(extDir, 'package.nls.json'), 'utf8'));
const nlsZh = JSON.parse(readFileSync(join(extDir, 'package.nls.zh.json'), 'utf8'));
const vsixPath = join(repoRoot, 'artifacts', `awacode.awaui-${pkg.version}.vsix`);
const shaPath = `${vsixPath}.sha256`;
const catalogPath = join(repoRoot, 'artifacts', 'catalog.json');

const expectedCommands = [
	'awaui.run',
	'awaui.preview.open',
	'awaui.hotReload.start',
	'awaui.hotReload.apply',
	'awaui.verifyNow',
	'awaui.newProject',
	'awaui.doctor',
	'awaui.explainDiagnostic',
	'awaui.restartLanguageServer',
	'awaui.sessions.refresh',
	'awaui.sessions.clean',
	'awaui.sessions.snapshot',
	'awaui.sessions.screenshot',
	'awaui.sessions.logs',
];

function zipEntries(archivePath) {
	return execFileSync('unzip', ['-Z1', archivePath], { encoding: 'utf8' })
		.trim()
		.split(/\r?\n/)
		.filter(Boolean);
}

function collectNlsPlaceholders(node, found = new Set()) {
	if (typeof node === 'string') {
		const match = /^%([^%]+)%$/.exec(node);
		if (match) found.add(match[1]);
	} else if (Array.isArray(node)) {
		for (const item of node) collectNlsPlaceholders(item, found);
	} else if (node && typeof node === 'object') {
		for (const val of Object.values(node)) collectNlsPlaceholders(val, found);
	}
	return found;
}

function readZipExternalModes(zipBuf) {
	// Parse Central Directory entries to verify POSIX mode bits (high 16 bits of external attributes).
	const modes = new Map();
	let pos = 0;
	while (pos + 46 <= zipBuf.length) {
		const sig = zipBuf.readUInt32LE(pos);
		if (sig === 0x02014b50) {
			const nameLen = zipBuf.readUInt16LE(pos + 28);
			const extraLen = zipBuf.readUInt16LE(pos + 30);
			const commentLen = zipBuf.readUInt16LE(pos + 32);
			const extAttrs = zipBuf.readUInt32LE(pos + 38);
			const name = zipBuf.toString('utf8', pos + 46, pos + 46 + nameLen);
			modes.set(name, extAttrs >>> 16);
			pos += 46 + nameLen + extraLen + commentLen;
		} else {
			pos++;
		}
	}
	return modes;
}

test('1. awacode.awaui manifest: native C# AOT entry, commands, editorLangId menu, NLS keys and settings', () => {
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'awaui');
	assert.equal(pkg.version, '0.2.1');
	assert.equal(pkg.license, 'MIT');

	// Native-only: AwA.Code runs the NativeAOT host declared by awa.nativeMain; there is no Node entry.
	assert.equal(pkg.main, undefined, 'package.json must not declare a Node main');
	assert.equal(pkg.browser, undefined, 'package.json must not declare a browser entry');
	assert.equal(pkg.scripts, undefined);
	assert.equal(pkg.devDependencies, undefined);
	assert.deepEqual(pkg.awa?.nativeMain, {
		path: 'dist/awa-awaui',
		protocol: 2,
		documentSync: 'all',
		dev: {
			command: 'dotnet',
			args: ['run', '--project', 'native/AwaUiStudio.Native.csproj', '--no-launch-profile'],
		},
	});
	assert.ok(existsSync(join(extDir, 'native', 'AwaUiStudio.Native.csproj')));
	assert.ok(existsSync(join(extDir, 'native', 'tests', 'AwaUiStudio.Native.Tests.csproj')));
	assert.ok(!existsSync(join(extDir, 'src')), 'TypeScript sources must not exist');
	assert.ok(!existsSync(join(extDir, 'dist', 'extension.js')), 'Node bundle must not exist');

	// Activation events
	for (const event of [
		'onLanguage:awaui',
		'workspaceContains:**/*.awaui',
		'workspaceContains:**/awaui.json',
		'onView:awaui.sessions',
		'onCommand:awaui.run',
		'onCommand:awaui.preview.open',
		'onCommand:awaui.hotReload.start',
		'onCommand:awaui.hotReload.apply',
		'onCommand:awaui.verifyNow',
		'onCommand:awaui.newProject',
		'onCommand:awaui.doctor',
		'onCommand:awaui.explainDiagnostic',
		'onCommand:awaui.restartLanguageServer',
	]) {
		assert.ok(pkg.activationEvents.includes(event), `Missing activation event ${event}`);
	}

	// Languages, grammars, LSP preset, views, commands & settings
	assert.deepEqual(pkg.contributes.languages.map(l => l.id), ['awaui']);
	assert.deepEqual(pkg.contributes.languages[0].extensions, ['.awaui']);
	assert.equal(pkg.contributes.grammars.length, 1);
	assert.equal(pkg.contributes.grammars[0].scopeName, 'source.awaui');
	assert.deepEqual(pkg.contributes.grammars[0].embeddedLanguages, { 'source.cs': 'csharp', 'source.css': 'css' });
	assert.deepEqual(pkg.contributes.snippets, [
		{ language: 'awaui', path: './snippets/awaui.code-snippets' },
	]);
	assert.deepEqual(pkg.contributes.awacode.languageServers.awaui, {
		languages: ['awaui'],
		displayName: 'AwAUI Language Server',
	});
	assert.deepEqual(pkg.contributes.commands.map(c => c.command), expectedCommands);
	assert.deepEqual(pkg.contributes.views.explorer.map(v => v.id), ['awaui.sessions']);
	assert.ok(Object.keys(pkg.contributes.configuration.properties).length >= 12);

	// editor/title must use editorLangId (NOT resourceLangId) so Preview and Run render in AwA.Code.
	const editorTitle = pkg.contributes.menus['editor/title'];
	assert.ok(Array.isArray(editorTitle) && editorTitle.length >= 2, 'Missing editor/title menu');
	const previewTitleItem = editorTitle.find(item => item.command === 'awaui.preview.open');
	assert.ok(previewTitleItem, 'Missing awaui.preview.open in editor/title');
	assert.equal(previewTitleItem.when, 'editorLangId == awaui');
	const runTitleItem = editorTitle.find(item => item.command === 'awaui.run');
	assert.ok(runTitleItem, 'Missing awaui.run in editor/title');
	assert.equal(runTitleItem.when, 'editorLangId == awaui');
	const editorContext = pkg.contributes.menus['editor/context'];
	assert.ok(Array.isArray(editorContext) && editorContext.some(i => i.command === 'awaui.preview.open' && i.when === 'editorLangId == awaui'), 'Missing awaui.preview.open in editor/context');
	const explorerContext = pkg.contributes.menus['explorer/context'];
	assert.ok(Array.isArray(explorerContext) && explorerContext.some(i => i.command === 'awaui.preview.open' && i.when === 'resourceExtname == .awaui'), 'Missing awaui.preview.open in explorer/context');
	assert.ok(Array.isArray(pkg.contributes.keybindings) && pkg.contributes.keybindings.some(k => k.command === 'awaui.preview.open' && k.when === 'editorLangId == awaui'), 'Missing awaui.preview.open keybinding');
	assert.ok(!JSON.stringify(pkg.contributes.menus).includes('resourceLangId'), 'Menus must not use resourceLangId');

	// Strict menu group and command compliance
	for (const [menuId, entries] of Object.entries(pkg.contributes.menus)) {
		for (const entry of entries) {
			if (entry.group) {
				assert.match(entry.group, /^[^@]+(?:@-?\d+)?$/, `Invalid group '${entry.group}' in '${menuId}'`);
			}
			if (entry.command) {
				assert.ok(expectedCommands.includes(entry.command), `Menu '${menuId}' references unknown command ${entry.command}`);
			}
		}
	}

	// NLS key completeness across package.nls.json and package.nls.zh.json
	const placeholders = collectNlsPlaceholders(pkg);
	assert.ok(placeholders.size >= 20, `Expected >= 20 NLS keys, got ${placeholders.size}`);
	assert.deepEqual(Object.keys(nlsEn).sort(), Object.keys(nlsZh).sort(), 'NLS key sets differ between en and zh');
	for (const key of placeholders) {
		assert.equal(typeof nlsEn[key], 'string', `Missing key '${key}' in package.nls.json`);
		assert.ok(nlsEn[key].trim().length > 0, `Empty value for '${key}' in package.nls.json`);
		assert.equal(typeof nlsZh[key], 'string', `Missing key '${key}' in package.nls.zh.json`);
		assert.ok(nlsZh[key].trim().length > 0, `Empty value for '${key}' in package.nls.zh.json`);
	}
});

test('2. AwAUI grammar and language configuration are valid', () => {
	const grammar = JSON.parse(readFileSync(join(extDir, 'syntaxes', 'awaui.tmLanguage.json'), 'utf8'));
	assert.equal(grammar.scopeName, 'source.awaui');
	assert.deepEqual(grammar.fileTypes, ['awaui']);
	assert.ok(Array.isArray(grammar.patterns) && grammar.patterns.length > 0);
	assert.ok(grammar.repository && typeof grammar.repository === 'object');

	const langCfg = JSON.parse(readFileSync(join(extDir, 'language-configuration.json'), 'utf8'));
	assert.deepEqual(langCfg.comments?.blockComment, ['@*', '*@']);
	assert.ok(Array.isArray(langCfg.brackets) && langCfg.brackets.length >= 4);

	const snippets = JSON.parse(readFileSync(join(extDir, 'snippets', 'awaui.code-snippets'), 'utf8'));
	const snippetEntries = Object.entries(snippets);
	assert.ok(snippetEntries.length >= 20, `Expected >= 20 AwAUI snippets, got ${snippetEntries.length}`);
	for (const [name, entry] of snippetEntries) {
		assert.ok(
			(typeof entry.prefix === 'string' && entry.prefix.trim().length > 0) ||
			(Array.isArray(entry.prefix) && entry.prefix.length > 0 && entry.prefix.every(p => typeof p === 'string' && p.trim().length > 0)),
			`Snippet '${name}' must declare a non-empty prefix`,
		);
		assert.ok(
			(typeof entry.body === 'string' && entry.body.length > 0) ||
			(Array.isArray(entry.body) && entry.body.length > 0 && entry.body.every(line => typeof line === 'string')),
			`Snippet '${name}' must declare a non-empty body`,
		);
	}
});

test('3. Deterministic universal VSIX, executable POSIX modes, missing-LSP warning and catalog integrity', () => {
	assert.ok(existsSync(vsixPath), `Missing VSIX: ${vsixPath} (run npm run pack)`);
	assert.ok(existsSync(shaPath), `Missing SHA-256: ${shaPath}`);
	const verified = packAllExtensions('verify');
	assert.equal(verified.ok, true);

	// Universal VSIX keeps declarative assets and excludes server/, native/, dist/, test/.
	const entries = zipEntries(vsixPath);
	for (const reqEntry of [
		'[Content_Types].xml',
		'extension.vsixmanifest',
		'extension/package.json',
		'extension/package.nls.json',
		'extension/package.nls.zh.json',
		'extension/syntaxes/awaui.tmLanguage.json',
		'extension/snippets/awaui.code-snippets',
		'extension/language-configuration.json',
		'extension/icon.png',
		'extension/README.md',
		'extension/LICENSE.txt',
	]) {
		assert.ok(entries.includes(reqEntry), `VSIX missing entry: ${reqEntry}`);
	}
	for (const entry of entries) {
		for (const excluded of ['extension/src/', 'extension/dist/', 'extension/native/', 'extension/test/', 'extension/server/']) {
			assert.ok(!entry.startsWith(excluded), `Universal VSIX must not contain ${entry}`);
		}
	}
	const packedPkg = JSON.parse(execFileSync('unzip', ['-p', vsixPath, 'extension/package.json'], { encoding: 'utf8' }));
	assert.equal(packedPkg.main, undefined);
	assert.equal(packedPkg.awa?.nativeMain, undefined);
	assert.equal(packedPkg.version, pkg.version);

	const catalog = JSON.parse(readFileSync(catalogPath, 'utf8'));
	const catAwaUi = catalog.extensions.find(e => e.id === 'awacode.awaui');
	assert.ok(catAwaUi, 'Missing awacode.awaui in artifacts/catalog.json');
	assert.equal(catAwaUi.version, pkg.version);
	assert.equal(catAwaUi.vsixRelativePath, `artifacts/awacode.awaui-${pkg.version}.vsix`);
	assert.equal(catAwaUi.commandCount, expectedCommands.length);
	assert.ok(catAwaUi.capabilities.includes('languageServers'));
	assert.ok(catAwaUi.capabilities.includes('snippets'));
	assert.ok(catAwaUi.capabilities.includes('nativeHost'));

	// createDeterministicZip writes 0o100755 for executable entries and 0o100644 for regular files.
	const zipBuf = createDeterministicZip([
		{ path: 'extension/dist/awa-awaui', data: Buffer.from('#!/bin/sh\n'), executable: true },
		{ path: 'extension/README.md', data: Buffer.from('hello\n') },
	]);
	const modes = readZipExternalModes(zipBuf);
	assert.equal(modes.get('extension/dist/awa-awaui'), 0o100755);
	assert.equal(modes.get('extension/README.md'), 0o100644);

	// packNativeExtension emits a warning when awa-awaui is packed without staged server/awaui-lsp.dll and sets 0o100755 for Unix native binaries.
	const scratch = mkdtempSync(join(tmpdir(), 'awa-awaui-pack-test-'));
	try {
		const fakeExt = join(scratch, 'ext');
		const outDir = join(scratch, 'out');
		mkdirSync(join(fakeExt, 'syntaxes'), { recursive: true });
		writeFileSync(join(fakeExt, 'package.json'), readFileSync(join(extDir, 'package.json')));
		writeFileSync(join(fakeExt, 'README.md'), '# test\n');
		const fakeExe = join(scratch, 'awa-awaui');
		writeFileSync(fakeExe, Buffer.from([0xcf, 0xfa, 0xed, 0xfe, 0x00, 0x00, 0x00, 0x00]));

		const packed = packNativeExtension(fakeExt, {
			targetPlatform: 'darwin-arm64',
			executablePath: fakeExe,
			outDir,
		});
		assert.ok(packed.warnings.some(w => w.includes('server/awaui-lsp.dll')), 'Expected missing server/awaui-lsp.dll warning');
		const nativeModes = readZipExternalModes(readFileSync(join(outDir, packed.assetName)));
		assert.equal(nativeModes.get('extension/dist/awa-awaui'), 0o100755);
		assert.equal(nativeModes.get('extension/package.json'), 0o100644);
	} finally {
		rmSync(scratch, { recursive: true, force: true });
	}
});
