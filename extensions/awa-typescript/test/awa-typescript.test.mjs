// Declarative manifest, grammar, snippet, view and VSIX/catalog integrity checks for awacode.typescript.
// The extension's behaviour is implemented by the NativeAOT C# host (native/) and covered by its xUnit suite
// (native/tests): `dotnet test extensions/awa-typescript/native/tests/AwaTypeScript.Native.Tests.csproj`.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { packAllExtensions, packExtensionInMemory } from '../../../tools/pack-vsix.mjs';

const here = fileURLToPath(new URL('.', import.meta.url));
const extDir = resolve(here, '..');
const repoRoot = resolve(extDir, '..', '..');
const VERSION = '0.3.0';
const vsixPath = join(repoRoot, 'artifacts', `awacode.typescript-${VERSION}.vsix`);
const shaPath = `${vsixPath}.sha256`;
const catalogPath = join(repoRoot, 'artifacts', 'catalog.json');
const sha256SumsPath = join(repoRoot, 'artifacts', 'SHA256SUMS.txt');
const hostPlatform = `${process.platform}-${process.arch}`;
const platformVsixPath = join(repoRoot, 'artifacts', `awacode.typescript-${VERSION}-${hostPlatform}.vsix`);
const TS_LANGUAGES = ['typescript', 'typescriptreact', 'javascript', 'javascriptreact'];

function zipEntries(archivePath) {
	return execFileSync('unzip', ['-Z1', archivePath], { encoding: 'utf8' })
		.trim()
		.split(/\r?\n/)
		.filter(Boolean);
}

function readManifest() {
	return JSON.parse(readFileSync(join(extDir, 'package.json'), 'utf8'));
}

