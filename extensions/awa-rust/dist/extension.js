'use strict';
// Built deterministically by AwA.Extensions tools/build-extensions.mjs
// Extension: awacode.rust@0.1.0

const __awaModules = Object.create(null);
const __awaCache = Object.create(null);
function __awaDefault(mod) { return mod && mod.__esModule && "default" in mod ? mod.default : mod; }
function __awaExportStar(from, to) {
  if (!from || typeof from !== "object") return;
  for (const k of Object.keys(from)) {
    if (k !== "default" && !Object.prototype.hasOwnProperty.call(to, k)) {
      Object.defineProperty(to, k, { enumerable: true, get: () => from[k] });
    }
  }
}
function __awaRequire(id) {
  if (Object.prototype.hasOwnProperty.call(__awaModules, id)) {
    if (Object.prototype.hasOwnProperty.call(__awaCache, id)) return __awaCache[id].exports;
    const mod = { exports: {} };
    Object.defineProperty(mod.exports, "__esModule", { value: true });
    __awaCache[id] = mod;
    __awaModules[id](mod, mod.exports, __awaRequire);
    return mod.exports;
  }
  return require(id);
}

__awaModules["src/cargo/cargoTomlParser.ts"] = function(module, exports, require) {
// Pure TypeScript parser for Rust Cargo.toml manifests and Cargo workspaces.
// Supports [package], [workspace] members/exclude/resolver, [workspace.package],
// [workspace.dependencies], [dependencies], [dev-dependencies], [build-dependencies],
// [features], [[bin]], and [lib].

const { existsSync, readdirSync, readFileSync, statSync } = __awaRequire("node:fs");
const { dirname, join, relative, resolve } = __awaRequire("node:path");

                                   
	                    
	                       
	                       
	                           
	                       
	                           
	                          
	                          
	                          
 

                                        
	                  
	                  
	                        
	                              
	                              
	                                  
 

                                  
	             
	                                               
	                       
	                    
	                   
	                   
	                  
	                   
	                                
 

                                 
	                    
	                    
 

                                  
	                        
	                   
	                                 
	                                        
	                                
	                                   
	                                     
	                                         
	                                   
	                       
	                
 

                                         
	                
	                             
	                                          
	                                     
 

function stripTomlComment(line        )         {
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

function countDelimitersOutsideStrings(text        )                                               {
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

function unquoteTomlString(raw        )         {
	const t = raw.trim();
	if (t.length >= 2 && ((t.startsWith('"') && t.endsWith('"')) || (t.startsWith('\'') && t.endsWith('\'')))) {
		return t.slice(1, -1);
	}
	return t;
}

function splitTopLevelCommas(text        )           {
	const parts           = [];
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

function parseTomlStringArray(rawValue        )           {
	const t = rawValue.trim();
	if (!t.startsWith('[') || !t.endsWith(']')) return [];
	const inner = t.slice(1, -1).trim();
	if (!inner) return [];
	return splitTopLevelCommas(inner)
		.map(item => unquoteTomlString(item))
		.filter(Boolean);
}

function parseInlineTable(rawValue        )                         {
	const out                         = {};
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

function parseDepFromValue(name        , kind                         , rawValue        )                  {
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

function findOrCreateDep(list                   , name        , kind                         )                  {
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

function applyDepProperty(dep                 , prop        , rawVal        )       {
	if (prop === 'version') dep.version = unquoteTomlString(rawVal);
	else if (prop === 'path') dep.path = unquoteTomlString(rawVal);
	else if (prop === 'git') dep.git = unquoteTomlString(rawVal);
	else if (prop === 'features') dep.features = parseTomlStringArray(rawVal);
	else if (prop === 'optional') dep.optional = rawVal.trim() === 'true';
	else if (prop === 'workspace') dep.workspace = rawVal.trim() === 'true';
	else if (prop === 'default-features') dep.defaultFeatures = rawVal.trim() === 'true';
}

function parseCargoToml(content        , filePath                = null)                  {
	const result                  = {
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
	const logicalLines           = [];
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

	const ensurePackage = ()                   => {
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

	const ensureWorkspace = ()                        => {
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
	let currentBin                        = null;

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

function walkForCargoTomls(root        , maxDepth = 4)           {
	const found           = [];
	function visit(dir        , depth        ) {
		if (depth > maxDepth) return;
		let names          ;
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

function discoverCargoWorkspace(roots          )                         {
	const manifests                    = [];
	const seen = new Set        ();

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

function findEnclosingCargoManifest(filePath        , roots           = [])                         {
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

function formatCargoCrateSummary(snapshot                        )           {
	const lines           = [];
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

Object.defineProperty(exports, "parseCargoToml", { enumerable: true, get: () => parseCargoToml });
Object.defineProperty(exports, "discoverCargoWorkspace", { enumerable: true, get: () => discoverCargoWorkspace });
Object.defineProperty(exports, "findEnclosingCargoManifest", { enumerable: true, get: () => findEnclosingCargoManifest });
Object.defineProperty(exports, "formatCargoCrateSummary", { enumerable: true, get: () => formatCargoCrateSummary });

};

__awaModules["src/extension.ts"] = function(module, exports, require) {
// AwA Rust (`awacode.rust`) v0.1.0 entry point.
// 100% open-source MIT, zero external runtime dependencies.
// Compatible with both AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code.

const { spawnSync } = __awaRequire("node:child_process");
const { existsSync, mkdirSync, readFileSync, writeFileSync } = __awaRequire("node:fs");
const { dirname, join, resolve } = __awaRequire("node:path");
const vscodeModule = __awaRequire("vscode");
const { discoverCargoWorkspace, findEnclosingCargoManifest, formatCargoCrateSummary, parseCargoToml } = __awaRequire("src/cargo/cargoTomlParser.ts");
const { CONFIG_SECTION, createHostRuntime } = __awaRequire("src/host/vscodeSafe.ts");
             
	                   
	                           
	                 
	              
	          
                               
const { discoverRustTests, discoverRustTypeDecls, findMacroInvocationAtLine, findRustTestAtLine, findRustTypeDeclAtLine, insertOrMergeDeriveTraits } = __awaRequire("src/rust/rustAstLite.ts");
const { buildRustDoctorReport, detectRustTooling } = __awaRequire("src/rust/rustDetector.ts");

let activeRuntime                     = null;

const REGISTERED_COMMANDS = [
	'awacode.rust.check',
	'awacode.rust.build',
	'awacode.rust.testAll',
	'awacode.rust.testAtCursor',
	'awacode.rust.clippy',
	'awacode.rust.fmt',
	'awacode.rust.run',
	'awacode.rust.inspectCrate',
	'awacode.rust.deriveCommon',
	'awacode.rust.expandMacroHint',
	'awacode.rust.generateLaunchJson',
	'awacode.rust.doctor',
]         ;

                                             
	            
	                
	                 
	               
	               
	            
	                
 

                                        
	                      
	                  
	                   
	                                               
 

class RustStatusBarManager {
	                 runtime             ;
	                 crateItem                           ;
	                 doctorItem                           ;
	        crateText = 'Rust';
	        doctorText = 'Rust Doctor';
	        health                                         = 'unknown';

	constructor(runtime             ) {
		this.runtime = runtime;
		const left = runtime.vscode.StatusBarAlignment?.Left ?? 1;

		this.crateItem = runtime.safeCreateStatusBarItem(left, 98);
		if (this.crateItem) {
			this.crateItem.command = 'awacode.rust.inspectCrate';
			this.crateItem.tooltip = '查看 Cargo.toml Crate 与工作区信息 (Inspect Crate)';
		}

		this.doctorItem = runtime.safeCreateStatusBarItem(left, 97);
		if (this.doctorItem) {
			this.doctorItem.command = 'awacode.rust.doctor';
			this.doctorItem.tooltip = '运行 Rust Doctor 工具链诊断 (Run Rust Doctor)';
		}

		this.render();
	}

	       updateFromWorkspace(snapshot                               )       {
		const pkg = snapshot?.primaryCrate?.package;
		const wsEdition = snapshot?.workspaceManifest?.workspace?.packageEdition;
		if (pkg?.name) {
			const ed = pkg.edition ?? wsEdition;
			this.crateText = ed ? `Rust ${ed} (${pkg.name})` : `Rust (${pkg.name})`;
		} else if (snapshot?.workspaceManifest?.workspace) {
			const count = snapshot.workspaceManifest.workspace.members.length;
			this.crateText = `Rust Workspace (${count})`;
		} else {
			this.crateText = 'Rust';
		}
		this.render();
	}

	       updateFromDoctor(report                  )       {
		this.health = report.health;
		if (report.health === 'healthy') {
			this.doctorText = 'Rust Doctor ✓';
		} else if (report.health === 'degraded') {
			this.doctorText = `Rust Doctor ⚠ ${report.recommendations.length}`;
		} else {
			this.doctorText = 'Rust Doctor ⊗';
		}
		this.render();
	}

	        render()       {
		try {
			if (this.crateItem) {
				this.crateItem.text = this.crateText;
				this.crateItem.show();
			}
			if (this.doctorItem) {
				this.doctorItem.text = this.doctorText;
				if (this.health === 'missing-rustc') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.errorBackground');
				} else if (this.health === 'degraded') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.warningBackground');
				} else {
					this.doctorItem.backgroundColor = undefined;
				}
				this.doctorItem.show();
			}
		} catch {
			// Guard optional status bar transport failures.
		}
	}

	       getSnapshot()                        {
		return {
			attachedCount: [this.crateItem, this.doctorItem].filter(Boolean).length,
			crateText: this.crateText,
			doctorText: this.doctorText,
			health: this.health,
		};
	}

	       dispose()       {
		for (const item of [this.crateItem, this.doctorItem]) {
			try {
				item?.dispose();
			} catch {
				// Ignore.
			}
		}
	}
}

function buildRustLaunchConfigurations(workspace                               )                       {
	const pkgName = workspace?.primaryCrate?.package?.name ?? '${workspaceFolderBasename}';
	const binName = workspace?.primaryCrate?.bins[0]?.name ?? workspace?.primaryCrate?.package?.defaultRun ?? pkgName;
	return [
		{
			name: `Rust: Debug ${binName} (LLDB)`,
			type: 'awa-lldb',
			request: 'launch',
			cargo: {
				args: ['build', `--bin=${binName}`, `--package=${pkgName}`],
				filter: { name: binName, kind: 'bin' },
			},
			args: [],
			cwd: '${workspaceFolder}',
			sourceLanguages: ['rust'],
		},
		{
			name: `Rust: Debug Unit Tests in ${pkgName} (LLDB)`,
			type: 'awa-lldb',
			request: 'launch',
			cargo: {
				args: ['test', '--no-run', '--lib', `--package=${pkgName}`],
				filter: { name: pkgName, kind: 'lib' },
			},
			args: [],
			cwd: '${workspaceFolder}',
			sourceLanguages: ['rust'],
		},
	];
}

function runRustSubprocess(
	executable        ,
	args          ,
	cwd        ,
	options                                         
)                             {
	const proc = spawnSync(executable, args, {
		cwd,
		encoding: 'utf8',
		input: options?.input,
		timeout: options?.timeoutMs ?? 90_000,
		stdio: [options?.input !== undefined ? 'pipe' : 'ignore', 'pipe', 'pipe'],
	});
	const exitCode = typeof proc.status === 'number' ? proc.status : 1;
	const ok = !proc.error && exitCode === 0;
	return {
		ok,
		command: [executable, ...args].join(' '),
		exitCode,
		stdout: typeof proc.stdout === 'string' ? proc.stdout : '',
		stderr: typeof proc.stderr === 'string' ? proc.stderr : (proc.error ? proc.error.message : ''),
		cwd,
	};
}

function resolveCargoBinary(settings                       )                {
	return detectRustTooling(settings).cargo.path;
}

function resolveCargoDirectory(runtime             , preferredPath         )                {
	const roots = runtime.getWorkspaceRoots();
	if (preferredPath) {
		const abs = resolve(preferredPath);
		const manifest = findEnclosingCargoManifest(abs, roots);
		if (manifest?.dir) return manifest.dir;
		return existsSync(abs) ? abs : dirname(abs);
	}
	const activeDoc = runtime.vscode.window?.activeTextEditor?.document;
	if (activeDoc?.fileName) {
		const manifest = findEnclosingCargoManifest(activeDoc.fileName, roots);
		if (manifest?.dir) return manifest.dir;
	}
	const snap = discoverCargoWorkspace(roots);
	if (snap.workspaceManifest?.dir) return snap.workspaceManifest.dir;
	if (snap.primaryCrate?.dir) return snap.primaryCrate.dir;
	return roots[0] ?? null;
}

function activate(context                  ) {
	const vscode = vscodeModule                        ;
	const runtime = createHostRuntime(vscode, context);
	activeRuntime = runtime;

	const statusBar = new RustStatusBarManager(runtime);
	context.subscriptions.push({ dispose: () => statusBar.dispose() });

	let cachedWorkspace = discoverCargoWorkspace(runtime.getWorkspaceRoots());
	statusBar.updateFromWorkspace(cachedWorkspace);

	const debugProvider                             = {
		provideDebugConfigurations() {
			return buildRustLaunchConfigurations(cachedWorkspace);
		},
		resolveDebugConfiguration(_folder, config) {
			const next                     = {
				...config,
				type: config.type || 'awa-lldb',
				name: config.name || 'Rust: Debug Binary (LLDB)',
				request: config.request || 'launch',
			};
			if (!next.sourceLanguages) {
				next.sourceLanguages = ['rust'];
			}
			if (next.request === 'launch' && !next.program && !next.cargo) {
				const pkgName = cachedWorkspace.primaryCrate?.package?.name ?? '${workspaceFolderBasename}';
				next.cargo = {
					args: ['build', `--bin=${pkgName}`, `--package=${pkgName}`],
					filter: { name: pkgName, kind: 'bin' },
				};
			}
			if (next.request === 'launch' && !next.cwd) {
				next.cwd = '${workspaceFolder}';
			}
			return next;
		},
	};
	runtime.safeRegisterDebugConfigurationProvider('awa-lldb', debugProvider);

	const register = (id        , cb                                 ) => {
		context.subscriptions.push(vscode.commands.registerCommand(id, cb));
	};

	const executeCargo = async (
		subcommand        ,
		extraArgs          ,
		targetDir         
	)                                      => {
		const settings = runtime.getSettings();
		const cargoBin = resolveCargoBinary(settings);
		const cwd = resolveCargoDirectory(runtime, targetDir);
		const args = [subcommand, ...extraArgs];
		if (!cargoBin) {
			await runtime.notify('error', '`cargo` binary not found. Install Rust via rustup or run Rust Doctor.');
			return { ok: false, command: `cargo ${args.join(' ')}`, exitCode: 1, stdout: '', stderr: 'cargo not found', cwd: cwd ?? '', reason: 'missing-cargo' };
		}
		if (!cwd) {
			await runtime.notify('warning', `No Cargo.toml workspace directory available for \`cargo ${subcommand}\`.`);
			return { ok: false, command: `cargo ${args.join(' ')}`, exitCode: 1, stdout: '', stderr: 'no workspace', cwd: '', reason: 'no-workspace' };
		}
		runtime.log(`Running: ${cargoBin} ${args.join(' ')} (cwd=${cwd})`);
		const res = runRustSubprocess(cargoBin, args, cwd);
		if (res.stdout) runtime.log(res.stdout.trimEnd());
		if (res.stderr) runtime.log(res.stderr.trimEnd());
		return res;
	};

	// 1. awacode.rust.check
	register('awacode.rust.check', async (targetDir          )                                      => {
		const settings = runtime.getSettings();
		const extra = settings.allFeatures ? ['--all-features'] : [];
		const res = await executeCargo('check', extra, typeof targetDir === 'string' ? targetDir : undefined);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'cargo check succeeded.' : `cargo check failed (exit ${res.exitCode}).`);
		return res;
	});

	// 2. awacode.rust.build
	register('awacode.rust.build', async (targetDir          , releaseFlag          )                                      => {
		const settings = runtime.getSettings();
		const extra           = [];
		if (settings.allFeatures) extra.push('--all-features');
		if (releaseFlag === true || (releaseFlag === undefined && settings.buildRelease)) {
			extra.push('--release');
		}
		const res = await executeCargo('build', extra, typeof targetDir === 'string' ? targetDir : undefined);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'cargo build succeeded.' : `cargo build failed (exit ${res.exitCode}).`);
		return res;
	});

	// 3. awacode.rust.testAll
	register('awacode.rust.testAll', async (targetDir          )                                      => {
		const settings = runtime.getSettings();
		const extra           = [];
		if (settings.allFeatures) extra.push('--all-features');
		extra.push(...settings.testExtraArgs);
		const res = await executeCargo('test', extra, typeof targetDir === 'string' ? targetDir : undefined);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'cargo test passed.' : `cargo test failed (exit ${res.exitCode}).`);
		return res;
	});

	// 4. awacode.rust.testAtCursor
	register('awacode.rust.testAtCursor', async (targetUri          , explicitLine          ) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'Open a Rust file containing a `#[test]` function to run test at cursor.');
			return { ok: false, reason: 'no-document' };
		}
		const cursorLine = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const found = findRustTestAtLine(active.document.getText(), cursorLine);
		if (!found) {
			await runtime.notify('warning', `No Rust #[test] / #[tokio::test] function found enclosing line ${cursorLine + 1}.`);
			return { ok: false, reason: 'no-test-at-cursor', line: cursorLine };
		}

		const cwd = resolveCargoDirectory(runtime, active.document.fileName);
		const extra = [found.fullPath, '--', '--exact', '--nocapture'];
		const res = await executeCargo('test', extra, cwd ?? undefined);
		await runtime.notify(
			res.ok ? 'info' : 'error',
			res.ok ? `Rust test ${found.fullPath} passed.` : `Rust test ${found.fullPath} failed (exit ${res.exitCode}).`
		);
		return {
			...res,
			testName: found.name,
			fullPath: found.fullPath,
			isAsync: found.isAsync,
			attribute: found.attribute,
		};
	});

	// 5. awacode.rust.clippy
	register('awacode.rust.clippy', async (targetDir          )                                      => {
		const settings = runtime.getSettings();
		const extra = [...settings.clippyExtraArgs];
		if (settings.allFeatures && !extra.includes('--all-features')) {
			extra.push('--all-features');
		}
		const res = await executeCargo('clippy', extra, typeof targetDir === 'string' ? targetDir : undefined);
		await runtime.notify(res.ok ? 'info' : 'warning', res.ok ? 'cargo clippy passed cleanly.' : `cargo clippy reported issues (exit ${res.exitCode}).`);
		return res;
	});

	// 6. awacode.rust.fmt
	register('awacode.rust.fmt', async (targetUri          ) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		const settings = runtime.getSettings();
		const tooling = detectRustTooling(settings);

		if (active && (active.document.languageId === 'rust' || active.document.fileName.endsWith('.rs'))) {
			if (!tooling.rustfmt.path) {
				await runtime.notify('error', '`rustfmt` not found. Install via `rustup component add rustfmt`.');
				return { ok: false, reason: 'missing-rustfmt' };
			}
			const manifest = active.document.fileName
				? findEnclosingCargoManifest(active.document.fileName, runtime.getWorkspaceRoots())
				: null;
			const edition = settings.rustfmtEdition !== 'auto'
				? settings.rustfmtEdition
				: (manifest?.package?.edition ?? cachedWorkspace.workspaceManifest?.workspace?.packageEdition ?? '2021');
			const origText = active.document.getText();
			const cwd = dirname(active.document.fileName || runtime.getWorkspaceRoots()[0] || process.cwd());
			const res = runRustSubprocess(tooling.rustfmt.path, ['--edition', edition], cwd, { input: origText });
			if (!res.ok) {
				await runtime.notify('error', `rustfmt failed: ${res.stderr.trim() || `exit ${res.exitCode}`}`);
				return { ok: false, exitCode: res.exitCode, stderr: res.stderr };
			}
			const formatted = res.stdout;
			const changed = formatted !== origText;
			if (changed) {
				await runtime.applyFullDocumentEdit(active.document, formatted);
			}
			await runtime.notify('info', changed ? `Formatted Rust file with rustfmt (edition ${edition}).` : 'Rust file is already rustfmt-clean.');
			return { ok: true, changed, edition, text: formatted };
		}

		// Fallback to workspace `cargo fmt`
		const res = await executeCargo('fmt', []);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'cargo fmt completed.' : `cargo fmt failed (exit ${res.exitCode}).`);
		return res;
	});

	// 7. awacode.rust.run
	register('awacode.rust.run', async (binOrDir          )                                      => {
		const extra           = [];
		let targetDir                    ;
		if (typeof binOrDir === 'string' && binOrDir.trim()) {
			if (existsSync(binOrDir)) {
				targetDir = binOrDir;
			} else {
				extra.push('--bin', binOrDir.trim());
			}
		}
		const res = await executeCargo('run', extra, targetDir);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'cargo run exited cleanly.' : `cargo run failed (exit ${res.exitCode}).`);
		return res;
	});

	// 8. awacode.rust.inspectCrate
	register('awacode.rust.inspectCrate', async (targetRoot          ) => {
		const roots = typeof targetRoot === 'string' && targetRoot.trim()
			? [resolve(targetRoot.trim())]
			: runtime.getWorkspaceRoots();
		const snapshot = discoverCargoWorkspace(roots);
		cachedWorkspace = snapshot;
		statusBar.updateFromWorkspace(snapshot);
		const summaryLines = formatCargoCrateSummary(snapshot);
		for (const line of summaryLines) {
			runtime.log(line);
		}
		const pkg = snapshot.primaryCrate?.package;
		await runtime.notify(
			'info',
			pkg?.name
				? `Cargo Crate: ${pkg.name}@${pkg.version ?? 'workspace'} (edition ${pkg.edition ?? '2021'}, ${snapshot.primaryCrate .dependencies.length} deps)`
				: (snapshot.workspaceManifest?.workspace
					? `Cargo Workspace (${snapshot.workspaceManifest.workspace.members.length} members)`
					: 'No Cargo.toml manifests found in workspace.')
		);
		return {
			ok: snapshot.manifests.length > 0,
			snapshot,
			summaryLines,
		};
	});

	// 9. awacode.rust.deriveCommon
	register('awacode.rust.deriveCommon', async (targetUri          , explicitLine          , explicitTraits          ) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'Open a Rust file and place cursor on a `struct` or `enum` to derive common traits.');
			return { ok: false, reason: 'no-document' };
		}
		const settings = runtime.getSettings();
		const cursorLine = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const traits = Array.isArray(explicitTraits)
			? explicitTraits.filter((t)              => typeof t === 'string' && t.trim().length > 0)
			: settings.deriveDefaultTraits;

		const result = insertOrMergeDeriveTraits(active.document.getText(), cursorLine, traits);
		if (!result.targetName) {
			await runtime.notify('warning', `No Rust struct or enum declaration found at line ${cursorLine + 1}.`);
			return { ok: false, reason: 'no-type-at-cursor', ...result };
		}
		if (result.changed) {
			await runtime.applyFullDocumentEdit(active.document, result.text);
			await runtime.notify(
				'info',
				`${result.merged ? 'Merged' : 'Inserted'} #[derive(${result.finalTraits.join(', ')})] on ${result.targetKind} ${result.targetName}.`
			);
		} else {
			await runtime.notify('info', `${result.targetKind} ${result.targetName} already derives ${traits.join(', ')}.`);
		}
		return { ok: true, ...result };
	});

	// 10. awacode.rust.expandMacroHint
	register('awacode.rust.expandMacroHint', async (targetUri          , explicitLine          ) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'Open a Rust file to inspect macro expansion hints.');
			return { ok: false, reason: 'no-document' };
		}
		const cursorLine = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const hint = findMacroInvocationAtLine(active.document.getText(), cursorLine);
		runtime.log(hint.summary);
		for (const d of hint.details) {
			runtime.log(`  ${d}`);
		}
		await runtime.notify('info', `${hint.summary} — run \`${hint.cargoExpandCommand}\``);
		return { ok: true, ...hint };
	});

	// 11. awacode.rust.generateLaunchJson
	register('awacode.rust.generateLaunchJson', async (targetRoot          ) => {
		const root = typeof targetRoot === 'string' && targetRoot.trim()
			? resolve(targetRoot.trim())
			: (runtime.getWorkspaceRoots()[0] ?? null);
		if (!root) {
			await runtime.notify('warning', 'Open a workspace folder to generate `.vscode/launch.json`.');
			return { ok: false, reason: 'no-workspace' };
		}
		const snap = discoverCargoWorkspace([root]);
		const newConfigs = buildRustLaunchConfigurations(snap);
		const vscodeDir = join(root, '.vscode');
		const launchPath = join(vscodeDir, 'launch.json');
		mkdirSync(vscodeDir, { recursive: true });

		let existing                                                              = { version: '0.2.0', configurations: [] };
		let merged = false;
		if (existsSync(launchPath)) {
			try {
				const parsed = JSON.parse(readFileSync(launchPath, 'utf8'));
				if (parsed && typeof parsed === 'object') {
					existing = parsed;
					if (!Array.isArray(existing.configurations)) existing.configurations = [];
					merged = true;
				}
			} catch {
				existing = { version: '0.2.0', configurations: [] };
			}
		}

		const existingNames = new Set((existing.configurations ?? []).map(c => c.name));
		const added                       = [];
		for (const cfg of newConfigs) {
			if (!existingNames.has(cfg.name)) {
				existing.configurations .push(cfg);
				added.push(cfg);
			}
		}
		existing.version = existing.version || '0.2.0';
		writeFileSync(launchPath, JSON.stringify(existing, null, 2) + '\n', 'utf8');
		await runtime.openAndShowFile(launchPath);
		await runtime.notify('info', `Generated Rust LLDB launch.json (${added.length} configuration(s) added).`);
		return {
			ok: true,
			filePath: launchPath,
			merged,
			addedCount: added.length,
			configurations: existing.configurations,
		};
	});

	// 12. awacode.rust.doctor
	register('awacode.rust.doctor', async ()                            => {
		const settings = runtime.getSettings();
		cachedWorkspace = discoverCargoWorkspace(runtime.getWorkspaceRoots());
		const tooling = detectRustTooling(settings);
		const report = buildRustDoctorReport(tooling, cachedWorkspace);
		statusBar.updateFromWorkspace(cachedWorkspace);
		statusBar.updateFromDoctor(report);
		for (const line of report.summaryLines) {
			runtime.log(line);
		}
		await runtime.notify(
			report.health === 'missing-rustc' ? 'error' : (report.health === 'degraded' ? 'warning' : 'info'),
			`Rust Doctor: ${report.health} (rustc=${tooling.rustc.version ?? 'missing'}, cargo=${tooling.cargo.available ? 'ok' : 'missing'}, rust-analyzer=${tooling.rustAnalyzer.available ? 'ok' : 'missing'})`
		);
		return report;
	});

	try {
		if (typeof vscode.workspace?.onDidChangeConfiguration === 'function') {
			context.subscriptions.push(
				vscode.workspace.onDidChangeConfiguration(evt => {
					if (evt.affectsConfiguration(CONFIG_SECTION)) {
						cachedWorkspace = discoverCargoWorkspace(runtime.getWorkspaceRoots());
						statusBar.updateFromWorkspace(cachedWorkspace);
					}
				})
			);
		}
	} catch {
		// Guard optional configuration listener differences.
	}

	runtime.log(
		`Activated awacode.rust v0.1.0 (${REGISTERED_COMMANDS.length} commands, ${cachedWorkspace.manifests.length} Cargo.toml manifest(s), capabilities=${JSON.stringify(runtime.capabilities)}).`
	);

	context.subscriptions.push({
		dispose: () => runtime.dispose(),
	});

	return {
		id: 'awacode.rust',
		version: '0.1.0',
		commands: [...REGISTERED_COMMANDS],
		capabilities: { ...runtime.capabilities },
		statusBar,
		getWorkspaceSnapshot: () => cachedWorkspace,
		getSettings: () => runtime.getSettings(),
		getLogs: () => [...runtime.logs],
		cargo: {
			parseCargoToml,
			discoverCargoWorkspace,
			findEnclosingCargoManifest,
			formatCargoCrateSummary,
		},
		ast: {
			discoverRustTests,
			findRustTestAtLine,
			discoverRustTypeDecls,
			findRustTypeDeclAtLine,
			insertOrMergeDeriveTraits,
			findMacroInvocationAtLine,
		},
		debug: {
			buildRustLaunchConfigurations,
		},
		tooling: {
			detectRustTooling: () => detectRustTooling(runtime.getSettings()),
			buildRustDoctorReport,
			runDoctor: () => {
				const settings = runtime.getSettings();
				cachedWorkspace = discoverCargoWorkspace(runtime.getWorkspaceRoots());
				const report = buildRustDoctorReport(detectRustTooling(settings), cachedWorkspace);
				statusBar.updateFromWorkspace(cachedWorkspace);
				statusBar.updateFromDoctor(report);
				return report;
			},
		},
	};
}

