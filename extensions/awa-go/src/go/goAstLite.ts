// Pure TypeScript Go AST-lite analyzer & code transformer:
// - Go struct & field parser + automatic Struct Tags generator (`json:"snake_case"`, etc.)
// - Go test/benchmark/fuzz/subtest discovery & enclosing test lookup for testAtCursor

import type { StructTagCaseStyle } from '../host/vscodeSafe.ts';

export interface GoStructField {
	name: string;
	typeExpr: string;
	rawTag: string | null;
	hasTag: boolean;
	line: number; // 0-based
	isEmbedded: boolean;
	isExported: boolean;
	trailingComment: string;
}

export interface GoStructInfo {
	name: string;
	startLine: number; // 0-based line of `type Name struct {`
	endLine: number;   // 0-based line of closing `}`
	fields: GoStructField[];
}

export interface AddStructTagsOptions {
	cursorLine?: number;
	tagKey?: string;
	style?: StructTagCaseStyle;
	omitempty?: boolean;
	includeUnexported?: boolean;
	overwriteExisting?: boolean;
	allStructs?: boolean;
}

export interface AddedStructTagEntry {
	structName: string;
	fieldName: string;
	tagKey: string;
	tagValue: string;
	line: number; // 0-based
}

export interface AddStructTagsResult {
	changed: boolean;
	text: string;
	updatedFields: number;
	structsUpdated: string[];
	fields: AddedStructTagEntry[];
}

export interface GoSubtestInfo {
	name: string;
	startLine: number; // 0-based
	endLine: number;   // 0-based
}

export interface GoTestFunctionInfo {
	name: string;
	kind: 'test' | 'benchmark' | 'fuzz' | 'example';
	startLine: number; // 0-based
	endLine: number;   // 0-based
	subtests: GoSubtestInfo[];
}

export interface GoTestAtCursorResult {
	test: GoTestFunctionInfo;
	subtest: GoSubtestInfo | null;
	runPattern: string;
}

export function splitGoIdentifierWords(name: string): string[] {
	const cleaned = name.replace(/^_+/, '').replace(/_+$/, '');
	if (!cleaned) return [];
	const separated = cleaned
		.replace(/([A-Z]+)([A-Z][a-z])/g, '$1_$2')
		.replace(/([a-z0-9])([A-Z])/g, '$1_$2')
		.replace(/[-\s]+/g, '_');
	return separated
		.split('_')
		.map(w => w.trim().toLowerCase())
		.filter(Boolean);
}

export function toSnakeCase(name: string): string {
	return splitGoIdentifierWords(name).join('_');
}

export function convertFieldName(name: string, style: StructTagCaseStyle = 'snake_case'): string {
	const words = splitGoIdentifierWords(name);
	if (words.length === 0) return name.toLowerCase();
	if (style === 'snake_case') {
		return words.join('_');
	}
	if (style === 'kebab-case') {
		return words.join('-');
	}
	if (style === 'camelCase') {
		return words[0] + words.slice(1).map(w => w[0].toUpperCase() + w.slice(1)).join('');
	}
	// pascalCase
	return words.map(w => w[0].toUpperCase() + w.slice(1)).join('');
}

function splitCodeAndLineComment(line: string): { code: string; comment: string } {
	let inDouble = false;
	let inRaw = false;
	let inRune = false;
	for (let i = 0; i < line.length; i++) {
		const ch = line[i];
		if (inDouble) {
			if (ch === '\\') { i++; continue; }
			if (ch === '"') inDouble = false;
			continue;
		}
		if (inRaw) {
			if (ch === '`') inRaw = false;
			continue;
		}
		if (inRune) {
			if (ch === '\\') { i++; continue; }
			if (ch === '\'') inRune = false;
			continue;
		}
		if (ch === '"') { inDouble = true; continue; }
		if (ch === '`') { inRaw = true; continue; }
		if (ch === '\'') { inRune = true; continue; }
		if (ch === '/' && line[i + 1] === '/') {
			return { code: line.slice(0, i), comment: line.slice(i) };
		}
	}
	return { code: line, comment: '' };
}

