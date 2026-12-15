// Pure TypeScript parser for Rust Cargo.toml manifests and Cargo workspaces.
// Supports [package], [workspace] members/exclude/resolver, [workspace.package],
// [workspace.dependencies], [dependencies], [dev-dependencies], [build-dependencies],
// [features], [[bin]], and [lib].

import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';

export interface CargoPackageInfo {
	name: string | null;
	version: string | null;
	edition: string | null;
	rustVersion: string | null;
	license: string | null;
	description: string | null;
	defaultRun: string | null;
	versionWorkspace: boolean;
	editionWorkspace: boolean;
}

export interface CargoWorkspaceSection {
	members: string[];
	exclude: string[];
	resolver: string | null;
	packageEdition: string | null;
	packageVersion: string | null;
	packageRustVersion: string | null;
}

export interface CargoDependency {
	name: string;
	kind: 'normal' | 'dev' | 'build' | 'workspace';
	version: string | null;
	path: string | null;
	git: string | null;
	features: string[];
	optional: boolean;
	workspace: boolean;
	defaultFeatures: boolean | null;
}

export interface CargoBinTarget {
	name: string | null;
	path: string | null;
}

export interface ParsedCargoToml {
	filePath: string | null;
	dir: string | null;
	package: CargoPackageInfo | null;
	workspace: CargoWorkspaceSection | null;
	dependencies: CargoDependency[];
	devDependencies: CargoDependency[];
	buildDependencies: CargoDependency[];
	workspaceDependencies: CargoDependency[];
	features: Record<string, string[]>;
	bins: CargoBinTarget[];
	hasLib: boolean;
}

export interface CargoWorkspaceSnapshot {
	roots: string[];
	manifests: ParsedCargoToml[];
	workspaceManifest: ParsedCargoToml | null;
	primaryCrate: ParsedCargoToml | null;
}

function stripTomlComment(line: string): string {
	let inDouble = false;
	let inSingle = false;
	for (let i = 0; i < line.length; i++) {
		const ch = line[i];
		if (inDouble) {
			if (ch === '\\') { i++; continue; }
			if (ch === '"') inDouble = false;
			continue;
		}
		if (inSingle) {
			if (ch === '\'') inSingle = false;
			continue;
		}
		if (ch === '"') { inDouble = true; continue; }
		if (ch === '\'') { inSingle = true; continue; }
		if (ch === '#') {
			return line.slice(0, i);
		}
	}
	return line;
}

function countDelimitersOutsideStrings(text: string): { bracketDelta: number; braceDelta: number } {
	let bracketDelta = 0;
	let braceDelta = 0;
	let inDouble = false;
	let inSingle = false;
	for (let i = 0; i < text.length; i++) {
		const ch = text[i];
		if (inDouble) {
			if (ch === '\\') { i++; continue; }
			if (ch === '"') inDouble = false;
			continue;
		}
		if (inSingle) {
			if (ch === '\'') inSingle = false;
			continue;
		}
		if (ch === '"') { inDouble = true; continue; }
		if (ch === '\'') { inSingle = true; continue; }
		if (ch === '[') bracketDelta++;
		else if (ch === ']') bracketDelta--;
		else if (ch === '{') braceDelta++;
		else if (ch === '}') braceDelta--;
	}
	return { bracketDelta, braceDelta };
}

function unquoteTomlString(raw: string): string {
	const t = raw.trim();
	if (t.length >= 2 && ((t.startsWith('"') && t.endsWith('"')) || (t.startsWith('\'') && t.endsWith('\'')))) {
		return t.slice(1, -1);
	}
	return t;
}

