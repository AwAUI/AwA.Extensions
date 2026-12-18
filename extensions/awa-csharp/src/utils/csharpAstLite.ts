// Zero-dependency C# 1..15 lexer & AST-lite structural parser.
// Accurately skips // comments, /// XML doc comments, /* */ comments, normal strings,
// verbatim @"..." strings, interpolated $"..." / $@"..." strings, and C# 11+ raw string literals """...""".

export interface CSharpUsingDirective {
	raw: string;
	lineStart: number;
	lineEnd: number;
	offsetStart: number;
	offsetEnd: number;
	isGlobal: boolean;
	isStatic: boolean;
	alias: string | null;
	target: string;
}

export interface CSharpNamespaceDecl {
	kind: 'file-scoped' | 'block-scoped';
	name: string;
	lineStart: number;
	lineEnd: number;
	headerOffsetStart: number;
	headerOffsetEnd: number;
	openBraceOffset: number | null;
	closeBraceOffset: number | null;
	closeBraceLine: number | null;
}

export interface CSharpParameterInfo {
	raw: string;
	modifiers: string[];
	type: string;
	name: string;
	defaultValue: string | null;
}

export interface CSharpMemberInfo {
	kind: 'field' | 'property' | 'method' | 'constructor' | 'event' | 'constant';
	name: string;
	type: string;
	modifiers: string[];
	isPublic: boolean;
	isStatic: boolean;
	isAsync: boolean;
	typeParameters: string[];
	parameters: CSharpParameterInfo[];
	signature: string;
	lineStart: number;
	lineEnd: number;
	offsetStart: number;
	offsetEnd: number;
	indent: string;
}

export interface CSharpTypeDecl {
	kind: 'class' | 'struct' | 'record' | 'record struct' | 'record class' | 'interface' | 'enum' | 'union';
	name: string;
	modifiers: string[];
	typeParameters: string[];
	baseTypes: string[];
	lineStart: number;
	lineEnd: number;
	headerOffsetStart: number;
	headerOffsetEnd: number;
	openBraceOffset: number | null;
	closeBraceOffset: number | null;
	indent: string;
	members: CSharpMemberInfo[];
}

export interface ParsedCSharpDocument {
	source: string;
	eol: '\r\n' | '\n';
	usings: CSharpUsingDirective[];
	namespaceDecl: CSharpNamespaceDecl | null;
	types: CSharpTypeDecl[];
	codeIdentifiers: Set<string>;
}

const CSHARP_MODIFIERS = new Set([
	'public', 'private', 'protected', 'internal', 'static', 'readonly', 'const',
	'volatile', 'extern', 'virtual', 'override', 'abstract', 'sealed', 'partial',
	'async', 'unsafe', 'safe', 'file', 'required', 'scoped', 'closed', 'new', 'ref',
]);

const NON_MEMBER_KEYWORDS = new Set([
	'if', 'else', 'for', 'foreach', 'while', 'do', 'switch', 'case', 'default',
	'return', 'yield', 'throw', 'try', 'catch', 'finally', 'using', 'lock',
	'checked', 'unchecked', 'fixed', 'namespace', 'class', 'struct', 'interface',
	'enum', 'record', 'union', 'get', 'set', 'init', 'add', 'remove',
]);

export function detectEol(source: string): '\r\n' | '\n' {
	return source.includes('\r\n') ? '\r\n' : '\n';
}

export function buildLineStarts(source: string): number[] {
	const starts = [0];
	for (let i = 0; i < source.length; i++) {
		if (source[i] === '\n') {
			starts.push(i + 1);
		}
	}
	return starts;
}

export function offsetToLine(lineStarts: number[], offset: number): number {
	let lo = 0;
	let hi = lineStarts.length - 1;
	while (lo <= hi) {
		const mid = (lo + hi) >>> 1;
		if (lineStarts[mid] <= offset) {
			lo = mid + 1;
		} else {
			hi = mid - 1;
		}
	}
	return Math.max(0, hi);
}

export function lineIndentAt(source: string, lineStarts: number[], line: number): string {
	const start = lineStarts[line] ?? 0;
	let end = start;
	while (end < source.length && (source[end] === ' ' || source[end] === '\t')) {
		end++;
	}
	return source.slice(start, end);
}

