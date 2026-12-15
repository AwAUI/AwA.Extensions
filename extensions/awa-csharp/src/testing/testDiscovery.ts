// Multi-framework C# Test Discovery (xUnit v2/v3, NUnit, MSTest) via fast AST/attribute scan
// plus optional authoritative `dotnet test --no-build --list-tests` reconciliation.

import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import type { CSharpWorkspaceModel, WorkspaceModelSnapshot } from '../solution/workspaceModel.ts';
import { maskCommentsAndStrings, parseCSharpDocument } from '../utils/csharpAstLite.ts';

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

const IGNORED_DIRS = new Set(['bin', 'obj', '.git', '.vs', 'node_modules', 'TestResults']);

const XUNIT_ATTRS = new Set(['Fact', 'FactAttribute', 'Theory', 'TheoryAttribute', 'StaFact', 'WpfFact']);
const XUNIT_DATA_ATTRS = new Set(['InlineData', 'InlineDataAttribute', 'MemberData', 'MemberDataAttribute', 'ClassData', 'ClassDataAttribute']);
const NUNIT_ATTRS = new Set(['Test', 'TestAttribute', 'TestCase', 'TestCaseAttribute', 'TestCaseSource', 'TestCaseSourceAttribute', 'Theory']);
const NUNIT_DATA_ATTRS = new Set(['TestCase', 'TestCaseAttribute', 'TestCaseSource', 'TestCaseSourceAttribute']);
const MSTEST_ATTRS = new Set(['TestMethod', 'TestMethodAttribute', 'DataTestMethod', 'DataTestMethodAttribute']);
const MSTEST_DATA_ATTRS = new Set(['DataRow', 'DataRowAttribute', 'DynamicData', 'DynamicDataAttribute']);

function extractAttributeNamesFromBlock(lines: string[], methodLineZero: number): string[] {
	const attrs: string[] = [];
	let lineIdx = methodLineZero - 1;
	let collecting = true;
	let bracketBalance = 0;

	while (lineIdx >= 0 && collecting) {
		const trimmed = lines[lineIdx].trim();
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
	const parsed = parseCSharpDocument(source);
	const masked = maskCommentsAndStrings(source);
	const maskedLines = masked.split(/\r?\n/);
	const usingTargets = new Set(parsed.usings.map(u => u.target));
	const ns = parsed.namespaceDecl?.name ?? '';
	const results: DiscoveredTestCase[] = [];

	for (const typeDecl of parsed.types) {
		if (typeDecl.kind === 'interface' || typeDecl.kind === 'enum') continue;
		for (const member of typeDecl.members) {
			if (member.kind !== 'method') continue;
			const rawAttrs = extractAttributeNamesFromBlock(maskedLines, member.lineStart);
			const classified = classifyTestAttributes(rawAttrs, usingTargets);
			if (!classified) continue;

			const fqn = ns
				? `${ns}.${typeDecl.name}.${member.name}`
				: `${typeDecl.name}.${member.name}`;

			results.push({
				id: `${projectPath || projectName}::${fqn}`,
				fqn,
				projectName,
				projectPath,
				filePath: resolve(filePath),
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
		if (depth > maxDepth || !existsSync(current)) return;
		let entries: string[];
		try {
			entries = readdirSync(current).sort();
		} catch {
			return;
		}
		for (const name of entries) {
			if (IGNORED_DIRS.has(name) || name.startsWith('.')) continue;
			const full = join(current, name);
			let st;
			try {
				st = statSync(full);
			} catch {
				continue;
			}
			if (st.isDirectory()) {
				walk(full, depth + 1);
			} else if (st.isFile() && name.toLowerCase().endsWith('.cs')) {
				out.push(full);
			}
		}
	}
	walk(dir, 0);
	return out;
}

export function discoverTestsInWorkspace(
	_workspaceModel: CSharpWorkspaceModel,
	snapshot: WorkspaceModelSnapshot
): DiscoveredTestCase[] {
	const allTests: DiscoveredTestCase[] = [];
	const testProjects = snapshot.projects.filter(p => p.isTestProject);
	const projectsToScan = testProjects.length > 0 ? testProjects : snapshot.projects;

	for (const proj of projectsToScan) {
		const projDir = dirname(proj.filePath);
		const csFiles = collectCsFilesInDir(projDir);
		for (const csFile of csFiles) {
			try {
				const content = readFileSync(csFile, 'utf8');
				// Fast pre-check before full AST parse
				if (!/\[(Fact|Theory|Test|TestCase|TestMethod|DataTestMethod|Xunit\.|NUnit\.|Microsoft\.VisualStudio\.TestTools)/.test(content)) {
					continue;
				}
				const found = discoverTestsInSource(content, csFile, proj.name, proj.filePath);
				allTests.push(...found);
			} catch {
				// Ignore unreadable files.
			}
		}
	}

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
