// Pure, zero-dependency C# 1..15 refactoring & code generation text transformation engines:
// 1. Organize Usings (sort System.* first, deduplicate, remove provably unused)
// 2. Convert Namespace Style (block-scoped <-> file-scoped)
// 3. Generate Constructor (with optional ArgumentNullException.ThrowIfNull)
// 4. Generate XML Documentation Comment (<summary>, <typeparam>, <param>, <returns>)
// 5. Extract Interface (public members -> I<ClassName> + base list wiring)
// 6. Implement Interface (missing member stubs from workspace/local interfaces)
// 7. Add Missing Using (90+ .NET BCL types + workspace symbol map)
// 8. Toggle Async / Sync Method (void <-> async Task, T <-> async Task<T>)

import {
	buildLineStarts,
	detectEol,
	findEnclosingType,
	findMatchingBrace,
	maskCommentsAndStrings,
	offsetToLine,
	parseCSharpDocument,
	type CSharpMemberInfo,
	type CSharpTypeDecl,
	type CSharpUsingDirective,
} from '../utils/csharpAstLite.ts';

// Comprehensive built-in .NET BCL type-to-namespace catalog (100+ core types)
export const BCL_TYPE_TO_NAMESPACE: Record<string, string> = {
	// System
	Action: 'System',
	ArgumentException: 'System',
	ArgumentNullException: 'System',
	ArgumentOutOfRangeException: 'System',
	Array: 'System',
	BitConverter: 'System',
	Buffer: 'System',
	Console: 'System',
	Convert: 'System',
	DateOnly: 'System',
	DateTime: 'System',
	DateTimeOffset: 'System',
	Environment: 'System',
	EventArgs: 'System',
	EventHandler: 'System',
	Exception: 'System',
	Func: 'System',
	GC: 'System',
	Guid: 'System',
	IAsyncDisposable: 'System',
	IComparable: 'System',
	IDisposable: 'System',
	IEquatable: 'System',
	IFormatProvider: 'System',
	InvalidOperationException: 'System',
	Lazy: 'System',
	Math: 'System',
	Memory: 'System',
	NotImplementedException: 'System',
	NotSupportedException: 'System',
	OperatingSystem: 'System',
	Predicate: 'System',
	Random: 'System',
	ReadOnlyMemory: 'System',
	ReadOnlySpan: 'System',
	Span: 'System',
	StringComparer: 'System',
	StringComparison: 'System',
	TimeOnly: 'System',
	TimeProvider: 'System',
	TimeSpan: 'System',
	Uri: 'System',
	Version: 'System',

	// System.Collections.Generic
	Comparer: 'System.Collections.Generic',
	Dictionary: 'System.Collections.Generic',
	EqualityComparer: 'System.Collections.Generic',
	HashSet: 'System.Collections.Generic',
	IAsyncEnumerable: 'System.Collections.Generic',
	ICollection: 'System.Collections.Generic',
	IDictionary: 'System.Collections.Generic',
	IEnumerable: 'System.Collections.Generic',
	IEnumerator: 'System.Collections.Generic',
	IList: 'System.Collections.Generic',
	IReadOnlyCollection: 'System.Collections.Generic',
	IReadOnlyDictionary: 'System.Collections.Generic',
	IReadOnlyList: 'System.Collections.Generic',
	IReadOnlySet: 'System.Collections.Generic',
	KeyNotFoundException: 'System.Collections.Generic',
	KeyValuePair: 'System.Collections.Generic',
	LinkedList: 'System.Collections.Generic',
	List: 'System.Collections.Generic',
	PriorityQueue: 'System.Collections.Generic',
	Queue: 'System.Collections.Generic',
	SortedDictionary: 'System.Collections.Generic',
	SortedSet: 'System.Collections.Generic',
	Stack: 'System.Collections.Generic',

	// System.Collections.Concurrent
	BlockingCollection: 'System.Collections.Concurrent',
	ConcurrentBag: 'System.Collections.Concurrent',
	ConcurrentDictionary: 'System.Collections.Concurrent',
	ConcurrentQueue: 'System.Collections.Concurrent',
	ConcurrentStack: 'System.Collections.Concurrent',

	// System.Collections.Immutable
	ImmutableArray: 'System.Collections.Immutable',
	ImmutableDictionary: 'System.Collections.Immutable',
	ImmutableHashSet: 'System.Collections.Immutable',
	ImmutableList: 'System.Collections.Immutable',

	// System.Collections.Frozen
	FrozenDictionary: 'System.Collections.Frozen',
	FrozenSet: 'System.Collections.Frozen',

	// System.Linq
	Enumerable: 'System.Linq',
	IGrouping: 'System.Linq',
	ILookup: 'System.Linq',
	IOrderedEnumerable: 'System.Linq',
	IQueryable: 'System.Linq',

	// System.Text
	Encoding: 'System.Text',
	Rune: 'System.Text',
	StringBuilder: 'System.Text',

	// System.Text.Json
	JsonDocument: 'System.Text.Json',
	JsonElement: 'System.Text.Json',
	JsonException: 'System.Text.Json',
	JsonSerializer: 'System.Text.Json',
	JsonSerializerOptions: 'System.Text.Json',
	Utf8JsonReader: 'System.Text.Json',
	Utf8JsonWriter: 'System.Text.Json',

	// System.Text.Json.Serialization
	JsonConverter: 'System.Text.Json.Serialization',
	JsonIgnoreAttribute: 'System.Text.Json.Serialization',
	JsonIgnore: 'System.Text.Json.Serialization',
	JsonPropertyName: 'System.Text.Json.Serialization',
	JsonPropertyNameAttribute: 'System.Text.Json.Serialization',
	JsonSerializable: 'System.Text.Json.Serialization',
	JsonSerializerContext: 'System.Text.Json.Serialization',
	JsonSourceGenerationOptions: 'System.Text.Json.Serialization',

	// System.Text.RegularExpressions
	Capture: 'System.Text.RegularExpressions',
	GeneratedRegex: 'System.Text.RegularExpressions',
	Match: 'System.Text.RegularExpressions',
	Regex: 'System.Text.RegularExpressions',
	RegexOptions: 'System.Text.RegularExpressions',

	// System.Threading & System.Threading.Tasks
	CancellationToken: 'System.Threading',
	CancellationTokenSource: 'System.Threading',
	Interlocked: 'System.Threading',
	Lock: 'System.Threading',
	ManualResetEventSlim: 'System.Threading',
	PeriodicTimer: 'System.Threading',
	ReaderWriterLockSlim: 'System.Threading',
	SemaphoreSlim: 'System.Threading',
	Thread: 'System.Threading',
	Channel: 'System.Threading.Channels',
	ChannelReader: 'System.Threading.Channels',
	ChannelWriter: 'System.Threading.Channels',
	Parallel: 'System.Threading.Tasks',
	Task: 'System.Threading.Tasks',
	TaskCompletionSource: 'System.Threading.Tasks',
	ValueTask: 'System.Threading.Tasks',

	// System.IO
	BinaryReader: 'System.IO',
	BinaryWriter: 'System.IO',
	Directory: 'System.IO',
	DirectoryInfo: 'System.IO',
	File: 'System.IO',
	FileInfo: 'System.IO',
	FileMode: 'System.IO',
	FileStream: 'System.IO',
	IOException: 'System.IO',
	MemoryStream: 'System.IO',
	Path: 'System.IO',
	Stream: 'System.IO',
	StreamReader: 'System.IO',
	StreamWriter: 'System.IO',
	TextReader: 'System.IO',
	TextWriter: 'System.IO',

	// System.Net & System.Net.Http
	HttpClient: 'System.Net.Http',
	HttpContent: 'System.Net.Http',
	HttpMethod: 'System.Net.Http',
	HttpRequestException: 'System.Net.Http',
	HttpRequestMessage: 'System.Net.Http',
	HttpResponseMessage: 'System.Net.Http',
	StringContent: 'System.Net.Http',
	HttpStatusCode: 'System.Net',
	IPAddress: 'System.Net',
	IPEndPoint: 'System.Net',

	// System.Diagnostics
	Activity: 'System.Diagnostics',
	Debug: 'System.Diagnostics',
	Debugger: 'System.Diagnostics',
	Process: 'System.Diagnostics',
	ProcessStartInfo: 'System.Diagnostics',
	Stopwatch: 'System.Diagnostics',
	Trace: 'System.Diagnostics',
	NotNullWhen: 'System.Diagnostics.CodeAnalysis',
	MaybeNullWhen: 'System.Diagnostics.CodeAnalysis',
	DynamicallyAccessedMembers: 'System.Diagnostics.CodeAnalysis',

	// System.Globalization & Security & Xml & Reflection & Interop
	CultureInfo: 'System.Globalization',
	NumberStyles: 'System.Globalization',
	Assembly: 'System.Reflection',
	MethodInfo: 'System.Reflection',
	PropertyInfo: 'System.Reflection',
	RuntimeInformation: 'System.Runtime.InteropServices',
	Marshal: 'System.Runtime.InteropServices',
	HashAlgorithmName: 'System.Security.Cryptography',
	IncrementalHash: 'System.Security.Cryptography',
	RandomNumberGenerator: 'System.Security.Cryptography',
	SHA256: 'System.Security.Cryptography',
	XmlDocument: 'System.Xml',
	XmlReader: 'System.Xml',
	XAttribute: 'System.Xml.Linq',
	XDocument: 'System.Xml.Linq',
	XElement: 'System.Xml.Linq',
	XName: 'System.Xml.Linq',

	// Testing & DI & Logging & AwAUI
	Assert: 'Xunit',
	Fact: 'Xunit',
	InlineData: 'Xunit',
	Theory: 'Xunit',
	IServiceCollection: 'Microsoft.Extensions.DependencyInjection',
	IServiceProvider: 'Microsoft.Extensions.DependencyInjection',
	ILogger: 'Microsoft.Extensions.Logging',
	ILoggerFactory: 'Microsoft.Extensions.Logging',
	LogLevel: 'Microsoft.Extensions.Logging',
	LoggerMessage: 'Microsoft.Extensions.Logging',
	IConfiguration: 'Microsoft.Extensions.Configuration',
	ComponentBase: 'AwAUI.Components',
	Parameter: 'AwAUI.Components',
};

