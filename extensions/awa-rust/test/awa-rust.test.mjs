// Declarative checks for awacode.rust: manifest, awa.nativeMain, grammars, language configuration, snippets and the
// packed VSIX / catalog. The extension logic is the NativeAOT C# host under native/ (xUnit tests in native/tests).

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
const vsixPath = join(repoRoot, 'artifacts', `awacode.rust-${pkg.version}.vsix`);
const shaPath = `${vsixPath}.sha256`;
const catalogPath = join(repoRoot, 'artifacts', 'catalog.json');

const expectedCommands = [
	'awacode.rust.check',
	'awacode.rust.build',
	'awacode.rust.testAll',
	'awacode.rust.testAtCursor',
	'awacode.rust.runTest',
	'awacode.rust.debugTest',
	'awacode.rust.debugBin',
	'awacode.rust.clippy',
	'awacode.rust.fmt',
	'awacode.rust.run',
	'awacode.rust.inspectCrate',
	'awacode.rust.deriveCommon',
	'awacode.rust.expandMacroHint',
	'awacode.rust.generateLaunchJson',
	'awacode.rust.doctor',
	'awacode.rust.explorer.refresh',
	'awacode.rust.explorer.openItem',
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

test('1. awacode.rust v0.2.0 manifest: native C# host (awa.nativeMain), no Node entry, contributions', () => {
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'rust');
	assert.equal(pkg.version, '0.3.0');
	assert.equal(pkg.license, 'MIT');
	assert.equal(pkg.main, undefined, 'official extensions ship only as NativeAOT C# hosts: no Node `main`');
	assert.equal(pkg.browser, undefined);
	assert.equal(pkg.scripts, undefined);
	assert.equal(pkg.devDependencies, undefined);
	assert.deepEqual(pkg.awa.nativeMain, {
		path: 'dist/awa-rust',
		protocol: 2,
		documentSync: 'selector',
		dev: { command: 'dotnet', args: ['run', '--project', 'native/AwaRust.Native.csproj', '--no-launch-profile'] },
	});
	assert.ok(existsSync(join(extDir, 'native', 'AwaRust.Native.csproj')));
	const csproj = readFileSync(join(extDir, 'native', 'AwaRust.Native.csproj'), 'utf8');
	assert.match(csproj, /<AssemblyName>awa-rust<\/AssemblyName>/);
	assert.match(csproj, /<PublishAot>true<\/PublishAot>/);
	assert.ok(!existsSync(join(extDir, 'src')), 'TypeScript sources were removed');
	assert.ok(!existsSync(join(extDir, 'tsconfig.json')));

	// Activation: languages, Cargo workspaces, explorer view, debug provider and every command
	for (const evt of ['onLanguage:rust', 'onLanguage:toml', 'workspaceContains:**/Cargo.toml', 'onView:awacode.rust.explorer', 'onDebugInitialConfigurations', 'onDebugResolve:awa-lldb']) {
		assert.ok(pkg.activationEvents.includes(evt), `Missing activation event ${evt}`);
	}
	for (const cmd of expectedCommands) {
		assert.ok(pkg.activationEvents.includes(`onCommand:${cmd}`), `Missing onCommand activation for ${cmd}`);
	}

	// Languages & grammars
	assert.deepEqual(pkg.contributes.languages.map(l => l.id), ['rust', 'toml']);
	assert.equal(pkg.contributes.grammars.length, 2);
	assert.equal(pkg.contributes.grammars[0].scopeName, 'source.rust');
	assert.equal(pkg.contributes.grammars[1].scopeName, 'source.toml');

	// rust-analyzer LSP preset
	const ra = pkg.contributes.awacode.languageServers['rust-analyzer'];
	assert.ok(ra, 'Missing rust-analyzer preset');
	assert.equal(ra.command, 'rust-analyzer');
	assert.deepEqual(ra.args, []);
	assert.deepEqual(ra.languages, ['rust']);

	// Explorer view, task definitions, debuggers, submenus, settings & commands
	assert.deepEqual(pkg.contributes.views.explorer.map(v => v.id), ['awacode.rust.explorer']);
	assert.equal(pkg.contributes.taskDefinitions[0].type, 'awa-cargo');
	assert.equal(pkg.contributes.debuggers[0].type, 'awa-lldb');
	assert.equal(pkg.contributes.debuggers[0].initialConfigurations.length, 2);
	assert.ok(pkg.contributes.debuggers[0].configurationSnippets.length >= 3);
	assert.equal(pkg.contributes.problemMatchers[0].name, 'awa-rustc');
	assert.equal(pkg.contributes.submenus[0].label, '%awacode.rust.submenu.tools%');
	assert.equal(Object.keys(pkg.contributes.configuration.properties).length, 14);
	for (const key of ['awacode.rust.cargoPath', 'awacode.rust.rustcPath', 'awacode.rust.rustAnalyzer.path']) {
		assert.equal(pkg.contributes.configuration.properties[key].scope, 'application', `${key} is machine-level (tool path)`);
	}
	assert.deepEqual(pkg.contributes.commands.map(c => c.command), expectedCommands);

	// editor/title menu must use editorLangId (never resourceLangId)
	const editorTitle = pkg.contributes.menus['editor/title'];
	assert.ok(Array.isArray(editorTitle) && editorTitle.length >= 2, 'Missing editor/title menu');
	assert.equal(editorTitle.find(m => m.command === 'awacode.rust.run')?.when, 'editorLangId == rust');
	assert.equal(editorTitle.find(m => m.command === 'awacode.rust.testAll')?.when, 'editorLangId == rust');
	assert.ok(!JSON.stringify(pkg.contributes.menus).includes('resourceLangId'), 'Menus must not use resourceLangId');
	assert.ok(pkg.contributes.menus['view/title']?.some(m => m.command === 'awacode.rust.explorer.refresh'));
	assert.ok(pkg.contributes.menus['view/item/context']?.some(m => m.command === 'awacode.rust.runTest'));
	assert.ok(pkg.contributes.menus['view/item/context']?.some(m => m.command === 'awacode.rust.debugTest'));
	assert.ok(pkg.contributes.menus['view/item/context']?.some(m => m.command === 'awacode.rust.debugBin'));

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
		assert.ok(expectedCommands.includes(kb.command));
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

test('2. Rust 2021/2024 & TOML grammars, lifetime-safe language configuration and 30 snippets', () => {
	// Lifetime-safe language-configuration.json: MUST NOT auto-close single quote `'`
	const langCfg = JSON.parse(readFileSync(join(extDir, 'language-configuration.json'), 'utf8'));
	assert.ok(
		!langCfg.autoClosingPairs.some(p => p.open === '\'' && p.close === '\''),
		'Rust language-configuration.json must NOT auto-close single quote so lifetimes (`\'a`) work cleanly'
	);
	const tomlCfg = JSON.parse(readFileSync(join(extDir, 'toml-language-configuration.json'), 'utf8'));
	assert.equal(tomlCfg.comments.lineComment, '#');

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
});

test('3. Deterministic universal VSIX & catalog integrity', () => {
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
		'extension/package.nls.json',
		'extension/package.nls.zh.json',
		'extension/syntaxes/rust.tmLanguage.json',
		'extension/syntaxes/toml.tmLanguage.json',
		'extension/snippets/rust.code-snippets',
		'extension/language-configuration.json',
		'extension/toml-language-configuration.json',
		'extension/icon.svg',
		'extension/README.md',
	]) {
		assert.ok(zipEntries.includes(reqEntry), `VSIX missing entry: ${reqEntry}`);
	}
	for (const entry of zipEntries) {
		assert.ok(!entry.includes('..'));
		assert.ok(!entry.startsWith('/'));
		for (const excluded of ['src/', 'test/', 'native/', 'dist/']) {
			assert.ok(!entry.startsWith(`extension/${excluded}`), `VSIX must not contain ${entry}`);
		}
	}

	// The universal package is declarative only: no Node entry and no awa.nativeMain (its executable is not inside).
	const packedPkg = JSON.parse(execFileSync('unzip', ['-p', vsixPath, 'extension/package.json'], { encoding: 'utf8' }));
	assert.equal(packedPkg.main, undefined);
	assert.equal(packedPkg.awa?.nativeMain, undefined);
	assert.equal(packedPkg.version, '0.3.0');
	assert.deepEqual(packedPkg.contributes, pkg.contributes);

	const vsixManifestXml = execFileSync('unzip', ['-p', vsixPath, 'extension.vsixmanifest'], { encoding: 'utf8' });
	assert.match(vsixManifestXml, /<Identity[^>]*Id="rust"[^>]*Version="0\.3\.0"[^>]*Publisher="awacode"/);

	const catalog = JSON.parse(readFileSync(catalogPath, 'utf8'));
	const catRust = catalog.extensions.find(e => e.id === 'awacode.rust');
	assert.ok(catRust, 'Missing awacode.rust in artifacts/catalog.json');
	assert.equal(catRust.version, '0.3.0');
	assert.equal(catRust.vsixRelativePath, 'artifacts/awacode.rust-0.3.0.vsix');
	assert.equal(catRust.commandCount, expectedCommands.length);
	assert.equal(catRust.settingCount, 14);
	assert.ok(catRust.capabilities.includes('languageServers'));
	assert.ok(catRust.capabilities.includes('debuggers'));
	assert.ok(catRust.capabilities.includes('nativeHost'));

	// Platform packages (tools/build-native.mjs) carry the NativeAOT executable and keep awa.nativeMain.
	for (const platform of catRust.platforms ?? []) {
		const platformVsix = join(repoRoot, platform.vsixRelativePath);
		assert.ok(existsSync(platformVsix), `Missing platform VSIX ${platformVsix}`);
		const entries = execFileSync('unzip', ['-Z1', platformVsix], { encoding: 'utf8' }).split(/\r?\n/);
		const exe = platform.targetPlatform.startsWith('win32-') ? 'extension/dist/awa-rust.exe' : 'extension/dist/awa-rust';
		assert.ok(entries.includes(exe), `${platform.assetName} is missing ${exe}`);
		assert.ok(!entries.includes('extension/dist/extension.js'));
		const platformPkg = JSON.parse(execFileSync('unzip', ['-p', platformVsix, 'extension/package.json'], { encoding: 'utf8' }));
		assert.equal(platformPkg.awa.nativeMain.protocol, 2);
		assert.equal(platformPkg.main, undefined);
	}
});
