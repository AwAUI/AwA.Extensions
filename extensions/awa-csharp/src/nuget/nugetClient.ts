// Zero-dependency NuGet v3 HTTP client (built-in Node fetch + AbortController timeout),
// nuget.config source parser, SemVer comparator, and CPM-aware Directory.Packages.props / .csproj editor.

import { existsSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';

export const DEFAULT_NUGET_SEARCH_URL = 'https://azuresearch-usnc.nuget.org/query';
export const DEFAULT_NUGET_FLAT_CONTAINER_URL = 'https://api.nuget.org/v3-flatcontainer';

export interface NuGetSourceEntry {
	name: string;
	url: string;
	enabled: boolean;
}

export interface NuGetSearchResultItem {
	id: string;
	version: string;
	description: string;
	authors: string[];
	totalDownloads: number;
	verified: boolean;
	versions: string[];
}

export interface NuGetPackageVersionsInfo {
	id: string;
	versions: string[];
	latestStable: string | null;
	latestPrerelease: string | null;
}

export interface NuGetClientOptions {
	searchUrl?: string;
	flatContainerUrl?: string;
	timeoutMs?: number;
	signal?: AbortSignal;
	take?: number;
	prerelease?: boolean;
}

function escapeRegex(str: string): string {
	return str.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

export function parseNuGetConfig(xml: string): NuGetSourceEntry[] {
	const clean = xml.replace(/<!--[\s\S]*?-->/g, '');
	const sources: NuGetSourceEntry[] = [];
	const disabled = new Set<string>();

	const disabledBlock = clean.match(/<disabledPackageSources>([\s\S]*?)<\/disabledPackageSources>/i);
	if (disabledBlock) {
		const addRe = /<add\b([^>]*?)\/?>/gi;
		let m: RegExpExecArray | null;
		while ((m = addRe.exec(disabledBlock[1])) !== null) {
			const keyM = m[1].match(/\bkey\s*=\s*"([^"]+)"/i);
			const valM = m[1].match(/\bvalue\s*=\s*"([^"]+)"/i);
			if (keyM && (!valM || valM[1].toLowerCase() === 'true')) {
				disabled.add(keyM[1].toLowerCase());
			}
		}
	}

	const pkgSourcesBlock = clean.match(/<packageSources>([\s\S]*?)<\/packageSources>/i);
	if (pkgSourcesBlock) {
		const tokenRe = /<(clear|add)\b([^>]*?)\/?>/gi;
		let m: RegExpExecArray | null;
		while ((m = tokenRe.exec(pkgSourcesBlock[1])) !== null) {
			if (m[1].toLowerCase() === 'clear') {
				sources.length = 0;
				continue;
			}
			const keyM = m[2].match(/\bkey\s*=\s*"([^"]+)"/i);
			const valM = m[2].match(/\bvalue\s*=\s*"([^"]+)"/i);
			if (keyM && valM) {
				sources.push({
					name: keyM[1].trim(),
					url: valM[1].trim(),
					enabled: !disabled.has(keyM[1].trim().toLowerCase()),
				});
			}
		}
	}

	return sources;
}

export function discoverNuGetConfigSources(workspaceRoots: string[]): { configPath: string | null; sources: NuGetSourceEntry[] } {
	for (const root of workspaceRoots) {
		for (const name of ['nuget.config', 'NuGet.Config', 'NuGet.config']) {
			const candidate = join(resolve(root), name);
			if (existsSync(candidate)) {
				try {
					const parsed = parseNuGetConfig(readFileSync(candidate, 'utf8'));
					if (parsed.length > 0) {
						return { configPath: candidate, sources: parsed };
					}
				} catch {
					// Continue searching.
				}
			}
		}
	}
	return {
		configPath: null,
		sources: [{ name: 'nuget.org', url: 'https://api.nuget.org/v3/index.json', enabled: true }],
	};
}

export function isPrereleaseVersion(version: string): boolean {
	return version.includes('-');
}

export function compareNuGetVersions(a: string, b: string): number {
	const [coreA, preA = ''] = a.trim().split('-', 2);
	const [coreB, preB = ''] = b.trim().split('-', 2);
	const numsA = coreA.split('.').map(n => Number.parseInt(n, 10) || 0);
	const numsB = coreB.split('.').map(n => Number.parseInt(n, 10) || 0);
	const len = Math.max(numsA.length, numsB.length);
	for (let i = 0; i < len; i++) {
		const va = numsA[i] ?? 0;
		const vb = numsB[i] ?? 0;
		if (va !== vb) return va - vb;
	}
	if (!preA && !preB) return 0;
	if (!preA) return 1; // Stable > prerelease
	if (!preB) return -1;
	return preA.localeCompare(preB, 'en', { numeric: true, sensitivity: 'base' });
}