// Known identifiers & extension methods per BCL namespace for provably-unused detection
const KNOWN_NAMESPACE_MEMBERS: Record<string, string[]> = {
	'System.Linq': [
		'Where', 'Select', 'SelectMany', 'First', 'FirstOrDefault', 'Single', 'SingleOrDefault',
		'Last', 'LastOrDefault', 'Any', 'All', 'Count', 'LongCount', 'Sum', 'Min', 'Max', 'Average',
		'OrderBy', 'OrderByDescending', 'ThenBy', 'ThenByDescending', 'GroupBy', 'Distinct', 'DistinctBy',
		'ToList', 'ToArray', 'ToDictionary', 'ToHashSet', 'ToLookup', 'Skip', 'Take', 'TakeWhile', 'SkipWhile',
		'Concat', 'Union', 'Intersect', 'Except', 'Zip', 'Aggregate', 'OfType', 'Cast', 'Contains', 'SequenceEqual',
		'Enumerable', 'IQueryable', 'IGrouping', 'ILookup', 'IOrderedEnumerable',
	],
};

// Populate KNOWN_NAMESPACE_MEMBERS from BCL_TYPE_TO_NAMESPACE automatically
for (const [typeName, ns] of Object.entries(BCL_TYPE_TO_NAMESPACE)) {
	if (!KNOWN_NAMESPACE_MEMBERS[ns]) {
		KNOWN_NAMESPACE_MEMBERS[ns] = [];
	}
	if (!KNOWN_NAMESPACE_MEMBERS[ns].includes(typeName)) {
		KNOWN_NAMESPACE_MEMBERS[ns].push(typeName);
	}
}

