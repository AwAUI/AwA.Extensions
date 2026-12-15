// AwA Go (`awacode.go`) v0.1.0 entry point.
// 100% open-source MIT, zero external runtime dependencies.
// Compatible with both AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code.

import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import * as vscodeModule from 'vscode';
import {
	addStructTagsToText,
	convertFieldName,
	discoverGoTests,
	findGoTestAtLine,
	parseGoStructs,
	toSnakeCase,
	type AddStructTagsOptions,
} from './go/goAstLite.ts';
import {
	buildGoDoctorReport,
	detectGoTooling,
	type GoDoctorReport,
} from './go/goDetector.ts';
import {
	discoverGoWorkspace,
	findEnclosingGoModule,
	formatGoModuleSummary,
	parseGoMod,
	parseGoWork,
	type GoWorkspaceSnapshot,
} from './go/goModParser.ts';
import {
	CONFIG_SECTION,
	createHostRuntime,
	type GoExtensionSettings,
	type HostRuntime,
	type StructTagCaseStyle,
} from './host/vscodeSafe.ts';
import type {
	DebugConfiguration,
	DebugConfigurationProvider,
	ExtensionContext,
	StatusBarItem,
	VsCodeApi,
} from './host/vscodeTypes.ts';

let activeRuntime: HostRuntime | null = null;

export const REGISTERED_COMMANDS = [
	'awacode.go.testAll',
	'awacode.go.testPackage',
	'awacode.go.testAtCursor',
	'awacode.go.build',
	'awacode.go.run',
	'awacode.go.vet',
	'awacode.go.modTidy',
	'awacode.go.formatFile',
	'awacode.go.addStructTags',
	'awacode.go.inspectModule',
	'awacode.go.generateLaunchJson',
	'awacode.go.doctor',
] as const;

export interface GoCommandExecutionResult {
	ok: boolean;
	command: string;
	exitCode: number;
	stdout: string;
	stderr: string;
	cwd: string;
	reason?: string;
}

export interface GoStatusBarSnapshot {
	attachedCount: number;
	moduleText: string;
	doctorText: string;
	health: GoDoctorReport['health'] | 'unknown';
}

class GoStatusBarManager {
	private readonly runtime: HostRuntime;
	private readonly moduleItem: StatusBarItem | undefined;
	private readonly doctorItem: StatusBarItem | undefined;
	private moduleText = 'Go';
	private doctorText = 'Go Doctor';
	private health: GoDoctorReport['health'] | 'unknown' = 'unknown';

	constructor(runtime: HostRuntime) {
		this.runtime = runtime;
		const left = runtime.vscode.StatusBarAlignment?.Left ?? 1;

		this.moduleItem = runtime.safeCreateStatusBarItem(left, 98);
		if (this.moduleItem) {
			this.moduleItem.command = 'awacode.go.inspectModule';
			this.moduleItem.tooltip = '查看 Go 模块与 go.mod 信息 (Inspect Go Module)';
		}

		this.doctorItem = runtime.safeCreateStatusBarItem(left, 97);
		if (this.doctorItem) {
			this.doctorItem.command = 'awacode.go.doctor';
			this.doctorItem.tooltip = '运行 Go Doctor 工具链诊断 (Run Go Doctor)';
		}

		this.render();
	}

	public updateFromWorkspace(snapshot: GoWorkspaceSnapshot | null): void {
		const mod = snapshot?.primaryModule;
		if (mod?.modulePath) {
			const shortName = mod.modulePath.split('/').pop() ?? mod.modulePath;
			this.moduleText = mod.goVersion ? `Go ${mod.goVersion} (${shortName})` : `Go (${shortName})`;
		} else {
			this.moduleText = 'Go';
		}
		this.render();
	}

	public updateFromDoctor(report: GoDoctorReport): void {
		this.health = report.health;
		if (report.health === 'healthy') {
			this.doctorText = 'Go Doctor ✓';
		} else if (report.health === 'degraded') {
			this.doctorText = `Go Doctor ⚠ ${report.recommendations.length}`;
		} else {
			this.doctorText = 'Go Doctor ⊗';
		}
		this.render();
	}

