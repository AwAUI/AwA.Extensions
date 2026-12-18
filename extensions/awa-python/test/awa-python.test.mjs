// Declarative manifest, grammar, snippet, view and VSIX/catalog integrity checks for awacode.python.
// The extension's behaviour is implemented by the NativeAOT C# host (native/) and covered by its xUnit suite
// (native/tests): `dotnet test extensions/awa-python/native/tests/AwaPython.Native.Tests.csproj`.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { packAllExtensions, packExtensionInMemory } from '../../../tools/pack-vsix.mjs';

const here = fileURLToPath(new URL('.', import.meta.url));
const extDir = resolve(here, '..');
const repoRoot = resolve(extDir, '..', '..');
const VERSION = '0.3.0';
const ASSET = `awacode.python-${VERSION}.vsix`;
const hostPlatform = `${process.platform}-${process.arch}`;
const platformVsixPath = join(repoRoot, 'artifacts', `awacode.python-${VERSION}-${hostPlatform}.vsix`);

const EXPECTED_COMMANDS = [
	'awacode.python.doctor',
	'awacode.python.selectInterpreter',
	'awacode.python.refreshEnvironments',
	'awacode.python.discoverTests',
	'awacode.python.runAllTests',
	'awacode.python.runTestAtCursor',
	'awacode.python.runFailedTests',
	'awacode.python.debugCurrentFile',
	'awacode.python.organizeImports',
	'awacode.python.addTypeAnnotationsStub',
	'awacode.python.createVirtualEnv',
	'awacode.python.inspectDependencies',
	'awacode.python.generatePyprojectToml',
	'awacode.python.showOutput',
	'awacode.python.goToTest',
	'awacode.python.runFile',
	'awacode.python.runTestItem',
	'awacode.python.debugTestItem',
];

function readJson(...segments) {
	return JSON.parse(readFileSync(join(extDir, ...segments), 'utf8'));
}

function zipEntries(archivePath) {
	return execFileSync('unzip', ['-Z1', archivePath], { encoding: 'utf8' })
		.trim()
		.split(/\r?\n/)
		.filter(Boolean);
}

function withTempDir(fn) {
	const dir = mkdtempSync(join(tmpdir(), 'awa-python-pack-'));
	try {
		return fn(dir);
	} finally {
		rmSync(dir, { recursive: true, force: true });
	}
}