const VALUE_TYPES = new Set([
	'bool', 'byte', 'sbyte', 'char', 'decimal', 'double', 'float',
	'int', 'uint', 'long', 'ulong', 'short', 'ushort', 'nint', 'nuint',
	'Guid', 'DateTime', 'DateTimeOffset', 'DateOnly', 'TimeOnly', 'TimeSpan',
	'CancellationToken', 'Index', 'Range',
]);

function isSystemNamespace(target: string): boolean {
	return target === 'System' || target.startsWith('System.');
}

function compareUsings(a: CSharpUsingDirective, b: CSharpUsingDirective, sortSystemFirst: boolean): number {
	// Group order: 0 = global normal, 1 = normal, 2 = static, 3 = alias
	const groupOf = (u: CSharpUsingDirective): number => {
		const globalOffset = u.isGlobal ? 0 : 4;
		if (u.alias) return globalOffset + 3;
		if (u.isStatic) return globalOffset + 2;
		return globalOffset + 1;
	};
	const ga = groupOf(a);
	const gb = groupOf(b);
	if (ga !== gb) return ga - gb;

	if (!a.alias && !b.alias && sortSystemFirst) {
		const aSys = isSystemNamespace(a.target);
		const bSys = isSystemNamespace(b.target);
		if (aSys !== bSys) return aSys ? -1 : 1;
	}

	const keyA = a.alias ? `${a.alias}=${a.target}` : a.target;
	const keyB = b.alias ? `${b.alias}=${b.target}` : b.target;
	return keyA.localeCompare(keyB, 'en', { sensitivity: 'base' });
}

function formatUsingDirective(u: CSharpUsingDirective): string {
	const parts: string[] = [];
	if (u.isGlobal) parts.push('global');
	parts.push('using');
	if (u.isStatic) parts.push('static');
	if (u.alias) {
		parts.push(`${u.alias} = ${u.target};`);
	} else {
		parts.push(`${u.target};`);
	}
	return parts.join(' ');
}

function isUsingProvablyUnused(
	u: CSharpUsingDirective,
	codeIdentifiers: Set<string>,
	workspaceNamespaceTypes?: Map<string, Set<string>>
): boolean {
	if (u.isGlobal || u.isStatic) {
		return false;
	}
	if (u.alias) {
		return !codeIdentifiers.has(u.alias);
	}
	const knownBcl = KNOWN_NAMESPACE_MEMBERS[u.target];
	if (knownBcl) {
		const lastSeg = u.target.split('.').pop() ?? '';
		if (lastSeg && codeIdentifiers.has(lastSeg)) return false;
		return !knownBcl.some(sym => codeIdentifiers.has(sym));
	}
	if (workspaceNamespaceTypes && workspaceNamespaceTypes.has(u.target)) {
		const typesInNs = workspaceNamespaceTypes.get(u.target)!;
		const lastSeg = u.target.split('.').pop() ?? '';
		if (lastSeg && codeIdentifiers.has(lastSeg)) return false;
		for (const t of typesInNs) {
			if (codeIdentifiers.has(t)) return false;
		}
		return true;
	}
	return false;
}

export interface OrganizeUsingsResult {
	changed: boolean;
	text: string;
	keptCount: number;
	removedCount: number;
	removedUsings: string[];
}