function splitTopLevelCommas(text: string): string[] {
	const parts: string[] = [];
	let current = '';
	let inDouble = false;
	let inSingle = false;
	let bracketDepth = 0;
	let braceDepth = 0;
	for (let i = 0; i < text.length; i++) {
		const ch = text[i];
		if (inDouble) {
			current += ch;
			if (ch === '\\' && i + 1 < text.length) {
				current += text[++i];
				continue;
			}
			if (ch === '"') inDouble = false;
			continue;
		}
		if (inSingle) {
			current += ch;
			if (ch === '\'') inSingle = false;
			continue;
		}
		if (ch === '"') { inDouble = true; current += ch; continue; }
		if (ch === '\'') { inSingle = true; current += ch; continue; }
		if (ch === '[') { bracketDepth++; current += ch; continue; }
		if (ch === ']') { bracketDepth--; current += ch; continue; }
		if (ch === '{') { braceDepth++; current += ch; continue; }
		if (ch === '}') { braceDepth--; current += ch; continue; }
		if (ch === ',' && bracketDepth === 0 && braceDepth === 0) {
			if (current.trim()) parts.push(current.trim());
			current = '';
			continue;
		}
		current += ch;
	}
	if (current.trim()) parts.push(current.trim());
	return parts;
}

function parseTomlStringArray(rawValue: string): string[] {
	const t = rawValue.trim();
	if (!t.startsWith('[') || !t.endsWith(']')) return [];
	const inner = t.slice(1, -1).trim();
	if (!inner) return [];
	return splitTopLevelCommas(inner)
		.map(item => unquoteTomlString(item))
		.filter(Boolean);
}

function parseInlineTable(rawValue: string): Record<string, string> {
	const out: Record<string, string> = {};
	const t = rawValue.trim();
	if (!t.startsWith('{') || !t.endsWith('}')) return out;
	const inner = t.slice(1, -1).trim();
	if (!inner) return out;
	for (const entry of splitTopLevelCommas(inner)) {
		const eqIdx = entry.indexOf('=');
		if (eqIdx <= 0) continue;
		const k = unquoteTomlString(entry.slice(0, eqIdx).trim());
		const v = entry.slice(eqIdx + 1).trim();
		out[k] = v;
	}
	return out;
}

function parseDepFromValue(name: string, kind: CargoDependency['kind'], rawValue: string): CargoDependency {
	const t = rawValue.trim();
	if (t.startsWith('{') && t.endsWith('}')) {
		const table = parseInlineTable(t);
		return {
			name,
			kind,
			version: table.version ? unquoteTomlString(table.version) : null,
			path: table.path ? unquoteTomlString(table.path) : null,
			git: table.git ? unquoteTomlString(table.git) : null,
			features: table.features ? parseTomlStringArray(table.features) : [],
			optional: table.optional === 'true',
			workspace: table.workspace === 'true',
			defaultFeatures: table['default-features'] !== undefined
				? table['default-features'] === 'true'
				: null,
		};
	}
	return {
		name,
		kind,
		version: unquoteTomlString(t),
		path: null,
		git: null,
		features: [],
		optional: false,
		workspace: false,
		defaultFeatures: null,
	};
}

function findOrCreateDep(list: CargoDependency[], name: string, kind: CargoDependency['kind']): CargoDependency {
	let existing = list.find(d => d.name === name);
	if (!existing) {
		existing = {
			name,
			kind,
			version: null,
			path: null,
			git: null,
			features: [],
			optional: false,
			workspace: false,
			defaultFeatures: null,
		};
		list.push(existing);
	}
	return existing;
}

function applyDepProperty(dep: CargoDependency, prop: string, rawVal: string): void {
	if (prop === 'version') dep.version = unquoteTomlString(rawVal);
	else if (prop === 'path') dep.path = unquoteTomlString(rawVal);
	else if (prop === 'git') dep.git = unquoteTomlString(rawVal);
	else if (prop === 'features') dep.features = parseTomlStringArray(rawVal);
	else if (prop === 'optional') dep.optional = rawVal.trim() === 'true';
	else if (prop === 'workspace') dep.workspace = rawVal.trim() === 'true';
	else if (prop === 'default-features') dep.defaultFeatures = rawVal.trim() === 'true';
}

