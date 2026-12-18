// Pure, zero-dependency parsers for .slnx, .sln, .csproj/.fsproj/.vbproj,
// Directory.Build.props, Directory.Packages.props (Central Package Management), and global.json.

import { basename, dirname, extname, posix, resolve } from 'node:path';

export interface SolutionProjectEntry {
	name: string;
	relativePath: string;
	fullPath: string;
	folderPath: string | null;
	guid?: string;
	typeGuid?: string;
}

export interface SolutionFolderEntry {
	name: string;
	path: string;
	guid?: string;
}

export interface ParsedSolution {
	format: 'slnx' | 'sln';
	filePath: string;
	name: string;
	folders: SolutionFolderEntry[];
	projects: SolutionProjectEntry[];
	configurations: string[];
}

export interface PackageReferenceInfo {
	id: string;
	version: string | null;
	versionOverride: string | null;
	resolvedVersion: string | null;
	versionSource: 'inline' | 'override' | 'cpm' | 'global' | 'unspecified';
	privateAssets: string | null;
}

export interface ProjectReferenceInfo {
	relativePath: string;
	fullPath: string;
	name: string;
}

export interface ParsedProject {
	filePath: string;
	name: string;
	language: 'csharp' | 'fsharp' | 'vb' | 'unknown';
	sdk: string | null;
	targetFrameworks: string[];
	rootNamespace: string;
	assemblyName: string;
	outputType: string;
	langVersion: string | null;
	nullable: string | null;
	implicitUsings: string | null;
	isTestProject: boolean;
	isExecutable: boolean;
	packageReferences: PackageReferenceInfo[];
	projectReferences: ProjectReferenceInfo[];
	directoryBuildPropsPath: string | null;
	directoryPackagesPropsPath: string | null;
}

export interface DirectoryBuildPropsInfo {
	filePath: string;
	properties: Record<string, string>;
}

export interface DirectoryPackagesPropsInfo {
	filePath: string;
	managePackageVersionsCentrally: boolean;
	packageVersions: Record<string, string>;
	globalPackageReferences: Array<{ id: string; version: string | null }>;
}

export interface GlobalJsonInfo {
	filePath: string;
	sdkVersion: string | null;
	rollForward: string | null;
	allowPrerelease: boolean | null;
}

const SOLUTION_FOLDER_TYPE_GUID = '2150E333-8FDC-42A3-9474-1A3956D46DE8';

function stripXmlComments(xml: string): string {
	return xml.replace(/<!--[\s\S]*?-->/g, '');
}

function parseXmlAttributes(attrText: string): Record<string, string> {
	const attrs: Record<string, string> = Object.create(null);
	const re = /([A-Za-z_][\w.:-]*)\s*=\s*(?:"([^"]*)"|'([^']*)')/g;
	let m: RegExpExecArray | null;
	while ((m = re.exec(attrText)) !== null) {
		attrs[m[1]] = (m[2] ?? m[3] ?? '').trim();
	}
	return attrs;
}

