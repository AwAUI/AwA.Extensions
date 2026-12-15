// Multi-framework Python test discovery (pytest & unittest) + stateful PythonTestManager.
// Discovers `def test_*`, `async def test_*`, `class Test*`, `unittest.TestCase` subclasses,
// and `@pytest.mark.parametrize` decorators with exact 1-based line numbers.

import { spawnSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { basename, join, relative, resolve } from 'node:path';
import type { PythonWorkspaceModel } from '../env/pythonEnvironmentDetector.ts';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { Event, EventEmitter } from '../host/vscodeTypes.ts';

export type PythonTestFramework = 'pytest' | 'unittest';
export type PythonTestOutcome = 'unrun' | 'passed' | 'failed' | 'skipped';

export interface DiscoveredPythonTest {
	id: string;
	nodeId: string;
	name: string;
	className: string | null;
	filePath: string;
	relativePath: string;
	line: number; // 1-based line number of def/async def
	isAsync: boolean;
	isParametrized: boolean;
	parametrizeArgs: string[];
	framework: PythonTestFramework;
}

export interface DiscoveredPythonTestClass {
	name: string;
	filePath: string;
	relativePath: string;
	line: number;
	framework: PythonTestFramework;
	tests: DiscoveredPythonTest[];
}

export interface DiscoveredPythonTestFile {
	filePath: string;
	relativePath: string;
	classes: DiscoveredPythonTestClass[];
	topLevelTests: DiscoveredPythonTest[];
	allTests: DiscoveredPythonTest[];
}

export interface PythonTestDiscoveryResult {
	files: DiscoveredPythonTestFile[];
	totalTests: number;
}

export interface PythonTestRunSummary {
	ok: boolean;
	framework: PythonTestFramework;
	command: string;
	exitCode: number;
	passed: number;
	failed: number;
	skipped: number;
	stdout: string;
	stderr: string;
	failedIds: string[];
}

const SKIP_DIRS = new Set([
	'.git',
	'.venv',
	'venv',
	'env',
	'.env',
	'__pycache__',
	'.pytest_cache',
	'.mypy_cache',
	'.ruff_cache',
	'node_modules',
	'dist',
	'build',
	'.tox',
]);

function isPythonTestFileName(fileName: string, relPosix: string): boolean {
	if (!fileName.endsWith('.py')) return false;
	if (/^test_.*\.py$/i.test(fileName) || /.*_test\.py$/i.test(fileName)) return true;
	if (/(?:^|\/)tests\/.*\.py$/i.test(relPosix) && fileName !== '__init__.py' && fileName !== 'conftest.py') {
		return true;
	}
	return false;
}

export function discoverPythonTestsInSource(
	source: string,
	filePath: string,
	workspaceRoot?: string
): DiscoveredPythonTestFile {
	const absPath = resolve(filePath);
	const relPath = workspaceRoot
		? relative(resolve(workspaceRoot), absPath).replace(/\\/g, '/')
		: basename(absPath);
	const lines = source.replace(/\r\n/g, '\n').split('\n');

	const classes: DiscoveredPythonTestClass[] = [];
	const topLevelTests: DiscoveredPythonTest[] = [];
	const allTests: DiscoveredPythonTest[] = [];

	let activeClass: { info: DiscoveredPythonTestClass; indent: number } | null = null;
	let pendingParametrize: string[] = [];
	let pendingDecoratorIndent = -1;

	const classRe = /^(\s*)class\s+([A-Za-z_][\w]*)(?:\s*\(([^)]*)\))?\s*:/;
	const defRe = /^(\s*)(async\s+)?def\s+(test_[A-Za-z0-9_]*)\s*\(/;
	const paramRe = /^(\s*)@pytest\.mark\.parametrize\s*\((.*)$/;

	for (let i = 0; i < lines.length; i++) {
		const rawLine = lines[i];
		const trimmed = rawLine.trim();
		const lineNum = i + 1;

		if (!trimmed || trimmed.startsWith('#')) continue;
		const indent = rawLine.length - rawLine.trimStart().length;

		// Close active class when dedenting back to or below its indent level
		if (activeClass && indent <= activeClass.indent) {
			activeClass = null;
		}

		// Reset stale pending decorators if we encounter non-decorator non-def code
		if (pendingParametrize.length > 0 && !trimmed.startsWith('@') && !defRe.test(rawLine)) {
			if (indent <= pendingDecoratorIndent) {
				pendingParametrize = [];
				pendingDecoratorIndent = -1;
			}
		}

		const mParam = rawLine.match(paramRe);
		if (mParam) {
			let argText = mParam[2].trim();
			// Check first quoted argument on same or next line
			let argMatch = argText.match(/^["']([^"']+)["']/) ?? argText.match(/^\(\s*["']([^"']+)["']/);
			if (!argMatch && i + 1 < lines.length) {
				argMatch = lines[i + 1].trim().match(/^[\(\[]?\s*["']([^"']+)["']/);
			}
			pendingParametrize.push(argMatch ? argMatch[1] : 'parametrized');
			pendingDecoratorIndent = indent;
			continue;
		}

		if (trimmed.startsWith('@')) {
			// Preserve pendingParametrize across stacked decorators
			continue;
		}

		const mClass = rawLine.match(classRe);
		if (mClass) {
			const clsName = mClass[2];
			const bases = mClass[3] ?? '';
			const isUnittest = /\b(?:unittest\.)?TestCase\b/.test(bases);
			const isPytestClass = clsName.startsWith('Test');
			if (isUnittest || isPytestClass) {
				const clsInfo: DiscoveredPythonTestClass = {
					name: clsName,
					filePath: absPath,
					relativePath: relPath,
					line: lineNum,
					framework: isUnittest ? 'unittest' : 'pytest',
					tests: [],
				};
				classes.push(clsInfo);
				activeClass = { info: clsInfo, indent };
			} else {
				activeClass = null;
			}
			pendingParametrize = [];
			pendingDecoratorIndent = -1;
			continue;
		}

		const mDef = rawLine.match(defRe);
		if (mDef) {
			const isAsync = Boolean(mDef[2]);
			const fnName = mDef[3];
			const inClass = activeClass && indent > activeClass.indent ? activeClass.info : null;
			const framework: PythonTestFramework = inClass ? inClass.framework : 'pytest';
			const nodeId = inClass ? `${relPath}::${inClass.name}::${fnName}` : `${relPath}::${fnName}`;

			const testObj: DiscoveredPythonTest = {
				id: nodeId,
				nodeId,
				name: fnName,
				className: inClass ? inClass.name : null,
				filePath: absPath,
				relativePath: relPath,
				line: lineNum,
				isAsync,
				isParametrized: pendingParametrize.length > 0,
				parametrizeArgs: [...pendingParametrize],
				framework,
			};

			allTests.push(testObj);
			if (inClass) {
				inClass.tests.push(testObj);
			} else {
				topLevelTests.push(testObj);
			}
			pendingParametrize = [];
			pendingDecoratorIndent = -1;
		}
	}

	return {
		filePath: absPath,
		relativePath: relPath,
		classes,
		topLevelTests,
		allTests,
	};
}

function collectPythonTestFiles(root: string, dir: string, depth: number, maxDepth: number, out: string[]): void {
	if (depth > maxDepth) return;
	let names: string[];
	try {
		names = readdirSync(dir).sort();
	} catch {
		return;
	}
	for (const name of names) {
		if (SKIP_DIRS.has(name)) continue;
		const full = join(dir, name);
		try {
			const st = statSync(full);
			if (st.isDirectory()) {
				if (!name.startsWith('.')) {
					collectPythonTestFiles(root, full, depth + 1, maxDepth, out);
				}
			} else if (st.isFile()) {
				const rel = relative(root, full).replace(/\\/g, '/');
				if (isPythonTestFileName(name, rel)) {
					out.push(full);
				}
			}
		} catch {
			// Skip unreadable entries.
		}
	}
}

export function discoverPythonTestsInWorkspace(roots: string[], maxDepth = 5): PythonTestDiscoveryResult {
	const files: DiscoveredPythonTestFile[] = [];
	let totalTests = 0;

	for (const root of roots) {
		const absRoot = resolve(root);
		if (!existsSync(absRoot)) continue;
		const candidates: string[] = [];
		collectPythonTestFiles(absRoot, absRoot, 0, maxDepth, candidates);
		for (const f of candidates) {
			try {
				const parsed = discoverPythonTestsInSource(readFileSync(f, 'utf8'), f, absRoot);
				if (parsed.allTests.length > 0) {
					files.push(parsed);
					totalTests += parsed.allTests.length;
				}
			} catch {
				// Skip unreadable file.
			}
		}
	}

	return { files, totalTests };
}

export function findPythonTestAtLine(testFile: DiscoveredPythonTestFile, oneBasedLine: number): DiscoveredPythonTest | null {
	let best: DiscoveredPythonTest | null = null;
	for (const t of testFile.allTests) {
		if (t.line <= oneBasedLine) {
			best = t;
		} else {
			break;
		}
	}
	return best ?? testFile.allTests[0] ?? null;
}

export function parsePytestOutput(output: string): {
	passed: number;
	failed: number;
	skipped: number;
	nodeOutcomes: Map<string, PythonTestOutcome>;
} {
	const nodeOutcomes = new Map<string, PythonTestOutcome>();
	let passed = 0;
	let failed = 0;
	let skipped = 0;

	for (const line of output.replace(/\r\n/g, '\n').split('\n')) {
		const mNode = line.match(/^([^\s]+::[^\s]+?)(?:\[[^\]]*\])?\s+(PASSED|FAILED|ERROR|SKIPPED|XFAIL)\b/);
		if (mNode) {
			const id = mNode[1];
			const status = mNode[2];
			if (status === 'PASSED') nodeOutcomes.set(id, 'passed');
			else if (status === 'FAILED' || status === 'ERROR') nodeOutcomes.set(id, 'failed');
			else nodeOutcomes.set(id, 'skipped');
		}
	}

	const summaryMatch = output.match(/=+\s*([^=]+?)\s+in\s+[\d.]+s\s*=+/);
	if (summaryMatch) {
		const body = summaryMatch[1];
		const pM = body.match(/(\d+)\s+passed/);
		const fM = body.match(/(\d+)\s+(?:failed|error)/);
		const sM = body.match(/(\d+)\s+skipped/);
		if (pM) passed = Number(pM[1]);
		if (fM) failed = Number(fM[1]);
		if (sM) skipped = Number(sM[1]);
	} else {
		for (const st of nodeOutcomes.values()) {
			if (st === 'passed') passed++;
			else if (st === 'failed') failed++;
			else if (st === 'skipped') skipped++;
		}
	}

	return { passed, failed, skipped, nodeOutcomes };
}

export function parseUnittestOutput(output: string): { passed: number; failed: number; skipped: number } {
	const ranMatch = output.match(/Ran\s+(\d+)\s+tests?\s+in\s+[\d.]+s/);
	const total = ranMatch ? Number(ranMatch[1]) : 0;
	let failed = 0;
	let skipped = 0;
	const failMatch = output.match(/failures=(\d+)/);
	const errMatch = output.match(/errors=(\d+)/);
	const skipMatch = output.match(/skipped=(\d+)/);
	if (failMatch) failed += Number(failMatch[1]);
	if (errMatch) failed += Number(errMatch[1]);
	if (skipMatch) skipped += Number(skipMatch[1]);
	const passed = Math.max(0, total - failed - skipped);
	return { passed, failed, skipped };
}

export class PythonTestManager {
	private readonly runtime: HostRuntime;
	private readonly workspaceModel: PythonWorkspaceModel;
	private readonly emitter: EventEmitter<void>;
	public readonly onDidChangeTests: Event<void>;

	private lastDiscovery: PythonTestDiscoveryResult = { files: [], totalTests: 0 };
	private readonly outcomes = new Map<string, PythonTestOutcome>();

	constructor(runtime: HostRuntime, workspaceModel: PythonWorkspaceModel) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.emitter = runtime.createEventEmitter<void>();
		this.onDidChangeTests = this.emitter.event;
	}

	public getDiscovery(): PythonTestDiscoveryResult {
		return this.lastDiscovery;
	}

	public getOutcome(nodeId: string): PythonTestOutcome {
		return this.outcomes.get(nodeId) ?? 'unrun';
	}

	public setOutcome(nodeId: string, outcome: PythonTestOutcome): void {
		this.outcomes.set(nodeId, outcome);
		this.emitter.fire(undefined);
	}

	public getFailedNodeIds(): string[] {
		const failed: string[] = [];
		for (const [id, st] of this.outcomes.entries()) {
			if (st === 'failed') failed.push(id);
		}
		return failed;
	}

	public discoverWorkspaceTests(): PythonTestDiscoveryResult {
		const roots = this.runtime.getWorkspaceRoots();
		this.lastDiscovery = discoverPythonTestsInWorkspace(roots);
		this.emitter.fire(undefined);
		return this.lastDiscovery;
	}

	public runTests(options?: { nodeIds?: string[]; framework?: PythonTestFramework }): PythonTestRunSummary {
		const settings = this.runtime.getSettings();
		const snap = this.workspaceModel.getSnapshot() ?? this.workspaceModel.scan(this.runtime.getWorkspaceRoots(), {
			workspaceState: this.runtime.context.workspaceState,
			defaultInterpreterPath: settings.defaultInterpreterPath,
		});

		const pythonExe = snap.activeInterpreter?.path ?? settings.defaultInterpreterPath ?? 'python3';
		const cwd = settings.testingCwd ? resolve(settings.testingCwd) : (snap.roots[0] ?? process.cwd());
		const framework: PythonTestFramework = options?.framework
			?? (settings.unittestEnabled && !settings.pytestEnabled ? 'unittest' : 'pytest');

		const args = framework === 'pytest'
			? ['-m', 'pytest', '-v', ...settings.pytestArgs, ...(options?.nodeIds ?? [])]
			: ['-m', 'unittest', 'discover', '-v'];

		const proc = spawnSync(pythonExe, args, {
			cwd,
			encoding: 'utf8',
			timeout: 60_000,
			stdio: ['ignore', 'pipe', 'pipe'],
		});

		const exitCode = typeof proc.status === 'number' ? proc.status : 1;
		const ok = !proc.error && exitCode === 0;
		const stdout = typeof proc.stdout === 'string' ? proc.stdout : '';
		const stderr = typeof proc.stderr === 'string'
			? proc.stderr
			: (proc.error ? proc.error.message : '');

		const combined = `${stdout}\n${stderr}`;
		let passed = 0;
		let failed = 0;
		let skipped = 0;
		const failedIds: string[] = [];

		if (framework === 'pytest') {
			const parsed = parsePytestOutput(combined);
			passed = parsed.passed;
			failed = parsed.failed;
			skipped = parsed.skipped;
			for (const [id, status] of parsed.nodeOutcomes.entries()) {
				this.outcomes.set(id, status);
				if (status === 'failed') failedIds.push(id);
			}
		} else {
			const parsed = parseUnittestOutput(combined);
			passed = parsed.passed;
			failed = parsed.failed;
			skipped = parsed.skipped;
			// Mark discovered tests when unittest ran cleanly
			if (ok && passed > 0) {
				for (const f of this.lastDiscovery.files) {
					for (const t of f.allTests) {
						this.outcomes.set(t.nodeId, 'passed');
					}
				}
			}
		}

		this.emitter.fire(undefined);

		return {
			ok,
			framework,
			command: [pythonExe, ...args].join(' '),
			exitCode,
			passed,
			failed,
			skipped,
			stdout,
			stderr,
			failedIds,
		};
	}
}