export function formatDownloadCount(downloads: number): string {
	if (downloads >= 1_000_000_000) return `${(downloads / 1_000_000_000).toFixed(1)}B`;
	if (downloads >= 1_000_000) return `${(downloads / 1_000_000).toFixed(1)}M`;
	if (downloads >= 1_000) return `${(downloads / 1_000).toFixed(1)}K`;
	return String(downloads);
}

async function fetchJsonWithTimeout<T>(url: string, timeoutMs = 8000, externalSignal?: AbortSignal): Promise<T> {
	const controller = new AbortController();
	const timer = setTimeout(() => controller.abort(new Error(`Request timed out after ${timeoutMs}ms`)), timeoutMs);
	const onExternalAbort = () => controller.abort(externalSignal?.reason);
	if (externalSignal) {
		if (externalSignal.aborted) {
			clearTimeout(timer);
			throw new Error('Request aborted');
		}
		externalSignal.addEventListener('abort', onExternalAbort, { once: true });
	}
	try {
		const response = await fetch(url, {
			method: 'GET',
			headers: { Accept: 'application/json', 'User-Agent': 'AwA.Code-CSharp/0.2.0' },
			signal: controller.signal,
		});
		if (!response.ok) {
			throw new Error(`HTTP ${response.status} ${response.statusText} from ${url}`);
		}
		return (await response.json()) as T;
	} finally {
		clearTimeout(timer);
		if (externalSignal) {
			externalSignal.removeEventListener('abort', onExternalAbort);
		}
	}
}

export async function searchNuGetPackages(
	query: string,
	options?: NuGetClientOptions
): Promise<NuGetSearchResultItem[]> {
	const base = (options?.searchUrl?.trim() || DEFAULT_NUGET_SEARCH_URL).replace(/\?+$/, '');
	const url = new URL(base);
	url.searchParams.set('q', query.trim());
	url.searchParams.set('take', String(options?.take ?? 20));
	url.searchParams.set('prerelease', options?.prerelease ? 'true' : 'false');
	url.searchParams.set('semVerLevel', '2.0.0');

	const payload = await fetchJsonWithTimeout<{
		data?: Array<{
			id?: string;
			version?: string;
			description?: string;
			authors?: string[] | string;
			totalDownloads?: number;
			verified?: boolean;
			versions?: Array<{ version?: string }>;
		}>;
	}>(url.toString(), options?.timeoutMs ?? 8000, options?.signal);

	return (payload.data ?? [])
		.filter(item => typeof item.id === 'string' && item.id.length > 0)
		.map(item => ({
			id: item.id!,
			version: item.version ?? '',
			description: (item.description ?? '').replace(/\s+/g, ' ').trim(),
			authors: Array.isArray(item.authors)
				? item.authors
				: (typeof item.authors === 'string' ? [item.authors] : []),
			totalDownloads: typeof item.totalDownloads === 'number' ? item.totalDownloads : 0,
			verified: Boolean(item.verified),
			versions: (item.versions ?? []).map(v => v.version ?? '').filter(Boolean),
		}));
}

export async function fetchNuGetPackageVersions(
	packageId: string,
	options?: NuGetClientOptions
): Promise<NuGetPackageVersionsInfo> {
	const base = (options?.flatContainerUrl?.trim() || DEFAULT_NUGET_FLAT_CONTAINER_URL).replace(/\/+$/, '');
	const lowerId = encodeURIComponent(packageId.trim().toLowerCase());
	const url = `${base}/${lowerId}/index.json`;

	const payload = await fetchJsonWithTimeout<{ versions?: string[] }>(
		url,
		options?.timeoutMs ?? 8000,
		options?.signal
	);
	const versions = [...(payload.versions ?? [])].sort(compareNuGetVersions);
	const stable = versions.filter(v => !isPrereleaseVersion(v));
	const latestStable = stable.length > 0 ? stable[stable.length - 1] : null;
	const latestPrerelease = versions.length > 0 ? versions[versions.length - 1] : null;

	return {
		id: packageId.trim(),
		versions,
		latestStable,
		latestPrerelease,
	};
}

// --- CPM-Aware XML Editing Helpers ---