function isIdentStart(ch: string): boolean {
	return (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch === '_';
}

function isIdentPart(ch: string): boolean {
	return isIdentStart(ch) || (ch >= '0' && ch <= '9');
}

// Produces a same-length masked string where comments and string/char literal contents
// are replaced with spaces (preserving '\n' so line numbers & offsets match 1:1).
// For interpolated strings, code inside `{ ... }` expressions is preserved!
export function maskCommentsAndStrings(source: string): string {
	const chars = source.split('');
	const len = source.length;
	let i = 0;

	function blankRange(start: number, end: number): void {
		for (let k = start; k < end; k++) {
			if (chars[k] !== '\n' && chars[k] !== '\r') {
				chars[k] = ' ';
			}
		}
	}

	function scanInterpolated(startIdx: number, isVerbatim: boolean): number {
		let cur = startIdx;
		while (cur < len) {
			const c = source[cur];
			if (isVerbatim) {
				if (c === '"' && source[cur + 1] === '"') {
					blankRange(cur, cur + 2);
					cur += 2;
					continue;
				}
				if (c === '"') {
					blankRange(cur, cur + 1);
					return cur + 1;
				}
			} else {
				if (c === '\\') {
					blankRange(cur, Math.min(len, cur + 2));
					cur += 2;
					continue;
				}
				if (c === '"') {
					blankRange(cur, cur + 1);
					return cur + 1;
				}
			}
			if (c === '{' && source[cur + 1] === '{') {
				blankRange(cur, cur + 2);
				cur += 2;
				continue;
			}
			if (c === '}' && source[cur + 1] === '}') {
				blankRange(cur, cur + 2);
				cur += 2;
				continue;
			}
			if (c === '{') {
				blankRange(cur, cur + 1);
				cur++;
				let depth = 1;
				while (cur < len && depth > 0) {
					const ic = source[cur];
					if (ic === '"') {
						// nested normal string inside interpolation
						const endStr = scanSimpleString(cur);
						cur = endStr;
						continue;
					}
					if (ic === '\'') {
						const endCh = scanCharLiteral(cur);
						cur = endCh;
						continue;
					}
					if (ic === '{') depth++;
					else if (ic === '}') {
						depth--;
						if (depth === 0) {
							blankRange(cur, cur + 1);
							cur++;
							break;
						}
					}
					cur++;
				}
				continue;
			}
			blankRange(cur, cur + 1);
			cur++;
		}
		return cur;
	}

	function scanSimpleString(startQuote: number): number {
		blankRange(startQuote, startQuote + 1);
		let cur = startQuote + 1;
		while (cur < len) {
			const c = source[cur];
			if (c === '\\') {
				blankRange(cur, Math.min(len, cur + 2));
				cur += 2;
				continue;
			}
			blankRange(cur, cur + 1);
			cur++;
			if (c === '"') break;
		}
		return cur;
	}

	function scanCharLiteral(startQuote: number): number {
		blankRange(startQuote, startQuote + 1);
		let cur = startQuote + 1;
		while (cur < len) {
			const c = source[cur];
			if (c === '\\') {
				blankRange(cur, Math.min(len, cur + 2));
				cur += 2;
				continue;
			}
			blankRange(cur, cur + 1);
			cur++;
			if (c === '\'') break;
		}
		return cur;
	}

	while (i < len) {
		const c = source[i];
		const next = source[i + 1];

		// Line comment (// or ///)
		if (c === '/' && next === '/') {
			const start = i;
			i += 2;
			while (i < len && source[i] !== '\n') i++;
			blankRange(start, i);
			continue;
		}

		// Block comment (/* ... */)
		if (c === '/' && next === '*') {
			const start = i;
			i += 2;
			while (i < len && !(source[i] === '*' && source[i + 1] === '/')) i++;
			i = Math.min(len, i + 2);
			blankRange(start, i);
			continue;
		}

		// Raw interpolated string: $+ followed by """+
		if (c === '$') {
			let dollarCount = 0;
			while (source[i + dollarCount] === '$') dollarCount++;
			let quoteStart = i + dollarCount;
			let quoteCount = 0;
			while (source[quoteStart + quoteCount] === '"') quoteCount++;
			if (quoteCount >= 3) {
				const openEnd = quoteStart + quoteCount;
				blankRange(i, openEnd);
				const closingQuotes = '"'.repeat(quoteCount);
				const openBraceSeq = '{'.repeat(dollarCount);
				const closeBraceSeq = '}'.repeat(dollarCount);
				let cur = openEnd;
				while (cur < len) {
					if (source.startsWith(closingQuotes, cur)) {
						blankRange(cur, cur + quoteCount);
						cur += quoteCount;
						break;
					}
					if (source.startsWith(openBraceSeq, cur)) {
						blankRange(cur, cur + dollarCount);
						cur += dollarCount;
						while (cur < len && !source.startsWith(closeBraceSeq, cur)) {
							cur++;
						}
						if (source.startsWith(closeBraceSeq, cur)) {
							blankRange(cur, cur + dollarCount);
							cur += dollarCount;
						}
						continue;
					}
					blankRange(cur, cur + 1);
					cur++;
				}
				i = cur;
				continue;
			}
			// $@"..."
			if (dollarCount === 1 && source[i + 1] === '@' && source[i + 2] === '"') {
				blankRange(i, i + 3);
				i = scanInterpolated(i + 3, true);
				continue;
			}
			// $"..."
			if (dollarCount === 1 && source[i + 1] === '"') {
				blankRange(i, i + 2);
				i = scanInterpolated(i + 2, false);
				continue;
			}
		}

		// @$"..."
		if (c === '@' && next === '$' && source[i + 2] === '"') {
			blankRange(i, i + 3);
			i = scanInterpolated(i + 3, true);
			continue;
		}

		// Verbatim string @"..."
		if (c === '@' && next === '"') {
			blankRange(i, i + 2);
			i += 2;
			while (i < len) {
				if (source[i] === '"' && source[i + 1] === '"') {
					blankRange(i, i + 2);
					i += 2;
					continue;
				}
				const ch = source[i];
				blankRange(i, i + 1);
				i++;
				if (ch === '"') break;
			}
			continue;
		}

		// Raw non-interpolated string """..."""
		if (c === '"' && next === '"' && source[i + 2] === '"') {
			let quoteCount = 3;
			while (source[i + quoteCount] === '"') quoteCount++;
			const closing = '"'.repeat(quoteCount);
			const start = i;
			i += quoteCount;
			const closeIdx = source.indexOf(closing, i);
			i = closeIdx >= 0 ? closeIdx + quoteCount : len;
			blankRange(start, i);
			continue;
		}

		// Normal string "..."
		if (c === '"') {
			i = scanSimpleString(i);
			continue;
		}

		// Char literal '...'
		if (c === '\'') {
			i = scanCharLiteral(i);
			continue;
		}

		i++;
	}

	return chars.join('');
}

export function findMatchingBrace(masked: string, openBraceOffset: number): number {
	let depth = 0;
	for (let i = openBraceOffset; i < masked.length; i++) {
		const c = masked[i];
		if (c === '{') depth++;
		else if (c === '}') {
			depth--;
			if (depth === 0) return i;
		}
	}
	return -1;
}

function splitTopLevelCommas(text: string): string[] {
	const parts: string[] = [];
	let cur = '';
	let angle = 0;
	let paren = 0;
	let bracket = 0;
	let brace = 0;
	for (let i = 0; i < text.length; i++) {
		const c = text[i];
		if (c === '<') angle++;
		else if (c === '>') angle = Math.max(0, angle - 1);
		else if (c === '(') paren++;
		else if (c === ')') paren = Math.max(0, paren - 1);
		else if (c === '[') bracket++;
		else if (c === ']') bracket = Math.max(0, bracket - 1);
		else if (c === '{') brace++;
		else if (c === '}') brace = Math.max(0, brace - 1);
		else if (c === ',' && angle === 0 && paren === 0 && bracket === 0 && brace === 0) {
			if (cur.trim()) parts.push(cur.trim());
			cur = '';
			continue;
		}
		cur += c;
	}
	if (cur.trim()) parts.push(cur.trim());
	return parts;
}

export function parseParameters(rawParams: string): CSharpParameterInfo[] {
	if (!rawParams.trim()) return [];
	const parts = splitTopLevelCommas(rawParams);
	const params: CSharpParameterInfo[] = [];

	for (const part of parts) {
		// Remove leading attributes [NotNull] etc.
		const cleaned = part.replace(/^\s*(?:\[[^\]]*\]\s*)+/, '').trim();
		if (!cleaned) continue;

		let defaultValue: string | null = null;
		let beforeEq = cleaned;
		// Find top-level '='
		let angle = 0;
		let paren = 0;
		for (let i = 0; i < cleaned.length; i++) {
			const c = cleaned[i];
			if (c === '<') angle++;
			else if (c === '>') angle = Math.max(0, angle - 1);
			else if (c === '(') paren++;
			else if (c === ')') paren = Math.max(0, paren - 1);
			else if (c === '=' && cleaned[i + 1] !== '>' && angle === 0 && paren === 0) {
				beforeEq = cleaned.slice(0, i).trim();
				defaultValue = cleaned.slice(i + 1).trim();
				break;
			}
		}

		const modifiers: string[] = [];
		let rest = beforeEq;
		const modRe = /^(this|params|ref\s+readonly|ref|out|in|scoped)\s+/;
		let mm: RegExpExecArray | null;
		while ((mm = modRe.exec(rest)) !== null) {
			modifiers.push(mm[1].replace(/\s+/g, ' '));
			rest = rest.slice(mm[0].length).trim();
		}

		const lastSpace = rest.lastIndexOf(' ');
		if (lastSpace <= 0) {
			continue;
		}
		const type = rest.slice(0, lastSpace).trim();
		const name = rest.slice(lastSpace + 1).trim();
		params.push({ raw: part, modifiers, type, name, defaultValue });
	}
	return params;
}