function countBracesOutsideLiterals(
	line: string,
	state: { inBlockComment: boolean; inRawString: boolean }
): { opens: number; closes: number } {
	let opens = 0;
	let closes = 0;
	let inDouble = false;
	let inRune = false;
	for (let i = 0; i < line.length; i++) {
		const ch = line[i];
		const next = line[i + 1];

		if (state.inBlockComment) {
			if (ch === '*' && next === '/') {
				state.inBlockComment = false;
				i++;
			}
			continue;
		}
		if (state.inRawString) {
			if (ch === '`') state.inRawString = false;
			continue;
		}
		if (inDouble) {
			if (ch === '\\') { i++; continue; }
			if (ch === '"') inDouble = false;
			continue;
		}
		if (inRune) {
			if (ch === '\\') { i++; continue; }
			if (ch === '\'') inRune = false;
			continue;
		}

		if (ch === '/' && next === '/') {
			break;
		}
		if (ch === '/' && next === '*') {
			state.inBlockComment = true;
			i++;
			continue;
		}
		if (ch === '"') { inDouble = true; continue; }
		if (ch === '`') { state.inRawString = true; continue; }
		if (ch === '\'') { inRune = true; continue; }
		if (ch === '{') opens++;
		else if (ch === '}') closes++;
	}
	return { opens, closes };
}

function findMatchingClosingBraceLine(lines: string[], startLine: number): number {
	const state = { inBlockComment: false, inRawString: false };
	let depth = 0;
	let sawOpen = false;
	for (let i = startLine; i < lines.length; i++) {
		const { opens, closes } = countBracesOutsideLiterals(lines[i], state);
		if (opens > 0) sawOpen = true;
		depth += opens - closes;
		if (sawOpen && depth <= 0) {
			return i;
		}
	}
	return lines.length - 1;
}

