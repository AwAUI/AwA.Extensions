// Vitest / Jest / Node test runner detector and pure-JS test discovery parser
// supporting nested describe/suite + it/test (with .only/.skip/.todo/.each/.concurrent) and exact line numbers.

import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import type { TestRunnerSetting } from '../host/vscodeSafe.ts';
import type { TsWorkspaceSnapshot } from '../workspace/packageWorkspace.ts';

export type DetectedTestRunner = 'vitest' | 'jest' | 'node';

export interface DiscoveredTsTest {
	id: string;
	name: string;
	fullName: string;
	suitePath: string[];
	kind: 'it' | 'test';
	modifier: 'none' | 'only' | 'skip' | 'todo' | 'each' | 'concurrent';
	filePath: string;
	relativePath: string;
	line: number; // 1-based line number
}

export interface DiscoveredTsTestFile {
	filePath: string;
	relativePath: string;
	runner: DetectedTestRunner;
	suites: Array<{ name: string; line: number; depth: number }>;
	tests: DiscoveredTsTest[];
}

export interface TsTestDiscoveryResult {
	runner: DetectedTestRunner;
	files: DiscoveredTsTestFile[];
	totalTests: number;
}

const TEST_FILE_RE = /\.(?:test|spec)\.(?:[cm]?[jt]s|[jt]sx)$/i;
const SKIP_DIRS = new Set([
	'node_modules',
	'.git',
	'dist',
	'build',
	'out',
	'.next',
	'coverage',
	'artifacts',
]);

export function detectTestRunner(
	workspace: TsWorkspaceSnapshot | null,
	setting: TestRunnerSetting = 'auto'
): DetectedTestRunner {
	if (setting !== 'auto') {
		return setting;
	}

	const roots = workspace?.roots ?? [];
	for (const root of roots) {
		for (const cfg of ['vitest.config.ts', 'vitest.config.mts', 'vitest.config.js', 'vitest.config.mjs']) {
			if (existsSync(join(root, cfg))) return 'vitest';
		}
		for (const cfg of ['jest.config.ts', 'jest.config.js', 'jest.config.cjs', 'jest.config.mjs', 'jest.config.json']) {
			if (existsSync(join(root, cfg))) return 'jest';
		}
	}

	for (const pkg of workspace?.packages ?? []) {
		if (pkg.devDependencies.vitest || pkg.dependencies.vitest || /\bvitest\b/.test(pkg.scripts.test ?? '')) {
			return 'vitest';
		}
		if (pkg.devDependencies.jest || pkg.dependencies.jest || /\bjest\b/.test(pkg.scripts.test ?? '')) {
			return 'jest';
		}
	}

	return 'node';
}

