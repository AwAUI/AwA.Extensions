// Pure Python refactoring & scaffolding engine (zero external dependencies):
// - organizePythonImportsText: PEP 8 / isort grouping (__future__, stdlib, third-party, local/relative), dedup & merge
// - addTypeAnnotationsStubText: generates type annotation stubs on Python def / async def signatures
// - buildPyprojectTomlTemplate: generates clean PEP 621 pyproject.toml

export const PYTHON_STDLIB_MODULES = new Set([
	'__future__', 'abc', 'aifc', 'argparse', 'array', 'ast', 'asyncio', 'atexit', 'base64',
	'bdb', 'binascii', 'bisect', 'builtins', 'bz2', 'calendar', 'cgi', 'cmath', 'cmd', 'code',
	'codecs', 'codeop', 'collections', 'colorsys', 'compileall', 'concurrent', 'configparser',
	'contextlib', 'contextvars', 'copy', 'copyreg', 'cProfile', 'csv', 'ctypes', 'curses',
	'dataclasses', 'datetime', 'dbm', 'decimal', 'difflib', 'dis', 'doctest', 'email',
	'encodings', 'enum', 'errno', 'faulthandler', 'fcntl', 'filecmp', 'fileinput', 'fnmatch',
	'fractions', 'ftplib', 'functools', 'gc', 'getopt', 'getpass', 'gettext', 'glob', 'graphlib',
	'grp', 'gzip', 'hashlib', 'heapq', 'hmac', 'html', 'http', 'idlelib', 'imaplib', 'importlib',
	'inspect', 'io', 'ipaddress', 'itertools', 'json', 'keyword', 'linecache', 'locale', 'logging',
	'lzma', 'mailbox', 'marshal', 'math', 'mimetypes', 'mmap', 'modulefinder', 'multiprocessing',
	'netrc', 'numbers', 'operator', 'optparse', 'os', 'pathlib', 'pdb', 'pickle', 'pickletools',
	'pkgutil', 'platform', 'plistlib', 'poplib', 'posix', 'posixpath', 'pprint', 'profile',
	'pstats', 'pty', 'pwd', 'py_compile', 'pyclbr', 'pydoc', 'queue', 'quopri', 'random', 're',
	'readline', 'reprlib', 'resource', 'rlcompleter', 'runpy', 'sched', 'secrets', 'select',
	'selectors', 'shelve', 'shlex', 'shutil', 'signal', 'site', 'smtplib', 'socket',
	'socketserver', 'sqlite3', 'ssl', 'stat', 'statistics', 'string', 'stringprep', 'struct',
	'subprocess', 'sys', 'sysconfig', 'syslog', 'tabnanny', 'tarfile', 'tempfile', 'termios',
	'test', 'textwrap', 'threading', 'time', 'timeit', 'tkinter', 'token', 'tokenize', 'tomllib',
	'trace', 'traceback', 'tracemalloc', 'tty', 'turtle', 'types', 'typing', 'unicodedata',
	'unittest', 'urllib', 'uuid', 'venv', 'warnings', 'wave', 'weakref', 'webbrowser', 'winreg',
	'winsound', 'wsgiref', 'xml', 'xmlrpc', 'zipapp', 'zipfile', 'zipimport', 'zlib', 'zoneinfo',
]);

export interface OrganizePythonImportsOptions {
	localPackages?: string[];
}

interface ParsedPyImport {
	kind: 'import' | 'from';
	module: string;
	alias?: string | null;
	names: Array<{ name: string; alias: string | null }>;
}

function classifyPythonImportGroup(moduleName: string, localPackages: Set<string>): number {
	if (moduleName === '__future__') return 0;
	if (moduleName.startsWith('.')) return 3;
	const top = moduleName.split('.')[0];
	if (localPackages.has(top)) return 3;
	if (PYTHON_STDLIB_MODULES.has(top)) return 1;
	return 2;
}

