// Pure TypeScript Rust AST-lite analyzer & refactoring engine:
// - Enclosing #[test] / #[tokio::test] / nested mod test discovery for testAtCursor
// - Struct/enum declaration lookup & #[derive(...)] insertion / deduplicating merge
// - Macro & procedural derive invocation inspection for expandMacroHint

export interface RustTestInfo {
	name: string;
	fullPath: string;
	modulePath: string[];
	attribute: string;
	isAsync: boolean;
	ignored: boolean;
	attrStartLine: number; // 0-based
	fnLine: number;        // 0-based
	endLine: number;       // 0-based
}

export interface RustTypeDeclInfo {
	name: string;
	kind: 'struct' | 'enum';
	declLine: number;       // 0-based line of `struct` / `enum`
	startLine: number;      // 0-based first attribute line (or declLine)
	endLine: number;        // 0-based closing `}` or `;`
	indent: string;
	deriveAttr: {
		startLine: number;
		endLine: number;
		raw: string;
		traits: string[];
	} | null;
}

export interface DeriveInsertResult {
	changed: boolean;
	text: string;
	targetName: string | null;
	targetKind: 'struct' | 'enum' | null;
	line: number | null;
	merged: boolean;
	addedTraits: string[];
	finalTraits: string[];
}

export interface MacroHintInfo {
	found: boolean;
	kind: 'function-like' | 'derive' | 'attribute' | 'macro_rules' | 'none';
	name: string | null;
	line: number; // 0-based
	enclosingItem: string | null;
	cargoExpandCommand: string;
	summary: string;
	details: string[];
}

interface RustLexState {
	blockCommentDepth: number;
	rawStringHashes: number | null; // null = not inside raw string
}

function scanRustLineBraces(line: string, state: RustLexState): { opens: number; closes: number } {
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

function findMatchingClosingBraceLine(lines: string[], startLine: number): number {
	const state: RustLexState = { blockCommentDepth: 0, rawStringHashes: null };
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

function isTestAttribute(trimmed: string): boolean {
	return /^#\[\s*(?:(?:[A-Za-z_]\w*::)*test|rstest(?:::[A-Za-z_]\w*)?|test_case)\s*(?:\(|\]|$)/.test(trimmed);
}

export function discoverRustTests(source: string): RustTestInfo[] {
	const lines = source.replace(/\r\n/g, '\n').split('\n');
	const tests: RustTestInfo[] = [];

	// Track inline `mod name { ... }` scopes via brace depth stack
	const modStack: Array<{ name: string; closeAtDepth: number }> = [];
	const state: RustLexState = { blockCommentDepth: 0, rawStringHashes: null };
	let braceDepth = 0;

	let pendingTestAttr: { startLine: number; attr: string; ignored: boolean } | null = null;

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

export function findRustTestAtLine(source: string, lineZeroBased: number): RustTestInfo | null {
	const tests = discoverRustTests(source);
	return tests.find(t => lineZeroBased >= t.attrStartLine && lineZeroBased <= t.endLine) ?? null;
}

function parseDeriveTraitList(rawAttr: string): string[] {
	const openIdx = rawAttr.indexOf('(');
	const closeIdx = rawAttr.lastIndexOf(')');
	if (openIdx < 0 || closeIdx <= openIdx) return [];
	return rawAttr
		.slice(openIdx + 1, closeIdx)
		.split(',')
		.map(s => s.trim())
		.filter(Boolean);
}

function findTypeDeclEndLine(lines: string[], declLine: number): number {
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

export function discoverRustTypeDecls(source: string): RustTypeDeclInfo[] {
	const lines = source.replace(/\r\n/g, '\n').split('\n');
	const decls: RustTypeDeclInfo[] = [];

	const declPattern = /^(\s*)(?:pub(?:\s*\([^)]*\))?\s+)?(struct|enum)\s+([A-Za-z_][A-Za-z0-9_]*)\b/;

	for (let i = 0; i < lines.length; i++) {
		const match = lines[i].match(declPattern);
		if (!match) continue;

		const indent = match[1];
		const kind = match[2] as 'struct' | 'enum';
		const name = match[3];
		const endLine = findTypeDeclEndLine(lines, i);

		// Walk upwards over contiguous attributes and doc comments
		let startLine = i;
		let deriveAttr: RustTypeDeclInfo['deriveAttr'] = null;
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

export function findRustTypeDeclAtLine(source: string, lineZeroBased: number): RustTypeDeclInfo | null {
	const decls = discoverRustTypeDecls(source);
	if (decls.length === 0) return null;

	const enclosing = decls.find(d => lineZeroBased >= d.startLine && lineZeroBased <= d.endLine);
	if (enclosing) return enclosing;

	return null;
}

function hasTraitAlready(existingTraits: string[], candidate: string): boolean {
	const candShort = candidate.split('::').pop() ?? candidate;
	return existingTraits.some(t => t === candidate || (t.split('::').pop() ?? t) === candShort);
}

export function insertOrMergeDeriveTraits(
	source: string,
	cursorLine: number,
	traits: string[] = ['Debug', 'Clone', 'PartialEq', 'Eq']
): DeriveInsertResult {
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
		const added: string[] = [];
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

export function findMacroInvocationAtLine(source: string, lineZeroBased: number): MacroHintInfo {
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
			summary: `Derive macro #[derive(${traits.join(', ')})]` + (target ? ` on ${enclosingType!.kind} ${target}` : ''),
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