test('1. v0.2.0 native-only manifest: awa.nativeMain, no Node entry, commands registered by the C# host', () => {
	const pkg = readManifest();
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'typescript');
	assert.equal(pkg.version, VERSION);

	// Native-only: AwA.Code runs the NativeAOT host declared by awa.nativeMain; there is no Node entry.
	assert.equal(pkg.main, undefined);
	assert.equal(pkg.browser, undefined);
	assert.equal(pkg.scripts, undefined);
	assert.equal(pkg.devDependencies, undefined);
	assert.equal(pkg.dependencies, undefined);
	assert.equal(pkg.awa.nativeMain.path, 'dist/awa-typescript');
	assert.equal(pkg.awa.nativeMain.protocol, 2);
	assert.equal(pkg.awa.nativeMain.documentSync, 'selector');
	assert.deepEqual(pkg.awa.nativeMain.dev, {
		command: 'dotnet',
		args: ['run', '--project', 'native/AwaTypeScript.Native.csproj', '--no-launch-profile'],
	});
	assert.ok(existsSync(join(extDir, 'native', 'AwaTypeScript.Native.csproj')));
	assert.ok(existsSync(join(extDir, 'native', 'tests', 'AwaTypeScript.Native.Tests.csproj')));
	for (const removed of ['src', 'tsconfig.json', join('dist', 'extension.js')]) {
		assert.ok(!existsSync(join(extDir, removed)), `TypeScript implementation leftover: ${removed}`);
	}

	// Every contributed command is registered by the native host (TypeScriptExtension.RegisteredCommands).
	const commandIds = pkg.contributes.commands.map(c => c.command);
	assert.equal(commandIds.length, 21);
	assert.equal(new Set(commandIds).size, commandIds.length, 'Duplicate command IDs found');
	const extensionSource = readFileSync(join(extDir, 'native', 'src', 'TypeScriptExtension.cs'), 'utf8');
	const registered = [...extensionSource.matchAll(/^\s*"(awacode\.(?:typescript|ts)\.[A-Za-z]+)",$/gm)].map(m => m[1]);
	assert.deepEqual(registered, commandIds);
	const commandsSource = readFileSync(join(extDir, 'native', 'src', 'Commands', 'TsCommands.cs'), 'utf8');
	for (const id of commandIds) {
		const isCodeLensConst = id === 'awacode.ts.runTestItem' || id === 'awacode.ts.debugTestItem';
		assert.ok(
			commandsSource.includes(`host.RegisterCommand("${id}"`) ||
			(isCodeLensConst && commandsSource.includes(`TsTestCodeLensProvider.${id.endsWith('runTestItem') ? 'RunTestItemCommand' : 'DebugTestItemCommand'}`)),
			`Native host does not register ${id}`,
		);
	}
	assert.match(extensionSource, new RegExp(`Version = "${VERSION.replace(/\./g, '\\.')}"`));

	// Activation events only reference declared commands / views / languages / debuggers.
	assert.ok(pkg.activationEvents.includes('onDebugInitialConfigurations'));
	assert.ok(pkg.activationEvents.includes('onDebugResolve:awa-node'));
	for (const evt of pkg.activationEvents) {
		const [kind, value] = evt.split(':');
		if (kind === 'onCommand') assert.ok(commandIds.includes(value), `Activation event for unknown command ${value}`);
		if (kind === 'onLanguage') assert.ok(TS_LANGUAGES.includes(value), `Activation event for unknown language ${value}`);
		if (kind === 'onView') assert.equal(value, 'awacode.typescript.npmScripts');
		if (kind === 'onDebugResolve') assert.equal(value, 'awa-node');
	}

	// Bilingual NLS completeness & matching key sets
	const nlsEn = JSON.parse(readFileSync(join(extDir, 'package.nls.json'), 'utf8'));
	const nlsZh = JSON.parse(readFileSync(join(extDir, 'package.nls.zh.json'), 'utf8'));
	assert.deepEqual(Object.keys(nlsEn).sort(), Object.keys(nlsZh).sort(), 'package.nls.json and package.nls.zh.json keys must match');
	for (const [key, val] of Object.entries(nlsEn)) {
		assert.ok(typeof val === 'string' && val.trim().length > 0, `Empty EN NLS value for ${key}`);
		assert.ok(typeof nlsZh[key] === 'string' && nlsZh[key].trim().length > 0, `Empty ZH NLS value for ${key}`);
	}
	const pkgRaw = readFileSync(join(extDir, 'package.json'), 'utf8');
	const usedKeys = new Set([...pkgRaw.matchAll(/%([A-Za-z0-9._-]+)%/g)].map(m => m[1]));
	assert.ok(usedKeys.size > 0, 'package.json must externalize strings to %key% placeholders');
	for (const key of usedKeys) {
		assert.ok(key in nlsEn, `Missing EN NLS key: ${key}`);
		assert.ok(key in nlsZh, `Missing ZH NLS key: ${key}`);
	}
	assert.deepEqual([...usedKeys].sort(), Object.keys(nlsEn).sort(), 'Unused keys in package.nls.json');
});