test('1. v0.2.0 native-only manifest: awa.nativeMain, no Node entry point, activation events and commands', () => {
	const pkg = readJson('package.json');
	assert.equal(pkg.publisher, 'awacode');
	assert.equal(pkg.name, 'python');
	assert.equal(pkg.version, VERSION);
	assert.equal(pkg.license, 'MIT');
	assert.equal(pkg.main, undefined, 'Native-only extension must not declare a Node "main" entry point');
	assert.equal(pkg.browser, undefined);
	assert.equal(pkg.scripts, undefined);
	assert.equal(pkg.devDependencies, undefined);
	assert.equal(pkg.dependencies, undefined);
	assert.deepEqual(pkg.extensionKind, ['workspace']);

	const nativeMain = pkg.awa?.nativeMain;
	assert.ok(nativeMain, 'Missing awa.nativeMain');
	assert.equal(nativeMain.path, 'dist/awa-python');
	assert.equal(nativeMain.protocol, 2);
	assert.equal(nativeMain.documentSync, 'selector');
	assert.equal(nativeMain.dev.command, 'dotnet');
	assert.deepEqual(nativeMain.dev.args, ['run', '--project', 'native/AwaPython.Native.csproj', '--no-launch-profile']);
	assert.ok(existsSync(join(extDir, 'native', 'AwaPython.Native.csproj')), 'awa.nativeMain.dev project is missing');
	assert.ok(existsSync(join(extDir, 'native', 'tests', 'AwaPython.Native.Tests.csproj')), 'xUnit project is missing');

	// No TypeScript / Node extension host leftovers.
	for (const leftover of ['src', 'tsconfig.json', join('dist', 'extension.js')]) {
		assert.ok(!existsSync(join(extDir, leftover)), `TypeScript leftover must be removed: ${leftover}`);
	}

	// Commands: identical set to the native host's registrations, no duplicates.
	const commands = pkg.contributes.commands.map(c => c.command);
	assert.deepEqual(commands.slice().sort(), EXPECTED_COMMANDS.slice().sort());
	assert.equal(new Set(commands).size, commands.length, 'Duplicate command IDs found');
	const nativeSource = readFileSync(join(extDir, 'native', 'src', 'PythonExtension.cs'), 'utf8');
	const registered = [...nativeSource.matchAll(/^\s*"(awacode\.python\.[A-Za-z]+)",\s*$/gm)].map(m => m[1]);
	assert.deepEqual(registered.slice().sort(), EXPECTED_COMMANDS.slice().sort(), 'Native RegisteredCommands differ from the manifest');

	// Activation events are unchanged from the Node host.
	assert.deepEqual(pkg.activationEvents.slice(0, 8), [
		'onLanguage:python',
		'workspaceContains:**/pyproject.toml',
		'workspaceContains:**/requirements.txt',
		'workspaceContains:**/*.py',
		'onView:awacode.python.environments',
		'onView:awacode.python.testExplorer',
		'onDebugInitialConfigurations',
		'onDebugResolve:awa-debugpy',
	]);
	assert.deepEqual(pkg.activationEvents.slice(8), EXPECTED_COMMANDS.map(c => `onCommand:${c}`));

	// Strict VsixPackageInspector compliance.
	for (const kb of pkg.contributes.keybindings) {
		assert.ok(commands.includes(kb.command), `Keybinding targets unknown command ${kb.command}`);
		assert.ok(!/\bf9\b/i.test(kb.key ?? ''), `Keybinding must not bind F9: ${kb.command}`);
		assert.ok(!/\bf9\b/i.test(kb.mac ?? ''), `Mac keybinding must not bind F9: ${kb.command}`);
	}
	for (const item of pkg.contributes.menus.commandPalette) {
		assert.equal(item.submenu, undefined, 'commandPalette must not contain submenu');
	}
	for (const [menuId, entries] of Object.entries(pkg.contributes.menus)) {
		for (const entry of entries) {
			if (entry.command) assert.ok(commands.includes(entry.command), `Menu '${menuId}' targets unknown command ${entry.command}`);
			if (entry.group) {
				assert.match(entry.group, /^[^@]+(?:@-?\d+)?$/, `Invalid group '${entry.group}' in '${menuId}'`);
			}
			if (entry.when) {
				assert.ok(!entry.when.includes('resourceLangId'), `Menu '${menuId}' must use editorLangId instead of resourceLangId`);
			}
		}
	}

	// editor/title menu
	const editorTitle = pkg.contributes.menus['editor/title'];
	assert.ok(Array.isArray(editorTitle), 'Missing editor/title menu');
	assert.deepEqual(editorTitle, [
		{ command: 'awacode.python.runFile', when: 'editorLangId == python', group: 'navigation@1' },
		{ command: 'awacode.python.runAllTests', when: 'editorLangId == python', group: 'navigation@2' },
	]);
	assert.equal(pkg.contributes.commands.find(c => c.command === 'awacode.python.runFile').icon, '$(play)');
	assert.equal(pkg.contributes.commands.find(c => c.command === 'awacode.python.runAllTests').icon, '$(beaker)');

	// Bilingual NLS completeness & matching key sets
	const nlsEn = readJson('package.nls.json');
	const nlsZh = readJson('package.nls.zh.json');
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

	assert.equal(Object.keys(pkg.contributes.configuration.properties).length, 14);
	for (const key of Object.keys(pkg.contributes.configuration.properties)) {
		assert.match(key, /^awacode\.python\./, `Setting outside the awacode.python namespace: ${key}`);
	}
});

