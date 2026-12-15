// Accurate C# namespace & identifier calculation from owning .csproj <RootNamespace> + relative folder path.

import { dirname, relative, resolve } from 'node:path';
import type { ParsedProject } from '../solution/solutionParser.ts';

const CSHARP_RESERVED_KEYWORDS = new Set([
	'abstract', 'as', 'base', 'bool', 'break', 'byte', 'case', 'catch', 'char',
	'checked', 'class', 'const', 'continue', 'decimal', 'default', 'delegate',
	'do', 'double', 'else', 'enum', 'event', 'explicit', 'extern', 'false',
	'finally', 'fixed', 'float', 'for', 'foreach', 'goto', 'if', 'implicit',
	'in', 'int', 'interface', 'internal', 'is', 'lock', 'long', 'namespace',
	'new', 'null', 'object', 'operator', 'out', 'override', 'params', 'private',
	'protected', 'public', 'readonly', 'ref', 'return', 'sbyte', 'sealed',
	'short', 'sizeof', 'stackalloc', 'static', 'string', 'struct', 'switch',
	'this', 'throw', 'true', 'try', 'typeof', 'uint', 'ulong', 'unchecked',
	'unsafe', 'ushort', 'using', 'virtual', 'void', 'volatile', 'while',
]);

export function sanitizeNamespaceSegment(rawSegment: string): string {
	const trimmed = rawSegment.trim();
	if (!trimmed) return '';
	// Split on dots inside a single directory segment (e.g., "AwA.Core") and sanitize each sub-part
	const subParts = trimmed.split('.').map(part => {
		let cleaned = part.replace(/[^A-Za-z0-9_]/g, '_');
		cleaned = cleaned.replace(/^_+/, m => (m.length > 1 ? '_' : m));
		if (!cleaned) return '';
		if (/^[0-9]/.test(cleaned)) {
			cleaned = `_${cleaned}`;
		}
		if (CSHARP_RESERVED_KEYWORDS.has(cleaned)) {
			cleaned = `@${cleaned}`;
		}
		return cleaned;
	}).filter(Boolean);

	return subParts.join('.');
}

export function isValidCSharpIdentifier(name: string): boolean {
	if (!name || typeof name !== 'string') return false;
	const trimmed = name.trim();
	if (!/^[A-Za-z_][A-Za-z0-9_]*$/.test(trimmed)) return false;
	return !CSHARP_RESERVED_KEYWORDS.has(trimmed);
}

export function validateCSharpItemName(input: string): string | undefined {
	const trimmed = (input ?? '').trim();
	if (!trimmed) {
		return 'Type name cannot be empty / 请输入有效的 C# 类型名称。';
	}
	const base = trimmed.endsWith('.cs') ? trimmed.slice(0, -3) : trimmed;
	if (!/^[A-Za-z_][A-Za-z0-9_]*$/.test(base)) {
		return 'Must be a valid C# identifier (letters, digits, underscore; cannot start with a digit).';
	}
	if (CSHARP_RESERVED_KEYWORDS.has(base)) {
		return `'${base}' is a C# reserved keyword.`;
	}
	return undefined;
}

export function resolveCSharpNamespace(
	targetFileOrDirPath: string,
	owningProject?: ParsedProject | null,
	fallbackRootNamespace = 'MyApp'
): string {
	const absTarget = resolve(targetFileOrDirPath);
	const targetDir = absTarget.toLowerCase().endsWith('.cs') ? dirname(absTarget) : absTarget;

	if (!owningProject) {
		return sanitizeNamespaceSegment(fallbackRootNamespace) || 'MyApp';
	}

	const projDir = dirname(resolve(owningProject.filePath));
	const rootNs = sanitizeNamespaceSegment(owningProject.rootNamespace || owningProject.assemblyName || owningProject.name)
		|| fallbackRootNamespace;

	const rel = relative(projDir, targetDir).replace(/\\/g, '/');
	if (!rel || rel === '.' || rel.startsWith('..')) {
		return rootNs;
	}

	const extraSegments = rel
		.split('/')
		.map(seg => sanitizeNamespaceSegment(seg))
		.filter(Boolean);

	return extraSegments.length > 0 ? `${rootNs}.${extraSegments.join('.')}` : rootNs;
}
