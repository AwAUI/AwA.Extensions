// Pure TypeScript / JavaScript AST-lite refactoring engine (zero external dependencies):
// - organizeImportsText: deduplicates, merges, and groups ESM imports (side-effect, node:*, external, aliased, relative)
// - convertToArrowFunctionText: converts function declarations at cursor to arrow functions
// - toggleAsyncAwaitText: toggles async keyword & Promise<T> return type annotation
// - buildTsConfigTemplate: generates clean modern tsconfig.json presets

export interface OrganizeImportsOptions {
	singleQuote?: boolean;
	semicolons?: 'ignore' | 'insert' | 'remove';
}

interface ParsedNamedSpecifier {
	imported: string;
	local: string;
	isType: boolean;
}

interface ParsedImportStmt {
	kind: 'side-effect' | 'standard';
	moduleSpecifier: string;
	isTypeOnly: boolean;
	defaultImport: string | null;
	namespaceImport: string | null;
	namedSpecifiers: ParsedNamedSpecifier[];
	originalIndex: number;
}

function classifyImportGroup(specifier: string, isSideEffect: boolean): number {
	if (isSideEffect) return 0;
	if (specifier.startsWith('node:')) return 1;
	if (specifier.startsWith('./') || specifier.startsWith('../') || specifier === '.' || specifier === '..') return 4;
	if (specifier.startsWith('@/') || specifier.startsWith('~/') || specifier.startsWith('#')) return 3;
	return 2;
}

