// Declarative checks for awacode.go: manifest, grammars, snippets, the native (C# NativeAOT) entry point and the
// packed VSIX / catalog. Behaviour (parsers, AST-lite, doctor, debug provider, commands) is covered by the xUnit
// tests in native/tests (run them with `node tools/test-native.mjs --extension awa-go`).
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { packAllExtensions } from '../../../tools/pack-vsix.mjs';

const here = fileURLToPath(new URL('.', import.meta.url));
const extDir = resolve(here, '..');
const repoRoot = resolve(extDir, '..', '..');
const pkg = JSON.parse(readFileSync(join(extDir, 'package.json'), 'utf8'));
const nlsEn = JSON.parse(readFileSync(join(extDir, 'package.nls.json'), 'utf8'));
const nlsZh = JSON.parse(readFileSync(join(extDir, 'package.nls.zh.json'), 'utf8'));
const vsixPath = join(repoRoot, 'artifacts', `awacode.go-${pkg.version}.vsix`);
const shaPath = `${vsixPath}.sha256`;
const catalogPath = join(repoRoot, 'artifacts', 'catalog.json');

const expectedCommands = [
	'awacode.go.testAll',
	'awacode.go.testPackage',
	'awacode.go.testAtCursor',
	'awacode.go.runTest',
	'awacode.go.debugTest',
	'awacode.go.build',
	'awacode.go.run',
	'awacode.go.vet',
	'awacode.go.modTidy',
	'awacode.go.formatFile',
	'awacode.go.addStructTags',
	'awacode.go.inspectModule',
	'awacode.go.generateLaunchJson',
	'awacode.go.doctor',
	'awacode.go.explorer.refresh',
	'awacode.go.explorer.openItem',
];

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

function zipEntries(archivePath) {
	return execFileSync('unzip', ['-Z1', archivePath], { encoding: 'utf8' })
		.trim()
		.split(/\r?\n/)
		.filter(Boolean);
}

test('1. awacode.go v0.2.0 manifest: native C# AOT entry, no Node main, commands, gopls LSP preset, awa-delve debugger', () => {
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'go');
	assert.equal(pkg.version, '0.3.0');
	assert.equal(pkg.license, 'MIT');

	// Native-only: AwA.Code runs the NativeAOT host declared by awa.nativeMain; there is no Node entry.
	assert.equal(pkg.main, undefined, 'package.json must not declare a Node main');
	assert.equal(pkg.scripts, undefined);
	assert.equal(pkg.devDependencies, undefined);
	assert.deepEqual(pkg.awa?.nativeMain, {
		path: 'dist/awa-go',
		protocol: 2,
		documentSync: 'selector',
		dev: {
			command: 'dotnet',
			args: ['run', '--project', 'native/AwaGo.Native.csproj', '--no-launch-profile'],
		},
	});
	assert.ok(existsSync(join(extDir, 'native', 'AwaGo.Native.csproj')));
	assert.ok(existsSync(join(extDir, 'native', 'tests', 'AwaGo.Native.Tests.csproj')));
	assert.ok(!existsSync(join(extDir, 'src')), 'TypeScript sources must be gone');
	assert.ok(!existsSync(join(extDir, 'dist', 'extension.js')), 'Node bundle must be gone');

	// Activation events cover every command plus language / workspace / view / debug triggers.
	for (const event of ['onLanguage:go', 'onLanguage:gomod', 'onLanguage:gosum', 'workspaceContains:**/go.mod', 'workspaceContains:**/go.work',
		'workspaceContains:**/*.go', 'onView:awacode.go.explorer', 'onDebugInitialConfigurations', 'onDebugResolve:awa-delve']) {
		assert.ok(pkg.activationEvents.includes(event), `Missing activation event ${event}`);
	}
	for (const command of expectedCommands) {
		assert.ok(pkg.activationEvents.includes(`onCommand:${command}`), `Missing onCommand activation for ${command}`);
	}

	// Languages & grammars
	assert.deepEqual(pkg.contributes.languages.map(l => l.id), ['go', 'gomod', 'gosum']);
	assert.equal(pkg.contributes.grammars.length, 2);
	assert.equal(pkg.contributes.grammars[0].scopeName, 'source.go');
	assert.equal(pkg.contributes.grammars[1].scopeName, 'go.mod');
	for (const lang of pkg.contributes.languages.filter(l => l.configuration)) {
		JSON.parse(readFileSync(join(extDir, lang.configuration), 'utf8'));
	}

	// gopls LSP preset
	const gopls = pkg.contributes.awacode.languageServers.gopls;
	assert.ok(gopls, 'Missing gopls preset');
	assert.equal(gopls.command, 'gopls');
	assert.deepEqual(gopls.args, ['serve']);
	assert.deepEqual(gopls.languages, ['go', 'gomod', 'gosum']);

	// Explorer view, task definitions, debuggers, submenus, settings & commands
	assert.deepEqual(pkg.contributes.views.explorer.map(v => v.id), ['awacode.go.explorer']);
	assert.equal(pkg.contributes.taskDefinitions[0].type, 'awa-go');
	assert.equal(pkg.contributes.debuggers[0].type, 'awa-delve');
	assert.equal(pkg.contributes.debuggers[0].initialConfigurations.length, 3);
	assert.ok(pkg.contributes.debuggers[0].configurationSnippets.length >= 3);
	assert.equal(pkg.contributes.submenus[0].label, '%awacode.go.submenu.tools%');
	assert.ok(Object.keys(pkg.contributes.configuration.properties).length >= 12);
	assert.deepEqual(pkg.contributes.commands.map(c => c.command), expectedCommands);

	// editor/title menu must use editorLangId (never resourceLangId)
	const editorTitle = pkg.contributes.menus['editor/title'];
	assert.ok(Array.isArray(editorTitle) && editorTitle.length >= 2, 'Missing editor/title menu');
	assert.equal(editorTitle.find(m => m.command === 'awacode.go.run')?.when, 'editorLangId == go');
	assert.equal(editorTitle.find(m => m.command === 'awacode.go.testPackage')?.when, 'editorLangId == go');
	assert.ok(!JSON.stringify(pkg.contributes.menus).includes('resourceLangId'), 'Menus must not use resourceLangId');
	assert.ok(pkg.contributes.menus['view/title']?.some(m => m.command === 'awacode.go.explorer.refresh'));
	assert.ok(pkg.contributes.menus['view/item/context']?.some(m => m.command === 'awacode.go.runTest'));
	assert.ok(pkg.contributes.menus['view/item/context']?.some(m => m.command === 'awacode.go.debugTest'));

	// Bilingual NLS completeness across package.nls.json and package.nls.zh.json
	const placeholders = collectNlsPlaceholders(pkg);
	assert.ok(placeholders.size >= 40, `Expected >= 40 NLS keys, got ${placeholders.size}`);
	assert.deepEqual(Object.keys(nlsEn).sort(), Object.keys(nlsZh).sort(), 'NLS key sets differ between en and zh');
	for (const key of placeholders) {
		assert.equal(typeof nlsEn[key], 'string', `Missing key '${key}' in package.nls.json`);
		assert.ok(nlsEn[key].trim().length > 0, `Empty value for '${key}' in package.nls.json`);
		assert.equal(typeof nlsZh[key], 'string', `Missing key '${key}' in package.nls.zh.json`);
		assert.ok(nlsZh[key].trim().length > 0, `Empty value for '${key}' in package.nls.zh.json`);
	}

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
			if (entry.command) {
				assert.ok(expectedCommands.includes(entry.command), `Menu '${menuId}' references unknown command ${entry.command}`);
			}
		}
	}
});

