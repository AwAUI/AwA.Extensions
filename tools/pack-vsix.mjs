#!/usr/bin/env node
// Deterministic, zero-dependency standard OPC .vsix packager, SHA-256 verifier,
// and official release catalog (artifacts/catalog.json + artifacts/SHA256SUMS.txt) builder
// for AwA.Extensions.
// Strictly complies with both VS Code OPC .vsix format and AwA.Code VsixPackageInspector security checks.

import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { existsSync, lstatSync, mkdirSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { extname, join, posix, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { constants as zlibConstants, deflateRawSync } from 'node:zlib';

const repoRoot = resolve(fileURLToPath(new URL('..', import.meta.url)));
const extensionsRoot = join(repoRoot, 'extensions');
const defaultArtifactsDir = join(repoRoot, 'artifacts');
const DEFAULT_REPOSITORY = 'AwAUI/AwA.Extensions';

// `dist/` only ever holds the NativeAOT executable, which platform packages add explicitly (packNativeExtension).
const EXCLUDED_TOP_LEVEL = new Set([
	'src',
	'dist',
	'native',
	'test',
	'tests',
	'node_modules',
	'.git',
	'.vscode',
	'.DS_Store',
	'tsconfig.json',
]);

const CONTENT_TYPES = {
	cjs: 'application/javascript',
	'code-snippets': 'application/json',
	css: 'text/css',
	html: 'text/html',
	js: 'application/javascript',
	json: 'application/json',
	md: 'text/markdown',
	mjs: 'application/javascript',
	png: 'image/png',
	svg: 'image/svg+xml',
	tmLanguage: 'application/xml',
	txt: 'text/plain',
	vsixmanifest: 'text/xml',
	xml: 'application/xml',
};

// VS Code target platforms → .NET runtime identifiers for awa.nativeMain (NativeAOT) builds.
export const NATIVE_TARGETS = {
	'darwin-arm64': 'osx-arm64',
	'darwin-x64': 'osx-x64',
	'linux-x64': 'linux-x64',
	'linux-arm64': 'linux-arm64',
	'win32-x64': 'win-x64',
	'win32-arm64': 'win-arm64',
};

/**
 * Target platform of a platform-specific archive name (`<id>-<version>-<platform>.vsix`), or null for universal ones.
 * Only `[A-Za-z0-9._-]` is used so GitHub Release asset names stay unchanged.
 */
export function platformOfArchive(fileName) {
	if (!fileName.endsWith('.vsix') && !fileName.endsWith('.vsix.sha256')) return null;
	const stem = fileName.replace(/\.vsix(\.sha256)?$/, '');
	for (const platform of Object.keys(NATIVE_TARGETS)) {
		if (stem.endsWith(`-${platform}`)) return platform;
	}
	return null;
}

const crcTable = new Uint32Array(256);
for (let i = 0; i < 256; i++) {
	let c = i;
	for (let k = 0; k < 8; k++) {
		c = (c & 1) !== 0 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
	}
	crcTable[i] = c >>> 0;
}

function crc32(buf) {
	let crc = 0xffffffff;
	for (let i = 0; i < buf.length; i++) {
		crc = crcTable[(crc ^ buf[i]) & 0xff] ^ (crc >>> 8);
	}
	return (crc ^ 0xffffffff) >>> 0;
}

export function sha256(buf) {
	return createHash('sha256').update(buf).digest('hex');
}

function escapeXml(str) {
	return String(str)
		.replace(/&/g, '&amp;')
		.replace(/</g, '&lt;')
		.replace(/>/g, '&gt;')
		.replace(/"/g, '&quot;')
		.replace(/'/g, '&apos;');
}

function normalizeRepositorySlug(raw) {
	const trimmed = String(raw ?? '').trim().replace(/^https?:\/\/github\.com\//i, '').replace(/\.git$/i, '').replace(/^\/+|\/+$/g, '');
	if (!trimmed) return DEFAULT_REPOSITORY;
	if (!/^[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+$/.test(trimmed)) {
		throw new Error(`Invalid repository slug '${raw}'. Expected '<owner>/<repo>'.`);
	}
	return trimmed;
}

function normalizeReleaseTag(raw) {
	if (raw == null) return null;
	const trimmed = String(raw).trim();
	if (!trimmed) return null;
	if (!/^[A-Za-z0-9._-]+$/.test(trimmed)) {
		throw new Error(`Invalid release tag '${raw}'.`);
	}
	return trimmed;
}

function collectExtensionFiles(extDir, currentDir = extDir, relPrefix = 'extension') {
	const entries = [];
	const names = readdirSync(currentDir).sort();
	for (const name of names) {
		if (name === '.DS_Store' || name === 'Thumbs.db' || name.endsWith('.vsix') || name.endsWith('.tmp')) {
			continue;
		}
		if (currentDir === extDir && EXCLUDED_TOP_LEVEL.has(name)) {
			continue;
		}
		const full = join(currentDir, name);
		const lst = lstatSync(full);
		if (lst.isSymbolicLink()) {
			throw new Error(`Refusing to package symlink inside extension: ${full}`);
		}
		const rel = posix.join(relPrefix, name);
		if (rel.includes('..') || rel.startsWith('/')) {
			throw new Error(`Invalid archive entry path: ${rel}`);
		}
		if (lst.isDirectory()) {
			entries.push(...collectExtensionFiles(extDir, full, rel));
		} else if (lst.isFile()) {
			entries.push({ path: rel, data: readFileSync(full) });
		}
	}
	return entries;
}

function buildContentTypesXml(entries) {
	const exts = new Set(['vsixmanifest']);
	for (const entry of entries) {
		const rawExt = extname(entry.path).replace(/^\./, '');
		if (rawExt) exts.add(rawExt);
	}
	const sortedExts = [...exts].sort();
	const lines = [
		'<?xml version="1.0" encoding="utf-8"?>',
		'<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">',
	];
	for (const ext of sortedExts) {
		const ct = CONTENT_TYPES[ext] ?? 'application/octet-stream';
		lines.push(`  <Default Extension="${escapeXml(ext)}" ContentType="${escapeXml(ct)}"/>`);
	}
	lines.push('</Types>');
	return lines.join('\n') + '\n';
}

// The universal package must not declare awa.nativeMain: AwA.Code refuses to install a package whose declared native
// executable is missing. Platform packages keep it and ship the executable.
function packageJsonWithoutNativeMain(pkg) {
	const clone = JSON.parse(JSON.stringify(pkg));
	if (clone.awa && typeof clone.awa === 'object') {
		delete clone.awa.nativeMain;
		if (Object.keys(clone.awa).length === 0) {
			delete clone.awa;
		}
	}
	return Buffer.from(JSON.stringify(clone, null, 2) + '\n', 'utf8');
}

function buildVsixManifestXml(pkg, entryPaths, targetPlatform = null) {
	const categories = (pkg.categories ?? ['Other']).join(',');
	const tags = (pkg.keywords ?? []).join(',');
	const extensionKind = Array.isArray(pkg.extensionKind)
		? pkg.extensionKind.join(',')
		: (pkg.extensionKind ?? 'workspace');
	const extensionDependencies = (pkg.extensionDependencies ?? []).join(',');
	const extensionPack = (pkg.extensionPack ?? []).join(',');

	const hasReadme = entryPaths.has('extension/README.md');
	const hasLicenseTxt = entryPaths.has('extension/LICENSE.txt');
	const hasLicensePlain = entryPaths.has('extension/LICENSE');
	const licensePath = hasLicenseTxt ? 'extension/LICENSE.txt' : (hasLicensePlain ? 'extension/LICENSE' : null);
	const iconRel = pkg.icon ? posix.join('extension', pkg.icon.replace(/^\.\//, '')) : null;
	const hasIcon = iconRel !== null && entryPaths.has(iconRel);

	const lines = [
		'<?xml version="1.0" encoding="utf-8"?>',
		'<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011" xmlns:d="http://schemas.microsoft.com/developer/vsx-schema-design/2011">',
		'  <Metadata>',
		`    <Identity Language="en-US" Id="${escapeXml(pkg.name)}" Version="${escapeXml(pkg.version)}" Publisher="${escapeXml(pkg.publisher)}"${targetPlatform ? ` TargetPlatform="${escapeXml(targetPlatform)}"` : ''}/>`,
		`    <DisplayName>${escapeXml(pkg.displayName ?? pkg.name)}</DisplayName>`,
		`    <Description xml:space="preserve">${escapeXml(pkg.description ?? '')}</Description>`,
		`    <Categories>${escapeXml(categories)}</Categories>`,
	];
	if (tags) {
		lines.push(`    <Tags>${escapeXml(tags)}</Tags>`);
	}
	lines.push('    <Properties>');
	lines.push(`      <Property Id="Microsoft.VisualStudio.Code.Engine" Value="${escapeXml(pkg.engines?.vscode ?? '^1.85.0')}"/>`);
	lines.push(`      <Property Id="Microsoft.VisualStudio.Code.ExtensionDependencies" Value="${escapeXml(extensionDependencies)}"/>`);
	lines.push(`      <Property Id="Microsoft.VisualStudio.Code.ExtensionPack" Value="${escapeXml(extensionPack)}"/>`);
	lines.push(`      <Property Id="Microsoft.VisualStudio.Code.ExtensionKind" Value="${escapeXml(extensionKind)}"/>`);
	lines.push('      <Property Id="Microsoft.VisualStudio.Code.LocalizedLanguages" Value=""/>');
	lines.push('    </Properties>');
	if (licensePath) {
		lines.push(`    <License>${escapeXml(licensePath)}</License>`);
	}
	if (hasIcon) {
		lines.push(`    <Icon>${escapeXml(iconRel)}</Icon>`);
	}
	lines.push('  </Metadata>');
	lines.push('  <Installation>');
	lines.push('    <InstallationTarget Id="Microsoft.VisualStudio.Code"/>');
	lines.push('  </Installation>');
	lines.push('  <Dependencies/>');
	lines.push('  <Assets>');
	lines.push('    <Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true"/>');
	if (hasReadme) {
		lines.push('    <Asset Type="Microsoft.VisualStudio.Services.Content.Details" Path="extension/README.md" Addressable="true"/>');
	}
	if (licensePath) {
		lines.push(`    <Asset Type="Microsoft.VisualStudio.Services.Content.License" Path="${escapeXml(licensePath)}" Addressable="true"/>`);
	}
	if (hasIcon) {
		lines.push(`    <Asset Type="Microsoft.VisualStudio.Services.Icons.Default" Path="${escapeXml(iconRel)}" Addressable="true"/>`);
	}
	lines.push('  </Assets>');
	lines.push('</PackageManifest>');
	return lines.join('\n') + '\n';
}

// Smallest raw deflate stream over the zlib strategies at maximum level/memory (deterministic for a given zlib build).
const DEFLATE_STRATEGIES = [zlibConstants.Z_DEFAULT_STRATEGY, zlibConstants.Z_FILTERED];
function smallestDeflate(raw) {
	let best = null;
	for (const strategy of DEFLATE_STRATEGIES) {
		const candidate = deflateRawSync(raw, { level: 9, memLevel: 9, windowBits: 15, strategy });
		if (best === null || candidate.length < best.length) best = candidate;
	}
	return best;
}

// JSON payloads (manifest, grammars, snippets, language configuration) ship minified when they are strict JSON;
// JSONC files (comments/trailing commas) are kept byte-for-byte.
const MINIFIABLE_JSON = /\.(json|code-snippets)$/i;
export function compactEntries(entries) {
	return entries.map(entry => {
		if (!MINIFIABLE_JSON.test(entry.path)) return entry;
		const text = Buffer.isBuffer(entry.data) ? entry.data.toString('utf8') : entry.data;
		try {
			const minified = Buffer.from(JSON.stringify(JSON.parse(text.replace(/^\uFEFF/, ''))), 'utf8');
			return minified.length < Buffer.byteLength(text) ? { ...entry, data: minified } : entry;
		} catch {
			return entry;
		}
	});
}

// Identifies POSIX executable payloads (ELF, Mach-O, Universal binary, or shebang script) by header bytes so
// packaged permissions are deterministic across build OSes regardless of checkout file modes.
function isPosixExecutablePayload(data) {
	const buf = Buffer.isBuffer(data) ? data : Buffer.from(data, 'utf8');
	if (buf.length < 2) return false;
	if (buf[0] === 0x23 && buf[1] === 0x21) return true; // #!
	if (buf.length < 4) return false;
	if (buf[0] === 0x7f && buf[1] === 0x45 && buf[2] === 0x4c && buf[3] === 0x46) return true; // \x7fELF
	const magic = buf.readUInt32BE(0);
	return magic === 0xfeedface || magic === 0xfeedfacf || magic === 0xcefaedfe || magic === 0xcffaedfe || magic === 0xcafebabe;
}

// Deterministic ZIP builder: fixed DOS timestamp 1980-01-01 00:00:00, UTF-8 names, deflate level 9,
// POSIX regular file external attrs (0o100755 when entry.executable is true, else 0o100644), sorted lexicographically.
export function createDeterministicZip(entries) {
	const seen = new Set();
	const sorted = [...entries].sort((a, b) => (a.path < b.path ? -1 : a.path > b.path ? 1 : 0));
	const localParts = [];
	const centralParts = [];
	let offset = 0;

	const dosTime = 0x0000;
	const dosDate = 0x0021; // 1980-01-01

	for (const entry of sorted) {
		const lower = entry.path.toLowerCase();
		if (seen.has(lower)) {
			throw new Error(`Duplicate ZIP entry detected: ${entry.path}`);
		}
		seen.add(lower);

		const nameBuf = Buffer.from(entry.path, 'utf8');
		const raw = Buffer.isBuffer(entry.data) ? entry.data : Buffer.from(entry.data, 'utf8');
		const deflated = smallestDeflate(raw);
		const useDeflate = deflated.length < raw.length;
		const method = useDeflate ? 8 : 0;
		const compressed = useDeflate ? deflated : raw;
		const crc = crc32(raw);

		const localHeader = Buffer.alloc(30);
		localHeader.writeUInt32LE(0x04034b50, 0);
		localHeader.writeUInt16LE(20, 4);
		localHeader.writeUInt16LE(0x0800, 6);
		localHeader.writeUInt16LE(method, 8);
		localHeader.writeUInt16LE(dosTime, 10);
		localHeader.writeUInt16LE(dosDate, 12);
		localHeader.writeUInt32LE(crc, 14);
		localHeader.writeUInt32LE(compressed.length, 18);
		localHeader.writeUInt32LE(raw.length, 22);
		localHeader.writeUInt16LE(nameBuf.length, 26);
		localHeader.writeUInt16LE(0, 28);

		localParts.push(localHeader, nameBuf, compressed);

		const centralHeader = Buffer.alloc(46);
		centralHeader.writeUInt32LE(0x02014b50, 0);
		centralHeader.writeUInt16LE((3 << 8) | 20, 4); // Unix, 2.0
		centralHeader.writeUInt16LE(20, 6);
		centralHeader.writeUInt16LE(0x0800, 8);
		centralHeader.writeUInt16LE(method, 10);
		centralHeader.writeUInt16LE(dosTime, 12);
		centralHeader.writeUInt16LE(dosDate, 14);
		centralHeader.writeUInt32LE(crc, 16);
		centralHeader.writeUInt32LE(compressed.length, 20);
		centralHeader.writeUInt32LE(raw.length, 24);
		centralHeader.writeUInt16LE(nameBuf.length, 28);
		centralHeader.writeUInt16LE(0, 30);
		centralHeader.writeUInt16LE(0, 32);
		centralHeader.writeUInt16LE(0, 34);
		centralHeader.writeUInt16LE(0, 36);
		const posixMode = entry.executable ? 0o100755 : 0o100644;
		centralHeader.writeUInt32LE((posixMode << 16) >>> 0, 38); // regular file -rwxr-xr-x or -rw-r--r--
		centralHeader.writeUInt32LE(offset, 42);

		centralParts.push(centralHeader, nameBuf);
		offset += localHeader.length + nameBuf.length + compressed.length;
	}

	const centralDir = Buffer.concat(centralParts);
	const eocd = Buffer.alloc(22);
	eocd.writeUInt32LE(0x06054b50, 0);
	eocd.writeUInt16LE(0, 4);
	eocd.writeUInt16LE(0, 6);
	eocd.writeUInt16LE(sorted.length, 8);
	eocd.writeUInt16LE(sorted.length, 10);
	eocd.writeUInt32LE(centralDir.length, 12);
	eocd.writeUInt32LE(offset, 16);
	eocd.writeUInt16LE(0, 20);

	return Buffer.concat([...localParts, centralDir, eocd]);
}

function deriveCapabilities(pkg) {
	const contributes = pkg.contributes ?? {};
	const caps = [];
	if ((contributes.languages ?? []).length > 0) caps.push('languages');
	if ((contributes.grammars ?? []).length > 0) caps.push('grammars');
	if ((contributes.snippets ?? []).length > 0) caps.push('snippets');
	if ((contributes.commands ?? []).length > 0) caps.push('commands');
	if ((contributes.keybindings ?? []).length > 0) caps.push('keybindings');
	if (contributes.menus && Object.keys(contributes.menus).length > 0) caps.push('menus');
	if (contributes.configuration) caps.push('configuration');
	if ((contributes.problemMatchers ?? []).length > 0) caps.push('problemMatchers');
	if ((contributes.taskDefinitions ?? []).length > 0) caps.push('tasks');
	if ((contributes.debuggers ?? []).length > 0) caps.push('debuggers');
	if (contributes.views && Object.keys(contributes.views).length > 0) caps.push('views');
	if (contributes.viewsContainers && Object.keys(contributes.viewsContainers).length > 0) caps.push('viewsContainers');
	if (contributes.awacode?.languageServers) caps.push('languageServers');
	if (pkg.awa?.nativeMain) caps.push('nativeHost');
	return caps;
}

/**
 * Resolves a `%key%` manifest placeholder against the extension's default `package.nls.json` (the catalog is
 * language-neutral; AwA.Code localizes the installed manifest itself).
 */
function localizeManifestString(extDir, value) {
	if (typeof value !== 'string') return value;
	const match = /^%([^%]+)%$/.exec(value);
	if (!match) return value;
	const nlsPath = join(extDir, 'package.nls.json');
	if (!existsSync(nlsPath)) return value;
	const resolved = JSON.parse(readFileSync(nlsPath, 'utf8'))[match[1]];
	return typeof resolved === 'string' ? resolved : value;
}

export function packExtensionInMemory(extDir, options = {}) {
	const repository = normalizeRepositorySlug(options.repository ?? DEFAULT_REPOSITORY);
	const releaseTag = normalizeReleaseTag(options.releaseTag ?? null);
	const rawRef = releaseTag ?? 'main';

	const pkgPath = join(extDir, 'package.json');
	const pkg = JSON.parse(readFileSync(pkgPath, 'utf8'));
	assert.ok(pkg.publisher && pkg.name && pkg.version, `Invalid package.json in ${extDir}`);
	// Official extensions ship only as NativeAOT C# hosts (awa.nativeMain); there is no Node entry point.
	assert.ok(!pkg.main && !pkg.browser, `${extDir}: official extensions must not declare a Node 'main'/'browser' entry.`);
	assert.ok(pkg.awa?.nativeMain && typeof pkg.awa.nativeMain.path === 'string',
		`${extDir}: official extensions must declare awa.nativeMain (a NativeAOT C# host).`);

	const extensionId = `${pkg.publisher}.${pkg.name}`.toLowerCase();
	const archiveFileName = `${extensionId}-${pkg.version}.vsix`;
	let sourceEntries = collectExtensionFiles(extDir);
	// The universal package is the declarative fallback for platforms without a native build (grammars, language
	// configuration, snippets, settings). A bundled language server (server/) is started by the native host, so only
	// platform packages carry it.
	sourceEntries = sourceEntries.filter(e => !e.path.startsWith('extension/server/'));
	const manifestEntry = sourceEntries.find(e => e.path === 'extension/package.json');
	manifestEntry.data = packageJsonWithoutNativeMain(pkg);
	sourceEntries = compactEntries(sourceEntries);
	const entryPaths = new Set(sourceEntries.map(e => e.path));
	const extRelDir = relative(repoRoot, extDir).replace(/\\/g, '/');

	const allEntries = [
		{ path: '[Content_Types].xml', data: Buffer.from(buildContentTypesXml(sourceEntries), 'utf8') },
		{ path: 'extension.vsixmanifest', data: Buffer.from(buildVsixManifestXml(pkg, entryPaths), 'utf8') },
		...sourceEntries,
	];

	const archive = createDeterministicZip(allEntries);
	const digest = sha256(archive);

	const languages = (pkg.contributes?.languages ?? []).map(l => l.id);
	const commands = (pkg.contributes?.commands ?? []).map(c => c.command);
	const configProps = pkg.contributes?.configuration?.properties
		? Object.keys(pkg.contributes.configuration.properties)
		: [];

	const downloadBase = releaseTag
		? `https://github.com/${repository}/releases/download/${encodeURIComponent(releaseTag)}`
		: `https://github.com/${repository}/releases/latest/download`;
	const rawBase = `https://raw.githubusercontent.com/${repository}/${encodeURIComponent(rawRef)}/${extRelDir}`;

	const iconClean = typeof pkg.icon === 'string' ? pkg.icon.replace(/^\.\//, '') : null;
	const hasIcon = iconClean !== null && entryPaths.has(posix.join('extension', iconClean));
	const hasReadme = entryPaths.has('extension/README.md');

	return {
		id: extensionId,
		publisher: pkg.publisher,
		name: pkg.name,
		version: pkg.version,
		displayName: localizeManifestString(extDir, pkg.displayName) ?? pkg.name,
		description: localizeManifestString(extDir, pkg.description) ?? '',
		categories: pkg.categories ?? ['Other'],
		directory: extRelDir,
		assetName: archiveFileName,
		vsixRelativePath: posix.join('artifacts', archiveFileName),
		downloadUrl: `${downloadBase}/${encodeURIComponent(archiveFileName)}`,
		sha256Url: `${downloadBase}/${encodeURIComponent(`${archiveFileName}.sha256`)}`,
		iconRelativePath: hasIcon ? posix.join(extRelDir, iconClean) : null,
		iconUrl: hasIcon ? `${rawBase}/${iconClean}` : null,
		readmeRelativePath: hasReadme ? posix.join(extRelDir, 'README.md') : null,
		readmeUrl: hasReadme ? `${rawBase}/README.md` : null,
		repositoryUrl: `https://github.com/${repository}/tree/${encodeURIComponent(rawRef)}/${extRelDir}`,
		archiveFileName,
		downloadBase,
		sha256: digest,
		byteLength: archive.length,
		engines: pkg.engines ?? { vscode: '^1.85.0' },
		languages,
		capabilities: deriveCapabilities(pkg),
		commandCount: commands.length,
		settingCount: configProps.length,
		entryCount: allEntries.length,
		entries: allEntries.map(e => e.path).sort(),
		archive,
	};
}

function buildCatalogObject(builtList, repository, releaseTag) {
	return {
		schemaVersion: 2,
		name: 'AwA.Extensions Official Catalog',
		repository,
		releaseTag,
		extensions: builtList.map(item => ({
			id: item.id,
			publisher: item.publisher,
			name: item.name,
			version: item.version,
			displayName: item.displayName,
			description: item.description,
			categories: item.categories,
			directory: item.directory,
			assetName: item.assetName,
			vsixRelativePath: item.vsixRelativePath,
			downloadUrl: item.downloadUrl,
			sha256Url: item.sha256Url,
			iconRelativePath: item.iconRelativePath,
			iconUrl: item.iconUrl,
			readmeRelativePath: item.readmeRelativePath,
			readmeUrl: item.readmeUrl,
			repositoryUrl: item.repositoryUrl,
			sha256: item.sha256,
			byteLength: item.byteLength,
			engines: item.engines,
			languages: item.languages,
			capabilities: item.capabilities,
			commandCount: item.commandCount,
			settingCount: item.settingCount,
			platforms: (item.platforms ?? []).map(p => ({
				targetPlatform: p.targetPlatform,
				assetName: p.assetName,
				vsixRelativePath: p.vsixRelativePath,
				downloadUrl: p.downloadUrl,
				sha256Url: p.sha256Url,
				sha256: p.sha256,
				byteLength: p.byteLength,
			})),
		})),
	};
}

/**
 * Platform-specific packages (`<id>-<version>-<platform>.vsix`, built by tools/build-native.mjs) already present in
 * <paramref name="outDir"/> for the extension's current version. They carry the NativeAOT host; the catalog lists them
 * next to the universal (declarative-only) package so AwA.Code can pick the one matching its platform.
 */
function collectPlatformAssets(outDir, item) {
	if (!existsSync(outDir)) return [];
	const prefix = `${item.id}-${item.version}-`;
	const assets = [];
	for (const file of readdirSync(outDir).sort()) {
		if (!file.startsWith(prefix) || !file.endsWith('.vsix')) continue;
		const targetPlatform = file.slice(prefix.length, -'.vsix'.length);
		if (!NATIVE_TARGETS[targetPlatform]) continue;
		const bytes = readFileSync(join(outDir, file));
		const digest = sha256(bytes);
		const shaPath = join(outDir, `${file}.sha256`);
		if (existsSync(shaPath)) {
			assert.equal(readFileSync(shaPath, 'utf8').trim(), `${digest}  ${file}`, `${file}.sha256 does not match the archive`);
		}
		assets.push({
			targetPlatform,
			assetName: file,
			archiveFileName: file,
			vsixRelativePath: posix.join('artifacts', file),
			downloadUrl: `${item.downloadBase}/${encodeURIComponent(file)}`,
			sha256Url: `${item.downloadBase}/${encodeURIComponent(`${file}.sha256`)}`,
			sha256: digest,
			byteLength: bytes.length,
		});
	}
	return assets;
}

function buildSha256SumsText(builtList) {
	return builtList
		.flatMap(item => [item, ...(item.platforms ?? [])])
		.map(item => `${item.sha256}  ${item.archiveFileName}`)
		.join('\n') + '\n';
}

export function packAllExtensions(mode = 'build', options = {}) {
	const repository = normalizeRepositorySlug(options.repository ?? process.env.AWA_EXTENSIONS_REPOSITORY ?? DEFAULT_REPOSITORY);
	const releaseTag = normalizeReleaseTag(options.releaseTag ?? process.env.AWA_RELEASE_TAG ?? null);
	const outDir = resolve(options.outDir ?? defaultArtifactsDir);
	const catalogPath = join(outDir, 'catalog.json');
	const sha256SumsPath = join(outDir, 'SHA256SUMS.txt');

	const dirs = readdirSync(extensionsRoot).sort();
	const builtList = [];

	for (const name of dirs) {
		const full = join(extensionsRoot, name);
		if (!statSync(full).isDirectory()) continue;
		if (!existsSync(join(full, 'package.json'))) continue;
		builtList.push(packExtensionInMemory(full, { repository, releaseTag }));
	}

	if (mode === 'build') {
		mkdirSync(outDir, { recursive: true });

		// Clean stale packaged files from previous builds so artifacts/ always matches current sources.
		for (const existing of readdirSync(outDir)) {
			// Platform-specific native packages (`id-version-platform.vsix`) are built separately by packNativeExtension;
			// keep the ones of each extension's current version and drop those left over from older versions.
			if (platformOfArchive(existing) !== null) {
				const owner = builtList.find(item => existing.startsWith(`${item.id}-`));
				if (owner && !existing.startsWith(`${owner.id}-${owner.version}-`)) rmSync(join(outDir, existing), { force: true });
				continue;
			}
			if (existing.endsWith('.vsix') || existing.endsWith('.vsix.sha256')) {
				rmSync(join(outDir, existing), { force: true });
			}
		}

		for (const item of builtList) {
			const outVsix = join(outDir, item.archiveFileName);
			const outSha = `${outVsix}.sha256`;
			writeFileSync(outVsix, item.archive);
			writeFileSync(outSha, `${item.sha256}  ${item.archiveFileName}\n`, 'utf8');
		}

		for (const item of builtList) item.platforms = collectPlatformAssets(outDir, item);
		writeFileSync(sha256SumsPath, buildSha256SumsText(builtList), 'utf8');
		const catalog = buildCatalogObject(builtList, repository, releaseTag);
		writeFileSync(catalogPath, JSON.stringify(catalog, null, 2) + '\n', 'utf8');

		return {
			mode: 'build',
			ok: true,
			repository,
			releaseTag,
			catalogPath: relative(repoRoot, catalogPath).replace(/\\/g, '/'),
			sha256SumsPath: relative(repoRoot, sha256SumsPath).replace(/\\/g, '/'),
			packages: builtList.map(i => ({
				id: i.id,
				version: i.version,
				assetName: i.assetName,
				vsixRelativePath: i.vsixRelativePath,
				downloadUrl: i.downloadUrl,
				sha256: i.sha256,
				byteLength: i.byteLength,
				entryCount: i.entryCount,
				platforms: i.platforms.map(p => p.targetPlatform),
			})),
		};
	}

	if (mode === 'verify') {
		assert.ok(existsSync(catalogPath), `Missing catalog: ${catalogPath}`);
		assert.ok(existsSync(sha256SumsPath), `Missing SHA256SUMS.txt: ${sha256SumsPath}`);
		const catalog = JSON.parse(readFileSync(catalogPath, 'utf8'));
		assert.equal(catalog.extensions.length, builtList.length, 'Catalog extension count mismatch');
		for (const item of builtList) item.platforms = collectPlatformAssets(outDir, item);

		const expectedSums = buildSha256SumsText(builtList);
		const actualSums = readFileSync(sha256SumsPath, 'utf8');
		assert.equal(actualSums, expectedSums, 'SHA256SUMS.txt differs from deterministic rebuild');

		for (const item of builtList) {
			const outVsix = join(outDir, item.archiveFileName);
			const outSha = `${outVsix}.sha256`;
			assert.ok(existsSync(outVsix), `Missing VSIX: ${outVsix}`);
			assert.ok(existsSync(outSha), `Missing SHA-256: ${outSha}`);
			const diskBytes = readFileSync(outVsix);
			const diskShaLine = readFileSync(outSha, 'utf8').trim();
			assert.equal(sha256(diskBytes), item.sha256, `On-disk VSIX differs from deterministic rebuild for ${item.id}`);
			assert.equal(Buffer.compare(diskBytes, item.archive), 0, `Byte mismatch for ${item.id}`);
			assert.equal(diskShaLine, `${item.sha256}  ${item.archiveFileName}`, `SHA-256 file mismatch for ${item.id}`);

			const catEntry = catalog.extensions.find(e => e.id === item.id);
			assert.ok(catEntry, `Missing catalog entry for ${item.id}`);
			assert.equal(catEntry.sha256, item.sha256, `Catalog sha256 mismatch for ${item.id}`);
			assert.equal(catEntry.byteLength, item.byteLength, `Catalog byteLength mismatch for ${item.id}`);
			assert.equal(catEntry.assetName, item.archiveFileName, `Catalog assetName mismatch for ${item.id}`);
			const catPlatforms = catEntry.platforms ?? [];
			assert.deepEqual(
				catPlatforms.map(p => `${p.targetPlatform} ${p.sha256} ${p.byteLength} ${p.assetName}`),
				item.platforms.map(p => `${p.targetPlatform} ${p.sha256} ${p.byteLength} ${p.assetName}`),
				`Catalog platform packages differ from artifacts/ for ${item.id}`);
		}

		return {
			mode: 'verify',
			ok: true,
			repository: catalog.repository,
			releaseTag: catalog.releaseTag ?? null,
			verified: builtList.map(i => ({ id: i.id, version: i.version, sha256: i.sha256, byteLength: i.byteLength })),
		};
	}

	throw new Error(`Unknown pack mode '${mode}'. Expected 'build' or 'verify'.`);
}

/**
 * Packs a platform-specific VSIX (`<id>-<version>-<platform>.vsix`) that ships the NativeAOT executable declared by
 * `awa.nativeMain` (and, when staged, the bundled language server under server/).
 */
export function packNativeExtension(extDir, options) {
	const targetPlatform = options.targetPlatform;
	assert.ok(NATIVE_TARGETS[targetPlatform], `Unsupported target platform '${targetPlatform}'.`);
	const pkg = JSON.parse(readFileSync(join(extDir, 'package.json'), 'utf8'));
	const nativeMain = pkg.awa?.nativeMain;
	assert.ok(nativeMain && typeof nativeMain === 'object' && typeof nativeMain.path === 'string',
		`${extDir}: package.json has no awa.nativeMain.path`);
	const exeSource = resolve(options.executablePath);
	assert.ok(existsSync(exeSource), `Missing native executable '${exeSource}'. Run dotnet publish first.`);

	const isWindows = targetPlatform.startsWith('win32-');
	const exeRelative = nativeMain.path.replace(/^\.\//, '') + (isWindows && !nativeMain.path.endsWith('.exe') ? '.exe' : '');
	const exeEntryPath = posix.join('extension', exeRelative);

	let sourceEntries = collectExtensionFiles(extDir).filter(e => e.path !== exeEntryPath);
	if (!isWindows) {
		sourceEntries = sourceEntries.map(e => (isPosixExecutablePayload(e.data) ? { ...e, executable: true } : e));
	}
	sourceEntries.push({ path: exeEntryPath, data: readFileSync(exeSource), executable: !isWindows });
	if (isWindows && exeRelative !== nativeMain.path.replace(/^\.\//, '')) {
		const manifestEntry = sourceEntries.find(e => e.path === 'extension/package.json');
		const clone = JSON.parse(JSON.stringify(pkg));
		clone.awa.nativeMain.path = exeRelative;
		manifestEntry.data = Buffer.from(JSON.stringify(clone, null, 2) + '\n', 'utf8');
	}
	sourceEntries = compactEntries(sourceEntries);
	const entryPaths = new Set(sourceEntries.map(e => e.path));

	const extensionId = `${pkg.publisher}.${pkg.name}`.toLowerCase();
	const warnings = [];
	if (extensionId === 'awacode.awaui') {
		const hasBundledLsp = entryPaths.has('extension/server/awaui-lsp.dll')
			|| entryPaths.has(`extension/server/awaui-lsp${isWindows ? '.exe' : ''}`);
		if (!hasBundledLsp) {
			const warning = `Warning: packing ${extensionId} (${targetPlatform}) without staged server/awaui-lsp.dll (or native server/awaui-lsp); .awaui files will lack bundled LSP unless awaui.lsp.path or awaui.repoPath is configured.`;
			warnings.push(warning);
			console.warn(warning);
		}
	}
	const archiveFileName = `${extensionId}-${pkg.version}-${targetPlatform}.vsix`;
	const allEntries = [
		{ path: '[Content_Types].xml', data: Buffer.from(buildContentTypesXml(sourceEntries), 'utf8') },
		{ path: 'extension.vsixmanifest', data: Buffer.from(buildVsixManifestXml(pkg, entryPaths, targetPlatform), 'utf8') },
		...sourceEntries,
	];
	const archive = createDeterministicZip(allEntries);
	const digest = sha256(archive);

	const outDir = resolve(options.outDir ?? defaultArtifactsDir);
	mkdirSync(outDir, { recursive: true });
	const outVsix = join(outDir, archiveFileName);
	writeFileSync(outVsix, archive);
	writeFileSync(`${outVsix}.sha256`, `${digest}  ${archiveFileName}\n`, 'utf8');
	return {
		id: extensionId,
		version: pkg.version,
		targetPlatform,
		assetName: archiveFileName,
		vsixRelativePath: relative(repoRoot, outVsix).replace(/\\/g, '/'),
		sha256: digest,
		byteLength: archive.length,
		entryCount: allEntries.length,
		warnings,
	};
}

function parseCliArgs(argv) {
	let mode = 'build';
	const options = {};
	for (let i = 0; i < argv.length; i++) {
		const arg = argv[i];
		if (!arg.startsWith('--') && i === 0) {
			mode = arg;
		} else if (arg === '--release-tag') {
			options.releaseTag = argv[++i];
		} else if (arg === '--repository') {
			options.repository = argv[++i];
		} else if (arg === '--out-dir') {
			options.outDir = argv[++i];
		} else if (arg === '--extension') {
			options.extension = argv[++i];
		} else if (arg === '--target') {
			options.targetPlatform = argv[++i];
		} else if (arg === '--executable') {
			options.executablePath = argv[++i];
		} else {
			throw new Error(`Unknown argument: ${arg}`);
		}
	}
	return { mode, options };
}

const isCli = resolve(process.argv[1] ?? '') === resolve(fileURLToPath(import.meta.url));
if (isCli) {
	const { mode, options } = parseCliArgs(process.argv.slice(2));
	const result = mode === 'native'
		? packNativeExtension(join(extensionsRoot, options.extension ?? ''), options)
		: packAllExtensions(mode, options);
	console.log(JSON.stringify(result, null, 2));
}