test('2. Python 3.12+ grammar, language configuration, 30 snippets, views, debugger and pyright preset', () => {
	const pkg = readJson('package.json');
	const contributes = pkg.contributes;

	assert.deepEqual(contributes.languages.map(l => l.id), ['python']);
	assert.equal(contributes.languages[0].configuration, './language-configuration.json');
	const langConfig = readJson('language-configuration.json');
	assert.ok(langConfig.comments, 'language-configuration.json must define comments');

	assert.equal(contributes.grammars.length, 1);
	assert.equal(contributes.grammars[0].scopeName, 'source.python');
	const pyGrammar = readJson('syntaxes', 'python.tmLanguage.json');
	assert.equal(pyGrammar.scopeName, 'source.python');
	const grammarText = JSON.stringify(pyGrammar);
	for (const rule of ['match-case', 'type-statement', 'fstring-interpolation']) {
		assert.ok(grammarText.includes(rule), `Grammar missing ${rule}`);
	}

	assert.deepEqual(contributes.snippets, [{ language: 'python', path: './snippets/python.code-snippets' }]);
	const snippets = readJson('snippets', 'python.code-snippets');
	assert.equal(Object.keys(snippets).length, 30);
	for (const [name, snippet] of Object.entries(snippets)) {
		assert.ok(snippet.prefix && snippet.body, `Snippet '${name}' must have prefix and body`);
	}

	// pyright-langserver preset
	const pyright = contributes.awacode.languageServers['pyright-langserver'];
	assert.ok(pyright, 'Missing pyright-langserver preset');
	assert.deepEqual(pyright.args, ['--stdio']);
	assert.deepEqual(pyright.languages, ['python']);

	// Views & Activity Bar beaker container
	const nlsEn = readJson('package.nls.json');
	const nlsZh = readJson('package.nls.zh.json');
	const container = contributes.viewsContainers.activitybar[0];
	assert.equal(container.id, 'awacode-python-testing');
	assert.equal(container.title, '%python.viewsContainer.testing%');
	assert.equal(nlsEn['python.viewsContainer.testing'], 'Python Testing');
	assert.equal(nlsZh['python.viewsContainer.testing'], 'Python 测试');
	assert.equal(container.icon, 'beaker.svg');
	assert.ok(existsSync(join(extDir, 'beaker.svg')));
	assert.ok(existsSync(join(extDir, 'icon.svg')));
	assert.equal(contributes.views['awacode-python-testing'][0].id, 'awacode.python.testExplorer');
	assert.equal(contributes.views['awacode-python-testing'][0].name, '%python.view.testExplorer%');
	assert.equal(nlsZh['python.view.testExplorer'], 'Python 测试资源管理器');
	assert.equal(contributes.views.explorer[0].id, 'awacode.python.environments');
	assert.equal(contributes.views.explorer[0].name, '%python.view.environments%');
	assert.equal(nlsZh['python.view.environments'], 'Python 环境与依赖');

	// awa-debugpy debugger schema
	const debuggerDef = contributes.debuggers[0];
	assert.equal(debuggerDef.type, 'awa-debugpy');
	assert.ok(debuggerDef.configurationAttributes.launch);
	assert.ok(debuggerDef.configurationAttributes.attach);
	assert.ok(debuggerDef.configurationSnippets.length >= 3);
});