test('2. Go / go.mod grammars and 30 idiomatic Go snippets', () => {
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
	for (const [name, snippet] of Object.entries(snippets)) {
		assert.ok(Array.isArray(snippet.body) || typeof snippet.body === 'string', `Snippet ${name} has no body`);
	}
});

test('3. Deterministic universal VSIX, platform VSIX & catalog integrity', () => {
	assert.ok(existsSync(vsixPath), `Missing VSIX: ${vsixPath} (run npm run pack)`);
	assert.ok(existsSync(shaPath), `Missing SHA-256: ${shaPath}`);
	const verified = packAllExtensions('verify');
	assert.equal(verified.ok, true);

	// The universal package is the declarative fallback: grammars, snippets, settings, no executable or sources.
	const entries = zipEntries(vsixPath);
	for (const reqEntry of [
		'[Content_Types].xml',
		'extension.vsixmanifest',
		'extension/package.json',
		'extension/package.nls.json',
		'extension/package.nls.zh.json',
		'extension/syntaxes/go.tmLanguage.json',
		'extension/syntaxes/gomod.tmLanguage.json',
		'extension/snippets/go.code-snippets',
		'extension/language-configuration.json',
		'extension/gomod-language-configuration.json',
		'extension/icon.svg',
		'extension/README.md',
		'extension/LICENSE.txt',
	]) {
		assert.ok(entries.includes(reqEntry), `VSIX missing entry: ${reqEntry}`);
	}
	for (const entry of entries) {
		for (const excluded of ['extension/src/', 'extension/dist/', 'extension/native/', 'extension/test/']) {
			assert.ok(!entry.startsWith(excluded), `Universal VSIX must not contain ${entry}`);
		}
	}
	const packedPkg = JSON.parse(execFileSync('unzip', ['-p', vsixPath, 'extension/package.json'], { encoding: 'utf8' }));
	assert.equal(packedPkg.main, undefined);
	assert.equal(packedPkg.version, pkg.version);

	const catalog = JSON.parse(readFileSync(catalogPath, 'utf8'));
	const catGo = catalog.extensions.find(e => e.id === 'awacode.go');
	assert.ok(catGo, 'Missing awacode.go in artifacts/catalog.json');
	assert.equal(catGo.version, pkg.version);
	assert.equal(catGo.vsixRelativePath, `artifacts/awacode.go-${pkg.version}.vsix`);
	assert.equal(catGo.commandCount, expectedCommands.length);
	assert.ok(catGo.capabilities.includes('languageServers'));
	assert.ok(catGo.capabilities.includes('debuggers'));
	assert.ok(!catGo.capabilities.includes('extensionHostRuntime'), 'awacode.go no longer ships a Node extension host entry');

	// Platform packages (built by tools/build-native.mjs) carry the NativeAOT executable at awa.nativeMain.path.
	for (const platform of catGo.platforms ?? []) {
		const platformVsix = join(repoRoot, 'artifacts', platform.assetName);
		assert.ok(existsSync(platformVsix), `Missing platform VSIX ${platform.assetName}`);
		const platformEntries = zipEntries(platformVsix);
		const exe = `extension/${pkg.awa.nativeMain.path}${platform.targetPlatform.startsWith('win32-') ? '.exe' : ''}`;
		assert.ok(platformEntries.includes(exe), `${platform.assetName} is missing ${exe}`);
		assert.ok(!platformEntries.some(e => e.startsWith('extension/src/') || e.startsWith('extension/native/')));
		const platformPkg = JSON.parse(execFileSync('unzip', ['-p', platformVsix, 'extension/package.json'], { encoding: 'utf8' }));
		assert.equal(platformPkg.awa.nativeMain.protocol, 2);
		assert.equal(platformPkg.main, undefined);
	}
});