function parseFromNames(rawNames: string): Array<{ name: string; alias: string | null }> {
	const cleaned = rawNames
		.replace(/^\(/, '')
		.replace(/\)$/, '')
		.replace(/#[^\n]*/g, '');
	const results: Array<{ name: string; alias: string | null }> = [];
	for (const part of cleaned.split(',')) {
		const trimmed = part.trim();
		if (!trimmed) continue;
		const aliasMatch = trimmed.match(/^([A-Za-z_*][\w]*)\s+as\s+([A-Za-z_][\w]*)$/);
		if (aliasMatch) {
			results.push({ name: aliasMatch[1], alias: aliasMatch[2] });
		} else {
			results.push({ name: trimmed, alias: null });
		}
	}
	return results;
}

export function organizePythonImportsText(source: string, options?: OrganizePythonImportsOptions): string {
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const localSet = new Set(options?.localPackages ?? []);

	// Preserve leading shebang, encoding comments, blank lines, and module docstring
	let idx = 0;
	const headerLines: string[] = [];
	while (idx < lines.length) {
		const trimmed = lines[idx].trim();
		if (trimmed === '' || trimmed.startsWith('#')) {
			headerLines.push(lines[idx]);
			idx++;
			continue;
		}
		if (trimmed.startsWith('"""') || trimmed.startsWith("'''")) {
			const delim = trimmed.slice(0, 3);
			headerLines.push(lines[idx]);
			if (trimmed.length >= 6 && trimmed.endsWith(delim)) {
				idx++;
				continue;
			}
			idx++;
			while (idx < lines.length) {
				headerLines.push(lines[idx]);
				const closed = lines[idx].includes(delim);
				idx++;
				if (closed) break;
			}
			continue;
		}
		break;
	}

	const plainImports = new Map<string, { module: string; alias: string | null }>();
	const fromImports = new Map<string, Array<{ name: string; alias: string | null }>>();
	let scanIdx = idx;
	let lastImportEnd = idx;
	let parsedCount = 0;

	while (scanIdx < lines.length) {
		const rawLine = lines[scanIdx];
		const trimmed = rawLine.trim();
		if (trimmed === '') {
			scanIdx++;
			continue;
		}
		// Stop on indented lines or non-import statements
		if (/^\s/.test(rawLine) || (!trimmed.startsWith('import ') && !trimmed.startsWith('from '))) {
			break;
		}

		// Accumulate parenthesized or backslash-continued multi-line import
		const chunk: string[] = [rawLine];
		let endIdx = scanIdx;
		let parenDepth = (rawLine.match(/\(/g)?.length ?? 0) - (rawLine.match(/\)/g)?.length ?? 0);
		while ((parenDepth > 0 || chunk[chunk.length - 1].trimEnd().endsWith('\\')) && endIdx + 1 < lines.length) {
			endIdx++;
			const nextLine = lines[endIdx];
			chunk.push(nextLine);
			parenDepth += (nextLine.match(/\(/g)?.length ?? 0) - (nextLine.match(/\)/g)?.length ?? 0);
		}

		const joined = chunk
			.map(l => l.replace(/#[^\n]*$/, '').replace(/\\\s*$/, '').trim())
			.join(' ')
			.trim();

		const mPlain = joined.match(/^import\s+(.+)$/);
		const mFrom = joined.match(/^from\s+(\.+[A-Za-z0-9_.]*|[A-Za-z0-9_.]+)\s+import\s+([\s\S]+)$/);

		if (mPlain) {
			const specs = mPlain[1].split(',').map(s => s.trim()).filter(Boolean);
			for (const spec of specs) {
				const aliasM = spec.match(/^([A-Za-z0-9_.]+)\s+as\s+([A-Za-z_][\w]*)$/);
				const mod = aliasM ? aliasM[1] : spec;
				const alias = aliasM ? aliasM[2] : null;
				const key = `${mod}|${alias ?? ''}`;
				if (!plainImports.has(key)) {
					plainImports.set(key, { module: mod, alias });
				}
			}
			parsedCount++;
			scanIdx = endIdx + 1;
			lastImportEnd = scanIdx;
			continue;
		}

		if (mFrom) {
			const mod = mFrom[1];
			const names = parseFromNames(mFrom[2]);
			const list = fromImports.get(mod) ?? [];
			for (const n of names) {
				if (!list.some(e => e.name === n.name && e.alias === n.alias)) {
					list.push(n);
				}
			}
			fromImports.set(mod, list);
			parsedCount++;
			scanIdx = endIdx + 1;
			lastImportEnd = scanIdx;
			continue;
		}

		break;
	}

	if (parsedCount === 0) {
		return normalized;
	}

	const entries: Array<{ group: number; kindRank: number; module: string; line: string }> = [];

	for (const { module, alias } of plainImports.values()) {
		entries.push({
			group: classifyPythonImportGroup(module, localSet),
			kindRank: 0,
			module,
			line: alias ? `import ${module} as ${alias}` : `import ${module}`,
		});
	}

	for (const [module, names] of fromImports.entries()) {
		const sortedNames = [...names].sort((a, b) => a.name.localeCompare(b.name));
		const formatted = sortedNames.map(n => (n.alias ? `${n.name} as ${n.alias}` : n.name)).join(', ');
		entries.push({
			group: classifyPythonImportGroup(module, localSet),
			kindRank: 1,
			module,
			line: `from ${module} import ${formatted}`,
		});
	}

	entries.sort((a, b) => {
		if (a.group !== b.group) return a.group - b.group;
		if (a.kindRank !== b.kindRank) return a.kindRank - b.kindRank;
		return a.module.localeCompare(b.module) || a.line.localeCompare(b.line);
	});

	const groupBlocks: string[] = [];
	let currentGroup = -1;
	let currentBlock: string[] = [];
	for (const e of entries) {
		if (e.group !== currentGroup) {
			if (currentBlock.length > 0) groupBlocks.push(currentBlock.join('\n'));
			currentGroup = e.group;
			currentBlock = [];
		}
		currentBlock.push(e.line);
	}
	if (currentBlock.length > 0) groupBlocks.push(currentBlock.join('\n'));

	while (headerLines.length > 0 && headerLines[headerLines.length - 1].trim() === '') {
		headerLines.pop();
	}

	let restStart = lastImportEnd;
	while (restStart < lines.length && lines[restStart].trim() === '') {
		restStart++;
	}
	const restLines = lines.slice(restStart);

	const sections: string[] = [];
	if (headerLines.length > 0) sections.push(headerLines.join('\n'));
	sections.push(groupBlocks.join('\n\n'));
	if (restLines.length > 0) sections.push(restLines.join('\n'));

	const result = sections.join('\n\n');
	return normalized.endsWith('\n') && !result.endsWith('\n') ? `${result}\n` : result;
}

function inferTypeFromDefaultValue(rawDefault: string): string {
	const v = rawDefault.trim();
	if (v === 'True' || v === 'False') return 'bool';
	if (/^-?\d+$/.test(v)) return 'int';
	if (/^-?\d+\.\d+$/.test(v)) return 'float';
	if ((v.startsWith('"') && v.endsWith('"')) || (v.startsWith("'") && v.endsWith("'"))) return 'str';
	if (v === '[]') return 'list[Any]';
	if (v === '{}') return 'dict[str, Any]';
	if (v === 'None') return 'Any | None';
	return 'Any';
}

function inferReturnTypeFromBody(lines: string[], defLineIdx: number, defIndent: number, fnName: string): string {
	if (fnName === '__init__') return 'None';
	let sawReturnWithValue = false;
	let sawStringReturn = false;
	let sawIntReturn = false;
	let sawBoolReturn = false;

	for (let i = defLineIdx + 1; i < lines.length; i++) {
		const line = lines[i];
		const trimmed = line.trim();
		if (!trimmed || trimmed.startsWith('#')) continue;
		const indent = line.length - line.trimStart().length;
		if (indent <= defIndent) break;

		const retMatch = trimmed.match(/^return(?:\s+(.*))?$/);
		if (retMatch) {
			const expr = retMatch[1]?.trim() ?? '';
			if (!expr || expr === 'None') continue;
			sawReturnWithValue = true;
			if (expr === 'True' || expr === 'False') sawBoolReturn = true;
			else if (/^-?\d+$/.test(expr)) sawIntReturn = true;
			else if (/^(?:f?["'])/.test(expr)) sawStringReturn = true;
		}
	}

	if (!sawReturnWithValue) return 'None';
	if (sawBoolReturn && !sawIntReturn && !sawStringReturn) return 'bool';
	if (sawIntReturn && !sawBoolReturn && !sawStringReturn) return 'int';
	if (sawStringReturn && !sawIntReturn && !sawBoolReturn) return 'str';
	return 'Any';
}

function splitTopLevelParams(rawParams: string): string[] {
	const out: string[] = [];
	let current = '';
	let depth = 0;
	for (const ch of rawParams) {
		if (ch === '[' || ch === '(' || ch === '{') depth++;
		else if (ch === ']' || ch === ')' || ch === '}') depth = Math.max(0, depth - 1);
		if (ch === ',' && depth === 0) {
			out.push(current);
			current = '';
		} else {
			current += ch;
		}
	}
	if (current.trim()) out.push(current);
	return out;
}

// Add type annotation stubs to a Python `def` / `async def` at or near `cursorLine` (0-based).
export function addTypeAnnotationsStubText(
	source: string,
	cursorLine = 0
): { text: string; changed: boolean; functionName?: string; usedAny?: boolean } {
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const clamped = Math.max(0, Math.min(cursorLine, Math.max(0, lines.length - 1)));

	const defRe = /^(\s*)((?:async\s+)?def\s+)([A-Za-z_][\w]*)(\[[^\]]+\])?\s*\(([^)]*)\)(\s*->\s*[^:]+)?\s*:(.*)$/;

	const searchOrder: number[] = [clamped];
	for (let d = 1; d <= 10; d++) {
		if (clamped - d >= 0) searchOrder.push(clamped - d);
	}
	for (let d = 1; d <= 5; d++) {
		if (clamped + d < lines.length) searchOrder.push(clamped + d);
	}

	let targetLine = -1;
	let match: RegExpMatchArray | null = null;
	for (const lineIdx of searchOrder) {
		const m = lines[lineIdx].match(defRe);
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
	const defPrefix = match[2];
	const fnName = match[3];
	const generics = match[4] ?? '';
	const rawParams = match[5] ?? '';
	const existingReturn = match[6];
	const trailing = match[7] ?? '';

	let usedAny = false;
	const params = rawParams.trim() ? splitTopLevelParams(rawParams) : [];
	const annotatedParams = params.map(raw => {
		const p = raw.trim();
		if (!p || p === 'self' || p === 'cls' || p === '/' || p === '*') {
			return p;
		}
		// Already annotated if it has `:` outside brackets
		if (/:/.test(p)) {
			return p;
		}
		const eqIdx = p.indexOf('=');
		if (eqIdx >= 0) {
			const namePart = p.slice(0, eqIdx).trim();
			const defaultPart = p.slice(eqIdx + 1).trim();
			const inferred = inferTypeFromDefaultValue(defaultPart);
			if (inferred.includes('Any')) usedAny = true;
			return `${namePart}: ${inferred} = ${defaultPart}`;
		}
		usedAny = true;
		return `${p}: Any`;
	});

	let returnAnnotation = existingReturn ?? '';
	if (!returnAnnotation) {
		const inferredRet = inferReturnTypeFromBody(lines, targetLine, indent.length, fnName);
		if (inferredRet.includes('Any')) usedAny = true;
		returnAnnotation = ` -> ${inferredRet}`;
	}

	const nextDefLine = `${indent}${defPrefix}${fnName}${generics}(${annotatedParams.join(', ')})${returnAnnotation}:${trailing}`;
	if (nextDefLine === lines[targetLine]) {
		return { text: normalized, changed: false, functionName: fnName, usedAny: false };
	}

	lines[targetLine] = nextDefLine;
	let updated = lines.join('\n');

	if (usedAny && !/\bfrom\s+typing\s+import\b[^\n]*\bAny\b/.test(updated)) {
		// Insert `from typing import Any` after shebang/docstring or at line 0
		const insertAt = updated.startsWith('#!') ? updated.indexOf('\n') + 1 : 0;
		updated = updated.slice(0, insertAt) + 'from typing import Any\n' + updated.slice(insertAt);
	}

	return { text: updated, changed: true, functionName: fnName, usedAny };
}

export interface PyprojectTemplateOptions {
	name?: string;
	version?: string;
	description?: string;
	requiresPython?: string;
}

export function buildPyprojectTomlTemplate(options?: PyprojectTemplateOptions): string {
	const name = (options?.name || 'my-python-project').toLowerCase().replace(/[^a-z0-9_-]/g, '-');
	const version = options?.version || '0.1.0';
	const description = options?.description || 'Python project configured for AwA.Code & Pytest';
	const requiresPython = options?.requiresPython || '>=3.12';

	return [
		'[build-system]',
		'requires = ["hatchling"]',
		'build-backend = "hatchling.build"',
		'',
		'[project]',
		`name = "${name}"`,
		`version = "${version}"`,
		`description = "${description}"`,
		`requires-python = "${requiresPython}"`,
		'dependencies = []',
		'',
		'[project.optional-dependencies]',
		'dev = [',
		'    "pytest>=8.0",',
		'    "pyright>=1.1.380",',
		'    "ruff>=0.6.0",',
		'    "debugpy>=1.8.0",',
		']',
		'',
		'[tool.pytest.ini_options]',
		'minversion = "8.0"',
		'addopts = "-ra -q"',
		'testpaths = ["tests"]',
		'',
		'[tool.pyright]',
		'pythonVersion = "3.12"',
		'typeCheckingMode = "standard"',
		'',
		'[tool.ruff]',
		'line-length = 100',
		'target-version = "py312"',
		'',
	].join('\n');
}
