// Pure TypeScript parser for Go module (`go.mod`) and Go workspace (`go.work`) files.
// Supports module, go version, toolchain, single-line and parenthesized blocks for
// require (with // indirect tracking), replace, exclude, retract, and go.work use directives.

import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';

export interface GoModRequire {
	path: string;
	version: string;
	indirect: boolean;
	line: number;
}

export interface GoModReplace {
	oldPath: string;
	oldVersion: string | null;
	newPath: string;
	newVersion: string | null;
	isLocal: boolean;
	line: number;
}

export interface GoModExclude {
	path: string;
	version: string;
	line: number;
}

export interface GoModRetract {
	low: string;
	high: string | null;
	rationale: string | null;
	line: number;
}

export interface ParsedGoMod {
	filePath: string | null;
	dir: string | null;
	modulePath: string | null;
	goVersion: string | null;
	toolchain: string | null;
	requires: GoModRequire[];
	replaces: GoModReplace[];
	excludes: GoModExclude[];
	retracts: GoModRetract[];
}

export interface GoWorkUse {
	dir: string;
	resolvedDir: string | null;
	line: number;
}

export interface ParsedGoWork {
	filePath: string | null;
	dir: string | null;
	goVersion: string | null;
	toolchain: string | null;
	uses: GoWorkUse[];
	replaces: GoModReplace[];
}

export interface GoWorkspaceSnapshot {
	roots: string[];
	workFiles: ParsedGoWork[];
	modules: ParsedGoMod[];
	primaryModule: ParsedGoMod | null;
}

function unquoteGoToken(token: string): string {
	const trimmed = token.trim();
	if (trimmed.length >= 2 && ((trimmed.startsWith('"') && trimmed.endsWith('"')) || (trimmed.startsWith('`') && trimmed.endsWith('`')))) {
		return trimmed.slice(1, -1);
	}
	return trimmed;
}

function splitLineAndComment(rawLine: string): { code: string; comment: string } {
	let inDouble = false;
	let inRaw = false;
	for (let i = 0; i < rawLine.length; i++) {
		const ch = rawLine[i];
		if (inDouble) {
			if (ch === '\\') {
				i++;
				continue;
			}
			if (ch === '"') inDouble = false;
			continue;
		}
		if (inRaw) {
			if (ch === '`') inRaw = false;
			continue;
		}
		if (ch === '"') {
			inDouble = true;
			continue;
		}
		if (ch === '`') {
			inRaw = true;
			continue;
		}
		if (ch === '/' && rawLine[i + 1] === '/') {
			return {
				code: rawLine.slice(0, i).trim(),
				comment: rawLine.slice(i + 2).trim(),
			};
		}
	}
	return { code: rawLine.trim(), comment: '' };
}

function tokenizeDirectiveArgs(text: string): string[] {
	const tokens: string[] = [];
	let i = 0;
	const len = text.length;
	while (i < len) {
		while (i < len && /\s/.test(text[i])) i++;
		if (i >= len) break;
		const ch = text[i];
		if (ch === '"' || ch === '`') {
			const quote = ch;
			const start = i;
			i++;
			while (i < len) {
				if (quote === '"' && text[i] === '\\') {
					i += 2;
					continue;
				}
				if (text[i] === quote) {
					i++;
					break;
				}
				i++;
			}
			tokens.push(text.slice(start, i));
			continue;
		}
		if (ch === '=' && text[i + 1] === '>') {
			tokens.push('=>');
			i += 2;
			continue;
		}
		const start = i;
		while (i < len && !/\s/.test(text[i])) {
			if (text[i] === '=' && text[i + 1] === '>') break;
			i++;
		}
		tokens.push(text.slice(start, i));
	}
	return tokens;
}

function parseReplaceEntry(body: string, lineNumber: number): GoModReplace | null {
	const tokens = tokenizeDirectiveArgs(body);
	const arrowIdx = tokens.indexOf('=>');
	if (arrowIdx < 1 || arrowIdx >= tokens.length - 1) {
		return null;
	}
	const left = tokens.slice(0, arrowIdx);
	const right = tokens.slice(arrowIdx + 1);
	const oldPath = unquoteGoToken(left[0]);
	const oldVersion = left.length >= 2 ? unquoteGoToken(left[1]) : null;
	const newPath = unquoteGoToken(right[0]);
	const newVersion = right.length >= 2 ? unquoteGoToken(right[1]) : null;
	const isLocal = !newVersion && (
		newPath.startsWith('./') ||
		newPath.startsWith('../') ||
		newPath.startsWith('/') ||
		/^[A-Za-z]:[\\/]/.test(newPath)
	);
	return {
		oldPath,
		oldVersion,
		newPath,
		newVersion,
		isLocal,
		line: lineNumber,
	};
}

