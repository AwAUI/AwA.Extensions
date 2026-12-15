// Visual Studio TRX XML test result parser + .NET stack trace file:line frame extractor.

export type TestOutcomeState = 'passed' | 'failed' | 'skipped' | 'running' | 'notRun';

export interface ParsedStackFrame {
	method: string;
	filePath: string;
	line: number;
	raw: string;
}

export interface TrxTestCaseResult {
	testId: string;
	testName: string;
	fqn: string;
	outcome: TestOutcomeState;
	durationMs: number;
	errorMessage: string | null;
	stackTrace: string | null;
	stackFrames: ParsedStackFrame[];
	stdout: string | null;
}

export interface ParsedTrxReport {
	outcome: string;
	total: number;
	executed: number;
	passed: number;
	failed: number;
	skipped: number;
	results: TrxTestCaseResult[];
}

function decodeXmlEntities(str: string): string {
	return str
		.replace(/&#x([0-9a-fA-F]+);/g, (_, hex) => String.fromCodePoint(parseInt(hex, 16)))
		.replace(/&#(\d+);/g, (_, dec) => String.fromCodePoint(parseInt(dec, 10)))
		.replace(/&quot;/g, '"')
		.replace(/&apos;/g, '\'')
		.replace(/&lt;/g, '<')
		.replace(/&gt;/g, '>')
		.replace(/&amp;/g, '&');
}

function parseXmlAttrs(raw: string): Record<string, string> {
	const attrs: Record<string, string> = Object.create(null);
	const re = /([A-Za-z_][\w.:-]*)\s*=\s*(?:"([^"]*)"|'([^']*)')/g;
	let m: RegExpExecArray | null;
	while ((m = re.exec(raw)) !== null) {
		attrs[m[1]] = decodeXmlEntities(m[2] ?? m[3] ?? '');
	}
	return attrs;
}

// Converts TRX duration format "HH:MM:SS.fffffff" to milliseconds.
export function parseTrxDurationMs(duration: string | undefined): number {
	if (!duration) return 0;
	const m = duration.trim().match(/^(?:(\d+)\.)?(\d+):(\d+):(\d+(?:\.\d+)?)$/);
	if (!m) return 0;
	const days = m[1] ? Number(m[1]) : 0;
	const hours = Number(m[2]);
	const minutes = Number(m[3]);
	const seconds = Number(m[4]);
	return Math.round((((days * 24 + hours) * 60 + minutes) * 60 + seconds) * 1000);
}

// Extracts clickable filePath:lineNumber frames from .NET stack traces (Unix and Windows paths).
export function parseStackTraceFrames(stackTrace: string | null | undefined): ParsedStackFrame[] {
	if (!stackTrace) return [];
	const frames: ParsedStackFrame[] = [];
	const frameRe = /^\s*at\s+(.+?)\s+in\s+((?:[A-Za-z]:\\|\/)[^:\r\n]+?):line\s+(\d+)\s*$/gm;
	let m: RegExpExecArray | null;
	while ((m = frameRe.exec(stackTrace)) !== null) {
		frames.push({
			method: m[1].trim(),
			filePath: m[2].trim(),
			line: Number(m[3]),
			raw: m[0].trim(),
		});
	}
	return frames;
}

function normalizeOutcome(raw: string | undefined): TestOutcomeState {
	const lower = (raw ?? '').toLowerCase();
	if (lower === 'passed') return 'passed';
	if (lower === 'failed' || lower === 'error' || lower === 'timeout' || lower === 'aborted') return 'failed';
	if (lower === 'notexecuted' || lower === 'skipped' || lower === 'inconclusive' || lower === 'notrunnable') return 'skipped';
	return 'notRun';
}

function extractTagInner(xml: string, tagName: string): string | null {
	const m = xml.match(new RegExp(`<${tagName}\\b[^>]*>([\\s\\S]*?)</${tagName}>`, 'i'));
	return m ? decodeXmlEntities(m[1]).trim() : null;
}

export function parseTrxXml(xml: string): ParsedTrxReport {
	// 1. Index TestDefinitions (<UnitTest id="..."> -> <TestMethod className="..." name="..." />)
	const fqnByTestId = new Map<string, string>();
	const unitTestRe = /<UnitTest\b([^>]*)>([\s\S]*?)<\/UnitTest>/gi;
	let m: RegExpExecArray | null;
	while ((m = unitTestRe.exec(xml)) !== null) {
		const utAttrs = parseXmlAttrs(m[1]);
		const id = utAttrs.id;
		if (!id) continue;
		const tmMatch = m[2].match(/<TestMethod\b([^>]*?)\/?>/i);
		if (tmMatch) {
			const tmAttrs = parseXmlAttrs(tmMatch[1]);
			const className = (tmAttrs.className ?? '').split(',')[0].trim();
			const methodName = (tmAttrs.name ?? '').trim();
			if (className && methodName) {
				fqnByTestId.set(id, `${className}.${methodName}`);
			} else if (utAttrs.name) {
				fqnByTestId.set(id, utAttrs.name);
			}
		} else if (utAttrs.name) {
			fqnByTestId.set(id, utAttrs.name);
		}
	}

	// 2. Parse <UnitTestResult ...>
	const results: TrxTestCaseResult[] = [];
	const resultRe = /<UnitTestResult\b([^>]*?)(?:\/>|>([\s\S]*?)<\/UnitTestResult>)/gi;
	while ((m = resultRe.exec(xml)) !== null) {
		const attrs = parseXmlAttrs(m[1]);
		const body = m[2] ?? '';
		const testId = attrs.testId ?? '';
		const testName = attrs.testName ?? '';
		const fqn = fqnByTestId.get(testId) ?? testName.replace(/\(.*\)$/, '');
		const outcome = normalizeOutcome(attrs.outcome);
		const durationMs = parseTrxDurationMs(attrs.duration);

		const errorInfoMatch = body.match(/<ErrorInfo\b[^>]*>([\s\S]*?)<\/ErrorInfo>/i);
		const errorBody = errorInfoMatch ? errorInfoMatch[1] : '';
		const errorMessage = errorBody ? extractTagInner(errorBody, 'Message') : null;
		const stackTrace = errorBody ? extractTagInner(errorBody, 'StackTrace') : null;
		const stackFrames = parseStackTraceFrames(stackTrace);
		const stdout = extractTagInner(body, 'StdOut');

		results.push({
			testId,
			testName,
			fqn,
			outcome,
			durationMs,
			errorMessage,
			stackTrace,
			stackFrames,
			stdout,
		});
	}

	// 3. Parse <ResultSummary> counters (fallback to computed counts)
	const summaryMatch = xml.match(/<ResultSummary\b([^>]*)>/i);
	const summaryOutcome = summaryMatch ? (parseXmlAttrs(summaryMatch[1]).outcome ?? 'Completed') : 'Completed';
	const countersMatch = xml.match(/<Counters\b([^>]*?)\/?>/i);
	const counters = countersMatch ? parseXmlAttrs(countersMatch[1]) : {};

	const passed = counters.passed !== undefined
		? Number(counters.passed)
		: results.filter(r => r.outcome === 'passed').length;
	const failed = counters.failed !== undefined
		? Number(counters.failed)
		: results.filter(r => r.outcome === 'failed').length;
	const total = counters.total !== undefined
		? Number(counters.total)
		: results.length;
	const executed = counters.executed !== undefined
		? Number(counters.executed)
		: passed + failed;
	const skipped = Math.max(0, total - passed - failed);

	return {
		outcome: summaryOutcome,
		total,
		executed,
		passed,
		failed,
		skipped,
		results,
	};
}