test('2. languages, TS 5.x / JS grammars, 30 snippets, LSP preset, NPM Scripts view, settings and menus', () => {
	const pkg = readManifest();

	// Languages & grammars
	assert.deepEqual(pkg.contributes.languages.map(l => l.id), TS_LANGUAGES);
	assert.equal(pkg.contributes.grammars.length, 4);
	assert.deepEqual(pkg.contributes.grammars.map(g => g.scopeName), ['source.ts', 'source.tsx', 'source.js', 'source.jsx']);
	for (const grammar of pkg.contributes.grammars) {
		assert.ok(existsSync(join(extDir, grammar.path)), `Missing grammar ${grammar.path}`);
	}
	const languageConfiguration = readFileSync(join(extDir, 'language-configuration.json'), 'utf8');
	assert.ok(languageConfiguration.length > 0);

	const tsGrammar = JSON.parse(readFileSync(join(extDir, 'syntaxes', 'typescript.tmLanguage.json'), 'utf8'));
	assert.equal(tsGrammar.scopeName, 'source.ts');
	const tsGrammarText = JSON.stringify(tsGrammar);
	assert.ok(tsGrammarText.includes('satisfies'));
	assert.ok(tsGrammarText.includes('using'));
	assert.ok(tsGrammarText.includes('const-type-parameter'));

	const jsGrammar = JSON.parse(readFileSync(join(extDir, 'syntaxes', 'javascript.tmLanguage.json'), 'utf8'));
	assert.equal(jsGrammar.scopeName, 'source.js');

	const snippets = JSON.parse(readFileSync(join(extDir, 'snippets', 'typescript.code-snippets'), 'utf8'));
	assert.ok(Object.keys(snippets).length >= 25, `Expected >= 25 snippets, got ${Object.keys(snippets).length}`);
	for (const [name, snippet] of Object.entries(snippets)) {
		assert.ok(snippet.prefix && snippet.body, `Snippet ${name} needs a prefix and a body`);
	}
	assert.deepEqual(pkg.contributes.snippets.map(s => s.language), TS_LANGUAGES);

	// LSP preset
	const lsPreset = pkg.contributes.awacode.languageServers['typescript-language-server'];
	assert.ok(lsPreset, 'Missing typescript-language-server preset');
	assert.deepEqual(lsPreset.args, ['--stdio']);
	assert.deepEqual(lsPreset.languages, TS_LANGUAGES);

	// Views, debuggers, settings
	const nlsEn = JSON.parse(readFileSync(join(extDir, 'package.nls.json'), 'utf8'));
	const nlsZh = JSON.parse(readFileSync(join(extDir, 'package.nls.zh.json'), 'utf8'));
	assert.equal(pkg.contributes.views.explorer[0].id, 'awacode.typescript.npmScripts');
	assert.equal(pkg.contributes.views.explorer[0].name, '%ts.view.npmScripts%');
	assert.equal(nlsEn['ts.view.npmScripts'], 'NPM Scripts');
	assert.equal(nlsZh['ts.view.npmScripts'], 'NPM 脚本');

	const debuggerDef = pkg.contributes.debuggers[0];
	assert.equal(debuggerDef.type, 'awa-node');
	assert.equal(debuggerDef.label, '%ts.debugger.label%');
	assert.equal(nlsEn['ts.debugger.label'], 'Node.js / TypeScript (AwA)');
	assert.deepEqual(debuggerDef.languages, TS_LANGUAGES);
	assert.ok(debuggerDef.configurationAttributes.launch);
	assert.ok(debuggerDef.configurationAttributes.attach);
	assert.ok(debuggerDef.initialConfigurations.length >= 2);
	const props = pkg.contributes.configuration.properties;
	assert.equal(Object.keys(props).length, 14);
	assert.deepEqual(props['awacode.typescript.packageManager'].enum, ['auto', 'npm', 'pnpm', 'yarn', 'bun']);
	assert.deepEqual(props['awacode.typescript.testRunner'].enum, ['auto', 'vitest', 'jest', 'node']);
	assert.equal(props['awacode.typescript.server.path'].scope, 'application');
	assert.equal(pkg.contributes.problemMatchers[0].name, 'awa-tsc');
	assert.equal(pkg.contributes.taskDefinitions[0].type, 'awa-npm');

	// Strict VsixPackageInspector compliance
	const commandIds = new Set(pkg.contributes.commands.map(c => c.command));
	for (const kb of pkg.contributes.keybindings) {
		assert.ok(commandIds.has(kb.command), `Keybinding for unknown command ${kb.command}`);
		assert.ok(!/\bf9\b/i.test(kb.key ?? ''), `Keybinding must not bind F9: ${kb.command}`);
		assert.ok(!/\bf9\b/i.test(kb.mac ?? ''), `Mac keybinding must not bind F9: ${kb.command}`);
	}
	for (const item of pkg.contributes.menus.commandPalette) {
		assert.equal(item.submenu, undefined, 'commandPalette must not contain submenu');
	}
	const submenuIds = new Set(pkg.contributes.submenus.map(s => s.id));
	for (const [menuId, entries] of Object.entries(pkg.contributes.menus)) {
		for (const entry of entries) {
			if (entry.command) assert.ok(commandIds.has(entry.command), `Menu '${menuId}' references unknown command ${entry.command}`);
			if (entry.submenu) assert.ok(submenuIds.has(entry.submenu), `Menu '${menuId}' references unknown submenu ${entry.submenu}`);
			if (entry.group) {
				assert.match(entry.group, /^[^@]+(?:@-?\d+)?$/, `Invalid group '${entry.group}' in '${menuId}'`);
			}
			if (entry.when) {
				assert.ok(!entry.when.includes('resourceLangId'), `Menu '${menuId}' must use editorLangId instead of resourceLangId`);
			}
		}
	}
	const editorTitleWhen = 'editorLangId == typescript || editorLangId == typescriptreact || editorLangId == javascript || editorLangId == javascriptreact';
	assert.deepEqual(pkg.contributes.menus['editor/title'], [
		{ command: 'awacode.ts.runFile', when: editorTitleWhen, group: 'navigation@1' },
		{ command: 'awacode.ts.testAll', when: editorTitleWhen, group: 'navigation@2' },
	]);
	assert.equal(pkg.contributes.commands.find(c => c.command === 'awacode.ts.runFile').icon, '$(play)');
	assert.equal(pkg.contributes.commands.find(c => c.command === 'awacode.ts.testAll').icon, '$(beaker)');
	// Tree item context values used by the native NPM Scripts provider.
	const viewItemContexts = pkg.contributes.menus['view/item/context'].map(e => /viewItem == (\w+)/.exec(e.when)?.[1]);
	assert.deepEqual([...new Set(viewItemContexts)].sort(), ['awaNpmPackage', 'awaNpmScript']);
	const providerSource = readFileSync(join(extDir, 'native', 'src', 'Views', 'NpmScriptsTreeProvider.cs'), 'utf8');
	for (const contextValue of ['awaNpmPackage', 'awaNpmScript', 'awaNpmEmpty']) {
		assert.ok(providerSource.includes(`"${contextValue}"`), `Native tree provider does not emit ${contextValue}`);
	}
});

