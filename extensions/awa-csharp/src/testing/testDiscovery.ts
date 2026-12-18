// Multi-framework C# Test Discovery (xUnit v2/v3, NUnit, MSTest) via fast AST/attribute scan
// plus optional authoritative `dotnet test --no-build --list-tests` reconciliation.

import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { readdir, readFile, stat } from 'node:fs/promises';
import { dirname, join, resolve } from 'node:path';
import type { CSharpWorkspaceModel, WorkspaceModelSnapshot } from '../solution/workspaceModel.ts';
import { parseCSharpDocumentForDiscovery, sliceLineFromStarts } from '../utils/csharpAstLite.ts';

export type TestFrameworkKind = 'xunit' | 'nunit' | 'mstest';

export interface DiscoveredTestCase {
	id: string;
	fqn: string;
	projectName: string;
	projectPath: string;
	filePath: string;
	line: number; // 1-based line number of method declaration
	classLine: number; // 1-based line number of class declaration
	namespace: string;
	className: string;
	methodName: string;
	framework: TestFrameworkKind;
	isParameterized: boolean;
	dataCaseCount: number;
	attributes: string[];
}

const IGNORED_DIRS = new Set([
	'bin',
	'obj',
	'.git',
	'.vs',
	'.vscode',
	'.idea',
	'node_modules',
	'artifacts',
	'packages',
	'dist',
	'out',
	'TestResults',
]);