function parseStructFieldLine(lineText: string, lineIndex: number): GoStructField | null {
	const { code, comment } = splitCodeAndLineComment(lineText);
	const trimmed = code.trim();
	if (!trimmed || trimmed.startsWith('/*') || trimmed.startsWith('*') || trimmed === '{' || trimmed === '}') {
		return null;
	}

	// Extract optional trailing backtick struct tag
	let rawTag: string | null = null;
	let withoutTag = trimmed;
	const backtickTagMatch = trimmed.match(/^(.*?)(\s+`[^`]*`)$/);
	if (backtickTagMatch) {
		withoutTag = backtickTagMatch[1].trim();
		rawTag = backtickTagMatch[2].trim();
	}

	// Embedded field check: single token like `BaseModel`, `*sync.Mutex`, `pkg.Type[T]`
	const fieldMatch = withoutTag.match(/^([A-Za-z_][A-Za-z0-9_]*)\s+(.+)$/);
	if (!fieldMatch) {
		// Embedded / anonymous field
		const embeddedName = withoutTag.replace(/^\*/, '').split('.').pop()?.replace(/\[.*\]$/, '') ?? withoutTag;
		return {
			name: embeddedName,
			typeExpr: withoutTag,
			rawTag,
			hasTag: rawTag !== null,
			line: lineIndex,
			isEmbedded: true,
			isExported: /^[A-Z]/.test(embeddedName),
			trailingComment: comment.trim(),
		};
	}

	const namePart = fieldMatch[1];
	const typePart = fieldMatch[2].trim();
	// Multi-name field declarations like `First, Last string` -> skip direct single-field tagging
	if (namePart.includes(',') || typePart.startsWith(',')) {
		return null;
	}

	return {
		name: namePart,
		typeExpr: typePart,
		rawTag,
		hasTag: rawTag !== null,
		line: lineIndex,
		isEmbedded: false,
		isExported: /^[A-Z]/.test(namePart),
		trailingComment: comment.trim(),
	};
}

export function parseGoStructs(source: string): GoStructInfo[] {
	const lines = source.replace(/\r\n/g, '\n').split('\n');
	const structs: GoStructInfo[] = [];

	for (let i = 0; i < lines.length; i++) {
		const { code } = splitCodeAndLineComment(lines[i]);
		const structHeader = code.match(/^\s*(?:type\s+)?([A-Za-z_][A-Za-z0-9_]*)(?:\s*\[[^\]]+\])?\s+struct\s*\{/);
		if (!structHeader) continue;

		// Ensure this is a `type Name struct {` or inside a `type ( ... )` block
		const isExplicitType = /^\s*type\s+/.test(code);
		const isTypeGroupEntry = !isExplicitType && i > 0 && lines.slice(Math.max(0, i - 15), i).some(l => /^\s*type\s*\(/.test(l));
		if (!isExplicitType && !isTypeGroupEntry) continue;

		const name = structHeader[1];
		const endLine = findMatchingClosingBraceLine(lines, i);
		const fields: GoStructField[] = [];

		// Parse direct top-level fields of this struct (depth === 1)
		const state = { inBlockComment: false, inRawString: false };
		const headerDelta = countBracesOutsideLiterals(lines[i], state);
		let depth = headerDelta.opens - headerDelta.closes;

		for (let j = i + 1; j < endLine; j++) {
			const beforeDepth = depth;
			const delta = countBracesOutsideLiterals(lines[j], state);
			if (beforeDepth === 1 && !state.inBlockComment) {
				const field = parseStructFieldLine(lines[j], j);
				if (field) {
					fields.push(field);
				}
			}
			depth += delta.opens - delta.closes;
		}

		structs.push({
			name,
			startLine: i,
			endLine,
			fields,
		});
	}

	return structs;
}

function escapeRegExp(str: string): string {
	return str.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

function hasTagKey(rawTag: string, tagKey: string): boolean {
	const inner = rawTag.startsWith('`') && rawTag.endsWith('`') ? rawTag.slice(1, -1) : rawTag;
	const rx = new RegExp(`(?:^|\\s)${escapeRegExp(tagKey)}:"[^"]*"`);
	return rx.test(inner);
}

function mergeOrReplaceTag(rawTag: string, tagKey: string, tagValue: string, overwriteExisting: boolean): string | null {
	const inner = rawTag.startsWith('`') && rawTag.endsWith('`') ? rawTag.slice(1, -1) : rawTag;
	const rx = new RegExp(`((?:^|\\s))${escapeRegExp(tagKey)}:"[^"]*"`);
	if (rx.test(inner)) {
		if (!overwriteExisting) {
			return null;
		}
		const replaced = inner.replace(rx, `$1${tagKey}:"${tagValue}"`);
		return `\`${replaced.trim()}\``;
	}
	const combined = inner.trim() ? `${inner.trim()} ${tagKey}:"${tagValue}"` : `${tagKey}:"${tagValue}"`;
	return `\`${combined}\``;
}

export function addStructTagsToText(source: string, options: AddStructTagsOptions = {}): AddStructTagsResult {
	const eol = source.includes('\r\n') ? '\r\n' : '\n';
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const tagKey = (options.tagKey ?? 'json').trim() || 'json';
	const style: StructTagCaseStyle = options.style ?? 'snake_case';
	const omitempty = Boolean(options.omitempty);
	const includeUnexported = Boolean(options.includeUnexported);
	const overwriteExisting = Boolean(options.overwriteExisting);

	const allStructs = parseGoStructs(normalized);
	if (allStructs.length === 0) {
		return {
			changed: false,
			text: source,
			updatedFields: 0,
			structsUpdated: [],
			fields: [],
		};
	}

	let targetStructs = allStructs;
	if (!options.allStructs && typeof options.cursorLine === 'number') {
		const enclosing = allStructs.filter(s => options.cursorLine! >= s.startLine && options.cursorLine! <= s.endLine);
		if (enclosing.length > 0) {
			targetStructs = enclosing;
		}
	}

	const addedFields: AddedStructTagEntry[] = [];
	const updatedStructSet = new Set<string>();

	for (const st of targetStructs) {
		for (const field of st.fields) {
			if (field.isEmbedded) continue;
			if (!field.isExported && !includeUnexported) continue;

			const baseVal = convertFieldName(field.name, style);
			const tagValue = omitempty ? `${baseVal},omitempty` : baseVal;
			const origLine = lines[field.line];
			const { code, comment } = splitCodeAndLineComment(origLine);
			const codeTrimmedEnd = code.trimEnd();
			const commentPart = comment ? ` ${comment.trim()}` : '';

			if (field.rawTag) {
				if (hasTagKey(field.rawTag, tagKey) && !overwriteExisting) {
					continue;
				}
				const nextTag = mergeOrReplaceTag(field.rawTag, tagKey, tagValue, overwriteExisting);
				if (!nextTag) continue;
				const tagIdx = codeTrimmedEnd.lastIndexOf(field.rawTag);
				if (tagIdx < 0) continue;
				lines[field.line] = `${codeTrimmedEnd.slice(0, tagIdx)}${nextTag}${commentPart}`;
				updatedStructSet.add(st.name);
				addedFields.push({
					structName: st.name,
					fieldName: field.name,
					tagKey,
					tagValue,
					line: field.line,
				});
			} else {
				lines[field.line] = `${codeTrimmedEnd} \`${tagKey}:"${tagValue}"\`${commentPart}`;
				updatedStructSet.add(st.name);
				addedFields.push({
					structName: st.name,
					fieldName: field.name,
					tagKey,
					tagValue,
					line: field.line,
				});
			}
		}
	}

	const changed = addedFields.length > 0;
	return {
		changed,
		text: changed ? lines.join(eol) : source,
		updatedFields: addedFields.length,
		structsUpdated: [...updatedStructSet],
		fields: addedFields,
	};
}

export function discoverGoTests(source: string): GoTestFunctionInfo[] {
	const lines = source.replace(/\r\n/g, '\n').split('\n');
	const tests: GoTestFunctionInfo[] = [];

	const fnPattern = /^\s*func\s+(Test[A-Z0-9_]\w*|Benchmark[A-Z0-9_]\w*|Fuzz[A-Z0-9_]\w*|Example\w*)\s*\(([^)]*)\)/;

	for (let i = 0; i < lines.length; i++) {
		const { code } = splitCodeAndLineComment(lines[i]);
		const match = code.match(fnPattern);
		if (!match) continue;

		const name = match[1];
		const params = match[2].trim();
		let kind: GoTestFunctionInfo['kind'] = 'test';
		if (name.startsWith('Test')) {
			if (!/\*testing\.T\b/.test(params)) continue;
			kind = 'test';
		} else if (name.startsWith('Benchmark')) {
			if (!/\*testing\.B\b/.test(params)) continue;
			kind = 'benchmark';
		} else if (name.startsWith('Fuzz')) {
			if (!/\*testing\.F\b/.test(params)) continue;
			kind = 'fuzz';
		} else {
			kind = 'example';
		}

		const endLine = findMatchingClosingBraceLine(lines, i);
		const subtests: GoSubtestInfo[] = [];

		for (let j = i + 1; j < endLine; j++) {
			const subMatch = lines[j].match(/\b[A-Za-z_][A-Za-z0-9_]*\.Run\s*\(\s*"([^"]+)"\s*,/);
			if (subMatch) {
				const subEnd = findMatchingClosingBraceLine(lines, j);
				subtests.push({
					name: subMatch[1],
					startLine: j,
					endLine: Math.min(subEnd, endLine),
				});
			}
		}

		tests.push({
			name,
			kind,
			startLine: i,
			endLine,
			subtests,
		});
	}

	return tests;
}

export function findGoTestAtLine(source: string, lineZeroBased: number): GoTestAtCursorResult | null {
	const tests = discoverGoTests(source);
	if (tests.length === 0) return null;

	const enclosing = tests.find(t => lineZeroBased >= t.startLine && lineZeroBased <= t.endLine);
	if (!enclosing) {
		return null;
	}

	const subtest = enclosing.subtests.find(st => lineZeroBased >= st.startLine && lineZeroBased <= st.endLine) ?? null;
	const escapedTest = escapeRegExp(enclosing.name);
	const runPattern = subtest
		? `^${escapedTest}$/^${escapeRegExp(subtest.name.replace(/\s+/g, '_'))}$`
		: `^${escapedTest}$`;

	return {
		test: enclosing,
		subtest,
		runPattern,
	};
}