	private render(): void {
		try {
			if (this.moduleItem) {
				this.moduleItem.text = this.moduleText;
				this.moduleItem.show();
			}
			if (this.doctorItem) {
				this.doctorItem.text = this.doctorText;
				if (this.health === 'missing-go') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.errorBackground');
				} else if (this.health === 'degraded') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.warningBackground');
				} else {
					this.doctorItem.backgroundColor = undefined;
				}
				this.doctorItem.show();
			}
		} catch {
			// Guard optional status bar transport failures.
		}
	}

	public getSnapshot(): GoStatusBarSnapshot {
		return {
			attachedCount: [this.moduleItem, this.doctorItem].filter(Boolean).length,
			moduleText: this.moduleText,
			doctorText: this.doctorText,
			health: this.health,
		};
	}

	public dispose(): void {
		for (const item of [this.moduleItem, this.doctorItem]) {
			try {
				item?.dispose();
			} catch {
				// Ignore.
			}
		}
	}
}

export function buildGoLaunchConfigurations(workspace: GoWorkspaceSnapshot | null): DebugConfiguration[] {
	const modName = workspace?.primaryModule?.modulePath?.split('/').pop() ?? 'package';
	return [
		{
			name: `Go: Launch ${modName} (Delve)`,
			type: 'awa-delve',
			request: 'launch',
			mode: 'auto',
			program: '${fileDirname}',
			args: [],
			cwd: '${workspaceFolder}',
			env: {},
		},
		{
			name: 'Go: Debug Current Test Package (Delve)',
			type: 'awa-delve',
			request: 'launch',
			mode: 'test',
			program: '${fileDirname}',
			args: [],
			cwd: '${workspaceFolder}',
		},
		{
			name: 'Go: Attach Remote Delve',
			type: 'awa-delve',
			request: 'attach',
			mode: 'remote',
			host: '127.0.0.1',
			port: 2345,
		},
	];
}

function buildGoEnv(settings: GoExtensionSettings): NodeJS.ProcessEnv {
	const env: NodeJS.ProcessEnv = { ...process.env };
	if (settings.goroot) env.GOROOT = settings.goroot;
	if (settings.gopath) env.GOPATH = settings.gopath;
	return env;
}

function runGoSubprocess(
	executable: string,
	args: string[],
	cwd: string,
	settings: GoExtensionSettings,
	options?: { input?: string; timeoutMs?: number }
): GoCommandExecutionResult {
	const proc = spawnSync(executable, args, {
		cwd,
		env: buildGoEnv(settings),
		encoding: 'utf8',
		input: options?.input,
		timeout: options?.timeoutMs ?? 60_000,
		stdio: [options?.input !== undefined ? 'pipe' : 'ignore', 'pipe', 'pipe'],
	});
	const exitCode = typeof proc.status === 'number' ? proc.status : 1;
	const ok = !proc.error && exitCode === 0;
	return {
		ok,
		command: [executable, ...args].join(' '),
		exitCode,
		stdout: typeof proc.stdout === 'string' ? proc.stdout : '',
		stderr: typeof proc.stderr === 'string' ? proc.stderr : (proc.error ? proc.error.message : ''),
		cwd,
	};
}

function resolveGoBinary(settings: GoExtensionSettings): string | null {
	const tooling = detectGoTooling(settings);
	return tooling.go.path;
}

function resolveWorkingDirectory(runtime: HostRuntime, preferredPath?: string): string | null {
	const roots = runtime.getWorkspaceRoots();
	if (preferredPath) {
		const abs = resolve(preferredPath);
		const enclosing = findEnclosingGoModule(abs, roots);
		if (enclosing?.dir) return enclosing.dir;
		return existsSync(abs) ? abs : dirname(abs);
	}
	const activeDoc = runtime.vscode.window?.activeTextEditor?.document;
	if (activeDoc?.fileName) {
		const enclosing = findEnclosingGoModule(activeDoc.fileName, roots);
		if (enclosing?.dir) return enclosing.dir;
		return dirname(activeDoc.fileName);
	}
	const snap = discoverGoWorkspace(roots);
	if (snap.primaryModule?.dir) return snap.primaryModule.dir;
	return roots[0] ?? null;
}