const TEST_ATTR_PRECHECK_RE = /\[\s*(?:[a-z]+\s*:\s*)?(?:Fact|Theory|StaFact|WpfFact|Test|TestCase|TestMethod|DataTestMethod|Xunit\.|NUnit\.|Microsoft\.VisualStudio\.TestTools)/;

export function hasPotentialTestAttribute(source: string): boolean {
	return source.indexOf('[') >= 0 && TEST_ATTR_PRECHECK_RE.test(source);
}

const XUNIT_ATTRS = new Set(['Fact', 'FactAttribute', 'Theory', 'TheoryAttribute', 'StaFact', 'WpfFact']);
const XUNIT_DATA_ATTRS = new Set(['InlineData', 'InlineDataAttribute', 'MemberData', 'MemberDataAttribute', 'ClassData', 'ClassDataAttribute']);
const NUNIT_ATTRS = new Set(['Test', 'TestAttribute', 'TestCase', 'TestCaseAttribute', 'TestCaseSource', 'TestCaseSourceAttribute', 'Theory']);
const NUNIT_DATA_ATTRS = new Set(['TestCase', 'TestCaseAttribute', 'TestCaseSource', 'TestCaseSourceAttribute']);
const MSTEST_ATTRS = new Set(['TestMethod', 'TestMethodAttribute', 'DataTestMethod', 'DataTestMethodAttribute']);
const MSTEST_DATA_ATTRS = new Set(['DataRow', 'DataRowAttribute', 'DynamicData', 'DynamicDataAttribute']);

function extractAttributeNamesFromBlock(masked: string, lineStarts: number[], methodLineZero: number): string[] {
	const attrs: string[] = [];
	let lineIdx = methodLineZero - 1;
	let collecting = true;
	let bracketBalance = 0;

	while (lineIdx >= 0 && collecting) {
		const trimmed = sliceLineFromStarts(masked, lineStarts, lineIdx).trim();
		if (trimmed === '' || trimmed.startsWith('///') || trimmed.startsWith('//')) {
			if (attrs.length > 0 && bracketBalance === 0 && trimmed === '') {
				break;
			}
			lineIdx--;
			continue;
		}
		if (trimmed.startsWith('#')) {
			lineIdx--;
			continue;
		}

		// Track multiline attributes walking upward
		for (let i = trimmed.length - 1; i >= 0; i--) {
			if (trimmed[i] === ']') bracketBalance++;
			else if (trimmed[i] === '[') bracketBalance--;
		}

		if (trimmed.startsWith('[') || trimmed.endsWith(']') || bracketBalance > 0) {
			// Extract attribute tokens inside [...]
			const attrRe = /(?:\[|,)\s*(?:[a-z]+\s*:\s*)?([A-Za-z_][\w.]*)/g;
			let m: RegExpExecArray | null;
			while ((m = attrRe.exec(trimmed)) !== null) {
				attrs.push(m[1]);
			}
			lineIdx--;
			continue;
		}
		collecting = false;
	}

	return attrs;
}

function classifyTestAttributes(
	rawAttrs: string[],
	sourceUsings: Set<string>
): { framework: TestFrameworkKind; isParameterized: boolean; dataCaseCount: number } | null {
	if (rawAttrs.length === 0) return null;
	const simpleNames = rawAttrs.map(a => a.split('.').pop() ?? a);

	const hasXunitUsing = sourceUsings.has('Xunit');
	const hasNunitUsing = sourceUsings.has('NUnit.Framework');
	const hasMsTestUsing = sourceUsings.has('Microsoft.VisualStudio.TestTools.UnitTesting');

	// Check explicit qualified prefixes first
	for (const a of rawAttrs) {
		if (a.startsWith('Xunit.')) {
			const simple = a.split('.').pop()!;
			if (XUNIT_ATTRS.has(simple)) {
				const isParam = simple.startsWith('Theory') || simpleNames.some(n => XUNIT_DATA_ATTRS.has(n));
				const dataCount = simpleNames.filter(n => n === 'InlineData' || n === 'InlineDataAttribute').length;
				return { framework: 'xunit', isParameterized: isParam, dataCaseCount: dataCount };
			}
		}
		if (a.startsWith('NUnit.Framework.')) {
			const simple = a.split('.').pop()!;
			if (NUNIT_ATTRS.has(simple)) {
				const isParam = simpleNames.some(n => NUNIT_DATA_ATTRS.has(n));
				const dataCount = simpleNames.filter(n => n === 'TestCase' || n === 'TestCaseAttribute').length;
				return { framework: 'nunit', isParameterized: isParam, dataCaseCount: dataCount };
			}
		}
		if (a.startsWith('Microsoft.VisualStudio.TestTools.UnitTesting.')) {
			const simple = a.split('.').pop()!;
			if (MSTEST_ATTRS.has(simple)) {
				const isParam = simple.startsWith('DataTestMethod') || simpleNames.some(n => MSTEST_DATA_ATTRS.has(n));
				const dataCount = simpleNames.filter(n => n === 'DataRow' || n === 'DataRowAttribute').length;
				return { framework: 'mstest', isParameterized: isParam, dataCaseCount: dataCount };
			}
		}
	}

	// MSTest unambiguous attributes
	if (simpleNames.some(n => MSTEST_ATTRS.has(n))) {
		const isParam = simpleNames.includes('DataTestMethod') || simpleNames.includes('DataTestMethodAttribute') || simpleNames.some(n => MSTEST_DATA_ATTRS.has(n));
		const dataCount = simpleNames.filter(n => n === 'DataRow' || n === 'DataRowAttribute').length;
		return { framework: 'mstest', isParameterized: isParam, dataCaseCount: dataCount };
	}

	// NUnit unambiguous attributes ([Test], [TestCase], [TestCaseSource])
	if (simpleNames.some(n => n === 'Test' || n === 'TestAttribute' || NUNIT_DATA_ATTRS.has(n))) {
		const isParam = simpleNames.some(n => NUNIT_DATA_ATTRS.has(n));
		const dataCount = simpleNames.filter(n => n === 'TestCase' || n === 'TestCaseAttribute').length;
		return { framework: 'nunit', isParameterized: isParam, dataCaseCount: dataCount };
	}

	// xUnit ([Fact], [Theory], [InlineData], [MemberData], [ClassData])
	if (simpleNames.some(n => XUNIT_ATTRS.has(n))) {
		// Disambiguate [Theory] between NUnit and xUnit
		if (!simpleNames.some(n => n === 'Fact' || n === 'FactAttribute') && hasNunitUsing && !hasXunitUsing && !hasMsTestUsing) {
			return { framework: 'nunit', isParameterized: true, dataCaseCount: 0 };
		}
		const isParam = simpleNames.some(n => n === 'Theory' || n === 'TheoryAttribute' || XUNIT_DATA_ATTRS.has(n));
		const dataCount = simpleNames.filter(n => n === 'InlineData' || n === 'InlineDataAttribute').length;
		return { framework: 'xunit', isParameterized: isParam, dataCaseCount: dataCount };
	}

	return null;
}

export function discoverTestsInSource(
	source: string,
	filePath: string,
	projectName = 'Workspace',
	projectPath = ''
): DiscoveredTestCase[] {
	if (!source || !hasPotentialTestAttribute(source)) {
		return [];
	}

	const { parsed, masked, lineStarts } = parseCSharpDocumentForDiscovery(source);
	const usingTargets = new Set(parsed.usings.map(u => u.target));
	const ns = parsed.namespaceDecl?.name ?? '';
	const fullFilePath = resolve(filePath);
	const idPrefix = projectPath || projectName;
	const results: DiscoveredTestCase[] = [];

	for (const typeDecl of parsed.types) {
		if (typeDecl.kind === 'interface' || typeDecl.kind === 'enum') continue;
		for (const member of typeDecl.members) {
			if (member.kind !== 'method') continue;
			const rawAttrs = extractAttributeNamesFromBlock(masked, lineStarts, member.lineStart);
			const classified = classifyTestAttributes(rawAttrs, usingTargets);
			if (!classified) continue;

			const fqn = ns
				? `${ns}.${typeDecl.name}.${member.name}`
				: `${typeDecl.name}.${member.name}`;

			results.push({
				id: `${idPrefix}::${fqn}`,
				fqn,
				projectName,
				projectPath,
				filePath: fullFilePath,
				line: member.lineStart + 1,
				classLine: typeDecl.lineStart + 1,
				namespace: ns || '(global)',
				className: typeDecl.name,
				methodName: member.name,
				framework: classified.framework,
				isParameterized: classified.isParameterized,
				dataCaseCount: classified.dataCaseCount,
				attributes: rawAttrs,
			});
		}
	}

	return results;
}

function collectCsFilesInDir(dir: string, maxDepth = 7): string[] {
	const out: string[] = [];
	function walk(current: string, depth: number): void {
		if (depth > maxDepth) return;
		let dirents;
		try {
			dirents = readdirSync(current, { withFileTypes: true });
		} catch {
			return;
		}
		dirents.sort((a, b) => (a.name < b.name ? -1 : (a.name > b.name ? 1 : 0)));
		for (const dirent of dirents) {
			const name = dirent.name;
			if (IGNORED_DIRS.has(name) || name.startsWith('.')) continue;
			if (dirent.isDirectory()) {
				if (depth < maxDepth) {
					walk(join(current, name), depth + 1);
				}
			} else if (dirent.isFile()) {
				if (name.toLowerCase().endsWith('.cs')) {
					out.push(join(current, name));
				}
			} else if (dirent.isSymbolicLink()) {
				const full = join(current, name);
				let st;
				try {
					st = statSync(full);
				} catch {
					continue;
				}
				if (st.isDirectory()) {
					if (depth < maxDepth) {
						walk(full, depth + 1);
					}
				} else if (st.isFile() && name.toLowerCase().endsWith('.cs')) {
					out.push(full);
				}
			}
		}
	}
	if (existsSync(dir)) {
		walk(dir, 0);
	}
	return out;
}

async function collectCsFilesInDirAsync(dir: string, maxDepth = 7, signal?: AbortSignal): Promise<string[]> {
	const out: string[] = [];
	async function walk(current: string, depth: number): Promise<void> {
		if (signal?.aborted || depth > maxDepth) return;
		let dirents;
		try {
			dirents = await readdir(current, { withFileTypes: true });
		} catch {
			return;
		}
		if (signal?.aborted) return;
		dirents.sort((a, b) => (a.name < b.name ? -1 : (a.name > b.name ? 1 : 0)));
		for (const dirent of dirents) {
			if (signal?.aborted) return;
			const name = dirent.name;
			if (IGNORED_DIRS.has(name) || name.startsWith('.')) continue;
			if (dirent.isDirectory()) {
				if (depth < maxDepth) {
					await walk(join(current, name), depth + 1);
				}
			} else if (dirent.isFile()) {
				if (name.toLowerCase().endsWith('.cs')) {
					out.push(join(current, name));
				}
			} else if (dirent.isSymbolicLink()) {
				const full = join(current, name);
				let st;
				try {
					st = await stat(full);
				} catch {
					continue;
				}
				if (st.isDirectory()) {
					if (depth < maxDepth) {
						await walk(full, depth + 1);
					}
				} else if (st.isFile() && name.toLowerCase().endsWith('.cs')) {
					out.push(full);
				}
			}
		}
	}
	if (existsSync(dir)) {
		await walk(dir, 0);
	}
	return out;
}

export function discoverTestsInWorkspace(
	_workspaceModel: CSharpWorkspaceModel,
	snapshot: WorkspaceModelSnapshot
): DiscoveredTestCase[] {
	const allTests: DiscoveredTestCase[] = [];

	if (snapshot.projects.length > 0) {
		// Only scan projects identified as test projects; never scan non-test production projects.
		const testProjects = snapshot.projects.filter(p => p.isTestProject);
		for (const proj of testProjects) {
			const projDir = dirname(proj.filePath);
			const csFiles = collectCsFilesInDir(projDir);
			for (const csFile of csFiles) {
				try {
					const content = readFileSync(csFile, 'utf8');
					if (!hasPotentialTestAttribute(content)) {
						continue;
					}
					const found = discoverTestsInSource(content, csFile, proj.name, proj.filePath);
					if (found.length > 0) {
						allTests.push(...found);
					}
				} catch {
					// Ignore unreadable files.
				}
			}
		}
	} else {
		// Safe fallback when workspace has loose .cs files without any .csproj.
		for (const root of snapshot.workspaceRoots) {
			const csFiles = collectCsFilesInDir(root);
			for (const csFile of csFiles) {
				try {
					const content = readFileSync(csFile, 'utf8');
					if (!hasPotentialTestAttribute(content)) {
						continue;
					}
					const found = discoverTestsInSource(content, csFile, 'Workspace', '');
					if (found.length > 0) {
						allTests.push(...found);
					}
				} catch {
					// Ignore unreadable files.
				}
			}
		}
	}

	allTests.sort((a, b) => a.projectName.localeCompare(b.projectName) || a.fqn.localeCompare(b.fqn));
	return allTests;
}

export async function discoverTestsInWorkspaceAsync(
	_workspaceModel: CSharpWorkspaceModel,
	snapshot: WorkspaceModelSnapshot,
	signal?: AbortSignal
): Promise<DiscoveredTestCase[] | null> {
	if (signal?.aborted) return null;

	const jobs: Array<{ csFile: string; projectName: string; projectPath: string }> = [];
	if (snapshot.projects.length > 0) {
		const testProjects = snapshot.projects.filter(p => p.isTestProject);
		for (const proj of testProjects) {
			if (signal?.aborted) return null;
			const projDir = dirname(proj.filePath);
			const csFiles = await collectCsFilesInDirAsync(projDir, 7, signal);
			for (const csFile of csFiles) {
				jobs.push({ csFile, projectName: proj.name, projectPath: proj.filePath });
			}
		}
	} else {
		for (const root of snapshot.workspaceRoots) {
			if (signal?.aborted) return null;
			const csFiles = await collectCsFilesInDirAsync(root, 7, signal);
			for (const csFile of csFiles) {
				jobs.push({ csFile, projectName: 'Workspace', projectPath: '' });
			}
		}
	}

	if (signal?.aborted) return null;
	if (jobs.length === 0) return [];

	const allTests: DiscoveredTestCase[] = [];
	const batchSize = 8;
	for (let i = 0; i < jobs.length; i += batchSize) {
		if (signal?.aborted) return null;
		const batch = jobs.slice(i, i + batchSize);
		const contents = await Promise.all(
			batch.map(async job => {
				try {
					return await readFile(job.csFile, 'utf8');
				} catch {
					return null;
				}
			})
		);
		if (signal?.aborted) return null;
		for (let j = 0; j < batch.length; j++) {
			const content = contents[j];
			if (!content || !hasPotentialTestAttribute(content)) continue;
			const found = discoverTestsInSource(content, batch[j].csFile, batch[j].projectName, batch[j].projectPath);
			if (found.length > 0) {
				allTests.push(...found);
			}
		}
	}

	if (signal?.aborted) return null;
	allTests.sort((a, b) => a.projectName.localeCompare(b.projectName) || a.fqn.localeCompare(b.fqn));
	return allTests;
}

export function parseDotnetListTestsOutput(output: string): string[] {
	const lines = output.split(/\r?\n/);
	const tests: string[] = [];
	let inSection = false;

	for (const rawLine of lines) {
		if (/The following Tests are available:/i.test(rawLine)) {
			inSection = true;
			continue;
		}
		if (!inSection) continue;
		if (rawLine.trim() === '') {
			continue;
		}
		if (/^\s{2,}\S/.test(rawLine)) {
			const trimmed = rawLine.trim();
			if (trimmed && !trimmed.startsWith('Test run')) {
				tests.push(trimmed);
			}
		} else {
			inSection = false;
		}
	}

	return tests;
}

export function reconcileWithDotnetListTests(
	discovered: DiscoveredTestCase[],
	listedFqns: string[]
): {
	matchedCount: number;
	extraFromDotnet: string[];
	tests: DiscoveredTestCase[];
} {
	const baseFqnSet = new Set(discovered.map(t => t.fqn));
	let matchedCount = 0;
	const extraFromDotnet: string[] = [];

	for (const listed of listedFqns) {
		const withoutArgs = listed.replace(/\(.*\)$/, '').trim();
		if (baseFqnSet.has(withoutArgs) || baseFqnSet.has(listed)) {
			matchedCount++;
		} else {
			extraFromDotnet.push(listed);
		}
	}

	return { matchedCount, extraFromDotnet, tests: discovered };
}
