// Declarative manifest, grammar, snippet, view and VSIX/catalog integrity checks for awacode.csharp.
// The extension's behaviour is implemented by the NativeAOT C# host (native/) and covered by its xUnit suite
// (native/tests): `dotnet test extensions/awa-csharp/native/tests/AwaCSharp.Native.Tests.csproj`.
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
const VERSION = '0.6.0';
const vsixPath = join(repoRoot, 'artifacts', `awacode.csharp-${VERSION}.vsix`);
const shaPath = `${vsixPath}.sha256`;
const catalogPath = join(repoRoot, 'artifacts', 'catalog.json');
const sha256SumsPath = join(repoRoot, 'artifacts', 'SHA256SUMS.txt');
const hostPlatform = `${process.platform}-${process.arch}`;
const platformVsixPath = join(repoRoot, 'artifacts', `awacode.csharp-${VERSION}-${hostPlatform}.vsix`);

function zipEntries(archivePath) {
	return execFileSync('unzip', ['-Z1', archivePath], { encoding: 'utf8' })
		.trim()
		.split(/\r?\n/)
		.filter(Boolean);
}

test('1. native-only manifest, 4 grammars, Roslyn inlayHints, views, snippets, and VSIX + catalog integrity', () => {
	const pkg = JSON.parse(readFileSync(join(extDir, 'package.json'), 'utf8'));
	const zhNls = JSON.parse(readFileSync(join(extDir, 'package.nls.zh.json'), 'utf8'));
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'csharp');
	assert.equal(pkg.version, VERSION);

	// Native-only: AwA.Code runs the NativeAOT host declared by awa.nativeMain; there is no Node entry.
	assert.equal(pkg.main, undefined);
	assert.equal(pkg.browser, undefined);
	assert.equal(pkg.awa.nativeMain.path, 'dist/awa-csharp');
	assert.equal(pkg.awa.nativeMain.protocol, 2);
	assert.equal(pkg.awa.nativeMain.documentSync, 'selector');
	assert.deepEqual(pkg.awa.nativeMain.dev, {
		command: 'dotnet',
		args: ['run', '--project', 'native/AwaCSharp.Native.csproj', '--no-launch-profile'],
	});
	assert.ok(existsSync(join(extDir, 'native', 'AwaCSharp.Native.csproj')));

	assert.equal(pkg.contributes.commands.length, 60);
	const configProps = pkg.contributes.configuration.properties;
	assert.equal(Object.keys(configProps).length, 27);
	assert.equal(configProps['awacode.csharp.enableInlayHintsForParameters'], undefined);
	assert.equal(configProps['awacode.csharp.enableInlayHintsForTypes'], undefined);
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
	assert.equal(pkg.contributes.languages.length, 4);
	assert.equal(pkg.contributes.grammars.length, 4);
	// The awaui language belongs to awacode.awaui (AwAUI Studio).
	assert.ok(!pkg.contributes.languages.some(l => l.id === 'awaui'));
	assert.ok(!pkg.activationEvents.includes('onLanguage:awaui'));
	assert.equal(pkg.contributes.configurationDefaults['[csharp]']['editor.tabSize'], 4);
	assert.ok(pkg.contributes.awacode.languageServers.roslyn);
	assert.ok(pkg.contributes.awacode.languageServers['csharp-ls']);

	// Per-project context menu actions for viewItem == awaCSharpProject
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
	// Without the default bundle, non-Chinese UIs would show the raw %keys%.
	const defaultNls = JSON.parse(readFileSync(join(extDir, 'package.nls.json'), 'utf8'));
	assert.deepEqual(Object.keys(defaultNls).sort(), Object.keys(zhNls).sort());
	for (const [, key] of JSON.stringify(pkg).matchAll(/"%([\w.-]+)%"/g)) assert.ok(defaultNls[key], `Missing NLS key ${key}`);

	// Explorer context menu: the solution / NuGet manager is reachable from solution and project files.
	const explorerContext = pkg.contributes.menus['explorer/context'];
	for (const [command, extname] of [['solution.manage', '.slnx'], ['nuget.manage', '.csproj'], ['project.properties', '.csproj']])
		assert.ok(explorerContext.some(m => m.command === `awacode.csharp.${command}` && m.when.includes(extname)), `Missing explorer action ${command}`);
	assert.equal(zhNls['csharp.testExplorer.name'], 'C# 测试资源管理器');

	// Strict VsixPackageInspector rules: no duplicate command IDs, no F9 keybinding, no submenu in commandPalette, valid group@int
	const cmdSet = new Set(pkg.contributes.commands.map(c => c.command));
	assert.equal(cmdSet.size, pkg.contributes.commands.length, 'Duplicate command IDs found');
	const cmdById = new Map(pkg.contributes.commands.map(c => [c.command, c]));

	// editor/title quick actions for C# editors (must use editorLangId, never resourceLangId)
	const editorTitle = pkg.contributes.menus['editor/title'];
	assert.ok(Array.isArray(editorTitle) && editorTitle.length >= 2, 'Missing editor/title menu');
	const runTitleItem = editorTitle.find(m => m.command === 'awacode.csharp.solutionExplorer.runProject');
	assert.ok(runTitleItem, 'Missing runProject action in editor/title');
	assert.equal(runTitleItem.when, 'editorLangId == csharp');
	assert.equal(runTitleItem.group, 'navigation@1');
	assert.equal(cmdById.get('awacode.csharp.solutionExplorer.runProject')?.icon, '$(play)');
	const testTitleItem = editorTitle.find(m => m.command === 'awacode.csharp.dotnetTest');
	assert.ok(testTitleItem, 'Missing dotnetTest action in editor/title');
	assert.equal(testTitleItem.when, 'editorLangId == csharp');
	assert.equal(testTitleItem.group, 'navigation@2');
	assert.equal(cmdById.get('awacode.csharp.dotnetTest')?.icon, '$(beaker)');
	assert.ok(!JSON.stringify(pkg.contributes.menus).includes('resourceLangId'), 'Menus must not use resourceLangId');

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
			if (entry.command) {
				assert.ok(cmdSet.has(entry.command), `Menu '${menuId}' references unknown command '${entry.command}'`);
			}
		}
	}

	// All 4 grammars & 53 snippets JSON validity
	for (const [file, scope] of [
		['csharp.tmLanguage.json', 'source.cs'],
		['csproj.tmLanguage.json', 'text.xml.msbuild'],
		['sln.tmLanguage.json', 'source.sln'],
		['razor.tmLanguage.json', 'text.html.cshtml'],
	]) {
		const g = JSON.parse(readFileSync(join(extDir, 'syntaxes', file), 'utf8'));
		assert.equal(g.scopeName, scope);
	}

	const snippets = JSON.parse(readFileSync(join(extDir, 'snippets', 'csharp.code-snippets'), 'utf8'));
	assert.ok(Object.keys(snippets).length >= 50);

	// The universal package is declarative only: no dist/ (the NativeAOT executable ships in platform packages) and
	// a manifest without awa.nativeMain (AwA.Code refuses a package whose native executable is missing).
	const universal = packExtensionInMemory(extDir);
	assert.equal(universal.assetName, `awacode.csharp-${VERSION}.vsix`);
	assert.ok(universal.capabilities.includes('nativeHost'));
	assert.ok(!universal.capabilities.includes('extensionHostRuntime'));
	assert.ok(!universal.entries.some(e => e.startsWith('extension/dist/')), 'Universal VSIX must not contain extension/dist/');

	// VSIX archive, SHA-256, SHA256SUMS.txt, and release catalog verification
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
		'extension/syntaxes/csharp.tmLanguage.json',
		'extension/syntaxes/csproj.tmLanguage.json',
		'extension/syntaxes/sln.tmLanguage.json',
		'extension/syntaxes/razor.tmLanguage.json',
		'extension/snippets/csharp.code-snippets',
		'extension/language-configuration.json',
		'extension/package.nls.zh.json',
		'extension/README.md',
		'extension/icon.svg',
	]) {
		assert.ok(entries.includes(required), `VSIX missing required entry: ${required}`);
	}

	assert.ok(!entries.includes('extension/syntaxes/awaui.tmLanguage.json'));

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
	assert.match(vsixManifestXml, /<Identity[^>]*Id="csharp"[^>]*Version="0\.6\.0"[^>]*Publisher="awacode"/);
	assert.doesNotMatch(vsixManifestXml, /TargetPlatform=/);

	const catalog = JSON.parse(readFileSync(catalogPath, 'utf8'));
	assert.equal(catalog.schemaVersion, 2);
	assert.equal(catalog.repository, 'AwAUI/AwA.Extensions');
	const catCSharp = catalog.extensions.find(e => e.id === 'awacode.csharp');
	assert.ok(catCSharp, 'awacode.csharp missing from catalog.json');
	assert.equal(catCSharp.version, VERSION);
	assert.equal(catCSharp.assetName, `awacode.csharp-${VERSION}.vsix`);
	assert.equal(catCSharp.vsixRelativePath, `artifacts/awacode.csharp-${VERSION}.vsix`);
	assert.match(catCSharp.downloadUrl, /^https:\/\/github\.com\/AwAUI\/AwA\.Extensions\/releases\/.*\/awacode\.csharp-0\.6\.0\.vsix$/);
	assert.match(catCSharp.iconUrl, /^https:\/\/raw\.githubusercontent\.com\/AwAUI\/AwA\.Extensions\/.*\/extensions\/awa-csharp\/icon\.svg$/);
	assert.equal(catCSharp.commandCount, 60);
	assert.equal(catCSharp.settingCount, 27);
	assert.ok(catCSharp.capabilities.includes('views'));
	assert.ok(catCSharp.capabilities.includes('viewsContainers'));
	assert.ok(catCSharp.capabilities.includes('nativeHost'), 'Catalog must advertise the native host');
	assert.ok(!catCSharp.capabilities.includes('extensionHostRuntime'), 'Catalog must not advertise a Node extension host runtime');

	// Platform package for this machine (built by `node tools/build-native.mjs --extension awa-csharp`): it carries the
	// NativeAOT executable at awa.nativeMain.path and keeps awa.nativeMain in its manifest.
	if (existsSync(platformVsixPath)) {
		const platformEntries = zipEntries(platformVsixPath);
		const exe = hostPlatform.startsWith('win32-') ? 'extension/dist/awa-csharp.exe' : 'extension/dist/awa-csharp';
		assert.ok(platformEntries.includes(exe), `Platform VSIX missing ${exe}`);
		assert.ok(!platformEntries.some(e => e.endsWith('.js')), 'Platform VSIX must not ship JavaScript');
		const platformPkg = JSON.parse(execFileSync('unzip', ['-p', platformVsixPath, 'extension/package.json'], { encoding: 'utf8' }));
		assert.equal(platformPkg.main, undefined);
		assert.equal(platformPkg.awa.nativeMain.path, exe.slice('extension/'.length));
		const platformManifestXml = execFileSync('unzip', ['-p', platformVsixPath, 'extension.vsixmanifest'], { encoding: 'utf8' });
		assert.match(platformManifestXml, new RegExp(`TargetPlatform="${hostPlatform}"`));
		assert.ok((catCSharp.platforms ?? []).some(p => p.targetPlatform === hostPlatform && p.assetName === `awacode.csharp-${VERSION}-${hostPlatform}.vsix`),
			`Catalog missing the ${hostPlatform} platform package`);
	}
});