export function parseCargoToml(content: string, filePath: string | null = null): ParsedCargoToml {
	const result: ParsedCargoToml = {
		filePath,
		dir: filePath ? dirname(filePath) : null,
		package: null,
		workspace: null,
		dependencies: [],
		devDependencies: [],
		buildDependencies: [],
		workspaceDependencies: [],
		features: {},
		bins: [],
		hasLib: false,
	};

	const rawLines = content.replace(/\r\n/g, '\n').split('\n');
	// Merge multi-line arrays / inline tables into logical statements
	const logicalLines: string[] = [];
	let pending = '';
	let openBrackets = 0;
	let openBraces = 0;

	for (const rawLine of rawLines) {
		const cleaned = stripTomlComment(rawLine).trim();
		if (!cleaned) continue;

		if (pending) {
			pending += ' ' + cleaned;
			const delta = countDelimitersOutsideStrings(cleaned);
			openBrackets += delta.bracketDelta;
			openBraces += delta.braceDelta;
			if (openBrackets <= 0 && openBraces <= 0) {
				logicalLines.push(pending);
				pending = '';
				openBrackets = 0;
				openBraces = 0;
			}
			continue;
		}

		// Section headers [foo] or [[bin]] stand alone
		if (/^\[/.test(cleaned)) {
			logicalLines.push(cleaned);
			continue;
		}

		const delta = countDelimitersOutsideStrings(cleaned);
		if (delta.bracketDelta > 0 || delta.braceDelta > 0) {
			pending = cleaned;
			openBrackets = delta.bracketDelta;
			openBraces = delta.braceDelta;
		} else {
			logicalLines.push(cleaned);
		}
	}
	if (pending) {
		logicalLines.push(pending);
	}

	const ensurePackage = (): CargoPackageInfo => {
		if (!result.package) {
			result.package = {
				name: null,
				version: null,
				edition: null,
				rustVersion: null,
				license: null,
				description: null,
				defaultRun: null,
				versionWorkspace: false,
				editionWorkspace: false,
			};
		}
		return result.package;
	};

	const ensureWorkspace = (): CargoWorkspaceSection => {
		if (!result.workspace) {
			result.workspace = {
				members: [],
				exclude: [],
				resolver: null,
				packageEdition: null,
				packageVersion: null,
				packageRustVersion: null,
			};
		}
		return result.workspace;
	};

	let currentSection = '';
	let currentBin: CargoBinTarget | null = null;

	for (const line of logicalLines) {
		const arrayHeader = line.match(/^\[\[\s*(.+?)\s*\]\]$/);
		if (arrayHeader) {
			currentSection = arrayHeader[1].trim();
			if (currentSection === 'bin') {
				currentBin = { name: null, path: null };
				result.bins.push(currentBin);
			} else {
				currentBin = null;
			}
			continue;
		}

		const tableHeader = line.match(/^\[\s*(.+?)\s*\]$/);
		if (tableHeader) {
			currentSection = tableHeader[1].trim();
			currentBin = null;
			if (currentSection === 'package') ensurePackage();
			else if (currentSection === 'workspace' || currentSection === 'workspace.package') ensureWorkspace();
			else if (currentSection === 'lib') result.hasLib = true;
			continue;
		}

		const eqIdx = line.indexOf('=');
		if (eqIdx <= 0) continue;
		const key = line.slice(0, eqIdx).trim();
		const value = line.slice(eqIdx + 1).trim();

		if (currentSection === 'package') {
			const pkg = ensurePackage();
			if (key === 'name') pkg.name = unquoteTomlString(value);
			else if (key === 'version') {
				if (value.startsWith('{')) {
					const tbl = parseInlineTable(value);
					pkg.versionWorkspace = tbl.workspace === 'true';
				} else {
					pkg.version = unquoteTomlString(value);
				}
			} else if (key === 'version.workspace') {
				pkg.versionWorkspace = value === 'true';
			} else if (key === 'edition') {
				if (value.startsWith('{')) {
					const tbl = parseInlineTable(value);
					pkg.editionWorkspace = tbl.workspace === 'true';
				} else {
					pkg.edition = unquoteTomlString(value);
				}
			} else if (key === 'edition.workspace') {
				pkg.editionWorkspace = value === 'true';
			} else if (key === 'rust-version') pkg.rustVersion = unquoteTomlString(value);
			else if (key === 'license') pkg.license = unquoteTomlString(value);
			else if (key === 'description') pkg.description = unquoteTomlString(value);
			else if (key === 'default-run') pkg.defaultRun = unquoteTomlString(value);
		} else if (currentSection === 'workspace') {
			const ws = ensureWorkspace();
			if (key === 'members') ws.members = parseTomlStringArray(value);
			else if (key === 'exclude') ws.exclude = parseTomlStringArray(value);
			else if (key === 'resolver') ws.resolver = unquoteTomlString(value);
		} else if (currentSection === 'workspace.package') {
			const ws = ensureWorkspace();
			if (key === 'edition') ws.packageEdition = unquoteTomlString(value);
			else if (key === 'version') ws.packageVersion = unquoteTomlString(value);
			else if (key === 'rust-version') ws.packageRustVersion = unquoteTomlString(value);
		} else if (currentSection === 'dependencies' || /^target\..+\.dependencies$/.test(currentSection)) {
			const depName = unquoteTomlString(key);
			result.dependencies.push(parseDepFromValue(depName, 'normal', value));
		} else if (currentSection === 'dev-dependencies' || /^target\..+\.dev-dependencies$/.test(currentSection)) {
			const depName = unquoteTomlString(key);
			result.devDependencies.push(parseDepFromValue(depName, 'dev', value));
		} else if (currentSection === 'build-dependencies' || /^target\..+\.build-dependencies$/.test(currentSection)) {
			const depName = unquoteTomlString(key);
			result.buildDependencies.push(parseDepFromValue(depName, 'build', value));
		} else if (currentSection === 'workspace.dependencies') {
			const depName = unquoteTomlString(key);
			result.workspaceDependencies.push(parseDepFromValue(depName, 'workspace', value));
		} else if (currentSection.startsWith('dependencies.')) {
			const depName = unquoteTomlString(currentSection.slice('dependencies.'.length));
			const dep = findOrCreateDep(result.dependencies, depName, 'normal');
			applyDepProperty(dep, key, value);
		} else if (currentSection.startsWith('dev-dependencies.')) {
			const depName = unquoteTomlString(currentSection.slice('dev-dependencies.'.length));
			const dep = findOrCreateDep(result.devDependencies, depName, 'dev');
			applyDepProperty(dep, key, value);
		} else if (currentSection.startsWith('build-dependencies.')) {
			const depName = unquoteTomlString(currentSection.slice('build-dependencies.'.length));
			const dep = findOrCreateDep(result.buildDependencies, depName, 'build');
			applyDepProperty(dep, key, value);
		} else if (currentSection.startsWith('workspace.dependencies.')) {
			const depName = unquoteTomlString(currentSection.slice('workspace.dependencies.'.length));
			const dep = findOrCreateDep(result.workspaceDependencies, depName, 'workspace');
			applyDepProperty(dep, key, value);
		} else if (currentSection === 'features') {
			const featName = unquoteTomlString(key);
			result.features[featName] = parseTomlStringArray(value);
		} else if (currentSection === 'bin' && currentBin) {
			if (key === 'name') currentBin.name = unquoteTomlString(value);
			else if (key === 'path') currentBin.path = unquoteTomlString(value);
		}
	}

	return result;
}

const IGNORED_DIRS = new Set(['.git', 'target', 'node_modules', 'dist', 'build', '.idea', '.vscode']);

function walkForCargoTomls(root: string, maxDepth = 4): string[] {
	const found: string[] = [];
	function visit(dir: string, depth: number) {
		if (depth > maxDepth) return;
		let names: string[];
		try {
			names = readdirSync(dir).sort();
		} catch {
			return;
		}
		for (const name of names) {
			const full = join(dir, name);
			let st;
			try {
				st = statSync(full);
			} catch {
				continue;
			}
			if (st.isFile() && name === 'Cargo.toml') {
				found.push(full);
			} else if (st.isDirectory() && !IGNORED_DIRS.has(name) && !name.startsWith('.')) {
				visit(full, depth + 1);
			}
		}
	}
	visit(root, 0);
	return found;
}

export function discoverCargoWorkspace(roots: string[]): CargoWorkspaceSnapshot {
	const manifests: ParsedCargoToml[] = [];
	const seen = new Set<string>();

	for (const root of roots) {
		if (!existsSync(root)) continue;
		for (const filePath of walkForCargoTomls(root)) {
			if (seen.has(filePath)) continue;
			seen.add(filePath);
			try {
				manifests.push(parseCargoToml(readFileSync(filePath, 'utf8'), filePath));
			} catch {
				// Skip unreadable Cargo.toml.
			}
		}
	}

	manifests.sort((a, b) => {
		const aDepth = a.filePath ? a.filePath.split(/[\\/]/).length : 999;
		const bDepth = b.filePath ? b.filePath.split(/[\\/]/).length : 999;
		if (aDepth !== bDepth) return aDepth - bDepth;
		return (a.filePath ?? '').localeCompare(b.filePath ?? '');
	});

	const workspaceManifest = manifests.find(m => m.workspace !== null) ?? null;
	const primaryCrate = manifests.find(m => m.package !== null) ?? workspaceManifest ?? null;

	return {
		roots: [...roots],
		manifests,
		workspaceManifest,
		primaryCrate,
	};
}

export function findEnclosingCargoManifest(filePath: string, roots: string[] = []): ParsedCargoToml | null {
	let current = existsSync(filePath) && statSync(filePath).isDirectory() ? resolve(filePath) : dirname(resolve(filePath));
	const normalizedRoots = roots.map(r => resolve(r));

	while (true) {
		const candidate = join(current, 'Cargo.toml');
		if (existsSync(candidate)) {
			try {
				return parseCargoToml(readFileSync(candidate, 'utf8'), candidate);
			} catch {
				return null;
			}
		}
		const parent = dirname(current);
		if (parent === current) break;
		if (normalizedRoots.length > 0 && normalizedRoots.some(r => r === current)) {
			break;
		}
		current = parent;
	}
	return null;
}

export function formatCargoCrateSummary(snapshot: CargoWorkspaceSnapshot): string[] {
	const lines: string[] = [];
	for (const m of snapshot.manifests) {
		const rel = m.filePath && snapshot.roots[0]
			? (relative(snapshot.roots[0], m.filePath) || 'Cargo.toml')
			: (m.filePath ?? 'Cargo.toml');
		if (m.workspace) {
			lines.push(
				`[workspace] (${rel}) — members: ${m.workspace.members.length}` +
				(m.workspace.resolver ? `, resolver=${m.workspace.resolver}` : '') +
				(m.workspace.packageEdition ? `, workspace edition=${m.workspace.packageEdition}` : '')
			);
			if (m.workspace.members.length > 0) {
				lines.push(`  members: ${m.workspace.members.join(', ')}`);
			}
		}
		if (m.package) {
			const ed = m.package.edition ?? (m.package.editionWorkspace ? 'workspace' : '2021');
			const ver = m.package.version ?? (m.package.versionWorkspace ? 'workspace' : '0.0.0');
			const featCount = Object.keys(m.features).length;
			lines.push(
				`crate ${m.package.name ?? '(unnamed)'}@${ver} [${rel}] — edition ${ed} · deps: ${m.dependencies.length}, dev-deps: ${m.devDependencies.length}, features: ${featCount}`
			);
		}
	}
	if (lines.length === 0) {
		lines.push('No Cargo.toml manifests found in workspace.');
	}
	return lines;
}