export function activate(context: ExtensionContext) {
	const vscode = vscodeModule as unknown as VsCodeApi;
	const runtime = createHostRuntime(vscode, context);
	activeRuntime = runtime;

	const statusBar = new GoStatusBarManager(runtime);
	context.subscriptions.push({ dispose: () => statusBar.dispose() });

	let cachedWorkspace = discoverGoWorkspace(runtime.getWorkspaceRoots());
	statusBar.updateFromWorkspace(cachedWorkspace);

	const debugProvider: DebugConfigurationProvider = {
		provideDebugConfigurations() {
			return buildGoLaunchConfigurations(cachedWorkspace);
		},
		resolveDebugConfiguration(_folder, config) {
			const settings = runtime.getSettings();
			const tooling = detectGoTooling(settings);
			const next: DebugConfiguration = {
				...config,
				type: config.type || 'awa-delve',
				name: config.name || 'Go: Launch Package (Delve)',
				request: config.request || 'launch',
			};
			if (next.request === 'launch') {
				if (!next.mode) next.mode = 'auto';
				if (!next.program) next.program = '${fileDirname}';
			} else if (next.request === 'attach') {
				if (!next.mode) next.mode = 'remote';
				if (next.mode === 'remote') {
					if (!next.host) next.host = '127.0.0.1';
					if (!next.port) next.port = 2345;
				}
			}
			if (!next.dlvToolPath && tooling.dlv.path) {
				next.dlvToolPath = tooling.dlv.path;
			}
			return next;
		},
	};
	runtime.safeRegisterDebugConfigurationProvider('awa-delve', debugProvider);

	const register = (id: string, cb: (...args: unknown[]) => unknown) => {
		context.subscriptions.push(vscode.commands.registerCommand(id, cb));
	};

	const buildTestArgs = (settings: GoExtensionSettings, target: string, extraArgs: string[] = []): string[] => {
		const args = ['test'];
		for (const flag of settings.testFlags) {
			if (!args.includes(flag)) args.push(flag);
		}
		if (settings.testRace && !args.includes('-race')) {
			args.push('-race');
		}
		if (settings.testTimeout && !args.includes('-timeout')) {
			args.push('-timeout', settings.testTimeout);
		}
		args.push(...extraArgs, target);
		return args;
	};

	// 1. awacode.go.testAll
	register('awacode.go.testAll', async (targetDir?: unknown): Promise<GoCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const goBin = resolveGoBinary(settings);
		const cwd = resolveWorkingDirectory(runtime, typeof targetDir === 'string' ? targetDir : undefined);
		if (!goBin) {
			await runtime.notify('error', 'Go toolchain (`go`) not found. Run Go Doctor for details.');
			return { ok: false, command: 'go test ./...', exitCode: 1, stdout: '', stderr: 'go binary not found', cwd: cwd ?? '', reason: 'missing-go' };
		}
		if (!cwd) {
			await runtime.notify('warning', 'No workspace folder or Go module available for `go test ./...`.');
			return { ok: false, command: 'go test ./...', exitCode: 1, stdout: '', stderr: 'no workspace', cwd: '', reason: 'no-workspace' };
		}
		const args = buildTestArgs(settings, './...');
		runtime.log(`Running: ${goBin} ${args.join(' ')} (cwd=${cwd})`);
		const res = runGoSubprocess(goBin, args, cwd, settings);
		if (res.stdout) runtime.log(res.stdout.trimEnd());
		if (res.stderr) runtime.log(res.stderr.trimEnd());
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'Go tests passed (./...).' : `Go tests failed (exit ${res.exitCode}).`);
		return res;
	});

	// 2. awacode.go.testPackage
	register('awacode.go.testPackage', async (targetPath?: unknown): Promise<GoCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const goBin = resolveGoBinary(settings);
		let pkgDir: string | null = null;
		if (typeof targetPath === 'string' && targetPath.trim()) {
			const abs = resolve(targetPath.trim());
			pkgDir = abs.endsWith('.go') ? dirname(abs) : abs;
		} else {
			const active = await runtime.getActiveDocument();
			if (active?.document.fileName) {
				pkgDir = dirname(active.document.fileName);
			} else {
				pkgDir = resolveWorkingDirectory(runtime);
			}
		}
		if (!goBin) {
			await runtime.notify('error', 'Go toolchain (`go`) not found.');
			return { ok: false, command: 'go test .', exitCode: 1, stdout: '', stderr: 'go binary not found', cwd: pkgDir ?? '', reason: 'missing-go' };
		}
		if (!pkgDir) {
			await runtime.notify('warning', 'No Go package directory available to test.');
			return { ok: false, command: 'go test .', exitCode: 1, stdout: '', stderr: 'no package dir', cwd: '', reason: 'no-package' };
		}
		const args = buildTestArgs(settings, '.');
		runtime.log(`Running: ${goBin} ${args.join(' ')} (cwd=${pkgDir})`);
		const res = runGoSubprocess(goBin, args, pkgDir, settings);
		if (res.stdout) runtime.log(res.stdout.trimEnd());
		if (res.stderr) runtime.log(res.stderr.trimEnd());
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'Go package tests passed.' : `Go package tests failed (exit ${res.exitCode}).`);
		return res;
	});

	// 3. awacode.go.testAtCursor
	register('awacode.go.testAtCursor', async (targetUri?: unknown, explicitLine?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'Open a Go test file (`*_test.go`) to run test at cursor.');
			return { ok: false, reason: 'no-document' };
		}
		const cursorLine = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const found = findGoTestAtLine(active.document.getText(), cursorLine);
		if (!found) {
			await runtime.notify('warning', `No Go Test/Benchmark/Fuzz function found enclosing line ${cursorLine + 1}.`);
			return { ok: false, reason: 'no-test-at-cursor', line: cursorLine };
		}

		const settings = runtime.getSettings();
		const goBin = resolveGoBinary(settings);
		const pkgDir = dirname(active.document.fileName);
		const extraArgs = found.test.kind === 'benchmark'
			? ['-run', '^$', '-bench', found.runPattern]
			: found.test.kind === 'fuzz'
				? ['-run', '^$', '-fuzz', found.runPattern, '-fuzztime', '5s']
				: ['-run', found.runPattern];
		const args = buildTestArgs(settings, '.', extraArgs);

		if (!goBin) {
			await runtime.notify('error', 'Go toolchain (`go`) not found.');
			return {
				ok: false,
				reason: 'missing-go',
				testName: found.test.name,
				subtestName: found.subtest?.name ?? null,
				pattern: found.runPattern,
				command: `go ${args.join(' ')}`,
			};
		}

		runtime.log(`Running cursor test ${found.test.name}${found.subtest ? `/${found.subtest.name}` : ''}: ${goBin} ${args.join(' ')}`);
		const res = runGoSubprocess(goBin, args, pkgDir, settings);
		if (res.stdout) runtime.log(res.stdout.trimEnd());
		if (res.stderr) runtime.log(res.stderr.trimEnd());
		await runtime.notify(
			res.ok ? 'info' : 'error',
			res.ok ? `Go test ${found.test.name} passed.` : `Go test ${found.test.name} failed (exit ${res.exitCode}).`
		);
		return {
			...res,
			testName: found.test.name,
			subtestName: found.subtest?.name ?? null,
			kind: found.test.kind,
			pattern: found.runPattern,
		};
	});

	// 4. awacode.go.build
	register('awacode.go.build', async (targetDir?: unknown): Promise<GoCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const goBin = resolveGoBinary(settings);
		const cwd = resolveWorkingDirectory(runtime, typeof targetDir === 'string' ? targetDir : undefined);
		if (!goBin) {
			await runtime.notify('error', 'Go toolchain (`go`) not found.');
			return { ok: false, command: 'go build ./...', exitCode: 1, stdout: '', stderr: 'go binary not found', cwd: cwd ?? '', reason: 'missing-go' };
		}
		if (!cwd) {
			await runtime.notify('warning', 'No Go workspace or module directory available to build.');
			return { ok: false, command: 'go build ./...', exitCode: 1, stdout: '', stderr: 'no workspace', cwd: '', reason: 'no-workspace' };
		}
		const args = ['build', './...'];
		runtime.log(`Running: ${goBin} ${args.join(' ')} (cwd=${cwd})`);
		const res = runGoSubprocess(goBin, args, cwd, settings);
		if (res.stdout) runtime.log(res.stdout.trimEnd());
		if (res.stderr) runtime.log(res.stderr.trimEnd());
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'Go build succeeded (./...).' : `Go build failed (exit ${res.exitCode}).`);
		return res;
	});

	// 5. awacode.go.run
	register('awacode.go.run', async (targetPath?: unknown): Promise<GoCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const goBin = resolveGoBinary(settings);
		let runTarget = '.';
		let cwd: string | null = null;
		if (typeof targetPath === 'string' && targetPath.trim()) {
			const abs = resolve(targetPath.trim());
			if (abs.endsWith('.go')) {
				cwd = dirname(abs);
				runTarget = abs;
			} else {
				cwd = abs;
				runTarget = '.';
			}
		} else {
			const active = await runtime.getActiveDocument();
			if (active?.document.fileName && active.document.fileName.endsWith('.go')) {
				cwd = dirname(active.document.fileName);
				runTarget = '.';
			} else {
				cwd = resolveWorkingDirectory(runtime);
			}
		}
		if (!goBin) {
			await runtime.notify('error', 'Go toolchain (`go`) not found.');
			return { ok: false, command: `go run ${runTarget}`, exitCode: 1, stdout: '', stderr: 'go binary not found', cwd: cwd ?? '', reason: 'missing-go' };
		}
		if (!cwd) {
			await runtime.notify('warning', 'No Go file or package directory available to run.');
			return { ok: false, command: `go run ${runTarget}`, exitCode: 1, stdout: '', stderr: 'no target', cwd: '', reason: 'no-target' };
		}
		const args = ['run', runTarget];
		runtime.log(`Running: ${goBin} ${args.join(' ')} (cwd=${cwd})`);
		const res = runGoSubprocess(goBin, args, cwd, settings);
		if (res.stdout) runtime.log(res.stdout.trimEnd());
		if (res.stderr) runtime.log(res.stderr.trimEnd());
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'Go program exited cleanly.' : `Go run failed (exit ${res.exitCode}).`);
		return res;
	});

	// 6. awacode.go.vet
	register('awacode.go.vet', async (targetDir?: unknown): Promise<GoCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const goBin = resolveGoBinary(settings);
		const cwd = resolveWorkingDirectory(runtime, typeof targetDir === 'string' ? targetDir : undefined);
		if (!goBin) {
			await runtime.notify('error', 'Go toolchain (`go`) not found.');
			return { ok: false, command: 'go vet ./...', exitCode: 1, stdout: '', stderr: 'go binary not found', cwd: cwd ?? '', reason: 'missing-go' };
		}
		if (!cwd) {
			await runtime.notify('warning', 'No Go workspace or module directory available to vet.');
			return { ok: false, command: 'go vet ./...', exitCode: 1, stdout: '', stderr: 'no workspace', cwd: '', reason: 'no-workspace' };
		}
		const args = ['vet', './...'];
		runtime.log(`Running: ${goBin} ${args.join(' ')} (cwd=${cwd})`);
		const res = runGoSubprocess(goBin, args, cwd, settings);
		if (res.stdout) runtime.log(res.stdout.trimEnd());
		if (res.stderr) runtime.log(res.stderr.trimEnd());
		await runtime.notify(res.ok ? 'info' : 'warning', res.ok ? 'go vet passed with zero issues.' : `go vet reported issues (exit ${res.exitCode}).`);
		return res;
	});

	// 7. awacode.go.modTidy
	register('awacode.go.modTidy', async (targetDir?: unknown): Promise<GoCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const goBin = resolveGoBinary(settings);
		const cwd = resolveWorkingDirectory(runtime, typeof targetDir === 'string' ? targetDir : undefined);
		if (!goBin) {
			await runtime.notify('error', 'Go toolchain (`go`) not found.');
			return { ok: false, command: 'go mod tidy', exitCode: 1, stdout: '', stderr: 'go binary not found', cwd: cwd ?? '', reason: 'missing-go' };
		}
		if (!cwd) {
			await runtime.notify('warning', 'No Go module directory available for `go mod tidy`.');
			return { ok: false, command: 'go mod tidy', exitCode: 1, stdout: '', stderr: 'no module', cwd: '', reason: 'no-module' };
		}
		const args = ['mod', 'tidy'];
		runtime.log(`Running: ${goBin} ${args.join(' ')} (cwd=${cwd})`);
		const res = runGoSubprocess(goBin, args, cwd, settings);
		if (res.stdout) runtime.log(res.stdout.trimEnd());
		if (res.stderr) runtime.log(res.stderr.trimEnd());
		cachedWorkspace = discoverGoWorkspace(runtime.getWorkspaceRoots());
		statusBar.updateFromWorkspace(cachedWorkspace);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'go mod tidy completed.' : `go mod tidy failed (exit ${res.exitCode}).`);
		return res;
	});

	// 8. awacode.go.formatFile
	register('awacode.go.formatFile', async (targetUri?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'Open a Go file to format with gofmt.');
			return { ok: false, reason: 'no-document' };
		}
		const settings = runtime.getSettings();
		const tooling = detectGoTooling(settings);
		const fmtBin = tooling.gofmt.path;
		if (!fmtBin) {
			await runtime.notify('error', '`gofmt` executable not found. Install Go or check PATH.');
			return { ok: false, reason: 'missing-gofmt' };
		}
		const origText = active.document.getText();
		const cwd = dirname(active.document.fileName || runtime.getWorkspaceRoots()[0] || process.cwd());
		const res = runGoSubprocess(fmtBin, [], cwd, settings, { input: origText });
		if (!res.ok) {
			await runtime.notify('error', `gofmt failed: ${res.stderr.trim() || `exit ${res.exitCode}`}`);
			return { ok: false, exitCode: res.exitCode, stderr: res.stderr };
		}
		const formatted = res.stdout;
		const changed = formatted !== origText;
		if (changed) {
			await runtime.applyFullDocumentEdit(active.document, formatted);
		}
		await runtime.notify('info', changed ? 'Formatted Go file with gofmt.' : 'Go file is already gofmt-clean.');
		return { ok: true, changed, text: formatted };
	});

	// 9. awacode.go.addStructTags
	register('awacode.go.addStructTags', async (argOrUri?: unknown, explicitOptions?: unknown) => {
		let targetUri: string | undefined;
		let opts: AddStructTagsOptions = {};
		if (typeof argOrUri === 'string') {
			targetUri = argOrUri;
		} else if (argOrUri && typeof argOrUri === 'object') {
			opts = { ...(argOrUri as AddStructTagsOptions) };
		}
		if (explicitOptions && typeof explicitOptions === 'object') {
			opts = { ...opts, ...(explicitOptions as AddStructTagsOptions) };
		}

		const active = await runtime.getActiveDocument(targetUri);
		if (!active) {
			await runtime.notify('warning', 'Open a Go file containing a struct declaration to add struct tags.');
			return { ok: false, reason: 'no-document' };
		}

		const settings = runtime.getSettings();
		const cursorLine = typeof opts.cursorLine === 'number'
			? opts.cursorLine
			: active.editor?.selection?.active?.line;
		const style: StructTagCaseStyle = opts.style ?? settings.structTagsDefaultStyle;

		const result = addStructTagsToText(active.document.getText(), {
			...opts,
			cursorLine,
			tagKey: opts.tagKey ?? 'json',
			style,
		});

		if (result.changed) {
			await runtime.applyFullDocumentEdit(active.document, result.text);
			await runtime.notify(
				'info',
				`Added ${result.updatedFields} \`${opts.tagKey ?? 'json'}\` struct tag(s) across ${result.structsUpdated.join(', ')}.`
			);
		} else {
			await runtime.notify('info', 'No untagged exported struct fields needed updates.');
		}
		return { ok: true, ...result };
	});

	// 10. awacode.go.inspectModule
	register('awacode.go.inspectModule', async (targetRoot?: unknown) => {
		const roots = typeof targetRoot === 'string' && targetRoot.trim()
			? [resolve(targetRoot.trim())]
			: runtime.getWorkspaceRoots();
		const snapshot = discoverGoWorkspace(roots);
		cachedWorkspace = snapshot;
		statusBar.updateFromWorkspace(snapshot);
		const summaryLines = formatGoModuleSummary(snapshot);
		for (const line of summaryLines) {
			runtime.log(line);
		}
		const primary = snapshot.primaryModule;
		await runtime.notify(
			'info',
			primary
				? `Go Module: ${primary.modulePath ?? '(unnamed)'} (go ${primary.goVersion ?? '?'}, ${primary.requires.length} requires)`
				: 'No go.mod / go.work found in workspace.'
		);
		return {
			ok: snapshot.modules.length > 0 || snapshot.workFiles.length > 0,
			snapshot,
			summaryLines,
		};
	});

	// 11. awacode.go.generateLaunchJson
	register('awacode.go.generateLaunchJson', async (targetRoot?: unknown) => {
		const root = typeof targetRoot === 'string' && targetRoot.trim()
			? resolve(targetRoot.trim())
			: (runtime.getWorkspaceRoots()[0] ?? null);
		if (!root) {
			await runtime.notify('warning', 'Open a workspace folder to generate `.vscode/launch.json`.');
			return { ok: false, reason: 'no-workspace' };
		}
		const snap = discoverGoWorkspace([root]);
		const newConfigs = buildGoLaunchConfigurations(snap);
		const vscodeDir = join(root, '.vscode');
		const launchPath = join(vscodeDir, 'launch.json');
		mkdirSync(vscodeDir, { recursive: true });

		let existing: { version?: string; configurations?: DebugConfiguration[] } = { version: '0.2.0', configurations: [] };
		let merged = false;
		if (existsSync(launchPath)) {
			try {
				const parsed = JSON.parse(readFileSync(launchPath, 'utf8'));
				if (parsed && typeof parsed === 'object') {
					existing = parsed;
					if (!Array.isArray(existing.configurations)) existing.configurations = [];
					merged = true;
				}
			} catch {
				existing = { version: '0.2.0', configurations: [] };
			}
		}

		const existingNames = new Set((existing.configurations ?? []).map(c => c.name));
		const added: DebugConfiguration[] = [];
		for (const cfg of newConfigs) {
			if (!existingNames.has(cfg.name)) {
				existing.configurations!.push(cfg);
				added.push(cfg);
			}
		}
		existing.version = existing.version || '0.2.0';
		writeFileSync(launchPath, JSON.stringify(existing, null, 2) + '\n', 'utf8');
		await runtime.openAndShowFile(launchPath);
		await runtime.notify('info', `Generated Go Delve launch.json (${added.length} configuration(s) added).`);
		return {
			ok: true,
			filePath: launchPath,
			merged,
			addedCount: added.length,
			configurations: existing.configurations,
		};
	});

	// 12. awacode.go.doctor
	register('awacode.go.doctor', async (): Promise<GoDoctorReport> => {
		const settings = runtime.getSettings();
		cachedWorkspace = discoverGoWorkspace(runtime.getWorkspaceRoots());
		const tooling = detectGoTooling(settings);
		const report = buildGoDoctorReport(tooling, cachedWorkspace);
		statusBar.updateFromWorkspace(cachedWorkspace);
		statusBar.updateFromDoctor(report);
		for (const line of report.summaryLines) {
			runtime.log(line);
		}
		await runtime.notify(
			report.health === 'missing-go' ? 'error' : (report.health === 'degraded' ? 'warning' : 'info'),
			`Go Doctor: ${report.health} (go=${tooling.go.version ?? 'missing'}, gopls=${tooling.gopls.available ? 'ok' : 'missing'}, dlv=${tooling.dlv.available ? 'ok' : 'missing'})`
		);
		return report;
	});

	try {
		if (typeof vscode.workspace?.onDidChangeConfiguration === 'function') {
			context.subscriptions.push(
				vscode.workspace.onDidChangeConfiguration(evt => {
					if (evt.affectsConfiguration(CONFIG_SECTION)) {
						cachedWorkspace = discoverGoWorkspace(runtime.getWorkspaceRoots());
						statusBar.updateFromWorkspace(cachedWorkspace);
					}
				})
			);
		}
	} catch {
		// Guard optional configuration listener differences.
	}

	runtime.log(
		`Activated awacode.go v0.1.0 (${REGISTERED_COMMANDS.length} commands, ${cachedWorkspace.modules.length} module(s), capabilities=${JSON.stringify(runtime.capabilities)}).`
	);

	context.subscriptions.push({
		dispose: () => runtime.dispose(),
	});

	return {
		id: 'awacode.go',
		version: '0.1.0',
		commands: [...REGISTERED_COMMANDS],
		capabilities: { ...runtime.capabilities },
		statusBar,
		getWorkspaceSnapshot: () => cachedWorkspace,
		getSettings: () => runtime.getSettings(),
		getLogs: () => [...runtime.logs],
		mod: {
			parseGoMod,
			parseGoWork,
			discoverGoWorkspace,
			findEnclosingGoModule,
			formatGoModuleSummary,
		},
		ast: {
			toSnakeCase,
			convertFieldName,
			parseGoStructs,
			addStructTagsToText,
			discoverGoTests,
			findGoTestAtLine,
		},
		debug: {
			buildGoLaunchConfigurations,
		},
		tooling: {
			detectGoTooling: () => detectGoTooling(runtime.getSettings()),
			buildGoDoctorReport,
			runDoctor: () => {
				const settings = runtime.getSettings();
				cachedWorkspace = discoverGoWorkspace(runtime.getWorkspaceRoots());
				const report = buildGoDoctorReport(detectGoTooling(settings), cachedWorkspace);
				statusBar.updateFromWorkspace(cachedWorkspace);
				statusBar.updateFromDoctor(report);
				return report;
			},
		},
	};
}

export function deactivate(): void {
	if (activeRuntime) {
		activeRuntime.dispose();
		activeRuntime = null;
	}
}