export function organizeUsingsText(
	source: string,
	options?: {
		sortSystemFirst?: boolean;
		removeUnused?: boolean;
		workspaceNamespaceTypes?: Map<string, Set<string>>;
	}
): OrganizeUsingsResult {
	const doc = parseCSharpDocument(source);
	if (doc.usings.length === 0) {
		return { changed: false, text: source, keptCount: 0, removedCount: 0, removedUsings: [] };
	}

	const sortSystemFirst = options?.sortSystemFirst ?? true;
	const removeUnused = options?.removeUnused ?? true;

	// Only reorganize contiguous top-level header usings (those appearing before the first type decl)
	const firstTypeOffset = doc.types.length > 0 ? doc.types[0].headerOffsetStart : source.length;
	const headerUsings = doc.usings.filter(u => u.offsetStart < firstTypeOffset);
	if (headerUsings.length === 0) {
		return { changed: false, text: source, keptCount: 0, removedCount: 0, removedUsings: [] };
	}

	const seenKeys = new Set<string>();
	const kept: CSharpUsingDirective[] = [];
	const removedUsings: string[] = [];

	for (const u of headerUsings) {
		const dedupKey = `${u.isGlobal ? 'g:' : ''}${u.isStatic ? 's:' : ''}${u.alias ?? ''}=${u.target}`;
		if (seenKeys.has(dedupKey)) {
			removedUsings.push(u.raw);
			continue;
		}
		seenKeys.add(dedupKey);
		if (removeUnused && isUsingProvablyUnused(u, doc.codeIdentifiers, options?.workspaceNamespaceTypes)) {
			removedUsings.push(u.raw);
			continue;
		}
		kept.push(u);
	}

	kept.sort((a, b) => compareUsings(a, b, sortSystemFirst));

	const lines = source.split(/\r?\n/);
	const usingLineSet = new Set<number>();
	let firstUsingLine = Infinity;
	for (const u of headerUsings) {
		for (let l = u.lineStart; l <= u.lineEnd; l++) {
			usingLineSet.add(l);
			if (l < firstUsingLine) firstUsingLine = l;
		}
	}

	const indent = (lines[firstUsingLine] ?? '').match(/^[ \t]*/)?.[0] ?? '';
	const formatted = kept.map(u => `${indent}${formatUsingDirective(u)}`);

	const resultLines: string[] = [];
	let inserted = false;
	for (let i = 0; i < lines.length; i++) {
		if (usingLineSet.has(i)) {
			if (!inserted) {
				resultLines.push(...formatted);
				inserted = true;
			}
			continue;
		}
		// Avoid leaving extra leading blank lines if all usings were removed
		if (formatted.length === 0 && inserted && resultLines.length === firstUsingLine && lines[i].trim() === '') {
			continue;
		}
		resultLines.push(lines[i]);
	}

	const newText = resultLines.join(doc.eol);
	return {
		changed: newText !== source,
		text: newText,
		keptCount: kept.length,
		removedCount: removedUsings.length,
		removedUsings,
	};
}

export interface ConvertNamespaceResult {
	changed: boolean;
	text: string;
	fromStyle: 'block-scoped' | 'file-scoped' | 'none';
	toStyle: 'block-scoped' | 'file-scoped' | 'none';
	namespaceName: string | null;
}

export function convertNamespaceStyleText(source: string): ConvertNamespaceResult {
	const doc = parseCSharpDocument(source);
	const ns = doc.namespaceDecl;
	if (!ns) {
		return { changed: false, text: source, fromStyle: 'none', toStyle: 'none', namespaceName: null };
	}

	const lines = source.split(/\r?\n/);

	if (ns.kind === 'block-scoped' && ns.openBraceOffset !== null && ns.closeBraceLine !== null) {
		const openBraceLine = offsetToLine(buildLineStarts(source), ns.openBraceOffset);
		const nsIndent = (lines[ns.lineStart] ?? '').match(/^[ \t]*/)?.[0] ?? '';

		const before = lines.slice(0, ns.lineStart);
		const bodyRaw = lines.slice(openBraceLine + 1, ns.closeBraceLine);
		const after = lines.slice(ns.closeBraceLine + 1);

		const dedentedBody = bodyRaw.map(line => {
			if (line.trim().length === 0) return '';
			if (line.startsWith('    ')) return line.slice(4);
			if (line.startsWith('\t')) return line.slice(1);
			return line.replace(/^ {1,4}/, '');
		});

		// Trim leading blank lines directly after `{` and trailing blank lines directly before `}`
		while (dedentedBody.length > 0 && dedentedBody[0].trim() === '') dedentedBody.shift();
		while (dedentedBody.length > 0 && dedentedBody[dedentedBody.length - 1].trim() === '') dedentedBody.pop();

		const outLines = [
			...before,
			`${nsIndent}namespace ${ns.name};`,
			...(dedentedBody.length > 0 ? ['', ...dedentedBody] : []),
			...after,
		];
		const newText = outLines.join(doc.eol);
		return {
			changed: newText !== source,
			text: newText,
			fromStyle: 'block-scoped',
			toStyle: 'file-scoped',
			namespaceName: ns.name,
		};
	}

	if (ns.kind === 'file-scoped') {
		const nsIndent = (lines[ns.lineStart] ?? '').match(/^[ \t]*/)?.[0] ?? '';
		const before = lines.slice(0, ns.lineStart);
		const bodyRaw = lines.slice(ns.lineEnd + 1);

		// Preserve trailing empty line if source ends with newline
		const hasTrailingNewline = source.endsWith('\n');
		if (hasTrailingNewline && bodyRaw.length > 0 && bodyRaw[bodyRaw.length - 1] === '') {
			bodyRaw.pop();
		}
		while (bodyRaw.length > 0 && bodyRaw[0].trim() === '') bodyRaw.shift();
		while (bodyRaw.length > 0 && bodyRaw[bodyRaw.length - 1].trim() === '') bodyRaw.pop();

		const indentedBody = bodyRaw.map(line => (line.trim().length === 0 ? '' : `    ${line}`));
		const outLines = [
			...before,
			`${nsIndent}namespace ${ns.name}`,
			`${nsIndent}{`,
			...indentedBody,
			`${nsIndent}}`,
		];
		if (hasTrailingNewline) outLines.push('');

		const newText = outLines.join(doc.eol);
		return {
			changed: newText !== source,
			text: newText,
			fromStyle: 'file-scoped',
			toStyle: 'block-scoped',
			namespaceName: ns.name,
		};
	}

	return { changed: false, text: source, fromStyle: 'none', toStyle: 'none', namespaceName: null };
}

function toCamelParamName(memberName: string): string {
	let cleaned = memberName.replace(/^(?:m_|s_|_)+/, '');
	if (!cleaned) cleaned = 'value';
	return cleaned[0].toLowerCase() + cleaned.slice(1);
}