test('3. VSIX + catalog integrity via packAllExtensions (universal package is declarative only)', () => {
	const universal = packExtensionInMemory(extDir);
	assert.equal(universal.id, 'awacode.python');
	assert.equal(universal.version, VERSION);
	assert.equal(universal.assetName, ASSET);
	assert.ok(universal.capabilities.includes('nativeHost'));
	assert.ok(!universal.capabilities.includes('extensionHostRuntime'));

	withTempDir(outDir => {
		const built = packAllExtensions('build', { outDir });
		assert.equal(built.ok, true);
		const verified = packAllExtensions('verify', { outDir });
		assert.equal(verified.ok, true);

		const vsixPath = join(outDir, ASSET);
		assert.ok(existsSync(vsixPath), `Missing packaged VSIX at ${vsixPath}`);
		assert.equal(readFileSync(`${vsixPath}.sha256`, 'utf8'), `${universal.sha256}  ${ASSET}\n`);
		assert.match(readFileSync(join(outDir, 'SHA256SUMS.txt'), 'utf8'), new RegExp(`^${universal.sha256}  ${ASSET.replace(/\./g, '\\.')}$`, 'm'));

		const entries = zipEntries(vsixPath);
		assert.deepEqual(entries.slice().sort(), universal.entries);
		for (const required of [
			'[Content_Types].xml',
			'extension.vsixmanifest',
			'extension/package.json',
			'extension/package.nls.json',
			'extension/package.nls.zh.json',
			'extension/syntaxes/python.tmLanguage.json',
			'extension/snippets/python.code-snippets',
			'extension/language-configuration.json',
			'extension/icon.svg',
			'extension/beaker.svg',
			'extension/README.md',
		]) {
			assert.ok(entries.includes(required), `VSIX missing required entry: ${required}`);
		}
		for (const entry of entries) {
			assert.ok(!entry.includes('..'));
			assert.ok(!entry.startsWith('/'));
			assert.ok(!entry.startsWith('extension/dist/'), `Universal VSIX must not ship ${entry}`);
			assert.ok(!entry.startsWith('extension/src/'));
			assert.ok(!entry.startsWith('extension/native/'));
			assert.ok(!entry.startsWith('extension/test/'));
			assert.ok(!entry.endsWith('.js'), `Universal VSIX must not ship JavaScript: ${entry}`);
			assert.ok(!entry.endsWith('.ts'), `Universal VSIX must not ship TypeScript: ${entry}`);
		}

		const packagedPkg = JSON.parse(execFileSync('unzip', ['-p', vsixPath, 'extension/package.json'], { encoding: 'utf8' }));
		assert.equal(packagedPkg.version, VERSION);
		assert.equal(packagedPkg.main, undefined);
		assert.equal(packagedPkg.awa?.nativeMain, undefined, 'Universal VSIX must not advertise a native entry point');
		assert.deepEqual(packagedPkg.contributes, readJson('package.json').contributes);

		const vsixManifestXml = execFileSync('unzip', ['-p', vsixPath, 'extension.vsixmanifest'], { encoding: 'utf8' });
		assert.match(vsixManifestXml, /<Identity[^>]*Id="python"[^>]*Version="0\.3\.0"[^>]*Publisher="awacode"/);
		assert.doesNotMatch(vsixManifestXml, /TargetPlatform=/);

		const catalog = JSON.parse(readFileSync(join(outDir, 'catalog.json'), 'utf8'));
		assert.equal(catalog.schemaVersion, 2);
		assert.equal(catalog.repository, 'AwAUI/AwA.Extensions');
		const catPy = catalog.extensions.find(e => e.id === 'awacode.python');
		assert.ok(catPy, 'awacode.python missing from catalog.json');
		assert.equal(catPy.version, VERSION);
		assert.equal(catPy.assetName, ASSET);
		assert.equal(catPy.vsixRelativePath, `artifacts/${ASSET}`);
		assert.equal(catPy.sha256, universal.sha256);
		assert.match(catPy.downloadUrl, /^https:\/\/github\.com\/AwAUI\/AwA\.Extensions\/releases\/.*\/awacode\.python-0\.3\.0\.vsix$/);
		assert.match(catPy.iconUrl, /^https:\/\/raw\.githubusercontent\.com\/AwAUI\/AwA\.Extensions\/.*\/extensions\/awa-python\/icon\.svg$/);
		assert.equal(catPy.commandCount, EXPECTED_COMMANDS.length);
		assert.equal(catPy.settingCount, 14);
		for (const capability of ['languageServers', 'debuggers', 'views', 'viewsContainers', 'nativeHost']) {
			assert.ok(catPy.capabilities.includes(capability), `Catalog missing capability ${capability}`);
		}
		assert.ok(!catPy.capabilities.includes('extensionHostRuntime'), 'Catalog must not advertise a Node extension host runtime');
	});
});

test('4. platform VSIX (when built by tools/build-native.mjs) ships the NativeAOT host and keeps awa.nativeMain', { skip: !existsSync(platformVsixPath) && `no ${hostPlatform} package in artifacts/` }, () => {
	const platformEntries = zipEntries(platformVsixPath);
	const exe = hostPlatform.startsWith('win32-') ? 'extension/dist/awa-python.exe' : 'extension/dist/awa-python';
	assert.ok(platformEntries.includes(exe), `Platform VSIX missing ${exe}`);
	assert.ok(!platformEntries.some(e => e.endsWith('.js')), 'Platform VSIX must not ship JavaScript');
	assert.ok(!platformEntries.some(e => e.startsWith('extension/src/') || e.startsWith('extension/native/') || e.startsWith('extension/test/')));
	const platformPkg = JSON.parse(execFileSync('unzip', ['-p', platformVsixPath, 'extension/package.json'], { encoding: 'utf8' }));
	assert.equal(platformPkg.version, VERSION);
	assert.equal(platformPkg.main, undefined);
	assert.equal(platformPkg.awa.nativeMain.path, exe.slice('extension/'.length));
	assert.equal(platformPkg.awa.nativeMain.protocol, 2);
	const platformManifestXml = execFileSync('unzip', ['-p', platformVsixPath, 'extension.vsixmanifest'], { encoding: 'utf8' });
	assert.match(platformManifestXml, new RegExp(`TargetPlatform="${hostPlatform}"`));

	// The executable inside the package must be the real NativeAOT binary, not a stub.
	const exeBytes = execFileSync('unzip', ['-p', platformVsixPath, exe], { maxBuffer: 256 * 1024 * 1024 });
	assert.ok(exeBytes.length > 512 * 1024, `Native host looks truncated (${exeBytes.length} bytes)`);
});