function parseGenericParams(rawGeneric: string | undefined): string[] {
	if (!rawGeneric) return [];
	return splitTopLevelCommas(rawGeneric)
		.map(p => p.replace(/^(?:in|out)\s+/, '').trim())
		.filter(Boolean);
}

function parseTypeMembers(
	source: string,
	masked: string,
	lineStarts: number[],
	typeName: string,
	bodyStart: number,
	bodyEnd: number
): CSharpMemberInfo[] {
	const members: CSharpMemberInfo[] = [];
	let i = bodyStart + 1;
	let depth = 0;

	while (i < bodyEnd) {
		// Skip whitespace
		while (i < bodyEnd && /\s/.test(masked[i])) i++;
		if (i >= bodyEnd) break;

		// Skip preprocessor directives lines
		if (masked[i] === '#') {
			while (i < bodyEnd && masked[i] !== '\n') i++;
			continue;
		}

		// Skip attributes at depth 0: [...]
		if (depth === 0 && masked[i] === '[') {
			let b = 1;
			i++;
			while (i < bodyEnd && b > 0) {
				if (masked[i] === '[') b++;
				else if (masked[i] === ']') b--;
				i++;
			}
			continue;
		}

		const stmtStart = i;
		let parenDepth = 0;
		let angleDepth = 0;
		let seenOpenBrace = -1;
		let stmtEnd = -1;

		while (i < bodyEnd) {
			const c = masked[i];
			if (c === '(') parenDepth++;
			else if (c === ')') parenDepth = Math.max(0, parenDepth - 1);
			else if (c === '<') angleDepth++;
			else if (c === '>') angleDepth = Math.max(0, angleDepth - 1);
			else if (c === '{' && parenDepth === 0) {
				seenOpenBrace = i;
				const close = findMatchingBrace(masked, i);
				if (close < 0 || close > bodyEnd) {
					i = bodyEnd;
					stmtEnd = bodyEnd;
					break;
				}
				i = close + 1;
				// Property initializer after `{ get; set; } = ...;`
				let afterWs = i;
				while (afterWs < bodyEnd && /\s/.test(masked[afterWs])) afterWs++;
				if (masked[afterWs] === '=') {
					while (afterWs < bodyEnd && masked[afterWs] !== ';') afterWs++;
					i = Math.min(bodyEnd, afterWs + 1);
				}
				stmtEnd = i;
				break;
			} else if (c === ';' && parenDepth === 0) {
				i++;
				stmtEnd = i;
				break;
			}
			i++;
		}

		if (stmtEnd <= stmtStart) continue;
		const headerSliceEnd = seenOpenBrace >= 0 ? seenOpenBrace : stmtEnd - 1;
		const headerRaw = source.slice(stmtStart, headerSliceEnd).trim();
		const headerMasked = masked.slice(stmtStart, headerSliceEnd).trim();
		if (!headerMasked) continue;

		// Skip nested type declarations in member listing
		if (/\b(class|struct|interface|enum|record|union|delegate)\b/.test(headerMasked)) {
			continue;
		}

		const lineStart = offsetToLine(lineStarts, stmtStart);
		const lineEnd = offsetToLine(lineStarts, Math.max(stmtStart, stmtEnd - 1));
		const indent = lineIndentAt(source, lineStarts, lineStart);

		// Clean leading comments/attributes from headerRaw for signature parsing
		const cleanHeader = headerRaw
			.replace(/^\s*(?:\/\/\/?[^\n]*\n\s*|\/\*[\s\S]*?\*\/\s*)+/g, '')
			.replace(/^\s*(?:\[[^\]]*\]\s*)+/g, '')
			.replace(/\s+/g, ' ')
			.trim();
		if (!cleanHeader) continue;

		// Extract leading modifiers
		const tokens = cleanHeader.split(/\s+/);
		const modifiers: string[] = [];
		let idx = 0;
		while (idx < tokens.length && CSHARP_MODIFIERS.has(tokens[idx])) {
			modifiers.push(tokens[idx]);
			idx++;
		}
		const rest = tokens.slice(idx).join(' ');
		if (!rest) continue;

		const isPublic = modifiers.includes('public');
		const isStatic = modifiers.includes('static');
		const isAsync = modifiers.includes('async');

		// Event: event Handler Name;
		const eventMatch = rest.match(/^event\s+(.+?)\s+([A-Za-z_@][\w]*)$/);
		if (eventMatch) {
			members.push({
				kind: 'event',
				name: eventMatch[2],
				type: eventMatch[1].trim(),
				modifiers,
				isPublic,
				isStatic,
				isAsync: false,
				typeParameters: [],
				parameters: [],
				signature: `event ${eventMatch[1].trim()} ${eventMatch[2]};`,
				lineStart,
				lineEnd,
				offsetStart: stmtStart,
				offsetEnd: stmtEnd,
				indent,
			});
			continue;
		}

		// Constructor: TypeName(...)
		const ctorMatch = rest.match(new RegExp(`^${typeName}\\s*\\(([\\s\\S]*?)\\)(?:\\s*:\\s*(?:base|this)[\\s\\S]*)?$`));
		if (ctorMatch && !modifiers.includes('static')) {
			const params = parseParameters(ctorMatch[1]);
			members.push({
				kind: 'constructor',
				name: typeName,
				type: typeName,
				modifiers,
				isPublic,
				isStatic: false,
				isAsync: false,
				typeParameters: [],
				parameters: params,
				signature: `${typeName}(${ctorMatch[1].trim()})`,
				lineStart,
				lineEnd,
				offsetStart: stmtStart,
				offsetEnd: stmtEnd,
				indent,
			});
			continue;
		}

		// Method: ReturnType Name<T>(params) [where ...] [=> ...]
		const exprSplit = rest.split('=>');
		const beforeArrow = exprSplit[0].trim();
		const methodMatch = beforeArrow.match(/^(.+?)\s+([A-Za-z_@][\w]*)(?:<([^>]+)>)?\s*\(([\s\S]*?)\)(?:\s+where\b[\s\S]*)?$/);
		if (methodMatch && !NON_MEMBER_KEYWORDS.has(methodMatch[2]) && !beforeArrow.includes('=')) {
			const retType = methodMatch[1].trim();
			const methodName = methodMatch[2];
			const typeParams = parseGenericParams(methodMatch[3]);
			const params = parseParameters(methodMatch[4]);
			const genericSuffix = typeParams.length > 0 ? `<${typeParams.join(', ')}>` : '';
			const paramText = methodMatch[4].trim();
			members.push({
				kind: 'method',
				name: methodName,
				type: retType,
				modifiers,
				isPublic,
				isStatic,
				isAsync,
				typeParameters: typeParams,
				parameters: params,
				signature: `${retType} ${methodName}${genericSuffix}(${paramText});`,
				lineStart,
				lineEnd,
				offsetStart: stmtStart,
				offsetEnd: stmtEnd,
				indent,
			});
			continue;
		}

		// Property (block `{ get; set; }` or expression-bodied `Type Prop => expr;`)
		const isExprProp = exprSplit.length > 1 && !beforeArrow.includes('(');
		if (seenOpenBrace >= 0 || isExprProp) {
			const propMatch = beforeArrow.match(/^(.+?)\s+([A-Za-z_@][\w]*)$/);
			if (propMatch && !NON_MEMBER_KEYWORDS.has(propMatch[2])) {
				const propType = propMatch[1].trim();
				const propName = propMatch[2];
				let accessors = '{ get; }';
				if (seenOpenBrace >= 0) {
					const bodyText = masked.slice(seenOpenBrace, stmtEnd);
					const hasGet = /\bget\b/.test(bodyText);
					const hasSet = /\bset\b/.test(bodyText) && !/\bprivate\s+set\b/.test(bodyText);
					const hasInit = /\binit\b/.test(bodyText);
					if (hasGet && hasSet) accessors = '{ get; set; }';
					else if (hasGet && hasInit) accessors = '{ get; init; }';
					else if (hasGet) accessors = '{ get; }';
					else if (hasSet) accessors = '{ set; }';
				}
				members.push({
					kind: 'property',
					name: propName,
					type: propType,
					modifiers,
					isPublic,
					isStatic,
					isAsync: false,
					typeParameters: [],
					parameters: [],
					signature: `${propType} ${propName} ${accessors}`,
					lineStart,
					lineEnd,
					offsetStart: stmtStart,
					offsetEnd: stmtEnd,
					indent,
				});
				continue;
			}
		}

		// Field or constant: [modifiers] Type name [= init];
		const fieldBeforeEq = beforeArrow.split('=')[0].trim();
		const fieldMatch = fieldBeforeEq.match(/^(.+?)\s+([A-Za-z_@][\w]*)$/);
		if (fieldMatch && !NON_MEMBER_KEYWORDS.has(fieldMatch[2]) && !fieldBeforeEq.includes('(')) {
			const isConst = modifiers.includes('const');
			members.push({
				kind: isConst ? 'constant' : 'field',
				name: fieldMatch[2],
				type: fieldMatch[1].trim(),
				modifiers,
				isPublic,
				isStatic: isStatic || isConst,
				isAsync: false,
				typeParameters: [],
				parameters: [],
				signature: `${fieldMatch[1].trim()} ${fieldMatch[2]};`,
				lineStart,
				lineEnd,
				offsetStart: stmtStart,
				offsetEnd: stmtEnd,
				indent,
			});
		}
	}

	return members;
}