function parseRetractEntry(body: string, comment: string, lineNumber: number): GoModRetract | null {
	const trimmed = body.trim();
	if (!trimmed) return null;
	const rangeMatch = trimmed.match(/^\[\s*([^,\s]+)\s*,\s*([^\]\s]+)\s*\]$/);
	if (rangeMatch) {
		return {
			low: unquoteGoToken(rangeMatch[1]),
			high: unquoteGoToken(rangeMatch[2]),
			rationale: comment || null,
			line: lineNumber,
		};
	}
	const tokens = tokenizeDirectiveArgs(trimmed);
	if (tokens.length >= 1) {
		return {
			low: unquoteGoToken(tokens[0]),
			high: null,
			rationale: comment || null,
			line: lineNumber,
		};
	}
	return null;
}

export function parseGoMod(content: string, filePath: string | null = null): ParsedGoMod {
	const result: ParsedGoMod = {
		filePath,
		dir: filePath ? dirname(filePath) : null,
		modulePath: null,
		goVersion: null,
		toolchain: null,
		requires: [],
		replaces: [],
		excludes: [],
		retracts: [],
	};

	const lines = content.replace(/\r\n/g, '\n').split('\n');
	let activeBlock: 'require' | 'replace' | 'exclude' | 'retract' | null = null;

	for (let idx = 0; idx < lines.length; idx++) {
		const lineNumber = idx + 1;
		const { code, comment } = splitLineAndComment(lines[idx]);
		if (!code) continue;

		if (activeBlock) {
			if (code === ')') {
				activeBlock = null;
				continue;
			}
			const cleanEntry = code.endsWith(')') ? code.slice(0, -1).trim() : code;
			if (cleanEntry) {
				if (activeBlock === 'require') {
					const tokens = tokenizeDirectiveArgs(cleanEntry);
					if (tokens.length >= 2) {
						result.requires.push({
							path: unquoteGoToken(tokens[0]),
							version: unquoteGoToken(tokens[1]),
							indirect: /\bindirect\b/i.test(comment),
							line: lineNumber,
						});
					}
				} else if (activeBlock === 'replace') {
					const rep = parseReplaceEntry(cleanEntry, lineNumber);
					if (rep) result.replaces.push(rep);
				} else if (activeBlock === 'exclude') {
					const tokens = tokenizeDirectiveArgs(cleanEntry);
					if (tokens.length >= 2) {
						result.excludes.push({
							path: unquoteGoToken(tokens[0]),
							version: unquoteGoToken(tokens[1]),
							line: lineNumber,
						});
					}
				} else if (activeBlock === 'retract') {
					const ret = parseRetractEntry(cleanEntry, comment, lineNumber);
					if (ret) result.retracts.push(ret);
				}
			}
			if (code.endsWith(')')) {
				activeBlock = null;
			}
			continue;
		}

		// Block opener: require ( / replace ( / exclude ( / retract (
		const blockMatch = code.match(/^(require|replace|exclude|retract)\s*\(\s*(.*)$/);
		if (blockMatch) {
			const kind = blockMatch[1] as 'require' | 'replace' | 'exclude' | 'retract';
			const trailing = blockMatch[2].trim();
			if (trailing === ')') {
				continue;
			}
			activeBlock = kind;
			if (trailing) {
				const closesInline = trailing.endsWith(')');
				const inner = closesInline ? trailing.slice(0, -1).trim() : trailing;
				if (inner) {
					if (kind === 'require') {
						const tokens = tokenizeDirectiveArgs(inner);
						if (tokens.length >= 2) {
							result.requires.push({
								path: unquoteGoToken(tokens[0]),
								version: unquoteGoToken(tokens[1]),
								indirect: /\bindirect\b/i.test(comment),
								line: lineNumber,
							});
						}
					} else if (kind === 'replace') {
						const rep = parseReplaceEntry(inner, lineNumber);
						if (rep) result.replaces.push(rep);
					} else if (kind === 'exclude') {
						const tokens = tokenizeDirectiveArgs(inner);
						if (tokens.length >= 2) {
							result.excludes.push({
								path: unquoteGoToken(tokens[0]),
								version: unquoteGoToken(tokens[1]),
								line: lineNumber,
							});
						}
					} else if (kind === 'retract') {
						const ret = parseRetractEntry(inner, comment, lineNumber);
						if (ret) result.retracts.push(ret);
					}
				}
				if (closesInline) {
					activeBlock = null;
				}
			}
			continue;
		}

		// Single-line directives
		const tokens = tokenizeDirectiveArgs(code);
		if (tokens.length === 0) continue;
		const kw = tokens[0];
		if (kw === 'module' && tokens.length >= 2) {
			result.modulePath = unquoteGoToken(tokens[1]);
		} else if (kw === 'go' && tokens.length >= 2) {
			result.goVersion = unquoteGoToken(tokens[1]);
		} else if (kw === 'toolchain' && tokens.length >= 2) {
			result.toolchain = unquoteGoToken(tokens[1]);
		} else if (kw === 'require' && tokens.length >= 3) {
			result.requires.push({
				path: unquoteGoToken(tokens[1]),
				version: unquoteGoToken(tokens[2]),
				indirect: /\bindirect\b/i.test(comment),
				line: lineNumber,
			});
		} else if (kw === 'replace') {
			const rep = parseReplaceEntry(code.slice('replace'.length).trim(), lineNumber);
			if (rep) result.replaces.push(rep);
		} else if (kw === 'exclude' && tokens.length >= 3) {
			result.excludes.push({
				path: unquoteGoToken(tokens[1]),
				version: unquoteGoToken(tokens[2]),
				line: lineNumber,
			});
		} else if (kw === 'retract') {
			const ret = parseRetractEntry(code.slice('retract'.length).trim(), comment, lineNumber);
			if (ret) result.retracts.push(ret);
		}
	}

	return result;
}

export function parseGoWork(content: string, filePath: string | null = null): ParsedGoWork {
	const dir = filePath ? dirname(filePath) : null;
	const result: ParsedGoWork = {
		filePath,
		dir,
		goVersion: null,
		toolchain: null,
		uses: [],
		replaces: [],
	};

	const lines = content.replace(/\r\n/g, '\n').split('\n');
	let activeBlock: 'use' | 'replace' | null = null;

	const pushUse = (rawDir: string, lineNumber: number) => {
		const cleaned = unquoteGoToken(rawDir);
		if (!cleaned) return;
		result.uses.push({
			dir: cleaned,
			resolvedDir: dir ? resolve(dir, cleaned) : null,
			line: lineNumber,
		});
	};

	for (let idx = 0; idx < lines.length; idx++) {
		const lineNumber = idx + 1;
		const { code } = splitLineAndComment(lines[idx]);
		if (!code) continue;

		if (activeBlock) {
			if (code === ')') {
				activeBlock = null;
				continue;
			}
			const cleanEntry = code.endsWith(')') ? code.slice(0, -1).trim() : code;
			if (cleanEntry) {
				if (activeBlock === 'use') {
					const tokens = tokenizeDirectiveArgs(cleanEntry);
					if (tokens.length >= 1) pushUse(tokens[0], lineNumber);
				} else if (activeBlock === 'replace') {
					const rep = parseReplaceEntry(cleanEntry, lineNumber);
					if (rep) result.replaces.push(rep);
				}
			}
			if (code.endsWith(')')) {
				activeBlock = null;
			}
			continue;
		}

		const blockMatch = code.match(/^(use|replace)\s*\(\s*(.*)$/);
		if (blockMatch) {
			const kind = blockMatch[1] as 'use' | 'replace';
			const trailing = blockMatch[2].trim();
			if (trailing === ')') continue;
			activeBlock = kind;
			if (trailing) {
				const closesInline = trailing.endsWith(')');
				const inner = closesInline ? trailing.slice(0, -1).trim() : trailing;
				if (inner) {
					if (kind === 'use') {
						const tokens = tokenizeDirectiveArgs(inner);
						if (tokens.length >= 1) pushUse(tokens[0], lineNumber);
					} else if (kind === 'replace') {
						const rep = parseReplaceEntry(inner, lineNumber);
						if (rep) result.replaces.push(rep);
					}
				}
				if (closesInline) activeBlock = null;
			}
			continue;
		}

		const tokens = tokenizeDirectiveArgs(code);
		if (tokens.length === 0) continue;
		const kw = tokens[0];
		if (kw === 'go' && tokens.length >= 2) {
			result.goVersion = unquoteGoToken(tokens[1]);
		} else if (kw === 'toolchain' && tokens.length >= 2) {
			result.toolchain = unquoteGoToken(tokens[1]);
		} else if (kw === 'use' && tokens.length >= 2) {
			pushUse(tokens[1], lineNumber);
		} else if (kw === 'replace') {
			const rep = parseReplaceEntry(code.slice('replace'.length).trim(), lineNumber);
			if (rep) result.replaces.push(rep);
		}
	}

	return result;
}

const IGNORED_DIRS = new Set(['.git', 'node_modules', 'vendor', 'dist', 'build', 'bin', '.idea', '.vscode', 'target']);

function walkForFiles(root: string, targetNames: Set<string>, maxDepth = 4): string[] {
	const found: string[] = [];
	function visit(dir: string, depth: number) {
		if (depth > maxDepth) return;
		let entries: string[];
		try {
			entries = readdirSync(dir).sort();
		} catch {
			return;
		}
		for (const name of entries) {
			const full = join(dir, name);
			let st;
			try {
				st = statSync(full);
			} catch {
				continue;
			}
			if (st.isFile() && targetNames.has(name)) {
				found.push(full);
			} else if (st.isDirectory() && !IGNORED_DIRS.has(name) && !name.startsWith('.')) {
				visit(full, depth + 1);
			}
		}
	}
	visit(root, 0);
	return found;
}

export function discoverGoWorkspace(roots: string[]): GoWorkspaceSnapshot {
	const workFiles: ParsedGoWork[] = [];
	const modules: ParsedGoMod[] = [];
	const seenModules = new Set<string>();

	for (const root of roots) {
		if (!existsSync(root)) continue;
		const matches = walkForFiles(root, new Set(['go.work', 'go.mod']));
		for (const filePath of matches) {
			try {
				const raw = readFileSync(filePath, 'utf8');
				if (filePath.endsWith('go.work')) {
					const parsed = parseGoWork(raw, filePath);
					workFiles.push(parsed);
					for (const u of parsed.uses) {
						if (u.resolvedDir) {
							const modPath = join(u.resolvedDir, 'go.mod');
							if (existsSync(modPath) && !seenModules.has(modPath)) {
								seenModules.add(modPath);
								modules.push(parseGoMod(readFileSync(modPath, 'utf8'), modPath));
							}
						}
					}
				} else if (filePath.endsWith('go.mod') && !seenModules.has(filePath)) {
					seenModules.add(filePath);
					modules.push(parseGoMod(raw, filePath));
				}
			} catch {
				// Skip unreadable files.
			}
		}
	}

	// Prefer root-level go.mod as primary module
	modules.sort((a, b) => {
		const aDepth = a.filePath ? a.filePath.split(/[\\/]/).length : 999;
		const bDepth = b.filePath ? b.filePath.split(/[\\/]/).length : 999;
		if (aDepth !== bDepth) return aDepth - bDepth;
		return (a.filePath ?? '').localeCompare(b.filePath ?? '');
	});

	return {
		roots: [...roots],
		workFiles,
		modules,
		primaryModule: modules[0] ?? null,
	};
}

export function findEnclosingGoModule(filePath: string, roots: string[] = []): ParsedGoMod | null {
	let current = existsSync(filePath) && statSync(filePath).isDirectory() ? resolve(filePath) : dirname(resolve(filePath));
	const normalizedRoots = roots.map(r => resolve(r));

	while (true) {
		const candidate = join(current, 'go.mod');
		if (existsSync(candidate)) {
			try {
				return parseGoMod(readFileSync(candidate, 'utf8'), candidate);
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

export function formatGoModuleSummary(snapshot: GoWorkspaceSnapshot): string[] {
	const lines: string[] = [];
	if (snapshot.workFiles.length > 0) {
		for (const wf of snapshot.workFiles) {
			lines.push(`go.work (${wf.filePath ?? 'in-memory'}): go ${wf.goVersion ?? 'unspecified'}, ${wf.uses.length} module(s)`);
			for (const u of wf.uses) {
				lines.push(`  use ${u.dir}`);
			}
		}
	}
	for (const mod of snapshot.modules) {
		const directCount = mod.requires.filter(r => !r.indirect).length;
		const indirectCount = mod.requires.filter(r => r.indirect).length;
		const relPath = mod.filePath && snapshot.roots[0]
			? (relative(snapshot.roots[0], mod.filePath) || 'go.mod')
			: (mod.filePath ?? 'go.mod');
		lines.push(
			`module ${mod.modulePath ?? '(unnamed)'} [${relPath}] — go ${mod.goVersion ?? '?'}` +
			(mod.toolchain ? ` (${mod.toolchain})` : '') +
			` · requires: ${directCount} direct, ${indirectCount} indirect · replaces: ${mod.replaces.length} · excludes: ${mod.excludes.length}`
		);
	}
	if (lines.length === 0) {
		lines.push('No go.mod or go.work files found in workspace.');
	}
	return lines;
}