function isNonNullableReferenceType(typeName: string): boolean {
	const trimmed = typeName.trim();
	if (trimmed.endsWith('?')) return false;
	const base = trimmed.replace(/<.*>$/, '').replace(/\[\]$/, '').split('.').pop() ?? trimmed;
	if (trimmed.endsWith('[]')) return true;
	return !VALUE_TYPES.has(base);
}

export interface GenerateConstructorResult {
	changed: boolean;
	text: string;
	typeName: string | null;
	memberNames: string[];
}

export function generateConstructorText(
	source: string,
	options?: {
		cursorLine?: number;
		selectedMemberNames?: string[];
		generateNullChecks?: boolean;
	}
): GenerateConstructorResult {
	const doc = parseCSharpDocument(source);
	const targetType = findEnclosingType(doc, options?.cursorLine ?? 0);
	if (!targetType || targetType.openBraceOffset === null || targetType.closeBraceOffset === null) {
		return { changed: false, text: source, typeName: null, memberNames: [] };
	}

	const eligible = targetType.members.filter(
		m => (m.kind === 'field' || m.kind === 'property') && !m.isStatic
	);
	const chosen = options?.selectedMemberNames
		? eligible.filter(m => options.selectedMemberNames!.includes(m.name))
		: eligible;

	if (chosen.length === 0) {
		return { changed: false, text: source, typeName: targetType.name, memberNames: [] };
	}

	const memberIndent = `${targetType.indent}    `;
	const bodyIndent = `${memberIndent}    `;
	const emitNullChecks = options?.generateNullChecks ?? true;

	const paramDecls: string[] = [];
	const nullChecks: string[] = [];
	const assignments: string[] = [];

	for (const mem of chosen) {
		const paramName = toCamelParamName(mem.name);
		paramDecls.push(`${mem.type} ${paramName}`);
		if (emitNullChecks && isNonNullableReferenceType(mem.type)) {
			nullChecks.push(`${bodyIndent}ArgumentNullException.ThrowIfNull(${paramName});`);
		}
		const lhs = mem.name === paramName ? `this.${mem.name}` : mem.name;
		assignments.push(`${bodyIndent}${lhs} = ${paramName};`);
	}

	const ctorLines = [
		`${memberIndent}public ${targetType.name}(${paramDecls.join(', ')})`,
		`${memberIndent}{`,
		...nullChecks,
		...assignments,
		`${memberIndent}}`,
	];

	const lines = source.split(/\r?\n/);
	const lineStarts = buildLineStarts(source);
	const openLine = offsetToLine(lineStarts, targetType.openBraceOffset);
	const lastFieldOrPropLine = chosen.reduce((max, m) => Math.max(max, m.lineEnd), openLine);
	const insertAt = Math.min(lines.length, lastFieldOrPropLine + 1);

	const outLines = [
		...lines.slice(0, insertAt),
		'',
		...ctorLines,
		...lines.slice(insertAt),
	];

	return {
		changed: true,
		text: outLines.join(doc.eol),
		typeName: targetType.name,
		memberNames: chosen.map(m => m.name),
	};
}

export interface GenerateXmlDocResult {
	changed: boolean;
	text: string;
	targetKind: string | null;
	targetName: string | null;
}