export function sliceLineFromStarts(text: string, lineStarts: number[], lineIndex: number): string {
	if (lineIndex < 0 || lineIndex >= lineStarts.length) return '';
	const start = lineStarts[lineIndex];
	let end = lineIndex + 1 < lineStarts.length ? lineStarts[lineIndex + 1] - 1 : text.length;
	if (end > start && text[end - 1] === '\r') {
		end--;
	}
	return end <= start ? '' : text.slice(start, end);
}

export function parseCSharpDocumentForDiscovery(source: string): {
	parsed: ParsedCSharpDocument;
	masked: string;
	lineStarts: number[];
} {
	return parseCSharpDocumentInternal(source, false);
}

export function parseCSharpDocument(source: string): ParsedCSharpDocument {
	return parseCSharpDocumentInternal(source, true).parsed;
}

function parseCSharpDocumentInternal(
	source: string,
	collectCodeIdentifiers: boolean
): {
	parsed: ParsedCSharpDocument;
	masked: string;
	lineStarts: number[];
} {
	const eol = detectEol(source);
	const lineStarts = buildLineStarts(source);
	const masked = maskCommentsAndStrings(source);

	// 1. Parse top-level using directives (excluding `using var ...` and `using (...)`)
	const usings: CSharpUsingDirective[] = [];
	const usingRe = /(^|\n)[ \t]*(?:(global)[ \t]+)?using[ \t]+(?:(static)[ \t]+)?(?:([A-Za-z_@][\w]*)[ \t]*=[ \t]*)?([A-Za-z_@][\w.<>, ?[\]]*)[ \t]*;/g;
	let m: RegExpExecArray | null;
	while ((m = usingRe.exec(masked)) !== null) {
		const matchStart = m.index + (m[1] ? m[1].length : 0);
		const matchEnd = m.index + m[0].length;
		const isGlobal = Boolean(m[2]);
		const isStatic = Boolean(m[3]);
		const alias = m[4] ?? null;
		const target = m[5].trim();
		// Exclude `using var x = ...;` or `using Foo x = ...;` (local using declaration inside method)
		if (target === 'var' || /\s+[A-Za-z_@][\w]*\s*=/.test(m[0]) && !alias) {
			continue;
		}
		// Ensure this using is not deeply nested inside a method body (brace depth <= 1 for block namespace)
		let braceDepth = 0;
		for (let k = 0; k < matchStart; k++) {
			if (masked[k] === '{') braceDepth++;
			else if (masked[k] === '}') braceDepth--;
		}
		if (braceDepth > 1) continue;

		usings.push({
			raw: source.slice(matchStart, matchEnd).trim(),
			lineStart: offsetToLine(lineStarts, matchStart),
			lineEnd: offsetToLine(lineStarts, matchEnd),
			offsetStart: matchStart,
			offsetEnd: matchEnd,
			isGlobal,
			isStatic,
			alias,
			target,
		});
	}

	// 2. Parse namespace declaration (file-scoped or block-scoped)
	let namespaceDecl: CSharpNamespaceDecl | null = null;
	const nsRe = /(^|\n)[ \t]*namespace[ \t]+([A-Za-z_@][\w.]*)\s*(;|\{)/g;
	const nsMatch = nsRe.exec(masked);
	if (nsMatch) {
		const headerOffsetStart = nsMatch.index + (nsMatch[1] ? nsMatch[1].length : 0);
		const headerOffsetEnd = nsMatch.index + nsMatch[0].length;
		const nsName = nsMatch[2];
		const delimiter = nsMatch[3];
		if (delimiter === ';') {
			namespaceDecl = {
				kind: 'file-scoped',
				name: nsName,
				lineStart: offsetToLine(lineStarts, headerOffsetStart),
				lineEnd: offsetToLine(lineStarts, headerOffsetEnd),
				headerOffsetStart,
				headerOffsetEnd,
				openBraceOffset: null,
				closeBraceOffset: null,
				closeBraceLine: null,
			};
		} else {
			const openBraceOffset = headerOffsetEnd - 1;
			const closeBraceOffset = findMatchingBrace(masked, openBraceOffset);
			namespaceDecl = {
				kind: 'block-scoped',
				name: nsName,
				lineStart: offsetToLine(lineStarts, headerOffsetStart),
				lineEnd: closeBraceOffset >= 0 ? offsetToLine(lineStarts, closeBraceOffset) : offsetToLine(lineStarts, headerOffsetEnd),
				headerOffsetStart,
				headerOffsetEnd,
				openBraceOffset,
				closeBraceOffset: closeBraceOffset >= 0 ? closeBraceOffset : null,
				closeBraceLine: closeBraceOffset >= 0 ? offsetToLine(lineStarts, closeBraceOffset) : null,
			};
		}
	}

	// 3. Parse type declarations
	const types: CSharpTypeDecl[] = [];
	const typeRe = /(^|\n)([ \t]*)((?:(?:public|private|protected|internal|static|abstract|sealed|partial|readonly|ref|file|closed|unsafe|new)\s+)*)(record\s+struct|record\s+class|class|struct|interface|enum|record|union)\s+([A-Za-z_@][\w]*)(?:<([^>]+)>)?(?:\s*\([^)]*\))?(?:\s*:\s*([^{;]+?))?\s*(\{|;)/g;
	while ((m = typeRe.exec(masked)) !== null) {
		const leadingOffset = m.index + (m[1] ? m[1].length : 0);
		const indent = m[2] ?? '';
		const modStr = (m[3] ?? '').trim();
		const modifiers = modStr ? modStr.split(/\s+/) : [];
		const kind = m[4].replace(/\s+/g, ' ') as CSharpTypeDecl['kind'];
		const name = m[5];
		const typeParameters = parseGenericParams(m[6]);
		const baseListRaw = m[7] ? m[7].replace(/\bwhere\b[\s\S]*$/, '').trim() : '';
		const baseTypes = baseListRaw
			? splitTopLevelCommas(baseListRaw).map(b => b.replace(/\([^)]*\)$/, '').trim()).filter(Boolean)
			: [];
		const delim = m[8];
		const headerOffsetEnd = m.index + m[0].length;
		const lineStart = offsetToLine(lineStarts, leadingOffset);

		if (delim === '{') {
			const openBraceOffset = headerOffsetEnd - 1;
			const closeBraceOffset = findMatchingBrace(masked, openBraceOffset);
			const endOffset = closeBraceOffset >= 0 ? closeBraceOffset : headerOffsetEnd;
			const members = closeBraceOffset >= 0
				? parseTypeMembers(source, masked, lineStarts, name, openBraceOffset, closeBraceOffset)
				: [];
			types.push({
				kind,
				name,
				modifiers,
				typeParameters,
				baseTypes,
				lineStart,
				lineEnd: offsetToLine(lineStarts, endOffset),
				headerOffsetStart: leadingOffset,
				headerOffsetEnd,
				openBraceOffset,
				closeBraceOffset: closeBraceOffset >= 0 ? closeBraceOffset : null,
				indent,
				members,
			});
		} else {
			types.push({
				kind,
				name,
				modifiers,
				typeParameters,
				baseTypes,
				lineStart,
				lineEnd: offsetToLine(lineStarts, headerOffsetEnd),
				headerOffsetStart: leadingOffset,
				headerOffsetEnd,
				openBraceOffset: null,
				closeBraceOffset: null,
				indent,
				members: [],
			});
		}
	}

	// 4. Collect code identifiers outside `using` directives (for unused-using analysis)
	const codeIdentifiers = new Set<string>();
	if (collectCodeIdentifiers) {
		const maskedChars = masked.split('');
		for (const u of usings) {
			for (let k = u.offsetStart; k < u.offsetEnd; k++) {
				if (maskedChars[k] !== '\n') maskedChars[k] = ' ';
			}
		}
		const codeOnly = maskedChars.join('');
		const idRe = /\b[A-Za-z_][A-Za-z0-9_]*\b/g;
		while ((m = idRe.exec(codeOnly)) !== null) {
			codeIdentifiers.add(m[0]);
		}
	}

	return {
		parsed: {
			source,
			eol,
			usings,
			namespaceDecl,
			types,
			codeIdentifiers,
		},
		masked,
		lineStarts,
	};
}

export function extractIdentifierAtPosition(source: string, line: number, character: number): string | null {
	const lines = source.split(/\r?\n/);
	const text = lines[line] ?? '';
	if (!text) return null;
	let pos = Math.min(Math.max(0, character), text.length);
	if (pos > 0 && (pos === text.length || !isIdentPart(text[pos])) && isIdentPart(text[pos - 1])) {
		pos--;
	}
	if (pos >= text.length || !isIdentPart(text[pos])) {
		return null;
	}
	let start = pos;
	while (start > 0 && isIdentPart(text[start - 1])) start--;
	let end = pos + 1;
	while (end < text.length && isIdentPart(text[end])) end++;
	const word = text.slice(start, end);
	return isIdentStart(word[0] ?? '') ? word : null;
}

export function findEnclosingType(doc: ParsedCSharpDocument, line: number): CSharpTypeDecl | null {
	let best: CSharpTypeDecl | null = null;
	for (const t of doc.types) {
		if (line >= t.lineStart && line <= t.lineEnd) {
			if (!best || (t.lineEnd - t.lineStart) < (best.lineEnd - best.lineStart)) {
				best = t;
			}
		}
	}
	return best ?? doc.types[0] ?? null;
}