test('3. universal VSIX, SHA-256, catalog integrity and the platform package', () => {
	// The universal package is declarative only: no dist/ (the NativeAOT executable ships in platform packages) and
	// a manifest without awa.nativeMain (AwA.Code refuses a package whose native executable is missing).
	const universal = packExtensionInMemory(extDir);
	assert.equal(universal.assetName, `awacode.typescript-${VERSION}.vsix`);
	assert.ok(universal.capabilities.includes('nativeHost'));
	assert.ok(universal.capabilities.includes('languageServers'));
	assert.ok(universal.capabilities.includes('debuggers'));
	assert.ok(universal.capabilities.includes('views'));
	assert.ok(!universal.capabilities.includes('extensionHostRuntime'));
	assert.ok(!universal.entries.some(e => e.startsWith('extension/dist/')), 'Universal VSIX must not contain extension/dist/');

	assert.ok(existsSync(vsixPath), `Missing packaged VSIX at ${vsixPath} (run: node --no-warnings tools/pack-vsix.mjs build)`);
	assert.ok(existsSync(shaPath), `Missing .sha256 at ${shaPath}`);
	assert.ok(existsSync(sha256SumsPath), `Missing SHA256SUMS.txt at ${sha256SumsPath}`);
	assert.ok(existsSync(catalogPath), `Missing artifacts/catalog.json at ${catalogPath}`);

	const verified = packAllExtensions('verify');
	assert.equal(verified.ok, true);

	const entries = zipEntries(vsixPath);
	assert.deepEqual(entries.slice().sort(), universal.entries);
	for (const required of [
		'[Content_Types].xml',
		'extension.vsixmanifest',
		'extension/package.json',
		'extension/package.nls.json',
		'extension/package.nls.zh.json',
		'extension/syntaxes/typescript.tmLanguage.json',
		'extension/syntaxes/javascript.tmLanguage.json',
		'extension/snippets/typescript.code-snippets',
		'extension/language-configuration.json',
		'extension/icon.svg',
		'extension/README.md',
		'extension/LICENSE.txt',
	]) {
		assert.ok(entries.includes(required), `VSIX missing entry: ${required}`);
	}
	for (const entry of entries) {
		assert.ok(!entry.includes('..'));
		assert.ok(!entry.startsWith('/'));
		assert.ok(!entry.startsWith('extension/dist/'), `Universal VSIX must not ship ${entry}`);
		assert.ok(!entry.startsWith('extension/src/'));
		assert.ok(!entry.startsWith('extension/native/'));
		assert.ok(!entry.startsWith('extension/test/'));
		assert.ok(!entry.endsWith('.js'), `Universal VSIX must not ship JavaScript: ${entry}`);
	}

	const packagedPkg = JSON.parse(execFileSync('unzip', ['-p', vsixPath, 'extension/package.json'], { encoding: 'utf8' }));
	assert.equal(packagedPkg.version, VERSION);
	assert.equal(packagedPkg.main, undefined);
	assert.equal(packagedPkg.awa?.nativeMain, undefined);

	const vsixManifestXml = execFileSync('unzip', ['-p', vsixPath, 'extension.vsixmanifest'], { encoding: 'utf8' });
	assert.match(vsixManifestXml, /<Identity[^>]*Id="typescript"[^>]*Version="0\.3\.0"[^>]*Publisher="awacode"/);
	assert.doesNotMatch(vsixManifestXml, /TargetPlatform=/);

	const catalog = JSON.parse(readFileSync(catalogPath, 'utf8'));
	const catTs = catalog.extensions.find(e => e.id === 'awacode.typescript');
	assert.ok(catTs, 'Missing awacode.typescript in artifacts/catalog.json');
	assert.equal(catTs.version, VERSION);
	assert.equal(catTs.assetName, `awacode.typescript-${VERSION}.vsix`);
	assert.equal(catTs.vsixRelativePath, `artifacts/awacode.typescript-${VERSION}.vsix`);
	assert.equal(catTs.commandCount, 21);
	assert.equal(catTs.settingCount, 14);
	assert.ok(catTs.capabilities.includes('languageServers'));
	assert.ok(catTs.capabilities.includes('debuggers'));
	assert.ok(catTs.capabilities.includes('views'));
	assert.ok(catTs.capabilities.includes('nativeHost'), 'Catalog must advertise the native host');
	assert.ok(!catTs.capabilities.includes('extensionHostRuntime'), 'Catalog must not advertise a Node extension host runtime');

	// Platform package for this machine (built by `node tools/build-native.mjs --extension awa-typescript`): it carries
	// the NativeAOT executable at awa.nativeMain.path and keeps awa.nativeMain in its manifest.
	if (existsSync(platformVsixPath)) {
		const platformEntries = zipEntries(platformVsixPath);
		const exe = hostPlatform.startsWith('win32-') ? 'extension/dist/awa-typescript.exe' : 'extension/dist/awa-typescript';
		assert.ok(platformEntries.includes(exe), `Platform VSIX missing ${exe}`);
		assert.ok(!platformEntries.some(e => e.endsWith('.js')), 'Platform VSIX must not ship JavaScript');
		assert.ok(!platformEntries.some(e => e.startsWith('extension/native/') || e.startsWith('extension/src/')));
		const platformPkg = JSON.parse(execFileSync('unzip', ['-p', platformVsixPath, 'extension/package.json'], { encoding: 'utf8' }));
		assert.equal(platformPkg.main, undefined);
		assert.equal(platformPkg.awa.nativeMain.path, exe.slice('extension/'.length));
		const platformManifestXml = execFileSync('unzip', ['-p', platformVsixPath, 'extension.vsixmanifest'], { encoding: 'utf8' });
		assert.match(platformManifestXml, new RegExp(`TargetPlatform="${hostPlatform}"`));
		assert.ok((catTs.platforms ?? []).some(p => p.targetPlatform === hostPlatform && p.assetName === `awacode.typescript-${VERSION}-${hostPlatform}.vsix`),
			`Catalog missing the ${hostPlatform} platform package`);
	}
});