function parseNamedList(inner: string): ParsedNamedSpecifier[] {
	const cleaned = inner
		.replace(/\/\/[^\n]*/g, '')
		.replace(/\/\*[\s\S]*?\*\//g, '');
	const items: ParsedNamedSpecifier[] = [];
	for (const rawPart of cleaned.split(',')) {
		const part = rawPart.trim();
		if (!part) continue;
		const typeMatch = part.match(/^type\s+(.+)$/);
		const isType = Boolean(typeMatch);
		const body = typeMatch ? typeMatch[1].trim() : part;
		const aliasMatch = body.match(/^([A-Za-z_$][\w$]*)\s+as\s+([A-Za-z_$][\w$]*)$/);
		if (aliasMatch) {
			items.push({ imported: aliasMatch[1], local: aliasMatch[2], isType });
		} else {
			items.push({ imported: body, local: body, isType });
		}
	}
	return items;
}

function parseSingleImportStatement(stmtText: string, originalIndex: number): ParsedImportStmt | null {
	const trimmed = stmtText.trim().replace(/;$/, '').trim();
	if (!trimmed.startsWith('import')) return null;

	// Side-effect import: import 'mod'
	const sideEffect = trimmed.match(/^import\s+['"]([^'"]+)['"]$/);
	if (sideEffect) {
		return {
			kind: 'side-effect',
			moduleSpecifier: sideEffect[1],
			isTypeOnly: false,
			defaultImport: null,
			namespaceImport: null,
			namedSpecifiers: [],
			originalIndex,
		};
	}

	const fromMatch = trimmed.match(/^import\s+(type\s+)?([\s\S]+?)\s+from\s+['"]([^'"]+)['"]$/);
	if (!fromMatch) return null;

	const isTypeOnly = Boolean(fromMatch[1]);
	const clause = fromMatch[2].trim();
	const moduleSpecifier = fromMatch[3];

	let defaultImport: string | null = null;
	let namespaceImport: string | null = null;
	let namedSpecifiers: ParsedNamedSpecifier[] = [];

	if (clause.startsWith('*')) {
		const ns = clause.match(/^\*\s+as\s+([A-Za-z_$][\w$]*)$/);
		if (!ns) return null;
		namespaceImport = ns[1];
	} else if (clause.startsWith('{')) {
		const closeIdx = clause.lastIndexOf('}');
		if (closeIdx < 0) return null;
		namedSpecifiers = parseNamedList(clause.slice(1, closeIdx));
	} else {
		const commaIdx = clause.indexOf(',');
		if (commaIdx < 0) {
			defaultImport = clause.trim();
		} else {
			defaultImport = clause.slice(0, commaIdx).trim();
			const rest = clause.slice(commaIdx + 1).trim();
			if (rest.startsWith('*')) {
				const ns = rest.match(/^\*\s+as\s+([A-Za-z_$][\w$]*)$/);
				if (ns) namespaceImport = ns[1];
			} else if (rest.startsWith('{')) {
				const closeIdx = rest.lastIndexOf('}');
				if (closeIdx >= 0) {
					namedSpecifiers = parseNamedList(rest.slice(1, closeIdx));
				}
			}
		}
	}

	return {
		kind: 'standard',
		moduleSpecifier,
		isTypeOnly,
		defaultImport,
		namespaceImport,
		namedSpecifiers,
		originalIndex,
	};
}

function formatImportStatement(stmt: ParsedImportStmt, quote: string, semi: string): string {
	const mod = `${quote}${stmt.moduleSpecifier}${quote}`;
	if (stmt.kind === 'side-effect') {
		return `import ${mod}${semi}`;
	}

	const typePrefix = stmt.isTypeOnly ? 'type ' : '';
	const parts: string[] = [];
	if (stmt.defaultImport) {
		parts.push(stmt.defaultImport);
	}
	if (stmt.namespaceImport) {
		parts.push(`* as ${stmt.namespaceImport}`);
	}
	if (stmt.namedSpecifiers.length > 0) {
		const sorted = [...stmt.namedSpecifiers].sort((a, b) => {
			if (a.isType !== b.isType) return a.isType ? 1 : -1;
			return a.imported.localeCompare(b.imported) || a.local.localeCompare(b.local);
		});
		const formatted = sorted.map(sp => {
			const prefix = (!stmt.isTypeOnly && sp.isType) ? 'type ' : '';
			return sp.imported === sp.local ? `${prefix}${sp.imported}` : `${prefix}${sp.imported} as ${sp.local}`;
		});
		parts.push(`{ ${formatted.join(', ')} }`);
	}

	return `import ${typePrefix}${parts.join(', ')} from ${mod}${semi}`;
}

export function organizeImportsText(source: string, options?: OrganizeImportsOptions): string {
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const quote = options?.singleQuote === false ? '"' : "'";
	const semi = options?.semicolons === 'remove' ? '' : ';';

	// Preserve leading shebang, comments, triple-slash directives, and directive prologues ('use strict', 'use client')
	let idx = 0;
	const headerLines: string[] = [];
	while (idx < lines.length) {
		const trimmed = lines[idx].trim();
		if (
			trimmed === '' ||
			trimmed.startsWith('#!') ||
			trimmed.startsWith('//') ||
			/^['"]use (?:strict|client|server)['"];?$/.test(trimmed)
		) {
			headerLines.push(lines[idx]);
			idx++;
			continue;
		}
		if (trimmed.startsWith('/*')) {
			while (idx < lines.length) {
				headerLines.push(lines[idx]);
				const closed = lines[idx].includes('*/');
				idx++;
				if (closed) break;
			}
			continue;
		}
		break;
	}

	// Collect contiguous top-level import block (allowing blank lines between imports)
	const parsedImports: ParsedImportStmt[] = [];
	let scanIdx = idx;
	let lastImportEnd = idx;
	let orderCounter = 0;

	while (scanIdx < lines.length) {
		const trimmed = lines[scanIdx].trim();
		if (trimmed === '') {
			scanIdx++;
			continue;
		}
		if (!/^import(?:\s|['"{*])/.test(trimmed) || trimmed.startsWith('import(') || trimmed.startsWith('import.')) {
			break;
		}

		// Accumulate multi-line import statement until from '...' or side-effect '...'
		const chunk: string[] = [lines[scanIdx]];
		let endIdx = scanIdx;
		while (endIdx < lines.length) {
			const joined = chunk.join('\n').trim();
			if (/^import\s+['"][^'"]+['"]\s*;?$/.test(joined) || /\bfrom\s+['"][^'"]+['"]\s*;?$/.test(joined)) {
				break;
			}
			endIdx++;
			if (endIdx < lines.length) {
				chunk.push(lines[endIdx]);
			}
		}

		const parsed = parseSingleImportStatement(chunk.join('\n'), orderCounter++);
		if (!parsed) {
			break;
		}
		parsedImports.push(parsed);
		scanIdx = endIdx + 1;
		lastImportEnd = scanIdx;
	}

	if (parsedImports.length === 0) {
		return normalized;
	}

	// Deduplicate & merge imports sharing moduleSpecifier + kind + isTypeOnly (when namespace doesn't conflict)
	const sideEffects: ParsedImportStmt[] = [];
	const seenSideEffects = new Set<string>();
	const mergedStandard = new Map<string, ParsedImportStmt>();
	const extraStandard: ParsedImportStmt[] = [];

	for (const imp of parsedImports) {
		if (imp.kind === 'side-effect') {
			if (!seenSideEffects.has(imp.moduleSpecifier)) {
				seenSideEffects.add(imp.moduleSpecifier);
				sideEffects.push(imp);
			}
			continue;
		}

		if (imp.namespaceImport) {
			const nsKey = `ns|${imp.isTypeOnly ? 'type' : 'val'}|${imp.moduleSpecifier}|${imp.namespaceImport}|${imp.defaultImport ?? ''}`;
			if (!mergedStandard.has(nsKey)) {
				mergedStandard.set(nsKey, { ...imp, namedSpecifiers: [...imp.namedSpecifiers] });
			}
			continue;
		}

		const key = `std|${imp.isTypeOnly ? 'type' : 'val'}|${imp.moduleSpecifier}`;
		const existing = mergedStandard.get(key);
		if (!existing) {
			mergedStandard.set(key, {
				...imp,
				namedSpecifiers: [...imp.namedSpecifiers],
			});
		} else {
			if (imp.defaultImport && !existing.defaultImport) {
				existing.defaultImport = imp.defaultImport;
			} else if (imp.defaultImport && existing.defaultImport && imp.defaultImport !== existing.defaultImport) {
				extraStandard.push(imp);
				continue;
			}
			for (const sp of imp.namedSpecifiers) {
				const dup = existing.namedSpecifiers.find(
					e => e.imported === sp.imported && e.local === sp.local
				);
				if (!dup) {
					existing.namedSpecifiers.push(sp);
				} else if (!sp.isType && dup.isType) {
					// Value import supersedes type-only import of same binding
					dup.isType = false;
				}
			}
		}
	}

	const allStandard = [...mergedStandard.values(), ...extraStandard];
	allStandard.sort((a, b) => {
		const ga = classifyImportGroup(a.moduleSpecifier, false);
		const gb = classifyImportGroup(b.moduleSpecifier, false);
		if (ga !== gb) return ga - gb;
		const modCmp = a.moduleSpecifier.localeCompare(b.moduleSpecifier);
		if (modCmp !== 0) return modCmp;
		if (a.isTypeOnly !== b.isTypeOnly) return a.isTypeOnly ? 1 : -1;
		return a.originalIndex - b.originalIndex;
	});

	const groupedBlocks: string[] = [];
	if (sideEffects.length > 0) {
		groupedBlocks.push(sideEffects.map(s => formatImportStatement(s, quote, semi)).join('\n'));
	}

	let currentGroup = -1;
	let currentLines: string[] = [];
	for (const imp of allStandard) {
		const g = classifyImportGroup(imp.moduleSpecifier, false);
		if (g !== currentGroup) {
			if (currentLines.length > 0) {
				groupedBlocks.push(currentLines.join('\n'));
			}
			currentGroup = g;
			currentLines = [];
		}
		currentLines.push(formatImportStatement(imp, quote, semi));
	}
	if (currentLines.length > 0) {
		groupedBlocks.push(currentLines.join('\n'));
	}

	// Trim trailing blank lines from headerLines
	while (headerLines.length > 0 && headerLines[headerLines.length - 1].trim() === '') {
		headerLines.pop();
	}

	// Skip leading blank lines of remainder
	let restStart = lastImportEnd;
	while (restStart < lines.length && lines[restStart].trim() === '') {
		restStart++;
	}
	const restLines = lines.slice(restStart);

	const outSections: string[] = [];
	if (headerLines.length > 0) {
		outSections.push(headerLines.join('\n'));
	}
	outSections.push(groupedBlocks.join('\n\n'));
	if (restLines.length > 0) {
		outSections.push(restLines.join('\n'));
	}

	const result = outSections.join('\n\n');
	return normalized.endsWith('\n') && !result.endsWith('\n') ? `${result}\n` : result;
}

// Find closing matching brace index starting at an opening '{' offset.
function findMatchingBrace(source: string, openBraceIdx: number): number {
	let depth = 0;
	let i = openBraceIdx;
	const len = source.length;
	let inSingle = false;
	let inDouble = false;
	let inTemplate = false;

	while (i < len) {
		const ch = source[i];
		if (inSingle) {
			if (ch === '\\') { i += 2; continue; }
			if (ch === "'") inSingle = false;
			i++;
			continue;
		}
		if (inDouble) {
			if (ch === '\\') { i += 2; continue; }
			if (ch === '"') inDouble = false;
			i++;
			continue;
		}
		if (inTemplate) {
			if (ch === '\\') { i += 2; continue; }
			if (ch === '`') inTemplate = false;
			i++;
			continue;
		}
		if (ch === '/' && source[i + 1] === '/') {
			i += 2;
			while (i < len && source[i] !== '\n') i++;
			continue;
		}
		if (ch === '/' && source[i + 1] === '*') {
			i += 2;
			while (i < len && !(source[i] === '*' && source[i + 1] === '/')) i++;
			i = Math.min(len, i + 2);
			continue;
		}
		if (ch === "'") { inSingle = true; i++; continue; }
		if (ch === '"') { inDouble = true; i++; continue; }
		if (ch === '`') { inTemplate = true; i++; continue; }
		if (ch === '{') depth++;
		else if (ch === '}') {
			depth--;
			if (depth === 0) return i;
		}
		i++;
	}
	return -1;
}

// Convert a `function` declaration at or near `cursorLine` (0-based) into a `const name = (...) => { ... };` arrow function.
export function convertToArrowFunctionText(source: string, cursorLine = 0): { text: string; changed: boolean; functionName?: string } {
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const clampedLine = Math.max(0, Math.min(cursorLine, Math.max(0, lines.length - 1)));

	// Search at cursorLine, then upward up to 10 lines, then downward up to 5 lines
	const fnRegex = /^(\s*)(export\s+(?:default\s+)?)?(async\s+)?function\s+([A-Za-z_$][\w$]*)\s*(<[^>]+>)?\s*\(([^)]*)\)(\s*:\s*[^\{]+?)?\s*\{/;
	let targetLine = -1;
	let match: RegExpMatchArray | null = null;

	const candidateOrder: number[] = [clampedLine];
	for (let d = 1; d <= 10; d++) {
		if (clampedLine - d >= 0) candidateOrder.push(clampedLine - d);
	}
	for (let d = 1; d <= 5; d++) {
		if (clampedLine + d < lines.length) candidateOrder.push(clampedLine + d);
	}

	for (const lineIdx of candidateOrder) {
		const m = lines[lineIdx].match(fnRegex);
		if (m) {
			targetLine = lineIdx;
			match = m;
			break;
		}
	}

	if (targetLine < 0 || !match) {
		return { text: normalized, changed: false };
	}

	const indent = match[1] ?? '';
	const exportPrefix = match[2] ?? '';
	const asyncPrefix = match[3] ?? '';
	const fnName = match[4];
	const generics = match[5] ?? '';
	const params = match[6] ?? '';
	const returnType = (match[7] ?? '').trimEnd();

	const isDefaultExport = /\bdefault\b/.test(exportPrefix);
	const effectiveExport = isDefaultExport ? '' : exportPrefix;

	const replacementHeader = `${indent}${effectiveExport}const ${fnName} = ${asyncPrefix}${generics}(${params})${returnType} => {`;

	// Locate opening brace offset in full string so we can append `;` after the matching closing `}`
	let lineStartOffset = 0;
	for (let i = 0; i < targetLine; i++) {
		lineStartOffset += lines[i].length + 1;
	}
	const openBraceInLine = lines[targetLine].indexOf('{', match[0].length - 1);
	const openBraceGlobal = lineStartOffset + openBraceInLine;
	const closeBraceGlobal = findMatchingBrace(normalized, openBraceGlobal);

	const beforeHeader = normalized.slice(0, lineStartOffset);
	const afterHeader = normalized.slice(lineStartOffset + match[0].length);
	let updated = beforeHeader + replacementHeader + afterHeader;

	if (closeBraceGlobal >= 0) {
		const delta = replacementHeader.length - match[0].length;
		const adjustedClose = closeBraceGlobal + delta;
		const afterClose = updated.slice(adjustedClose + 1);
		if (!afterClose.startsWith(';')) {
			const suffix = isDefaultExport ? `;\n${indent}export default ${fnName};` : ';';
			updated = updated.slice(0, adjustedClose + 1) + suffix + afterClose;
		} else if (isDefaultExport) {
			updated = updated.slice(0, adjustedClose + 2) + `\n${indent}export default ${fnName};` + updated.slice(adjustedClose + 2);
		}
	}

	return { text: updated, changed: true, functionName: fnName };
}

function wrapReturnTypeInPromise(retType: string): string {
	const trimmed = retType.trim();
	if (!trimmed) return '';
	if (/^Promise\s*</.test(trimmed)) return trimmed;
	return `Promise<${trimmed}>`;
}

function unwrapReturnTypeFromPromise(retType: string): string {
	const trimmed = retType.trim();
	const m = trimmed.match(/^Promise\s*<\s*([\s\S]+?)\s*>$/);
	return m ? m[1].trim() : trimmed;
}

// Toggle `async` on a function declaration, arrow function, or class method at/near `cursorLine` (0-based),
// automatically wrapping or unwrapping `Promise<T>` return types.
export function toggleAsyncAwaitText(source: string, cursorLine = 0): { text: string; changed: boolean; isAsync?: boolean } {
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const clampedLine = Math.max(0, Math.min(cursorLine, Math.max(0, lines.length - 1)));

	const candidateOrder: number[] = [clampedLine];
	for (let d = 1; d <= 8; d++) {
		if (clampedLine - d >= 0) candidateOrder.push(clampedLine - d);
	}

	// 1. Standard function declaration
	const fnDeclRe = /^(\s*(?:export\s+(?:default\s+)?)?)(async\s+)?(function\s+[A-Za-z_$][\w$]*\s*(?:<[^>]+>)?\s*\([^)]*\))(\s*:\s*([^\{]+?))?(\s*\{.*)$/;
	// 2. Arrow function assignment: const foo = async (...) : Ret =>
	const arrowRe = /^(\s*(?:export\s+)?(?:const|let|var)\s+[A-Za-z_$][\w$]*\s*=\s*)(async\s+)?((?:<[^>]+>)?\s*\([^)]*\))(\s*:\s*([^=]+?))?(\s*=>.*)$/;
	// 3. Class method: public async fetch(id: string): Promise<User> {
	const methodRe = /^(\s*(?:(?:public|private|protected|static|override)\s+)*)(async\s+)?([A-Za-z_$][\w$]*\s*(?:<[^>]+>)?\s*\([^)]*\))(\s*:\s*([^\{]+?))?(\s*\{.*)$/;

	const controlKeywords = new Set(['if', 'for', 'while', 'switch', 'catch', 'with']);

	for (const lineIdx of candidateOrder) {
		const line = lines[lineIdx];

		const mFn = line.match(fnDeclRe);
		if (mFn) {
			const wasAsync = Boolean(mFn[2]);
			const nextAsync = wasAsync ? '' : 'async ';
			const rawRet = mFn[5]?.trim();
			const nextRet = rawRet
				? `: ${wasAsync ? unwrapReturnTypeFromPromise(rawRet) : wrapReturnTypeInPromise(rawRet)}`
				: '';
			lines[lineIdx] = `${mFn[1]}${nextAsync}${mFn[3]}${nextRet}${mFn[6]}`;
			return { text: lines.join('\n'), changed: true, isAsync: !wasAsync };
		}

		const mArrow = line.match(arrowRe);
		if (mArrow) {
			const wasAsync = Boolean(mArrow[2]);
			const nextAsync = wasAsync ? '' : 'async ';
			const rawRet = mArrow[5]?.trim();
			const nextRet = rawRet
				? `: ${wasAsync ? unwrapReturnTypeFromPromise(rawRet) : wrapReturnTypeInPromise(rawRet)}`
				: '';
			lines[lineIdx] = `${mArrow[1]}${nextAsync}${mArrow[3]}${nextRet}${mArrow[6]}`;
			return { text: lines.join('\n'), changed: true, isAsync: !wasAsync };
		}

		const mMethod = line.match(methodRe);
		if (mMethod) {
			const nameToken = mMethod[3].split(/[(<\s]/)[0];
			if (!controlKeywords.has(nameToken) && nameToken !== 'constructor') {
				const wasAsync = Boolean(mMethod[2]);
				const nextAsync = wasAsync ? '' : 'async ';
				const rawRet = mMethod[5]?.trim();
				const nextRet = rawRet
					? `: ${wasAsync ? unwrapReturnTypeFromPromise(rawRet) : wrapReturnTypeInPromise(rawRet)}`
					: '';
				lines[lineIdx] = `${mMethod[1]}${nextAsync}${mMethod[3]}${nextRet}${mMethod[6]}`;
				return { text: lines.join('\n'), changed: true, isAsync: !wasAsync };
			}
		}
	}

	return { text: normalized, changed: false };
}

export type TsConfigPreset = 'node-esm' | 'react-app' | 'library' | 'strict-ts5';

export function buildTsConfigTemplate(preset: TsConfigPreset = 'node-esm'): string {
	const templates: Record<TsConfigPreset, Record<string, unknown>> = {
		'node-esm': {
			compilerOptions: {
				target: 'ES2024',
				module: 'NodeNext',
				moduleResolution: 'NodeNext',
				lib: ['ES2024'],
				strict: true,
				esModuleInterop: true,
				skipLibCheck: true,
				forceConsistentCasingInFileNames: true,
				resolveJsonModule: true,
				isolatedModules: true,
				noUncheckedIndexedAccess: true,
				outDir: './dist',
				rootDir: './src',
			},
			include: ['src/**/*.ts'],
			exclude: ['node_modules', 'dist'],
		},
		'react-app': {
			compilerOptions: {
				target: 'ES2022',
				module: 'ESNext',
				moduleResolution: 'Bundler',
				lib: ['ES2022', 'DOM', 'DOM.Iterable'],
				jsx: 'react-jsx',
				strict: true,
				noEmit: true,
				isolatedModules: true,
				skipLibCheck: true,
				resolveJsonModule: true,
				allowImportingTsExtensions: true,
			},
			include: ['src'],
			exclude: ['node_modules', 'dist'],
		},
		library: {
			compilerOptions: {
				target: 'ES2022',
				module: 'NodeNext',
				moduleResolution: 'NodeNext',
				declaration: true,
				declarationMap: true,
				sourceMap: true,
				strict: true,
				verbatimModuleSyntax: true,
				isolatedModules: true,
				skipLibCheck: true,
				outDir: './dist',
				rootDir: './src',
			},
			include: ['src/**/*.ts'],
			exclude: ['node_modules', 'dist', '**/*.test.ts'],
		},
		'strict-ts5': {
			compilerOptions: {
				target: 'ESNext',
				module: 'NodeNext',
				moduleResolution: 'NodeNext',
				strict: true,
				erasableSyntaxOnly: true,
				verbatimModuleSyntax: true,
				noUncheckedIndexedAccess: true,
				exactOptionalPropertyTypes: true,
				noImplicitOverride: true,
				noEmit: true,
				skipLibCheck: true,
			},
			include: ['src/**/*.ts', 'test/**/*.ts'],
			exclude: ['node_modules', 'dist'],
		},
	};

	return JSON.stringify(templates[preset], null, 2) + '\n';
}