export function discoverTestsInTsSource(
	source: string,
	filePath: string,
	workspaceRoot?: string,
	runner: DetectedTestRunner = 'vitest'
): DiscoveredTsTestFile {
	const absPath = resolve(filePath);
	const relPath = workspaceRoot ? relative(resolve(workspaceRoot), absPath).replace(/\\/g, '/') : absPath;
	const lines = source.replace(/\r\n/g, '\n').split('\n');

	const suites: Array<{ name: string; line: number; depth: number }> = [];
	const tests: DiscoveredTsTest[] = [];

	// Track active describe/suite stack by brace depth
	const suiteStack: Array<{ name: string; enterDepth: number }> = [];
	let braceDepth = 0;

	const describeRe = /^\s*(?:describe|suite)(?:\.(only|skip|concurrent|todo|each))?\s*(?:\([^)]*\))?\s*\(\s*(['"`])((?:\\.|(?!\2).)*)\2/;
	const testRe = /^\s*(it|test)(?:\.(only|skip|concurrent|todo|each))?\s*(?:\([^)]*\))?\s*\(\s*(['"`])((?:\\.|(?!\3).)*)\3/;

	for (let i = 0; i < lines.length; i++) {
		const rawLine = lines[i];
		const stripped = rawLine.replace(/\/\/.*$/, '');
		const lineNum = i + 1;

		// Pop suites whose closing brace returned depth to or below enterDepth
		const leadingCloses = (stripped.match(/^\s*\}+/)?.[0].match(/\}/g) ?? []).length;
		const effectiveDepthBefore = Math.max(0, braceDepth - leadingCloses);
		while (suiteStack.length > 0 && suiteStack[suiteStack.length - 1].enterDepth >= effectiveDepthBefore && leadingCloses > 0) {
			suiteStack.pop();
		}

		const mDesc = stripped.match(describeRe);
		if (mDesc) {
			const suiteName = mDesc[3];
			suites.push({ name: suiteName, line: lineNum, depth: suiteStack.length });
			suiteStack.push({ name: suiteName, enterDepth: braceDepth });
		} else {
			const mTest = stripped.match(testRe);
			if (mTest) {
				const kind = mTest[1] === 'it' ? 'it' : 'test';
				const modRaw = mTest[2];
				const modifier: DiscoveredTsTest['modifier'] = (
					modRaw === 'only' || modRaw === 'skip' || modRaw === 'todo' || modRaw === 'each' || modRaw === 'concurrent'
				) ? modRaw : 'none';
				const testName = mTest[4];
				const suitePath = suiteStack.map(s => s.name);
				const fullName = suitePath.length > 0 ? `${suitePath.join(' > ')} > ${testName}` : testName;
				tests.push({
					id: `${relPath}::${lineNum}::${fullName}`,
					name: testName,
					fullName,
					suitePath,
					kind,
					modifier,
					filePath: absPath,
					relativePath: relPath,
					line: lineNum,
				});
			}
		}

		// Update brace depth outside simple string literals
		const noStrings = stripped
			.replace(/'(?:\\.|[^'\\])*'/g, "''")
			.replace(/"(?:\\.|[^"\\])*"/g, '""')
			.replace(/`(?:\\.|[^`\\])*`/g, '``');
		for (const ch of noStrings) {
			if (ch === '{') braceDepth++;
			else if (ch === '}') {
				braceDepth = Math.max(0, braceDepth - 1);
				while (suiteStack.length > 0 && suiteStack[suiteStack.length - 1].enterDepth >= braceDepth) {
					suiteStack.pop();
				}
			}
		}
	}

	return {
		filePath: absPath,
		relativePath: relPath,
		runner,
		suites,
		tests,
	};
}

function collectTestFiles(dir: string, depth: number, maxDepth: number, out: string[]): void {
	if (depth > maxDepth) return;
	let names: string[];
	try {
		names = readdirSync(dir).sort();
	} catch {
		return;
	}
	for (const name of names) {
		if (SKIP_DIRS.has(name) || name.startsWith('.')) continue;
		const full = join(dir, name);
		try {
			const st = statSync(full);
			if (st.isDirectory()) {
				collectTestFiles(full, depth + 1, maxDepth, out);
			} else if (st.isFile() && TEST_FILE_RE.test(name)) {
				out.push(full);
			}
		} catch {
			// Skip unreadable path.
		}
	}
}

export function discoverTestsInTsWorkspace(
	roots: string[],
	runner: DetectedTestRunner = 'vitest',
	maxDepth = 5
): TsTestDiscoveryResult {
	const files: DiscoveredTsTestFile[] = [];
	let totalTests = 0;

	for (const root of roots) {
		const absRoot = resolve(root);
		if (!existsSync(absRoot)) continue;
		const foundFiles: string[] = [];
		collectTestFiles(absRoot, 0, maxDepth, foundFiles);
		for (const f of foundFiles) {
			try {
				const content = readFileSync(f, 'utf8');
				const parsed = discoverTestsInTsSource(content, f, absRoot, runner);
				if (parsed.tests.length > 0 || parsed.suites.length > 0) {
					files.push(parsed);
					totalTests += parsed.tests.length;
				}
			} catch {
				// Skip unreadable file.
			}
		}
	}

	return { runner, files, totalTests };
}

export function findTestAtLine(testFile: DiscoveredTsTestFile, oneBasedLine: number): DiscoveredTsTest | null {
	let best: DiscoveredTsTest | null = null;
	for (const t of testFile.tests) {
		if (t.line <= oneBasedLine) {
			best = t;
		} else {
			break;
		}
	}
	return best ?? testFile.tests[0] ?? null;
}

export function buildTestRunCommand(
	runner: DetectedTestRunner,
	options?: { filePath?: string; testName?: string; workspaceRoot?: string }
): { executable: string; args: string[] } {
	const root = options?.workspaceRoot ? resolve(options.workspaceRoot) : null;
	const localBin = (name: string): string | null => {
		if (!root) return null;
		const bin = join(root, 'node_modules', '.bin', process.platform === 'win32' ? `${name}.cmd` : name);
		return existsSync(bin) ? bin : null;
	};

	if (runner === 'vitest') {
		const bin = localBin('vitest');
		const baseArgs = ['run'];
		if (options?.filePath) baseArgs.push(options.filePath);
		if (options?.testName) baseArgs.push('-t', options.testName);
		return bin
			? { executable: bin, args: baseArgs }
			: { executable: 'npx', args: ['vitest', ...baseArgs] };
	}

	if (runner === 'jest') {
		const bin = localBin('jest');
		const baseArgs: string[] = [];
		if (options?.filePath) baseArgs.push(options.filePath);
		if (options?.testName) baseArgs.push('-t', options.testName);
		return bin
			? { executable: bin, args: baseArgs }
			: { executable: 'npx', args: ['jest', ...baseArgs] };
	}

	const nodeArgs = ['--test'];
	if (options?.testName) {
		nodeArgs.push(`--test-name-pattern=${options.testName}`);
	}
	if (options?.filePath) {
		nodeArgs.push(options.filePath);
	}
	return { executable: process.execPath || 'node', args: nodeArgs };
}