function deactivate()       {
	if (activeRuntime) {
		activeRuntime.dispose();
		activeRuntime = null;
	}
}

Object.defineProperty(exports, "REGISTERED_COMMANDS", { enumerable: true, get: () => REGISTERED_COMMANDS });
Object.defineProperty(exports, "buildRustLaunchConfigurations", { enumerable: true, get: () => buildRustLaunchConfigurations });
Object.defineProperty(exports, "activate", { enumerable: true, get: () => activate });
Object.defineProperty(exports, "deactivate", { enumerable: true, get: () => deactivate });

};

__awaModules["src/host/vscodeSafe.ts"] = function(module, exports, require) {
// Dual-host compatibility wrapper ensuring awacode.rust runs cleanly in BOTH
// AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code without ever throwing
// "Unsupported MainThread RPC" errors for optional UI/StatusBar/Debug/OutputChannel APIs.

             
	                   
	                           
	           
	                 
	              
	              
	             
	           
	           
	          
                          

const CONFIG_SECTION = 'awacode.rust';

                                        
	                  
	                  
	                         
	                                 
	                     
	             
		                   
		                        
		                       
		                                                          
	  
	                          
	                                         
	                        
	                      
	                              
 

                                   
	                       
	                   
	                       
 

                              
	                           
	                                   
	                        
	                                        
	                           
	                      
	                                                                            
	                                     
	                                                                                                                                                 
	                              
	                                                                                                            
	                                                                                 
	                                                                                                             
	                                                     
	                                                                                          
	                                                                                                                                                  
	                                                                 
	                
 

const MAX_LOG_ENTRIES = 600;
const STATE_CONFIG_PREFIX = 'awacode.rust.override.';

function createHostRuntime(vscode           , context                  )              {
	const logs           = [];
	const ownedDisposables               = [];
	const capabilities                   = {
		outputChannel: false,
		statusBar: false,
		debugProvider: false,
	};

	let outputChannel                           ;
	try {
		if (typeof vscode.window?.createOutputChannel === 'function') {
			outputChannel = vscode.window.createOutputChannel('AwA Rust');
			capabilities.outputChannel = true;
		}
	} catch {
		outputChannel = undefined;
	}

	function log(message        )       {
		const line = `[AwA Rust] ${message}`;
		logs.push(line);
		if (logs.length > MAX_LOG_ENTRIES) {
			logs.shift();
		}
		if (outputChannel) {
			try {
				outputChannel.appendLine(line);
			} catch {
				// Swallow optional UI transport failures cleanly.
			}
		}
	}

	function showOutput()          {
		if (!outputChannel) return false;
		try {
			outputChannel.show(true);
			return true;
		} catch {
			return false;
		}
	}

	async function notify(level                              , message        )                {
		log(`[${level.toUpperCase()}] ${message}`);
		try {
			if (level === 'error' && typeof vscode.window?.showErrorMessage === 'function') {
				await vscode.window.showErrorMessage(message);
			} else if (level === 'warning' && typeof vscode.window?.showWarningMessage === 'function') {
				await vscode.window.showWarningMessage(message);
			} else if (typeof vscode.window?.showInformationMessage === 'function') {
				await vscode.window.showInformationMessage(message);
			}
		} catch {
			// Minimal hosts may not implement MainThreadMessageService; log buffer retains output.
		}
	}

	function readConfigOrState   (key        , defaultValue   , scope                         = 'workspace')    {
		const stateStore = scope === 'global' ? context.globalState : context.workspaceState;
		const overrideVal = stateStore?.get   (`${STATE_CONFIG_PREFIX}${key}`);
		if (overrideVal !== undefined) {
			return overrideVal;
		}
		try {
			const cfg = vscode.workspace?.getConfiguration?.(CONFIG_SECTION);
			const val = cfg?.get   (key);
			if (val !== undefined) {
				return val;
			}
		} catch {
			// Fallback to default.
		}
		return defaultValue;
	}

	function getSettings()                        {
		const rawCheck = readConfigOrState        ('rustAnalyzer.check.command', 'clippy', 'workspace');
		const checkCommand = rawCheck === 'check' ? 'check' : 'clippy';

		const rawLifetime = readConfigOrState        ('rustAnalyzer.inlayHints.lifetimeElisionHints', 'skip_trivial', 'workspace');
		const lifetimeElisionHints = (rawLifetime === 'never' || rawLifetime === 'always') ? rawLifetime : 'skip_trivial';

		const rawEdition = readConfigOrState        ('rustfmt.edition', 'auto', 'workspace');
		const rustfmtEdition = (rawEdition === '2021' || rawEdition === '2024') ? rawEdition : 'auto';

		const rawClippy = readConfigOrState         ('clippy.extraArgs', ['--all-targets'], 'workspace');
		const clippyExtraArgs = Array.isArray(rawClippy)
			? rawClippy.filter((a)              => typeof a === 'string' && a.trim().length > 0)
			: ['--all-targets'];

		const rawTestArgs = readConfigOrState         ('test.extraArgs', ['--', '--nocapture'], 'workspace');
		const testExtraArgs = Array.isArray(rawTestArgs)
			? rawTestArgs.filter((a)              => typeof a === 'string' && a.trim().length > 0)
			: ['--', '--nocapture'];

		const rawTraits = readConfigOrState         ('derive.defaultTraits', ['Debug', 'Clone', 'PartialEq', 'Eq'], 'workspace');
		const deriveDefaultTraits = Array.isArray(rawTraits) && rawTraits.length > 0
			? rawTraits.filter((t)              => typeof t === 'string' && t.trim().length > 0)
			: ['Debug', 'Clone', 'PartialEq', 'Eq'];

		return {
			cargoPath: readConfigOrState        ('cargoPath', '', 'global'),
			rustcPath: readConfigOrState        ('rustcPath', '', 'global'),
			rustAnalyzerPath: readConfigOrState        ('rustAnalyzer.path', '', 'global'),
			checkCommand,
			allFeatures: Boolean(readConfigOrState         ('rustAnalyzer.cargo.allFeatures', false, 'workspace')),
			inlayHints: {
				typeHints: Boolean(readConfigOrState         ('rustAnalyzer.inlayHints.typeHints', true, 'workspace')),
				parameterHints: Boolean(readConfigOrState         ('rustAnalyzer.inlayHints.parameterHints', true, 'workspace')),
				chainingHints: Boolean(readConfigOrState         ('rustAnalyzer.inlayHints.chainingHints', true, 'workspace')),
				lifetimeElisionHints,
			},
			clippyExtraArgs,
			rustfmtEdition,
			testExtraArgs,
			buildRelease: Boolean(readConfigOrState         ('build.release', false, 'workspace')),
			deriveDefaultTraits,
		};
	}

	async function updateSetting(
		key        ,
		value         ,
		scope                         = 'workspace'
	)                                                                       {
		let persistedViaConfig = false;
		let persistedViaState = false;

		const stateStore = scope === 'global' ? context.globalState : context.workspaceState;
		try {
			await stateStore?.update(`${STATE_CONFIG_PREFIX}${key}`, value);
			persistedViaState = true;
		} catch {
			persistedViaState = false;
		}

		try {
			const cfg = vscode.workspace?.getConfiguration?.(CONFIG_SECTION);
			if (typeof cfg?.update === 'function') {
				const target = scope === 'global'
					? (vscode.ConfigurationTarget?.Global ?? 1)
					: (vscode.ConfigurationTarget?.Workspace ?? 2);
				await cfg.update(key, value, target);
				persistedViaConfig = true;
			}
		} catch {
			persistedViaConfig = false;
		}

		return { persistedViaConfig, persistedViaState };
	}

	function getWorkspaceRoots()           {
		const folders = vscode.workspace?.workspaceFolders ?? [];
		const roots           = [];
		for (const f of folders) {
			const fsPath = f?.uri?.fsPath || f?.uri?.path;
			if (fsPath && !roots.includes(fsPath)) {
				roots.push(fsPath);
			}
		}
		return roots;
	}

	async function getActiveDocument(targetUri         )                                                                       {
		if (targetUri) {
			const openDocs = vscode.workspace?.textDocuments ?? [];
			const found = openDocs.find(
				d => d.uri.toString() === targetUri || d.fileName === targetUri || d.uri.fsPath === targetUri
			);
			if (found) {
				const editor = vscode.window?.activeTextEditor?.document.uri.toString() === found.uri.toString()
					? vscode.window.activeTextEditor
					: undefined;
				return { document: found, editor };
			}
			try {
				const uri = targetUri.includes('://') ? vscode.Uri.parse(targetUri) : vscode.Uri.file(targetUri);
				const doc = await vscode.workspace.openTextDocument(uri);
				return { document: doc };
			} catch {
				return undefined;
			}
		}

		const activeEditor = vscode.window?.activeTextEditor;
		if (activeEditor?.document) {
			return { document: activeEditor.document, editor: activeEditor };
		}

		const firstRust = (vscode.workspace?.textDocuments ?? []).find(d => d.languageId === 'rust' || d.fileName.endsWith('.rs'));
		if (firstRust) {
			return { document: firstRust };
		}
		return undefined;
	}

	async function applyFullDocumentEdit(document              , newText        )                   {
		if (document.getText() === newText) {
			return true;
		}
		const lastLineIdx = Math.max(0, document.lineCount - 1);
		const lastLine = document.lineAt(lastLineIdx);
		const fullRange = new vscode.Range(new vscode.Position(0, 0), new vscode.Position(lastLineIdx, lastLine.text.length));
		const edit = new vscode.WorkspaceEdit();
		edit.replace(document.uri, fullRange, newText);
		return await vscode.workspace.applyEdit(edit);
	}

	async function openAndShowFile(filePath        , line         )                                                             {
		try {
			const uri = vscode.Uri.file(filePath);
			const doc = await vscode.workspace.openTextDocument(uri);
			let shown = false;
			try {
				const showOptions                          = {};
				if (typeof line === 'number' && line >= 1) {
					const zeroLine = Math.max(0, line - 1);
					const pos = new vscode.Position(zeroLine, 0);
					showOptions.selection = new vscode.Range(pos, pos);
				}
				await vscode.window.showTextDocument(doc, showOptions);
				shown = true;
			} catch {
				shown = false;
			}
			return { opened: true, shown, uri: uri.toString() };
		} catch {
			return { opened: false, shown: false };
		}
	}

	function createThemeColor(id        )                         {
		try {
			if (typeof vscode.ThemeColor === 'function') {
				return new vscode.ThemeColor(id);
			}
		} catch {
			// Fallback.
		}
		return { id };
	}

	function safeCreateStatusBarItem(alignment         , priority         )                            {
		try {
			if (typeof vscode.window?.createStatusBarItem === 'function') {
				const item = vscode.window.createStatusBarItem(alignment ?? (vscode.StatusBarAlignment?.Left ?? 1), priority);
				capabilities.statusBar = true;
				ownedDisposables.push(item);
				return item;
			}
		} catch {
			// Gracefully skip on minimal hosts.
		}
		return undefined;
	}

	function safeRegisterDebugConfigurationProvider(
		debugType        ,
		provider                            
	)                                                   {
		try {
			if (typeof vscode.debug?.registerDebugConfigurationProvider === 'function') {
				const disp = vscode.debug.registerDebugConfigurationProvider(debugType, provider);
				capabilities.debugProvider = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not support debug provider registration yet.
		}
		return { registered: false };
	}

	async function safeStartDebugging(config                    )                   {
		try {
			if (typeof vscode.debug?.startDebugging === 'function') {
				const folder = vscode.workspace.workspaceFolders?.[0];
				return Boolean(await vscode.debug.startDebugging(folder, config));
			}
		} catch {
			// Host does not support MainThreadDebugService.$startDebugging.
		}
		return false;
	}

	function dispose()       {
		for (const d of ownedDisposables) {
			try {
				d.dispose();
			} catch {
				// Ignore cleanup errors.
			}
		}
		ownedDisposables.length = 0;
		try {
			outputChannel?.dispose();
		} catch {
			// Ignore.
		}
	}

	return {
		vscode,
		context,
		logs,
		capabilities,
		log,
		showOutput,
		notify,
		getSettings,
		updateSetting,
		getWorkspaceRoots,
		getActiveDocument,
		applyFullDocumentEdit,
		openAndShowFile,
		createThemeColor,
		safeCreateStatusBarItem,
		safeRegisterDebugConfigurationProvider,
		safeStartDebugging,
		dispose,
	};
}

Object.defineProperty(exports, "CONFIG_SECTION", { enumerable: true, get: () => CONFIG_SECTION });
Object.defineProperty(exports, "createHostRuntime", { enumerable: true, get: () => createHostRuntime });

};

__awaModules["src/rust/rustAstLite.ts"] = function(module, exports, require) {
// Pure TypeScript Rust AST-lite analyzer & refactoring engine:
// - Enclosing #[test] / #[tokio::test] / nested mod test discovery for testAtCursor
// - Struct/enum declaration lookup & #[derive(...)] insertion / deduplicating merge
// - Macro & procedural derive invocation inspection for expandMacroHint

                               
	             
	                 
	                     
	                  
	                 
	                 
	                                 
	                                 
	                                 
 

                                   
	             
	                        
	                                                            
	                                                                     
	                                                     
	               
	             
		                  
		                
		            
		                 
	         
 

                                     
	                 
	             
	                          
	                                     
	                    
	                
	                      
	                      
 

                                
	               
	                                                                        
	                    
	                        
	                             
	                           
	                
	                  
 

                        
	                          
	                                                               
 

function scanRustLineBraces(line        , state              )                                    {
	let opens = 0;
	let closes = 0;
	let inDouble = false;
	const len = line.length;

	for (let i = 0; i < len; i++) {
		const ch = line[i];
		const next = line[i + 1];

		if (state.blockCommentDepth > 0) {
			if (ch === '/' && next === '*') {
				state.blockCommentDepth++;
				i++;
			} else if (ch === '*' && next === '/') {
				state.blockCommentDepth--;
				i++;
			}
			continue;
		}

		if (state.rawStringHashes !== null) {
			if (ch === '"') {
				let hashes = 0;
				while (i + 1 + hashes < len && line[i + 1 + hashes] === '#' && hashes < state.rawStringHashes) {
					hashes++;
				}
				if (hashes === state.rawStringHashes) {
					i += hashes;
					state.rawStringHashes = null;
				}
			}
			continue;
		}

		if (inDouble) {
			if (ch === '\\') {
				i++;
				continue;
			}
			if (ch === '"') {
				inDouble = false;
			}
			continue;
		}

		// Line comment
		if (ch === '/' && next === '/') {
			break;
		}
		// Nested block comment
		if (ch === '/' && next === '*') {
			state.blockCommentDepth++;
			i++;
			continue;
		}
		// Raw string: r"...", r#"..."#, br#"..."#, cr#"..."#
		if (ch === 'r' || ((ch === 'b' || ch === 'c') && next === 'r')) {
			const rIdx = ch === 'r' ? i : i + 1;
			const prev = i > 0 ? line[i - 1] : '';
			const boundaryOk = !prev || !/[A-Za-z0-9_]/.test(prev);
			if (boundaryOk) {
				let h = 0;
				while (rIdx + 1 + h < len && line[rIdx + 1 + h] === '#') h++;
				if (rIdx + 1 + h < len && line[rIdx + 1 + h] === '"') {
					state.rawStringHashes = h;
					i = rIdx + 1 + h;
					continue;
				}
			}
		}
		// Normal string
		if (ch === '"') {
			inDouble = true;
			continue;
		}
		// Char literal vs lifetime: `'a'` or `'\''` or `'\u{1234}'` (do NOT confuse with lifetime `'a`)
		if (ch === '\'') {
			if (next === '\\') {
				let j = i + 2;
				while (j < len && line[j] !== '\'') j++;
				if (j < len && line[j] === '\'') {
					i = j;
					continue;
				}
			} else if (i + 2 < len && line[i + 2] === '\'') {
				i = i + 2;
				continue;
			}
			// Otherwise it's a lifetime like `'a` or `'static` -> do nothing special
			continue;
		}

		if (ch === '{') opens++;
		else if (ch === '}') closes++;
	}

	return { opens, closes };
}

function findMatchingClosingBraceLine(lines          , startLine        )         {
	const state               = { blockCommentDepth: 0, rawStringHashes: null };
	let depth = 0;
	let sawOpen = false;
	for (let i = startLine; i < lines.length; i++) {
		const { opens, closes } = scanRustLineBraces(lines[i], state);
		if (opens > 0) sawOpen = true;
		depth += opens - closes;
		if (sawOpen && depth <= 0) {
			return i;
		}
	}
	return lines.length - 1;
}

function isTestAttribute(trimmed        )          {
	return /^#\[\s*(?:(?:[A-Za-z_]\w*::)*test|rstest(?:::[A-Za-z_]\w*)?|test_case)\s*(?:\(|\]|$)/.test(trimmed);
}

function discoverRustTests(source        )                 {
	const lines = source.replace(/\r\n/g, '\n').split('\n');
	const tests                 = [];

	// Track inline `mod name { ... }` scopes via brace depth stack
	const modStack                                                = [];
	const state               = { blockCommentDepth: 0, rawStringHashes: null };
	let braceDepth = 0;

	let pendingTestAttr                                                               = null;

	for (let i = 0; i < lines.length; i++) {
		const line = lines[i];
		const trimmed = line.trim();
		const depthBefore = braceDepth;

		// Detect inline `mod foo {`
		const modMatch = trimmed.match(/^(?:pub(?:\s*\([^)]*\))?\s+)?mod\s+([A-Za-z_][A-Za-z0-9_]*)\s*\{/);
		if (modMatch) {
			modStack.push({ name: modMatch[1], closeAtDepth: depthBefore });
			pendingTestAttr = null;
		}

		if (trimmed.startsWith('#[')) {
			if (isTestAttribute(trimmed)) {
				pendingTestAttr = {
					startLine: pendingTestAttr ? pendingTestAttr.startLine : i,
					attr: trimmed,
					ignored: pendingTestAttr?.ignored ?? false,
				};
			} else if (pendingTestAttr) {
				if (/^#\[\s*ignore\b/.test(trimmed)) {
					pendingTestAttr.ignored = true;
				}
			} else if (/^#\[\s*ignore\b/.test(trimmed)) {
				// Could appear before #[test]
				pendingTestAttr = { startLine: i, attr: '', ignored: true };
			}
		} else if (pendingTestAttr && (trimmed === '' || trimmed.startsWith('//'))) {
			// Allow doc comments or blank lines between attributes and fn
		} else if (pendingTestAttr) {
			const fnMatch = trimmed.match(/^(?:pub(?:\s*\([^)]*\))?\s+)?(async\s+)?(?:unsafe\s+)?fn\s+([A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^>]*>)?\s*\(/);
			if (fnMatch && pendingTestAttr.attr) {
				const isAsync = Boolean(fnMatch[1]);
				const name = fnMatch[2];
				const endLine = findMatchingClosingBraceLine(lines, i);
				const modulePath = modStack.map(m => m.name);
				const fullPath = modulePath.length > 0 ? `${modulePath.join('::')}::${name}` : name;
				tests.push({
					name,
					fullPath,
					modulePath,
					attribute: pendingTestAttr.attr,
					isAsync,
					ignored: pendingTestAttr.ignored,
					attrStartLine: pendingTestAttr.startLine,
					fnLine: i,
					endLine,
				});
			}
			pendingTestAttr = null;
		}

		const { opens, closes } = scanRustLineBraces(line, state);
		braceDepth = Math.max(0, braceDepth + opens - closes);

		while (modStack.length > 0 && braceDepth <= modStack[modStack.length - 1].closeAtDepth) {
			modStack.pop();
		}
	}

	return tests;
}

function findRustTestAtLine(source        , lineZeroBased        )                      {
	const tests = discoverRustTests(source);
	return tests.find(t => lineZeroBased >= t.attrStartLine && lineZeroBased <= t.endLine) ?? null;
}

function parseDeriveTraitList(rawAttr        )           {
	const openIdx = rawAttr.indexOf('(');
	const closeIdx = rawAttr.lastIndexOf(')');
	if (openIdx < 0 || closeIdx <= openIdx) return [];
	return rawAttr
		.slice(openIdx + 1, closeIdx)
		.split(',')
		.map(s => s.trim())
		.filter(Boolean);
}

function findTypeDeclEndLine(lines          , declLine        )         {
	// Tuple struct or unit struct ending with `;` before `{`
	for (let i = declLine; i < lines.length; i++) {
		const code = lines[i].replace(/\/\/.*$/, '');
		const braceIdx = code.indexOf('{');
		const semiIdx = code.indexOf(';');
		if (semiIdx >= 0 && (braceIdx < 0 || semiIdx < braceIdx)) {
			return i;
		}
		if (braceIdx >= 0) {
			return findMatchingClosingBraceLine(lines, declLine);
		}
	}
	return declLine;
}

function discoverRustTypeDecls(source        )                     {
	const lines = source.replace(/\r\n/g, '\n').split('\n');
	const decls                     = [];

	const declPattern = /^(\s*)(?:pub(?:\s*\([^)]*\))?\s+)?(struct|enum)\s+([A-Za-z_][A-Za-z0-9_]*)\b/;

	for (let i = 0; i < lines.length; i++) {
		const match = lines[i].match(declPattern);
		if (!match) continue;

		const indent = match[1];
		const kind = match[2]                     ;
		const name = match[3];
		const endLine = findTypeDeclEndLine(lines, i);

		// Walk upwards over contiguous attributes and doc comments
		let startLine = i;
		let deriveAttr                                 = null;
		let j = i - 1;
		while (j >= 0) {
			const t = lines[j].trim();
			if (t === '') {
				// Stop scanning attributes on blank line
				break;
			}
			if (t.startsWith('///') || t.startsWith('//')) {
				startLine = j;
				j--;
				continue;
			}
			if (t.startsWith('#[')) {
				startLine = j;
				if (/^#\[\s*derive\s*\(/.test(t) && !deriveAttr) {
					deriveAttr = {
						startLine: j,
						endLine: j,
						raw: t,
						traits: parseDeriveTraitList(t),
					};
				}
				j--;
				continue;
			}
			// Check for multi-line attribute ending with `)]` or `]`
			if (t.endsWith(']')) {
				let attrStart = j;
				while (attrStart >= 0 && !lines[attrStart].trim().startsWith('#[')) {
					attrStart--;
				}
				if (attrStart >= 0 && lines[attrStart].trim().startsWith('#[')) {
					const joined = lines.slice(attrStart, j + 1).map(l => l.trim()).join(' ');
					startLine = attrStart;
					if (/^#\[\s*derive\s*\(/.test(joined) && !deriveAttr) {
						deriveAttr = {
							startLine: attrStart,
							endLine: j,
							raw: joined,
							traits: parseDeriveTraitList(joined),
						};
					}
					j = attrStart - 1;
					continue;
				}
			}
			break;
		}

		decls.push({
			name,
			kind,
			declLine: i,
			startLine,
			endLine,
			indent,
			deriveAttr,
		});
	}

	return decls;
}

function findRustTypeDeclAtLine(source        , lineZeroBased        )                          {
	const decls = discoverRustTypeDecls(source);
	if (decls.length === 0) return null;

	const enclosing = decls.find(d => lineZeroBased >= d.startLine && lineZeroBased <= d.endLine);
	if (enclosing) return enclosing;

	return null;
}

function hasTraitAlready(existingTraits          , candidate        )          {
	const candShort = candidate.split('::').pop() ?? candidate;
	return existingTraits.some(t => t === candidate || (t.split('::').pop() ?? t) === candShort);
}

function insertOrMergeDeriveTraits(
	source        ,
	cursorLine        ,
	traits           = ['Debug', 'Clone', 'PartialEq', 'Eq']
)                     {
	const eol = source.includes('\r\n') ? '\r\n' : '\n';
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');

	const decl = findRustTypeDeclAtLine(normalized, cursorLine);
	if (!decl) {
		return {
			changed: false,
			text: source,
			targetName: null,
			targetKind: null,
			line: null,
			merged: false,
			addedTraits: [],
			finalTraits: [],
		};
	}

	const desired = traits.map(t => t.trim()).filter(Boolean);
	if (desired.length === 0) {
		return {
			changed: false,
			text: source,
			targetName: decl.name,
			targetKind: decl.kind,
			line: decl.declLine,
			merged: false,
			addedTraits: [],
			finalTraits: decl.deriveAttr?.traits ?? [],
		};
	}

	if (decl.deriveAttr) {
		const existing = [...decl.deriveAttr.traits];
		const added           = [];
		for (const tr of desired) {
			if (!hasTraitAlready(existing, tr)) {
				existing.push(tr);
				added.push(tr);
			}
		}
		if (added.length === 0) {
			return {
				changed: false,
				text: source,
				targetName: decl.name,
				targetKind: decl.kind,
				line: decl.deriveAttr.startLine,
				merged: true,
				addedTraits: [],
				finalTraits: existing,
			};
		}

		const indentMatch = lines[decl.deriveAttr.startLine].match(/^(\s*)/);
		const attrIndent = indentMatch ? indentMatch[1] : decl.indent;
		const newAttrLine = `${attrIndent}#[derive(${existing.join(', ')})]`;
		lines.splice(
			decl.deriveAttr.startLine,
			decl.deriveAttr.endLine - decl.deriveAttr.startLine + 1,
			newAttrLine
		);
		return {
			changed: true,
			text: lines.join(eol),
			targetName: decl.name,
			targetKind: decl.kind,
			line: decl.deriveAttr.startLine,
			merged: true,
			addedTraits: added,
			finalTraits: existing,
		};
	}

	// Insert right before first non-doc attribute (or directly before the struct/enum declaration)
	let insertAt = decl.declLine;
	for (let k = decl.startLine; k < decl.declLine; k++) {
		const t = lines[k].trim();
		if (t.startsWith('#[')) {
			insertAt = k;
			break;
		}
	}

	const newLine = `${decl.indent}#[derive(${desired.join(', ')})]`;
	lines.splice(insertAt, 0, newLine);

	return {
		changed: true,
		text: lines.join(eol),
		targetName: decl.name,
		targetKind: decl.kind,
		line: insertAt,
		merged: false,
		addedTraits: desired,
		finalTraits: desired,
	};
}

function findMacroInvocationAtLine(source        , lineZeroBased        )                {
	const lines = source.replace(/\r\n/g, '\n').split('\n');
	const line = lines[lineZeroBased] ?? '';
	const trimmed = line.trim();
	const enclosingType = findRustTypeDeclAtLine(source, lineZeroBased);

	// 1. macro_rules! definition
	const rulesMatch = trimmed.match(/\bmacro_rules!\s+([A-Za-z_][A-Za-z0-9_]*)/);
	if (rulesMatch) {
		const name = rulesMatch[1];
		return {
			found: true,
			kind: 'macro_rules',
			name,
			line: lineZeroBased,
			enclosingItem: name,
			cargoExpandCommand: 'cargo expand',
			summary: `Declarative macro definition \`macro_rules! ${name}\``,
			details: [
				`Macro: ${name}! (declarative macro_rules!)`,
				'Tip: Invoke `cargo expand` (install via `cargo install cargo-expand`) or rust-analyzer "Expand macro recursively" at a call site.',
			],
		};
	}

	// 2. #[derive(...)] attribute
	const deriveMatch = trimmed.match(/^#\[\s*derive\s*\(([^)]*)\)\s*\]/);
	if (deriveMatch) {
		const traits = parseDeriveTraitList(trimmed);
		const target = enclosingType?.name ?? null;
		const cmd = target ? `cargo expand ${target}` : 'cargo expand';
		return {
			found: true,
			kind: 'derive',
			name: traits.join(', ') || 'derive',
			line: lineZeroBased,
			enclosingItem: target,
			cargoExpandCommand: cmd,
			summary: `Derive macro #[derive(${traits.join(', ')})]` + (target ? ` on ${enclosingType .kind} ${target}` : ''),
			details: [
				`Traits: ${traits.join(', ')}`,
				`Target: ${target ?? 'following item'}`,
				`CLI expansion: ${cmd}`,
				'LSP action: rust-analyzer `rust-analyzer/expandMacro`',
			],
		};
	}

	// 3. Attribute proc-macro like #[tokio::main], #[async_trait], #[serde(...)]
	const attrMatch = trimmed.match(/^#\[\s*([A-Za-z_][A-Za-z0-9_:]*)(\([^)]*\))?\s*\]/);
	if (attrMatch) {
		const attrName = attrMatch[1];
		const target = enclosingType?.name ?? null;
		const cmd = target ? `cargo expand ${target}` : 'cargo expand';
		return {
			found: true,
			kind: 'attribute',
			name: attrName,
			line: lineZeroBased,
			enclosingItem: target,
			cargoExpandCommand: cmd,
			summary: `Attribute macro #[${attrName}]`,
			details: [
				`Attribute: #[${attrName}${attrMatch[2] ?? ''}]`,
				`CLI expansion: ${cmd}`,
				'LSP action: rust-analyzer `rust-analyzer/expandMacro`',
			],
		};
	}

	// 4. Function-like macro invocation: println!(...), vec![...], format!(...), path::my_macro!(...)
	const fnMacroMatch = trimmed.match(/\b([A-Za-z_][A-Za-z0-9_]*(?:::[A-Za-z_][A-Za-z0-9_]*)*)!\s*[(\[{]/);
	if (fnMacroMatch) {
		const macroName = fnMacroMatch[1];
		const enclosingTest = findRustTestAtLine(source, lineZeroBased);
		const itemPath = enclosingTest?.fullPath ?? enclosingType?.name ?? null;
		const cmd = itemPath ? `cargo expand ${itemPath}` : 'cargo expand';
		return {
			found: true,
			kind: 'function-like',
			name: `${macroName}!`,
			line: lineZeroBased,
			enclosingItem: itemPath,
			cargoExpandCommand: cmd,
			summary: `Macro invocation \`${macroName}!\` at line ${lineZeroBased + 1}`,
			details: [
				`Macro: ${macroName}!`,
				`CLI expansion: ${cmd}`,
				'LSP action: Use rust-analyzer `Expand macro recursively` for live expansion.',
			],
		};
	}

	return {
		found: false,
		kind: 'none',
		name: null,
		line: lineZeroBased,
		enclosingItem: enclosingType?.name ?? null,
		cargoExpandCommand: enclosingType ? `cargo expand ${enclosingType.name}` : 'cargo expand',
		summary: `No macro invocation detected on line ${lineZeroBased + 1}.`,
		details: [
			'Place cursor on a `macro!(...)`, `#[derive(...)]`, or attribute macro line.',
			'You can still inspect crate-wide macro expansion with `cargo expand`.',
		],
	};
}

Object.defineProperty(exports, "discoverRustTests", { enumerable: true, get: () => discoverRustTests });
Object.defineProperty(exports, "findRustTestAtLine", { enumerable: true, get: () => findRustTestAtLine });
Object.defineProperty(exports, "discoverRustTypeDecls", { enumerable: true, get: () => discoverRustTypeDecls });
Object.defineProperty(exports, "findRustTypeDeclAtLine", { enumerable: true, get: () => findRustTypeDeclAtLine });
Object.defineProperty(exports, "insertOrMergeDeriveTraits", { enumerable: true, get: () => insertOrMergeDeriveTraits });
Object.defineProperty(exports, "findMacroInvocationAtLine", { enumerable: true, get: () => findMacroInvocationAtLine });

};

__awaModules["src/rust/rustDetector.ts"] = function(module, exports, require) {
// Read-only Rust toolchain & companion tools detector:
// rustc, cargo, rust-analyzer, rustfmt, cargo-clippy, and lldb / codelldb.
// Never modifies user toolchains, rustup settings, or installed binaries.

const { execFileSync } = __awaRequire("node:child_process");
const { existsSync, statSync } = __awaRequire("node:fs");
const { homedir } = __awaRequire("node:os");
const { delimiter, join, resolve } = __awaRequire("node:path");
                                                                          
                                                                   

                                   
	                   
	                    
	                       
	                                                                                              
 

                                    
	                          
	             
	                        
	                        
	                               
	                          
	                         
	                                                                          
 

                                   
	                                                 
	                           
	            
		                
		                      
		                      
		                    
		                            
		                       
	  
	                          
	                       
 

function isFile(filePath        )          {
	try {
		return existsSync(filePath) && statSync(filePath).isFile();
	} catch {
		return false;
	}
}

function exeNames(base        )           {
	return process.platform === 'win32' ? [`${base}.exe`, `${base}.cmd`, base] : [base];
}

function safeExecFirstLine(exe        , args          , timeoutMs = 4000)                {
	try {
		const out = execFileSync(exe, args, {
			encoding: 'utf8',
			timeout: timeoutMs,
			stdio: ['ignore', 'pipe', 'pipe'],
		}).trim();
		const first = out.split(/\r?\n/)[0]?.trim() ?? '';
		return first || null;
	} catch {
		return null;
	}
}

function searchDirs(dirs          , names          )                {
	for (const dir of dirs) {
		if (!dir) continue;
		for (const name of names) {
			const candidate = join(dir, name);
			if (isFile(candidate)) return candidate;
		}
	}
	return null;
}

function detectRustTool(
	baseName        ,
	versionArgs          ,
	options                              
)                   {
	const names = exeNames(baseName);

	if (options?.configuredPath && options.configuredPath.trim()) {
		const abs = resolve(options.configuredPath.trim());
		if (isFile(abs)) {
			return {
				available: true,
				path: abs,
				version: safeExecFirstLine(abs, versionArgs),
				source: 'config',
			};
		}
	}

	const pathDirs = (process.env.PATH ?? '').split(delimiter).filter(Boolean);
	const fromPath = searchDirs(pathDirs, names);
	if (fromPath) {
		return {
			available: true,
			path: fromPath,
			version: safeExecFirstLine(fromPath, versionArgs),
			source: 'path',
		};
	}

	const home = homedir();
	const cargoHomeBins           = [];
	if (process.env.CARGO_HOME) cargoHomeBins.push(join(process.env.CARGO_HOME, 'bin'));
	cargoHomeBins.push(join(home, '.cargo', 'bin'));
	const fromCargoHome = searchDirs(cargoHomeBins, names);
	if (fromCargoHome) {
		return {
			available: true,
			path: fromCargoHome,
			version: safeExecFirstLine(fromCargoHome, versionArgs),
			source: 'cargo-home',
		};
	}

	const awaDir = join(home, '.awacode', 'tools', baseName);
	const fromAwa = searchDirs([awaDir], names);
	if (fromAwa) {
		return {
			available: true,
			path: fromAwa,
			version: safeExecFirstLine(fromAwa, versionArgs),
			source: 'awacode-tools',
		};
	}

	return {
		available: false,
		path: null,
		version: null,
		source: 'not-found',
	};
}

function detectRustTooling(settings                                 )                    {
	const rustc = detectRustTool('rustc', ['--version'], { configuredPath: settings?.rustcPath });
	const cargo = detectRustTool('cargo', ['--version'], { configuredPath: settings?.cargoPath });
	const rustAnalyzer = detectRustTool('rust-analyzer', ['--version'], { configuredPath: settings?.rustAnalyzerPath });
	const rustfmt = detectRustTool('rustfmt', ['--version']);

	let clippy = detectRustTool('cargo-clippy', ['--version']);
	if (!clippy.available && cargo.available && cargo.path) {
		const clippyVer = safeExecFirstLine(cargo.path, ['clippy', '--version']);
		if (clippyVer) {
			clippy = {
				available: true,
				path: cargo.path,
				version: clippyVer,
				source: 'cargo-subcommand',
			};
		}
	}

	const codelldb = detectRustTool('codelldb', ['--version']);
	const lldb = codelldb.available ? null : detectRustTool('lldb', ['--version']);
	const debuggerTool                                = codelldb.available
		? { ...codelldb, debuggerKind: 'codelldb' }
		: (lldb && lldb.available
			? { ...lldb, debuggerKind: 'lldb' }
			: { available: false, path: null, version: null, source: 'not-found', debuggerKind: null });

	return {
		platform: process.platform,
		arch: process.arch,
		rustc,
		cargo,
		rustAnalyzer,
		rustfmt,
		clippy,
		debugger: debuggerTool,
	};
}

function buildRustDoctorReport(
	tooling                   ,
	workspace                               
)                   {
	const recommendations           = [];

	if (!tooling.rustc.available || !tooling.cargo.available) {
		recommendations.push('Install the Rust toolchain via rustup (https://rustup.rs) or configure `awacode.rust.cargoPath` / `awacode.rust.rustcPath`.');
	}
	if (!tooling.rustAnalyzer.available) {
		recommendations.push('Install `rust-analyzer` (`rustup component add rust-analyzer`) for full Rust LSP IntelliSense and macro expansion.');
	}
	if (!tooling.rustfmt.available) {
		recommendations.push('Install `rustfmt` (`rustup component add rustfmt`) for automatic formatting.');
	}
	if (!tooling.clippy.available) {
		recommendations.push('Install `clippy` (`rustup component add clippy`) for idiomatic Rust linting.');
	}
	if (!tooling.debugger.available) {
		recommendations.push('Install `lldb` or `codelldb` to enable `awa-lldb` native Rust debugging.');
	}

	const health                             = (!tooling.rustc.available || !tooling.cargo.available)
		? 'missing-rustc'
		: (!tooling.rustAnalyzer.available || !tooling.clippy.available || !tooling.rustfmt.available)
			? 'degraded'
			: 'healthy';

	const primary = workspace?.primaryCrate ?? null;
	const wsSection = workspace?.workspaceManifest?.workspace ?? null;
	const edition = primary?.package?.edition ?? wsSection?.packageEdition ?? null;

	const summaryLines           = [
		`AwA Rust Doctor — status: ${health.toUpperCase()} (${tooling.platform}/${tooling.arch})`,
		`  rustc: ${tooling.rustc.available ? `${tooling.rustc.version ?? 'ok'} (${tooling.rustc.path})` : 'not found'}`,
		`  cargo: ${tooling.cargo.available ? `${tooling.cargo.version ?? 'ok'} (${tooling.cargo.path})` : 'not found'}`,
		`  rust-analyzer: ${tooling.rustAnalyzer.available ? `${tooling.rustAnalyzer.version ?? 'ok'} (${tooling.rustAnalyzer.path})` : 'not found'}`,
		`  rustfmt: ${tooling.rustfmt.available ? `${tooling.rustfmt.version ?? 'ok'} (${tooling.rustfmt.path})` : 'not found'}`,
		`  cargo-clippy: ${tooling.clippy.available ? `${tooling.clippy.version ?? 'ok'} (${tooling.clippy.path})` : 'not found'}`,
		`  debugger (lldb/codelldb): ${tooling.debugger.available ? `${tooling.debugger.debuggerKind} ${tooling.debugger.version ?? 'ok'} (${tooling.debugger.path})` : 'not found'}`,
		`  workspace: ${workspace?.manifests.length ?? 0} Cargo.toml manifest(s)` +
		(primary?.package?.name ? `, primary=${primary.package.name}` : '') +
		(edition ? ` (edition ${edition})` : ''),
	];

	if (recommendations.length > 0) {
		summaryLines.push('Recommendations:');
		for (const rec of recommendations) {
			summaryLines.push(`  - ${rec}`);
		}
	}

	return {
		health,
		tooling,
		workspace: {
			roots: workspace?.roots ?? [],
			manifestCount: workspace?.manifests.length ?? 0,
			hasWorkspace: Boolean(wsSection),
			memberCount: wsSection?.members.length ?? 0,
			primaryCrate: primary?.package?.name ?? null,
			edition,
		},
		recommendations,
		summaryLines,
	};
}

Object.defineProperty(exports, "detectRustTooling", { enumerable: true, get: () => detectRustTooling });
Object.defineProperty(exports, "buildRustDoctorReport", { enumerable: true, get: () => buildRustDoctorReport });

};

const __awaEntry = __awaRequire("src/extension.ts");
module.exports = __awaEntry;