export function upsertCpmPackageVersion(
	xml: string,
	packageId: string,
	version: string
): { changed: boolean; xml: string; action: 'updated' | 'added' | 'unchanged' } {
	const eol = xml.includes('\r\n') ? '\r\n' : '\n';
	const escapedId = escapeRegex(packageId);
	const existingRe = new RegExp(
		`(<PackageVersion\\b[^>]*?Include\\s*=\\s*"${escapedId}"[^>]*?Version\\s*=\\s*")([^"]*)("[^>]*?/?>)`,
		'i'
	);

	if (existingRe.test(xml)) {
		let action: 'updated' | 'unchanged' = 'unchanged';
		const next = xml.replace(existingRe, (full, pre, oldVer, post) => {
			if (oldVer === version) return full;
			action = 'updated';
			return `${pre}${version}${post}`;
		});
		return { changed: next !== xml, xml: next, action };
	}

	const newElem = `    <PackageVersion Include="${packageId}" Version="${version}" />`;
	// Insert before </ItemGroup> that contains PackageVersion, or before </Project>
	const itemGroupRe = /(<ItemGroup\b[^>]*>(?:[\s\S]*?<PackageVersion\b[\s\S]*?)?)([ \t]*<\/ItemGroup>)/i;
	if (itemGroupRe.test(xml)) {
		const next = xml.replace(itemGroupRe, `$1${newElem}${eol}$2`);
		return { changed: true, xml: next, action: 'added' };
	}

	const closeProjRe = /([ \t]*<\/Project>)/i;
	if (closeProjRe.test(xml)) {
		const block = `  <ItemGroup>${eol}${newElem}${eol}  </ItemGroup>${eol}`;
		const next = xml.replace(closeProjRe, `${block}$1`);
		return { changed: true, xml: next, action: 'added' };
	}

	return { changed: false, xml, action: 'unchanged' };
}

export function upsertCsprojPackageReference(
	xml: string,
	packageId: string,
	version: string | null
): { changed: boolean; xml: string; action: 'updated' | 'added' | 'unchanged' } {
	const eol = xml.includes('\r\n') ? '\r\n' : '\n';
	const escapedId = escapeRegex(packageId);
	const existingTagRe = new RegExp(
		`<PackageReference\\b[^>]*?Include\\s*=\\s*"${escapedId}"[^>]*/?>`,
		'i'
	);

	if (existingTagRe.test(xml)) {
		let action: 'updated' | 'unchanged' = 'unchanged';
		const next = xml.replace(existingTagRe, tag => {
			if (version === null) {
				// CPM mode: strip inline Version attribute if present
				const stripped = tag.replace(/\s+Version\s*=\s*"[^"]*"/i, '');
				if (stripped !== tag) action = 'updated';
				return stripped;
			}
			if (/\bVersion\s*=\s*"[^"]*"/i.test(tag)) {
				const replaced = tag.replace(/(\bVersion\s*=\s*")([^"]*)(")/i, (full, p1, oldVer, p3) => {
					if (oldVer === version) return full;
					action = 'updated';
					return `${p1}${version}${p3}`;
				});
				return replaced;
			}
			action = 'updated';
			return tag.replace(/\s*\/?>$/, m => ` Version="${version}"${m}`);
		});
		return { changed: next !== xml, xml: next, action };
	}

	const newElem = version === null
		? `    <PackageReference Include="${packageId}" />`
		: `    <PackageReference Include="${packageId}" Version="${version}" />`;

	const pkgGroupRe = /(<ItemGroup\b[^>]*>(?:[\s\S]*?<PackageReference\b[\s\S]*?)?)([ \t]*<\/ItemGroup>)/i;
	if (pkgGroupRe.test(xml)) {
		const next = xml.replace(pkgGroupRe, `$1${newElem}${eol}$2`);
		return { changed: true, xml: next, action: 'added' };
	}

	const closeProjRe = /([ \t]*<\/Project>)/i;
	if (closeProjRe.test(xml)) {
		const block = `  <ItemGroup>${eol}${newElem}${eol}  </ItemGroup>${eol}`;
		const next = xml.replace(closeProjRe, `${block}$1`);
		return { changed: true, xml: next, action: 'added' };
	}

	return { changed: false, xml, action: 'unchanged' };
}

export function removeCsprojPackageReference(xml: string, packageId: string): { changed: boolean; xml: string } {
	const escapedId = escapeRegex(packageId);
	const fullElemRe = new RegExp(
		`^[ \\t]*<PackageReference\\b[^>]*?Include\\s*=\\s*"${escapedId}"[^>]*?(?:/>|>[\\s\\S]*?</PackageReference>)[ \\t]*\\r?\\n?`,
		'gim'
	);
	const next = xml.replace(fullElemRe, '');
	return { changed: next !== xml, xml: next };
}

export function removeCpmPackageVersion(xml: string, packageId: string): { changed: boolean; xml: string } {
	const escapedId = escapeRegex(packageId);
	const fullElemRe = new RegExp(
		`^[ \\t]*<PackageVersion\\b[^>]*?Include\\s*=\\s*"${escapedId}"[^>]*?(?:/>|>[\\s\\S]*?</PackageVersion>)[ \\t]*\\r?\\n?`,
		'gim'
	);
	const next = xml.replace(fullElemRe, '');
	return { changed: next !== xml, xml: next };
}