function normalizeRelPath(raw: string): string {
	return raw.replace(/\\/g, '/').replace(/^\.\//, '').trim();
}

function projectLanguageFromPath(filePath: string): 'csharp' | 'fsharp' | 'vb' | 'unknown' {
	const ext = extname(filePath).toLowerCase();
	if (ext === '.csproj') return 'csharp';
	if (ext === '.fsproj') return 'fsharp';
	if (ext === '.vbproj') return 'vb';
	return 'unknown';
}

function extractXmlTagValues(xml: string, tagName: string): string[] {
	const values: string[] = [];
	const re = new RegExp(`<${tagName}\\b[^>]*>([\\s\\S]*?)</${tagName}>`, 'gi');
	let m: RegExpExecArray | null;
	while ((m = re.exec(xml)) !== null) {
		const trimmed = m[1].trim();
		if (trimmed.length > 0) {
			values.push(trimmed);
		}
	}
	return values;
}

function extractFirstXmlTagValue(xml: string, tagName: string): string | null {
	const vals = extractXmlTagValues(xml, tagName);
	return vals.length > 0 ? vals[vals.length - 1] : null;
}

export function parseSlnx(xmlContent: string, slnxPath: string): ParsedSolution {
	const clean = stripXmlComments(xmlContent);
	const slnDir = dirname(slnxPath);
	const folders: SolutionFolderEntry[] = [];
	const projects: SolutionProjectEntry[] = [];
	const configurations = new Set<string>(['Debug', 'Release']);

	const folderStack: string[] = [];
	const tokenRe = /<(\/?)(Folder|Project|BuildType|Platform)\b([^>]*?)(\/?)>/gi;
	let m: RegExpExecArray | null;

	while ((m = tokenRe.exec(clean)) !== null) {
		const isClose = m[1] === '/';
		const tag = m[2].toLowerCase();
		const attrs = parseXmlAttributes(m[3]);
		const isSelfClosing = m[4] === '/';

		if (tag === 'folder') {
			if (isClose) {
				folderStack.pop();
				continue;
			}
			const rawName = attrs.Name ?? attrs.name ?? '';
			const cleanName = rawName.replace(/^\/+|\/+$/g, '');
			const fullFolderPath = rawName.startsWith('/')
				? `/${cleanName}/`
				: (folderStack.length > 0
					? posix.join(folderStack[folderStack.length - 1], cleanName) + '/'
					: `/${cleanName}/`);
			if (cleanName) {
				folders.push({ name: cleanName, path: fullFolderPath });
			}
			if (!isSelfClosing) {
				folderStack.push(fullFolderPath);
			}
		} else if (tag === 'project' && !isClose) {
			const relRaw = attrs.Path ?? attrs.path;
			if (!relRaw) continue;
			const relativePath = normalizeRelPath(relRaw);
			const fullPath = resolve(slnDir, relativePath);
			const name = basename(relativePath, extname(relativePath));
			projects.push({
				name,
				relativePath,
				fullPath,
				folderPath: folderStack.length > 0 ? folderStack[folderStack.length - 1] : null,
			});
		} else if (tag === 'buildtype' && !isClose) {
			const cfgName = attrs.Name ?? attrs.name;
			if (cfgName) configurations.add(cfgName);
		}
	}

	return {
		format: 'slnx',
		filePath: slnxPath,
		name: basename(slnxPath, extname(slnxPath)),
		folders,
		projects,
		configurations: [...configurations],
	};
}

export function parseSln(content: string, slnPath: string): ParsedSolution {
	const slnDir = dirname(slnPath);
	const rawFolders = new Map<string, { name: string; guid: string }>();
	const rawProjects: Array<{
		typeGuid: string;
		name: string;
		relativePath: string;
		guid: string;
	}> = [];
	const nestedParents = new Map<string, string>();
	const configurations = new Set<string>();

	const projectLineRe = /^Project\("\{([0-9A-Fa-f-]+)\}"\)\s*=\s*"([^"]+)",\s*"([^"]+)",\s*"\{([0-9A-Fa-f-]+)\}"/gm;
	let m: RegExpExecArray | null;
	while ((m = projectLineRe.exec(content)) !== null) {
		const typeGuid = m[1].toUpperCase();
		const name = m[2];
		const relPath = normalizeRelPath(m[3]);
		const guid = m[4].toUpperCase();

		if (typeGuid === SOLUTION_FOLDER_TYPE_GUID) {
			rawFolders.set(guid, { name, guid });
		} else {
			rawProjects.push({ typeGuid, name, relativePath: relPath, guid });
		}
	}

	const nestedSection = content.match(
		/GlobalSection\(NestedProjects\)\s*=\s*preSolution([\s\S]*?)EndGlobalSection/i
	);
	if (nestedSection) {
		const pairRe = /\{([0-9A-Fa-f-]+)\}\s*=\s*\{([0-9A-Fa-f-]+)\}/g;
		while ((m = pairRe.exec(nestedSection[1])) !== null) {
			nestedParents.set(m[1].toUpperCase(), m[2].toUpperCase());
		}
	}

	const configSection = content.match(
		/GlobalSection\(SolutionConfigurationPlatforms\)\s*=\s*preSolution([\s\S]*?)EndGlobalSection/i
	);
	if (configSection) {
		const cfgRe = /^\s*([^|\r\n=]+)\|[^=\r\n]+=/gm;
		while ((m = cfgRe.exec(configSection[1])) !== null) {
			const cfg = m[1].trim();
			if (cfg) configurations.add(cfg);
		}
	}
	if (configurations.size === 0) {
		configurations.add('Debug');
		configurations.add('Release');
	}

	function buildFolderPath(guid: string): string | null {
		const chain: string[] = [];
		const visited = new Set<string>();
		let cur: string | undefined = guid;
		while (cur && !visited.has(cur)) {
			visited.add(cur);
			const f = rawFolders.get(cur);
			if (!f) break;
			chain.unshift(f.name);
			cur = nestedParents.get(cur);
		}
		return chain.length > 0 ? `/${chain.join('/')}/` : null;
	}

	const folders: SolutionFolderEntry[] = [];
	for (const [guid, f] of rawFolders.entries()) {
		folders.push({
			name: f.name,
			path: buildFolderPath(guid) ?? `/${f.name}/`,
			guid,
		});
	}

	const projects: SolutionProjectEntry[] = rawProjects.map(p => {
		const parentGuid = nestedParents.get(p.guid);
		return {
			name: p.name,
			relativePath: p.relativePath,
			fullPath: resolve(slnDir, p.relativePath),
			folderPath: parentGuid ? buildFolderPath(parentGuid) : null,
			guid: p.guid,
			typeGuid: p.typeGuid,
		};
	});

	return {
		format: 'sln',
		filePath: slnPath,
		name: basename(slnPath, extname(slnPath)),
		folders,
		projects,
		configurations: [...configurations],
	};
}

export function parseDirectoryBuildProps(xmlContent: string, filePath: string): DirectoryBuildPropsInfo {
	const clean = stripXmlComments(xmlContent);
	const properties: Record<string, string> = Object.create(null);
	const propKeys = [
		'TargetFramework',
		'TargetFrameworks',
		'LangVersion',
		'Nullable',
		'ImplicitUsings',
		'RootNamespace',
		'Authors',
		'Company',
		'TreatWarningsAsErrors',
		'ManagePackageVersionsCentrally',
	];
	for (const key of propKeys) {
		const val = extractFirstXmlTagValue(clean, key);
		if (val !== null) {
			properties[key] = val;
		}
	}
	return { filePath, properties };
}

export function parseDirectoryPackagesProps(xmlContent: string, filePath: string): DirectoryPackagesPropsInfo {
	const clean = stripXmlComments(xmlContent);
	const manageRaw = extractFirstXmlTagValue(clean, 'ManagePackageVersionsCentrally');
	const managePackageVersionsCentrally = manageRaw === null
		? true
		: manageRaw.toLowerCase() !== 'false';

	const packageVersions: Record<string, string> = Object.create(null);
	const globalPackageReferences: Array<{ id: string; version: string | null }> = [];

	const pvRe = /<PackageVersion\b([^>]*?)(?:\/>|>([\s\S]*?)<\/PackageVersion>)/gi;
	let m: RegExpExecArray | null;
	while ((m = pvRe.exec(clean)) !== null) {
		const attrs = parseXmlAttributes(m[1]);
		const id = attrs.Include ?? attrs.Update;
		const ver = attrs.Version ?? (m[2] ? extractFirstXmlTagValue(m[2], 'Version') : null);
		if (id && ver) {
			packageVersions[id] = ver;
		}
	}

	const gprRe = /<GlobalPackageReference\b([^>]*?)(?:\/>|>([\s\S]*?)<\/GlobalPackageReference>)/gi;
	while ((m = gprRe.exec(clean)) !== null) {
		const attrs = parseXmlAttributes(m[1]);
		const id = attrs.Include;
		const ver = attrs.Version ?? (m[2] ? extractFirstXmlTagValue(m[2], 'Version') : null);
		if (id) {
			globalPackageReferences.push({ id, version: ver });
		}
	}

	return {
		filePath,
		managePackageVersionsCentrally,
		packageVersions,
		globalPackageReferences,
	};
}

export function parseGlobalJson(jsonContent: string, filePath: string): GlobalJsonInfo {
	try {
		const parsed = JSON.parse(jsonContent) as {
			sdk?: { version?: string; rollForward?: string; allowPrerelease?: boolean };
		};
		return {
			filePath,
			sdkVersion: typeof parsed.sdk?.version === 'string' ? parsed.sdk.version : null,
			rollForward: typeof parsed.sdk?.rollForward === 'string' ? parsed.sdk.rollForward : null,
			allowPrerelease: typeof parsed.sdk?.allowPrerelease === 'boolean' ? parsed.sdk.allowPrerelease : null,
		};
	} catch {
		return {
			filePath,
			sdkVersion: null,
			rollForward: null,
			allowPrerelease: null,
		};
	}
}

export function parseCsproj(
	xmlContent: string,
	projectFilePath: string,
	inheritedBuildProps?: DirectoryBuildPropsInfo | null,
	cpmProps?: DirectoryPackagesPropsInfo | null
): ParsedProject {
	const clean = stripXmlComments(xmlContent);
	const projDir = dirname(projectFilePath);
	const fileBaseName = basename(projectFilePath, extname(projectFilePath));

	const projectTagMatch = clean.match(/<Project\b([^>]*)>/i);
	let sdk: string | null = projectTagMatch ? (parseXmlAttributes(projectTagMatch[1]).Sdk ?? null) : null;
	if (!sdk) {
		const sdkElem = clean.match(/<Sdk\b([^>]*)\/?>/i);
		if (sdkElem) {
			sdk = parseXmlAttributes(sdkElem[1]).Name ?? null;
		}
	}

	const buildDefaults = inheritedBuildProps?.properties ?? {};
	const tfmsRaw = extractFirstXmlTagValue(clean, 'TargetFrameworks')
		?? extractFirstXmlTagValue(clean, 'TargetFramework')
		?? buildDefaults.TargetFrameworks
		?? buildDefaults.TargetFramework
		?? '';

	const targetFrameworks = tfmsRaw
		.split(';')
		.map(s => s.trim())
		.filter(s => s.length > 0 && !s.startsWith('$('));

	const assemblyName = extractFirstXmlTagValue(clean, 'AssemblyName') ?? fileBaseName;
	const rootNamespace = extractFirstXmlTagValue(clean, 'RootNamespace')
		?? buildDefaults.RootNamespace
		?? assemblyName;
	const outputType = extractFirstXmlTagValue(clean, 'OutputType')
		?? (sdk && sdk.toLowerCase().includes('web') ? 'Exe' : 'Library');
	const langVersion = extractFirstXmlTagValue(clean, 'LangVersion') ?? buildDefaults.LangVersion ?? null;
	const nullable = extractFirstXmlTagValue(clean, 'Nullable') ?? buildDefaults.Nullable ?? null;
	const implicitUsings = extractFirstXmlTagValue(clean, 'ImplicitUsings') ?? buildDefaults.ImplicitUsings ?? null;
	const isTestRaw = extractFirstXmlTagValue(clean, 'IsTestProject');

	// Lookup helper for case-insensitive CPM package resolution
	const cpmMap = new Map<string, string>();
	if (cpmProps?.managePackageVersionsCentrally) {
		for (const [k, v] of Object.entries(cpmProps.packageVersions)) {
			cpmMap.set(k.toLowerCase(), v);
		}
	}

	const packageReferences: PackageReferenceInfo[] = [];
	const seenPkgIds = new Set<string>();
	const pkgRe = /<PackageReference\b([^>]*?)(?:\/>|>([\s\S]*?)<\/PackageReference>)/gi;
	let m: RegExpExecArray | null;
	while ((m = pkgRe.exec(clean)) !== null) {
		const attrs = parseXmlAttributes(m[1]);
		const body = m[2] ?? '';
		const id = attrs.Include ?? attrs.Update;
		if (!id) continue;
		const inlineVer = attrs.Version ?? (body ? extractFirstXmlTagValue(body, 'Version') : null);
		const verOverride = attrs.VersionOverride ?? (body ? extractFirstXmlTagValue(body, 'VersionOverride') : null);
		const privateAssets = attrs.PrivateAssets ?? (body ? extractFirstXmlTagValue(body, 'PrivateAssets') : null);

		let resolvedVersion: string | null = null;
		let versionSource: PackageReferenceInfo['versionSource'] = 'unspecified';
		if (verOverride) {
			resolvedVersion = verOverride;
			versionSource = 'override';
		} else if (inlineVer) {
			resolvedVersion = inlineVer;
			versionSource = 'inline';
		} else if (cpmMap.has(id.toLowerCase())) {
			resolvedVersion = cpmMap.get(id.toLowerCase())!;
			versionSource = 'cpm';
		}

		seenPkgIds.add(id.toLowerCase());
		packageReferences.push({
			id,
			version: inlineVer,
			versionOverride: verOverride,
			resolvedVersion,
			versionSource,
			privateAssets,
		});
	}

	// Include global package references from Directory.Packages.props
	if (cpmProps?.globalPackageReferences) {
		for (const gpr of cpmProps.globalPackageReferences) {
			if (!seenPkgIds.has(gpr.id.toLowerCase())) {
				packageReferences.push({
					id: gpr.id,
					version: gpr.version,
					versionOverride: null,
					resolvedVersion: gpr.version,
					versionSource: 'global',
					privateAssets: 'All',
				});
			}
		}
	}

	const projectReferences: ProjectReferenceInfo[] = [];
	const projRefRe = /<ProjectReference\b([^>]*?)(?:\/>|>([\s\S]*?)<\/ProjectReference>)/gi;
	while ((m = projRefRe.exec(clean)) !== null) {
		const attrs = parseXmlAttributes(m[1]);
		const inc = attrs.Include;
		if (!inc) continue;
		const rel = normalizeRelPath(inc);
		const fullPath = resolve(projDir, rel);
		projectReferences.push({
			relativePath: rel,
			fullPath,
			name: basename(rel, extname(rel)),
		});
	}

	const hasTestPackage = packageReferences.some(p => {
		const lower = p.id.toLowerCase();
		return lower === 'xunit'
			|| lower === 'xunit.v3'
			|| lower === 'xunit.v3.core'
			|| lower === 'xunit.v3.mtp-v2'
			|| lower === 'xunit.core'
			|| lower === 'nunit'
			|| lower === 'mstest'
			|| lower === 'mstest.testframework'
			|| lower === 'microsoft.net.test.sdk';
	});
	const isTestProject = isTestRaw !== null
		? isTestRaw.toLowerCase() === 'true'
		: (hasTestPackage || /tests?$/i.test(fileBaseName));

	const isExecutable = /^(exe|winexe)$/i.test(outputType)
		|| Boolean(sdk && sdk.toLowerCase().includes('web'));

	return {
		filePath: projectFilePath,
		name: fileBaseName,
		language: projectLanguageFromPath(projectFilePath),
		sdk,
		targetFrameworks,
		rootNamespace,
		assemblyName,
		outputType,
		langVersion,
		nullable,
		implicitUsings,
		isTestProject,
		isExecutable,
		packageReferences,
		projectReferences,
		directoryBuildPropsPath: inheritedBuildProps?.filePath ?? null,
		directoryPackagesPropsPath: cpmProps?.filePath ?? null,
	};
}