export function generateXmlDocText(source: string, cursorLine = 0): GenerateXmlDocResult {
	const doc = parseCSharpDocument(source);
	const lines = source.split(/\r?\n/);

	// Find closest type or member at or below cursorLine
	type DocTarget = {
		kind: string;
		name: string;
		lineStart: number;
		indent: string;
		typeParameters: string[];
		parameters: Array<{ name: string; type: string }>;
		returnType: string | null;
	};

	const candidates: DocTarget[] = [];
	for (const t of doc.types) {
		candidates.push({
			kind: t.kind,
			name: t.name,
			lineStart: t.lineStart,
			indent: t.indent,
			typeParameters: t.typeParameters,
			parameters: [],
			returnType: null,
		});
		for (const mem of t.members) {
			candidates.push({
				kind: mem.kind,
				name: mem.name,
				lineStart: mem.lineStart,
				indent: mem.indent,
				typeParameters: mem.typeParameters,
				parameters: mem.parameters.map(p => ({ name: p.name, type: p.type })),
				returnType: mem.kind === 'method' ? mem.type : null,
			});
		}
	}

	candidates.sort((a, b) => a.lineStart - b.lineStart);
	const target = candidates.find(c => c.lineStart >= cursorLine)
		?? candidates.filter(c => c.lineStart <= cursorLine).pop();

	if (!target) {
		return { changed: false, text: source, targetKind: null, targetName: null };
	}

	// Walk upward past attribute lines `[Fact]` so XML doc goes above attributes
	let insertLine = target.lineStart;
	while (insertLine > 0 && /^\s*\[/.test(lines[insertLine - 1])) {
		insertLine--;
	}
	if (insertLine > 0 && /^\s*\/\/\//.test(lines[insertLine - 1])) {
		return { changed: false, text: source, targetKind: target.kind, targetName: target.name };
	}

	const summaryText = target.kind === 'constructor'
		? `Initializes a new instance of the <see cref="${target.name}"/> class.`
		: `Represents or performs <c>${target.name}</c>.`;

	const docLines: string[] = [
		`${target.indent}/// <summary>`,
		`${target.indent}/// ${summaryText}`,
		`${target.indent}/// </summary>`,
	];

	for (const tp of target.typeParameters) {
		docLines.push(`${target.indent}/// <typeparam name="${tp}">Type parameter ${tp}.</typeparam>`);
	}
	for (const param of target.parameters) {
		docLines.push(`${target.indent}/// <param name="${param.name}">The ${param.name} parameter.</param>`);
	}
	if (target.returnType && target.returnType !== 'void') {
		const isVoidTask = target.returnType === 'Task' || target.returnType === 'ValueTask';
		docLines.push(
			`${target.indent}/// <returns>${isVoidTask ? 'A task representing the asynchronous operation.' : `The resulting <see cref="${target.returnType.replace(/<.*>/, '')}"/> value.`}</returns>`
		);
	}

	const outLines = [
		...lines.slice(0, insertLine),
		...docLines,
		...lines.slice(insertLine),
	];

	return {
		changed: true,
		text: outLines.join(doc.eol),
		targetKind: target.kind,
		targetName: target.name,
	};
}

export interface ExtractInterfaceResult {
	changed: boolean;
	text: string;
	interfaceName: string | null;
	interfaceCode: string | null;
	extractedMembers: string[];
}

export function extractInterfaceText(
	source: string,
	cursorLine = 0,
	options?: { interfaceName?: string }
): ExtractInterfaceResult {
	const doc = parseCSharpDocument(source);
	const targetType = findEnclosingType(doc, cursorLine);
	if (!targetType || targetType.kind === 'interface' || targetType.kind === 'enum') {
		return { changed: false, text: source, interfaceName: null, interfaceCode: null, extractedMembers: [] };
	}

	const publicMembers = targetType.members.filter(
		m => m.isPublic && !m.isStatic && (m.kind === 'method' || m.kind === 'property' || m.kind === 'event')
	);
	if (publicMembers.length === 0) {
		return { changed: false, text: source, interfaceName: null, interfaceCode: null, extractedMembers: [] };
	}

	const genericSuffix = targetType.typeParameters.length > 0
		? `<${targetType.typeParameters.join(', ')}>`
		: '';
	const interfaceName = options?.interfaceName || `I${targetType.name}`;
	const fullInterfaceRef = `${interfaceName}${genericSuffix}`;
	const memberIndent = `${targetType.indent}    `;

	const interfaceLines = [
		`${targetType.indent}public interface ${fullInterfaceRef}`,
		`${targetType.indent}{`,
		...publicMembers.map(m => `${memberIndent}${m.signature}`),
		`${targetType.indent}}`,
	];
	const interfaceCode = interfaceLines.join(doc.eol);

	// Wire `: I<ClassName>` into the class header if not already present
	const alreadyImplements = targetType.baseTypes.some(
		b => b.replace(/<.*>$/, '').trim() === interfaceName
	);

	let updatedSource = source;
	if (!alreadyImplements) {
		const headerChunk = source.slice(targetType.headerOffsetStart, targetType.headerOffsetEnd);
		const braceIdx = headerChunk.lastIndexOf('{');
		if (braceIdx >= 0) {
			const beforeBrace = headerChunk.slice(0, braceIdx).replace(/\s+$/, '');
			const trailingWs = headerChunk.slice(beforeBrace.length, braceIdx);
			let patchedHeader: string;
			if (targetType.baseTypes.length > 0) {
				patchedHeader = `${beforeBrace}, ${fullInterfaceRef}${trailingWs}{`;
			} else {
				patchedHeader = `${beforeBrace} : ${fullInterfaceRef}${trailingWs}{`;
			}
			updatedSource = source.slice(0, targetType.headerOffsetStart)
				+ patchedHeader
				+ source.slice(targetType.headerOffsetEnd);
		}
	}

	// Insert interface declaration above the target type (above its attributes/xml docs)
	const lines = updatedSource.split(/\r?\n/);
	let insertLine = targetType.lineStart;
	while (insertLine > 0 && (/^\s*\[/.test(lines[insertLine - 1]) || /^\s*\/\/\//.test(lines[insertLine - 1]))) {
		insertLine--;
	}

	const outLines = [
		...lines.slice(0, insertLine),
		...interfaceLines,
		'',
		...lines.slice(insertLine),
	];

	return {
		changed: true,
		text: outLines.join(doc.eol),
		interfaceName,
		interfaceCode,
		extractedMembers: publicMembers.map(m => m.name),
	};
}

export interface ImplementInterfaceResult {
	changed: boolean;
	text: string;
	implementedInterfaces: string[];
	addedMembers: string[];
}

export function implementInterfaceText(
	source: string,
	cursorLine = 0,
	externalInterfaces?: CSharpTypeDecl[]
): ImplementInterfaceResult {
	const doc = parseCSharpDocument(source);
	const targetType = findEnclosingType(doc, cursorLine);
	if (!targetType || targetType.kind === 'interface' || targetType.closeBraceOffset === null) {
		return { changed: false, text: source, implementedInterfaces: [], addedMembers: [] };
	}

	const interfaceCatalog = new Map<string, CSharpTypeDecl>();
	for (const iface of externalInterfaces ?? []) {
		if (iface.kind === 'interface') {
			interfaceCatalog.set(iface.name, iface);
		}
	}
	for (const t of doc.types) {
		if (t.kind === 'interface') {
			interfaceCatalog.set(t.name, t);
		}
	}

	const existingMemberKeys = new Set<string>();
	for (const m of targetType.members) {
		if (m.kind === 'method') {
			existingMemberKeys.add(`m:${m.name}/${m.parameters.length}`);
		} else {
			existingMemberKeys.add(`o:${m.name}`);
		}
	}

	const memberIndent = `${targetType.indent}    `;
	const bodyIndent = `${memberIndent}    `;
	const stubs: string[] = [];
	const implementedInterfaces: string[] = [];
	const addedMembers: string[] = [];

	for (const rawBase of targetType.baseTypes) {
		const simpleBase = rawBase.replace(/<.*>$/, '').split('.').pop()?.trim() ?? '';
		const iface = interfaceCatalog.get(simpleBase);
		if (!iface) continue;
		implementedInterfaces.push(iface.name);

		for (const mem of iface.members) {
			if (mem.kind === 'method') {
				const key = `m:${mem.name}/${mem.parameters.length}`;
				if (existingMemberKeys.has(key)) continue;
				existingMemberKeys.add(key);
				const gen = mem.typeParameters.length > 0 ? `<${mem.typeParameters.join(', ')}>` : '';
				const params = mem.parameters.map(p => p.raw).join(', ');
				stubs.push(
					`${memberIndent}public ${mem.type} ${mem.name}${gen}(${params})`,
					`${memberIndent}{`,
					`${bodyIndent}throw new NotImplementedException();`,
					`${memberIndent}}`
				);
				addedMembers.push(mem.name);
			} else if (mem.kind === 'property') {
				const key = `o:${mem.name}`;
				if (existingMemberKeys.has(key)) continue;
				existingMemberKeys.add(key);
				const hasSet = /\bset\b/.test(mem.signature);
				const hasInit = /\binit\b/.test(mem.signature);
				if (hasSet) {
					stubs.push(
						`${memberIndent}public ${mem.type} ${mem.name}`,
						`${memberIndent}{`,
						`${bodyIndent}get => throw new NotImplementedException();`,
						`${bodyIndent}set => throw new NotImplementedException();`,
						`${memberIndent}}`
					);
				} else if (hasInit) {
					stubs.push(`${memberIndent}public ${mem.type} ${mem.name} { get; init; }`);
				} else {
					stubs.push(`${memberIndent}public ${mem.type} ${mem.name} => throw new NotImplementedException();`);
				}
				addedMembers.push(mem.name);
			} else if (mem.kind === 'event') {
				const key = `o:${mem.name}`;
				if (existingMemberKeys.has(key)) continue;
				existingMemberKeys.add(key);
				stubs.push(`${memberIndent}public event ${mem.type} ${mem.name};`);
				addedMembers.push(mem.name);
			}
		}
	}

	if (stubs.length === 0) {
		return { changed: false, text: source, implementedInterfaces, addedMembers: [] };
	}

	const lineStarts = buildLineStarts(source);
	const closeLine = offsetToLine(lineStarts, targetType.closeBraceOffset);
	const lines = source.split(/\r?\n/);
	const needsLeadingBlank = closeLine > 0 && lines[closeLine - 1].trim() !== '' && lines[closeLine - 1].trim() !== '{';

	const outLines = [
		...lines.slice(0, closeLine),
		...(needsLeadingBlank ? [''] : []),
		...stubs,
		...lines.slice(closeLine),
	];

	return {
		changed: true,
		text: outLines.join(doc.eol),
		implementedInterfaces,
		addedMembers,
	};
}

export interface AddMissingUsingResult {
	changed: boolean;
	text: string;
	symbol: string;
	resolvedNamespace: string | null;
	candidates: string[];
	alreadyImported: boolean;
}

export function resolveNamespaceCandidatesForSymbol(
	symbol: string,
	workspaceSymbolToNamespaces?: Map<string, string[]>
): string[] {
	const cleanSymbol = symbol.replace(/<.*>$/, '').trim();
	const out: string[] = [];
	const addUnique = (ns: string) => {
		if (ns && !out.includes(ns)) out.push(ns);
	};

	const bclNs = BCL_TYPE_TO_NAMESPACE[cleanSymbol] ?? BCL_TYPE_TO_NAMESPACE[`${cleanSymbol}Attribute`];
	if (bclNs) addUnique(bclNs);

	if (workspaceSymbolToNamespaces) {
		const wsMatches = workspaceSymbolToNamespaces.get(cleanSymbol) ?? [];
		for (const ns of wsMatches) addUnique(ns);
	}
	return out;
}

export function insertUsingDirective(
	source: string,
	namespaceToAdd: string,
	sortSystemFirst = true
): { changed: boolean; text: string; alreadyImported: boolean } {
	const doc = parseCSharpDocument(source);
	if (doc.namespaceDecl?.name === namespaceToAdd) {
		return { changed: false, text: source, alreadyImported: true };
	}
	if (doc.usings.some(u => !u.alias && !u.isStatic && u.target === namespaceToAdd)) {
		return { changed: false, text: source, alreadyImported: true };
	}

	const lines = source.split(/\r?\n/);
	const newDirective = `using ${namespaceToAdd};`;

	if (doc.usings.length > 0) {
		const insertAfter = doc.usings[doc.usings.length - 1].lineEnd;
		const indent = (lines[doc.usings[0].lineStart] ?? '').match(/^[ \t]*/)?.[0] ?? '';
		const withInserted = [
			...lines.slice(0, insertAfter + 1),
			`${indent}${newDirective}`,
			...lines.slice(insertAfter + 1),
		].join(doc.eol);
		const organized = organizeUsingsText(withInserted, { sortSystemFirst, removeUnused: false });
		return { changed: true, text: organized.text, alreadyImported: false };
	}

	// No existing usings — insert after leading file header comments / #nullable directives
	let insertLine = 0;
	while (insertLine < lines.length) {
		const trimmed = lines[insertLine].trim();
		if (trimmed === '' || trimmed.startsWith('//') || trimmed.startsWith('#nullable') || trimmed.startsWith('#pragma')) {
			insertLine++;
			continue;
		}
		break;
	}

	const outLines = [
		...lines.slice(0, insertLine),
		newDirective,
		...(lines[insertLine]?.trim() ? [''] : []),
		...lines.slice(insertLine),
	];
	return { changed: true, text: outLines.join(doc.eol), alreadyImported: false };
}

export function addMissingUsingText(
	source: string,
	symbol: string,
	options?: {
		preferredNamespace?: string;
		workspaceSymbolToNamespaces?: Map<string, string[]>;
		sortSystemFirst?: boolean;
	}
): AddMissingUsingResult {
	const candidates = resolveNamespaceCandidatesForSymbol(symbol, options?.workspaceSymbolToNamespaces);
	const chosen = options?.preferredNamespace ?? candidates[0] ?? null;
	if (!chosen) {
		return {
			changed: false,
			text: source,
			symbol,
			resolvedNamespace: null,
			candidates: [],
			alreadyImported: false,
		};
	}

	const inserted = insertUsingDirective(source, chosen, options?.sortSystemFirst ?? true);
	return {
		changed: inserted.changed,
		text: inserted.text,
		symbol,
		resolvedNamespace: chosen,
		candidates,
		alreadyImported: inserted.alreadyImported,
	};
}

export interface ToggleAsyncMethodResult {
	changed: boolean;
	text: string;
	methodName: string | null;
	direction: 'sync-to-async' | 'async-to-sync' | 'none';
	addedTasksUsing: boolean;
}

export function toggleAsyncMethodText(
	source: string,
	cursorLine = 0,
	options?: { sortSystemFirst?: boolean }
): ToggleAsyncMethodResult {
	const doc = parseCSharpDocument(source);
	const targetType = findEnclosingType(doc, cursorLine);
	if (!targetType) {
		return { changed: false, text: source, methodName: null, direction: 'none', addedTasksUsing: false };
	}

	const methods = targetType.members.filter(m => m.kind === 'method');
	const method = methods.find(m => cursorLine >= m.lineStart && cursorLine <= m.lineEnd)
		?? methods.find(m => m.lineStart >= cursorLine)
		?? methods[0];

	if (!method) {
		return { changed: false, text: source, methodName: null, direction: 'none', addedTasksUsing: false };
	}

	const masked = maskCommentsAndStrings(source);
	const headerSlice = source.slice(method.offsetStart, method.offsetEnd);
	const maskedSlice = masked.slice(method.offsetStart, method.offsetEnd);
	const openBraceRel = maskedSlice.indexOf('{');
	const arrowRel = maskedSlice.indexOf('=>');
	const sigEndRel = openBraceRel >= 0 && (arrowRel < 0 || openBraceRel < arrowRel)
		? openBraceRel
		: (arrowRel >= 0 ? arrowRel : headerSlice.length);

	const sig = headerSlice.slice(0, sigEndRel);
	const restOfMember = headerSlice.slice(sigEndRel);

	// Restrict return-type/async edits strictly to the prefix before the method name & parameter list
	const parenIdx = sig.indexOf('(');
	const beforeParams = parenIdx >= 0 ? sig.slice(0, parenIdx) : sig;
	const fromParams = parenIdx >= 0 ? sig.slice(parenIdx) : '';
	const nameIdx = beforeParams.lastIndexOf(method.name);
	const beforeName = nameIdx >= 0 ? beforeParams.slice(0, nameIdx) : beforeParams;
	const nameAndAfter = (nameIdx >= 0 ? beforeParams.slice(nameIdx) : '') + fromParams;

	let newBeforeName = beforeName;
	let direction: ToggleAsyncMethodResult['direction'] = 'none';
	let addedTasksUsing = false;

	if (method.isAsync || /^(?:Task|ValueTask)(?:<.+>)?$/.test(method.type)) {
		// Async -> Sync
		direction = 'async-to-sync';
		newBeforeName = newBeforeName.replace(/\basync\s+/, '');
		const genericTaskMatch = method.type.match(/^(?:Task|ValueTask)<(.+)>$/);
		const retIdx = newBeforeName.lastIndexOf(method.type);
		if (retIdx >= 0) {
			const unwrapped = genericTaskMatch ? genericTaskMatch[1].trim() : 'void';
			newBeforeName = newBeforeName.slice(0, retIdx) + unwrapped + newBeforeName.slice(retIdx + method.type.length);
		}
	} else {
		// Sync -> Async
		direction = 'sync-to-async';
		const wrappedReturn = method.type === 'void' ? 'Task' : `Task<${method.type}>`;
		const retIdx = newBeforeName.lastIndexOf(method.type);
		if (retIdx >= 0) {
			newBeforeName = newBeforeName.slice(0, retIdx) + `async ${wrappedReturn}` + newBeforeName.slice(retIdx + method.type.length);
		}
	}

	const newSig = newBeforeName + nameAndAfter;
	if (newSig === sig) {
		return { changed: false, text: source, methodName: method.name, direction: 'none', addedTasksUsing: false };
	}

	let updated = source.slice(0, method.offsetStart) + newSig + restOfMember + source.slice(method.offsetEnd);
	if (direction === 'sync-to-async') {
		const ins = insertUsingDirective(updated, 'System.Threading.Tasks', options?.sortSystemFirst ?? true);
		if (ins.changed) {
			updated = ins.text;
			addedTasksUsing = true;
		}
	}

	return {
		changed: updated !== source,
		text: updated,
		methodName: method.name,
		direction,
		addedTasksUsing,
	};
}
