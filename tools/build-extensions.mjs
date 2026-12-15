#!/usr/bin/env node
// Zero-dependency TypeScript compiler & deterministic CommonJS bundler for AwA.Extensions.
// Uses Node 24's built-in module.stripTypeScriptTypes + a token-aware ESM-to-CJS module bundler
// so every extension emits a standalone CommonJS dist/extension.js compatible with both
// AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code.

import { existsSync, mkdirSync, readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { stripTypeScriptTypes } from 'node:module';
import { dirname, join, posix, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const repoRoot = resolve(fileURLToPath(new URL('..', import.meta.url)));
const extensionsRoot = join(repoRoot, 'extensions');

function toPosixPath(p) {
	return p.replace(/\\/g, '/');
}

function isIdentStart(ch) {
	return (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch === '_' || ch === '$';
}

function isIdentPart(ch) {
	return isIdentStart(ch) || (ch >= '0' && ch <= '9');
}

// Skip whitespace and JS comments starting at index i.
function skipWsAndComments(src, i) {
	const len = src.length;
	while (i < len) {
		const ch = src[i];
		if (ch === ' ' || ch === '\t' || ch === '\r' || ch === '\n') {
			i++;
			continue;
		}
		if (ch === '/' && src[i + 1] === '/') {
			i += 2;
			while (i < len && src[i] !== '\n') i++;
			continue;
		}
		if (ch === '/' && src[i + 1] === '*') {
			i += 2;
			while (i < len && !(src[i] === '*' && src[i + 1] === '/')) i++;
			i = Math.min(len, i + 2);
			continue;
		}
		break;
	}
	return i;
}

// Read a JS string literal starting at quote (' or "). Returns { value, end }.
function readStringLiteral(src, start) {
	const quote = src[start];
	let i = start + 1;
	let out = '';
	while (i < src.length) {
		const ch = src[i];
		if (ch === '\\') {
			const next = src[i + 1] ?? '';
			out += next;
			i += 2;
			continue;
		}
		if (ch === quote) {
			return { value: out, end: i + 1 };
		}
		out += ch;
		i++;
	}
	throw new Error(`Unterminated string literal at offset ${start}`);
}

const REGEX_PRECEDING_KEYWORDS = new Set([
	'return', 'throw', 'case', 'in', 'of', 'typeof', 'void', 'delete',
	'new', 'else', 'do', 'yield', 'await', 'export', 'default',
]);

// Skip a JS regex literal starting at '/'. Returns index after trailing flags.
function skipRegexLiteral(src, start) {
	let i = start + 1;
	const len = src.length;
	let inCharClass = false;
	while (i < len) {
		const c = src[i];
		if (c === '\\') {
			i += 2;
			continue;
		}
		if (c === '[') {
			inCharClass = true;
			i++;
			continue;
		}
		if (c === ']' && inCharClass) {
			inCharClass = false;
			i++;
			continue;
		}
		if (c === '/' && !inCharClass) {
			i++;
			while (i < len && /[a-z]/i.test(src[i])) i++;
			return i;
		}
		if (c === '\n') {
			// Not a valid single-line regex; bail gracefully
			return start + 1;
		}
		i++;
	}
	return len;
}

// Skip a template literal starting at backtick, respecting nested ${ ... }.
function skipTemplateLiteral(src, start) {
	let i = start + 1;
	const len = src.length;
	while (i < len) {
		const ch = src[i];
		if (ch === '\\') {
			i += 2;
			continue;
		}
		if (ch === '`') {
			return i + 1;
		}
		if (ch === '$' && src[i + 1] === '{') {
			i += 2;
			let braceDepth = 1;
			let canRegex = true;
			while (i < len && braceDepth > 0) {
				const c = src[i];
				if (c === '\'' || c === '"') {
					i = readStringLiteral(src, i).end;
					canRegex = false;
					continue;
				}
				if (c === '`') {
					i = skipTemplateLiteral(src, i);
					canRegex = false;
					continue;
				}
				if (c === '/' && src[i + 1] === '/') {
					i += 2;
					while (i < len && src[i] !== '\n') i++;
					continue;
				}
				if (c === '/' && src[i + 1] === '*') {
					i += 2;
					while (i < len && !(src[i] === '*' && src[i + 1] === '/')) i++;
					i = Math.min(len, i + 2);
					continue;
				}
				if (c === '/' && canRegex) {
					i = skipRegexLiteral(src, i);
					canRegex = false;
					continue;
				}
				if (isIdentStart(c)) {
					const id = readIdent(src, i);
					canRegex = REGEX_PRECEDING_KEYWORDS.has(id.value);
					i = id.end;
					continue;
				}
				if (c === '{') { braceDepth++; canRegex = true; }
				else if (c === '}') { braceDepth--; canRegex = false; }
				else if (c === ')' || c === ']') { canRegex = false; }
				else if (!/\s/.test(c) && !(c >= '0' && c <= '9')) { canRegex = true; }
				else if (c >= '0' && c <= '9') { canRegex = false; }
				i++;
			}
			continue;
		}
		i++;
	}
	return len;
}

function readIdent(src, start) {
	let i = start;
	if (i < src.length && isIdentStart(src[i])) {
		i++;
		while (i < src.length && isIdentPart(src[i])) i++;
	}
	return { value: src.slice(start, i), end: i };
}

function parseNamedSpecifiers(rawInner) {
	const cleaned = rawInner
		.replace(/\/\/[^\n]*/g, '')
		.replace(/\/\*[\s\S]*?\*\//g, '');
	const parts = cleaned
		.split(',')
		.map(p => p.trim())
		.filter(Boolean);
	return parts.map(part => {
		const m = part.match(/^([A-Za-z_$][\w$]*)\s+as\s+([A-Za-z_$][\w$]*)$/);
		if (m) {
			return { imported: m[1], local: m[2] };
		}
		return { imported: part, local: part };
	});
}

function resolveLocalModule(fromFile, specifier) {
	const baseDir = dirname(fromFile);
	const raw = resolve(baseDir, specifier);
	const candidates = [raw];
	if (raw.endsWith('.js')) {
		candidates.push(raw.slice(0, -3) + '.ts');
		candidates.push(raw.slice(0, -3) + '.mts');
	} else if (raw.endsWith('.mjs')) {
		candidates.push(raw.slice(0, -4) + '.mts');
		candidates.push(raw.slice(0, -4) + '.ts');
	} else if (raw.endsWith('.cjs')) {
		candidates.push(raw.slice(0, -4) + '.cts');
		candidates.push(raw.slice(0, -4) + '.ts');
	}
	candidates.push(
		`${raw}.ts`,
		`${raw}.js`,
		`${raw}.cjs`,
		`${raw}.mjs`,
		join(raw, 'index.ts'),
		join(raw, 'index.js'),
	);
	for (const candidate of candidates) {
		if (existsSync(candidate) && statSync(candidate).isFile()) {
			return candidate;
		}
	}
	throw new Error(`Unable to resolve local import '${specifier}' from '${fromFile}'`);
}

// Token-aware top-level ESM -> CommonJS transformer on already type-stripped JS.
function transformEsmToCjs(strippedCode, fromFile, extRoot, discoveredDeps) {
	let out = '';
	let i = 0;
	const len = strippedCode.length;
	let braceDepth = 0;
	let parenDepth = 0;
	let bracketDepth = 0;
	let canStartRegex = true;
	let tempCounter = 0;
	const exportedBindings = [];

	function resolveSpec(spec) {
		if (spec.startsWith('./') || spec.startsWith('../')) {
			const abs = resolveLocalModule(fromFile, spec);
			const id = toPosixPath(relative(extRoot, abs));
			discoveredDeps.add(abs);
			return id;
		}
		return spec;
	}

	function consumeOptionalSemicolon(pos) {
		const next = skipWsAndComments(strippedCode, pos);
		return strippedCode[next] === ';' ? next + 1 : pos;
	}

	while (i < len) {
		const ch = strippedCode[i];

		// Comments
		if (ch === '/' && strippedCode[i + 1] === '/') {
			const start = i;
			i += 2;
			while (i < len && strippedCode[i] !== '\n') i++;
			out += strippedCode.slice(start, i);
			continue;
		}
		if (ch === '/' && strippedCode[i + 1] === '*') {
			const start = i;
			i += 2;
			while (i < len && !(strippedCode[i] === '*' && strippedCode[i + 1] === '/')) i++;
			i = Math.min(len, i + 2);
			out += strippedCode.slice(start, i);
			continue;
		}

		// Regex literal
		if (ch === '/' && canStartRegex) {
			const end = skipRegexLiteral(strippedCode, i);
			out += strippedCode.slice(i, end);
			i = end;
			canStartRegex = false;
			continue;
		}

		// Strings & templates
		if (ch === '\'' || ch === '"') {
			const str = readStringLiteral(strippedCode, i);
			out += strippedCode.slice(i, str.end);
			i = str.end;
			canStartRegex = false;
			continue;
		}
		if (ch === '`') {
			const end = skipTemplateLiteral(strippedCode, i);
			out += strippedCode.slice(i, end);
			i = end;
			canStartRegex = false;
			continue;
		}

		// Track nesting depths
		if (ch === '{') { braceDepth++; canStartRegex = true; out += ch; i++; continue; }
		if (ch === '}') { braceDepth = Math.max(0, braceDepth - 1); canStartRegex = true; out += ch; i++; continue; }
		if (ch === '(') { parenDepth++; canStartRegex = true; out += ch; i++; continue; }
		if (ch === ')') { parenDepth = Math.max(0, parenDepth - 1); canStartRegex = false; out += ch; i++; continue; }
		if (ch === '[') { bracketDepth++; canStartRegex = true; out += ch; i++; continue; }
		if (ch === ']') { bracketDepth = Math.max(0, bracketDepth - 1); canStartRegex = false; out += ch; i++; continue; }

		// Identifiers inside nested scopes (update canStartRegex accurately)
		if ((braceDepth !== 0 || parenDepth !== 0 || bracketDepth !== 0) && isIdentStart(ch)) {
			const ident = readIdent(strippedCode, i);
			canStartRegex = REGEX_PRECEDING_KEYWORDS.has(ident.value);
			out += ident.value;
			i = ident.end;
			continue;
		}

		// Only inspect import / export at top-level depth 0
		if (braceDepth === 0 && parenDepth === 0 && bracketDepth === 0 && isIdentStart(ch)) {
			const prevChar = i > 0 ? strippedCode[i - 1] : '';
			const ident = readIdent(strippedCode, i);
			const isPropertyAccess = prevChar === '.';

			if (!isPropertyAccess && ident.value === 'import') {
				let cur = skipWsAndComments(strippedCode, ident.end);
				// Dynamic import(...) or import.meta — leave untouched
				if (strippedCode[cur] === '(' || strippedCode[cur] === '.') {
					out += ident.value;
					i = ident.end;
					continue;
				}
				// Side-effect import 'spec';
				if (strippedCode[cur] === '\'' || strippedCode[cur] === '"') {
					const s = readStringLiteral(strippedCode, cur);
					const resolved = resolveSpec(s.value);
					out += `__awaRequire(${JSON.stringify(resolved)});`;
					i = consumeOptionalSemicolon(s.end);
					continue;
				}
				// import * as ns from 'spec';
				if (strippedCode[cur] === '*') {
					cur = skipWsAndComments(strippedCode, cur + 1);
					const asKw = readIdent(strippedCode, cur);
					if (asKw.value !== 'as') throw new Error(`Expected 'as' in namespace import in ${fromFile}`);
					cur = skipWsAndComments(strippedCode, asKw.end);
					const nsName = readIdent(strippedCode, cur);
					cur = skipWsAndComments(strippedCode, nsName.end);
					const fromKw = readIdent(strippedCode, cur);
					if (fromKw.value !== 'from') throw new Error(`Expected 'from' in namespace import in ${fromFile}`);
					cur = skipWsAndComments(strippedCode, fromKw.end);
					const s = readStringLiteral(strippedCode, cur);
					const resolved = resolveSpec(s.value);
					out += `const ${nsName.value} = __awaRequire(${JSON.stringify(resolved)});`;
					i = consumeOptionalSemicolon(s.end);
					continue;
				}
				// import { ... } from 'spec';
				if (strippedCode[cur] === '{') {
					const closeIdx = strippedCode.indexOf('}', cur);
					if (closeIdx < 0) throw new Error(`Unterminated named import in ${fromFile}`);
					const specs = parseNamedSpecifiers(strippedCode.slice(cur + 1, closeIdx));
					cur = skipWsAndComments(strippedCode, closeIdx + 1);
					const fromKw = readIdent(strippedCode, cur);
					if (fromKw.value !== 'from') throw new Error(`Expected 'from' in named import in ${fromFile}`);
					cur = skipWsAndComments(strippedCode, fromKw.end);
					const s = readStringLiteral(strippedCode, cur);
					const resolved = resolveSpec(s.value);
					const destructure = specs.map(sp => (sp.imported === sp.local ? sp.local : `${sp.imported}: ${sp.local}`)).join(', ');
					out += `const { ${destructure} } = __awaRequire(${JSON.stringify(resolved)});`;
					i = consumeOptionalSemicolon(s.end);
					continue;
				}
				// import def [, { ... } | * as ns] from 'spec';
				const defName = readIdent(strippedCode, cur);
				cur = skipWsAndComments(strippedCode, defName.end);
				let extraSpecs = null;
				let extraNs = null;
				if (strippedCode[cur] === ',') {
					cur = skipWsAndComments(strippedCode, cur + 1);
					if (strippedCode[cur] === '{') {
						const closeIdx = strippedCode.indexOf('}', cur);
						extraSpecs = parseNamedSpecifiers(strippedCode.slice(cur + 1, closeIdx));
						cur = skipWsAndComments(strippedCode, closeIdx + 1);
					} else if (strippedCode[cur] === '*') {
						cur = skipWsAndComments(strippedCode, cur + 1);
						const asKw = readIdent(strippedCode, cur);
						cur = skipWsAndComments(strippedCode, asKw.end);
						const nsIdent = readIdent(strippedCode, cur);
						extraNs = nsIdent.value;
						cur = skipWsAndComments(strippedCode, nsIdent.end);
					}
				}
				const fromKw = readIdent(strippedCode, cur);
				if (fromKw.value !== 'from') throw new Error(`Expected 'from' in default import in ${fromFile}`);
				cur = skipWsAndComments(strippedCode, fromKw.end);
				const s = readStringLiteral(strippedCode, cur);
				const resolved = resolveSpec(s.value);
				const tmp = `__awaImp${++tempCounter}`;
				let code = `const ${tmp} = __awaRequire(${JSON.stringify(resolved)}); const ${defName.value} = __awaDefault(${tmp});`;
				if (extraNs) {
					code += ` const ${extraNs} = ${tmp};`;
				}
				if (extraSpecs) {
					const destructure = extraSpecs.map(sp => (sp.imported === sp.local ? sp.local : `${sp.imported}: ${sp.local}`)).join(', ');
					code += ` const { ${destructure} } = ${tmp};`;
				}
				out += code;
				i = consumeOptionalSemicolon(s.end);
				continue;
			}

			if (!isPropertyAccess && ident.value === 'export') {
				let cur = skipWsAndComments(strippedCode, ident.end);
				// export * from 'spec';
				if (strippedCode[cur] === '*') {
					cur = skipWsAndComments(strippedCode, cur + 1);
					const kw = readIdent(strippedCode, cur);
					if (kw.value === 'from') {
						cur = skipWsAndComments(strippedCode, kw.end);
						const s = readStringLiteral(strippedCode, cur);
						const resolved = resolveSpec(s.value);
						out += `__awaExportStar(__awaRequire(${JSON.stringify(resolved)}), exports);`;
						i = consumeOptionalSemicolon(s.end);
						continue;
					}
					if (kw.value === 'as') {
						cur = skipWsAndComments(strippedCode, kw.end);
						const nsIdent = readIdent(strippedCode, cur);
						cur = skipWsAndComments(strippedCode, nsIdent.end);
						const fromKw = readIdent(strippedCode, cur);
						cur = skipWsAndComments(strippedCode, fromKw.end);
						const s = readStringLiteral(strippedCode, cur);
						const resolved = resolveSpec(s.value);
						out += `exports.${nsIdent.value} = __awaRequire(${JSON.stringify(resolved)});`;
						i = consumeOptionalSemicolon(s.end);
						continue;
					}
				}
				// export { a, b as c } [from 'spec'];
				if (strippedCode[cur] === '{') {
					const closeIdx = strippedCode.indexOf('}', cur);
					if (closeIdx < 0) throw new Error(`Unterminated named export in ${fromFile}`);
					const specs = parseNamedSpecifiers(strippedCode.slice(cur + 1, closeIdx));
					const afterBrace = skipWsAndComments(strippedCode, closeIdx + 1);
					const maybeFrom = readIdent(strippedCode, afterBrace);
					if (maybeFrom.value === 'from') {
						const strStart = skipWsAndComments(strippedCode, maybeFrom.end);
						const s = readStringLiteral(strippedCode, strStart);
						const resolved = resolveSpec(s.value);
						const tmp = `__awaRe${++tempCounter}`;
						let code = `const ${tmp} = __awaRequire(${JSON.stringify(resolved)});`;
						for (const sp of specs) {
							code += ` Object.defineProperty(exports, ${JSON.stringify(sp.local)}, { enumerable: true, get: () => ${tmp}[${JSON.stringify(sp.imported)}] });`;
						}
						out += code;
						i = consumeOptionalSemicolon(s.end);
						continue;
					}
					for (const sp of specs) {
						exportedBindings.push({ exported: sp.local, local: sp.imported });
					}
					i = consumeOptionalSemicolon(closeIdx + 1);
					continue;
				}
				const nextKw = readIdent(strippedCode, cur);
				if (nextKw.value === 'default') {
					out += 'exports.default = ';
					i = nextKw.end;
					continue;
				}
				if (nextKw.value === 'async') {
					const afterAsync = skipWsAndComments(strippedCode, nextKw.end);
					const fnKw = readIdent(strippedCode, afterAsync);
					if (fnKw.value === 'function') {
						let fnNamePos = skipWsAndComments(strippedCode, fnKw.end);
						if (strippedCode[fnNamePos] === '*') fnNamePos = skipWsAndComments(strippedCode, fnNamePos + 1);
						const fnName = readIdent(strippedCode, fnNamePos);
						if (fnName.value) {
							exportedBindings.push({ exported: fnName.value, local: fnName.value });
						}
						i = cur; // drop 'export ' and continue emitting 'async function ...'
						continue;
					}
				}
				if (nextKw.value === 'function' || nextKw.value === 'class') {
					let namePos = skipWsAndComments(strippedCode, nextKw.end);
					if (nextKw.value === 'function' && strippedCode[namePos] === '*') {
						namePos = skipWsAndComments(strippedCode, namePos + 1);
					}
					const declName = readIdent(strippedCode, namePos);
					if (declName.value) {
						exportedBindings.push({ exported: declName.value, local: declName.value });
					}
					i = cur;
					continue;
				}
				if (nextKw.value === 'const' || nextKw.value === 'let' || nextKw.value === 'var') {
					const namePos = skipWsAndComments(strippedCode, nextKw.end);
					const declName = readIdent(strippedCode, namePos);
					if (declName.value) {
						exportedBindings.push({ exported: declName.value, local: declName.value });
					}
					i = cur;
					continue;
				}
			}

			canStartRegex = REGEX_PRECEDING_KEYWORDS.has(ident.value);
			out += ident.value;
			i = ident.end;
			continue;
		}

		if (ch >= '0' && ch <= '9') {
			canStartRegex = false;
		} else if (ch !== ' ' && ch !== '\t' && ch !== '\r' && ch !== '\n') {
			canStartRegex = true;
		}

		out += ch;
		i++;
	}

	if (exportedBindings.length > 0) {
		out += '\n';
		for (const binding of exportedBindings) {
			out += `Object.defineProperty(exports, ${JSON.stringify(binding.exported)}, { enumerable: true, get: () => ${binding.local} });\n`;
		}
	}

	return out;
}

export function buildExtension(extDir) {
	const pkgPath = join(extDir, 'package.json');
	const pkg = JSON.parse(readFileSync(pkgPath, 'utf8'));
	const entryTs = join(extDir, 'src', 'extension.ts');
	if (!existsSync(entryTs)) {
		return { skipped: true, extensionId: `${pkg.publisher}.${pkg.name}` };
	}

	const moduleMap = new Map();
	const queue = [entryTs];
	const visited = new Set();

	while (queue.length > 0) {
		const filePath = queue.shift();
		if (visited.has(filePath)) continue;
		visited.add(filePath);

		const raw = readFileSync(filePath, 'utf8').replace(/\r\n/g, '\n');
		const stripped = filePath.endsWith('.ts') || filePath.endsWith('.mts') || filePath.endsWith('.cts')
			? stripTypeScriptTypes(raw, { mode: 'strip' })
			: raw;
		const deps = new Set();
		const cjs = transformEsmToCjs(stripped, filePath, extDir, deps);
		const moduleId = toPosixPath(relative(extDir, filePath));
		moduleMap.set(moduleId, cjs);

		for (const dep of [...deps].sort()) {
			if (!visited.has(dep)) queue.push(dep);
		}
	}

	const sortedIds = [...moduleMap.keys()].sort();
	const entryId = toPosixPath(relative(extDir, entryTs));

	const parts = [];
	parts.push(`'use strict';`);
	parts.push(`// Built deterministically by AwA.Extensions tools/build-extensions.mjs`);
	parts.push(`// Extension: ${pkg.publisher}.${pkg.name}@${pkg.version}`);
	parts.push('');
	parts.push('const __awaModules = Object.create(null);');
	parts.push('const __awaCache = Object.create(null);');
	parts.push('function __awaDefault(mod) { return mod && mod.__esModule && "default" in mod ? mod.default : mod; }');
	parts.push('function __awaExportStar(from, to) {');
	parts.push('  if (!from || typeof from !== "object") return;');
	parts.push('  for (const k of Object.keys(from)) {');
	parts.push('    if (k !== "default" && !Object.prototype.hasOwnProperty.call(to, k)) {');
	parts.push('      Object.defineProperty(to, k, { enumerable: true, get: () => from[k] });');
	parts.push('    }');
	parts.push('  }');
	parts.push('}');
	parts.push('function __awaRequire(id) {');
	parts.push('  if (Object.prototype.hasOwnProperty.call(__awaModules, id)) {');
	parts.push('    if (Object.prototype.hasOwnProperty.call(__awaCache, id)) return __awaCache[id].exports;');
	parts.push('    const mod = { exports: {} };');
	parts.push('    Object.defineProperty(mod.exports, "__esModule", { value: true });');
	parts.push('    __awaCache[id] = mod;');
	parts.push('    __awaModules[id](mod, mod.exports, __awaRequire);');
	parts.push('    return mod.exports;');
	parts.push('  }');
	parts.push('  return require(id);');
	parts.push('}');
	parts.push('');

	for (const id of sortedIds) {
		const body = moduleMap.get(id);
		parts.push(`__awaModules[${JSON.stringify(id)}] = function(module, exports, require) {`);
		parts.push(body);
		parts.push('};');
		parts.push('');
	}

	parts.push(`const __awaEntry = __awaRequire(${JSON.stringify(entryId)});`);
	parts.push('module.exports = __awaEntry;');
	parts.push('');

	const bundle = parts.join('\n');
	const outPath = join(extDir, 'dist', 'extension.js');
	// Syntax verification before writing
	new vm.Script(bundle, { filename: outPath });

	mkdirSync(dirname(outPath), { recursive: true });
	writeFileSync(outPath, bundle, 'utf8');

	return {
		skipped: false,
		extensionId: `${pkg.publisher}.${pkg.name}`,
		version: pkg.version,
		moduleCount: sortedIds.length,
		outPath: toPosixPath(relative(repoRoot, outPath)),
		byteLength: Buffer.byteLength(bundle, 'utf8'),
	};
}

export function buildAllExtensions() {
	if (!existsSync(extensionsRoot)) {
		return [];
	}
	const results = [];
	const dirs = readdirSync(extensionsRoot).sort();
	for (const name of dirs) {
		const full = join(extensionsRoot, name);
		if (!statSync(full).isDirectory()) continue;
		if (!existsSync(join(full, 'package.json'))) continue;
		results.push(buildExtension(full));
	}
	return results;
}

const isCli = resolve(process.argv[1] ?? '') === resolve(fileURLToPath(import.meta.url));
if (isCli) {
	const results = buildAllExtensions();
	console.log(JSON.stringify({ action: 'build', ok: true, extensions: results }, null, 2));
}
