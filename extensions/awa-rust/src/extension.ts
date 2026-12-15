// AwA Rust (`awacode.rust`) v0.1.0 entry point.
// 100% open-source MIT, zero external runtime dependencies.
// Compatible with both AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code.

import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import * as vscodeModule from 'vscode';
import {
	discoverCargoWorkspace,
	findEnclosingCargoManifest,
	formatCargoCrateSummary,
	parseCargoToml,
	type CargoWorkspaceSnapshot,
} from './cargo/cargoTomlParser.ts';
import {
	CONFIG_SECTION,
	createHostRuntime,
	type HostRuntime,
	type RustExtensionSettings,
} from './host/vscodeSafe.ts';
import type {
	DebugConfiguration,
	DebugConfigurationProvider,
	ExtensionContext,
	StatusBarItem,
	VsCodeApi,
} from './host/vscodeTypes.ts';
import {
	discoverRustTests,
	discoverRustTypeDecls,
	findMacroInvocationAtLine,
	findRustTestAtLine,
	findRustTypeDeclAtLine,
	insertOrMergeDeriveTraits,
} from './rust/rustAstLite.ts';
import {
	buildRustDoctorReport,
	detectRustTooling,
	type RustDoctorReport,
} from './rust/rustDetector.ts';

let activeRuntime: HostRuntime | null = null;

export const REGISTERED_COMMANDS = [
	'awacode.rust.check',
	'awacode.rust.build',
	'awacode.rust.testAll',
	'awacode.rust.testAtCursor',
	'awacode.rust.clippy',
	'awacode.rust.fmt',
	'awacode.rust.run',
	'awacode.rust.inspectCrate',
	'awacode.rust.deriveCommon',
	'awacode.rust.expandMacroHint',
	'awacode.rust.generateLaunchJson',
	'awacode.rust.doctor',
] as const;

export interface RustCommandExecutionResult {
	ok: boolean;
	command: string;
	exitCode: number;
	stdout: string;
	stderr: string;
	cwd: string;
	reason?: string;
}

export interface RustStatusBarSnapshot {
	attachedCount: number;
	crateText: string;
	doctorText: string;
	health: RustDoctorReport['health'] | 'unknown';
}

class RustStatusBarManager {
	private readonly runtime: HostRuntime;
	private readonly crateItem: StatusBarItem | undefined;
	private readonly doctorItem: StatusBarItem | undefined;
	private crateText = 'Rust';
	private doctorText = 'Rust Doctor';
	private health: RustDoctorReport['health'] | 'unknown' = 'unknown';

	constructor(runtime: HostRuntime) {
		this.runtime = runtime;
		const left = runtime.vscode.StatusBarAlignment?.Left ?? 1;

		this.crateItem = runtime.safeCreateStatusBarItem(left, 98);
		if (this.crateItem) {
			this.crateItem.command = 'awacode.rust.inspectCrate';
			this.crateItem.tooltip = '查看 Cargo.toml Crate 与工作区信息 (Inspect Crate)';
		}

		this.doctorItem = runtime.safeCreateStatusBarItem(left, 97);
		if (this.doctorItem) {
			this.doctorItem.command = 'awacode.rust.doctor';
			this.doctorItem.tooltip = '运行 Rust Doctor 工具链诊断 (Run Rust Doctor)';
		}

		this.render();
	}

	public updateFromWorkspace(snapshot: CargoWorkspaceSnapshot | null): void {
		const pkg = snapshot?.primaryCrate?.package;
		const wsEdition = snapshot?.workspaceManifest?.workspace?.packageEdition;
		if (pkg?.name) {
			const ed = pkg.edition ?? wsEdition;
			this.crateText = ed ? `Rust ${ed} (${pkg.name})` : `Rust (${pkg.name})`;
		} else if (snapshot?.workspaceManifest?.workspace) {
			const count = snapshot.workspaceManifest.workspace.members.length;
			this.crateText = `Rust Workspace (${count})`;
		} else {
			this.crateText = 'Rust';
		}
		this.render();
	}

	public updateFromDoctor(report: RustDoctorReport): void {
		this.health = report.health;
		if (report.health === 'healthy') {
			this.doctorText = 'Rust Doctor ✓';
		} else if (report.health === 'degraded') {
			this.doctorText = `Rust Doctor ⚠ ${report.recommendations.length}`;
		} else {
			this.doctorText = 'Rust Doctor ⊗';
		}
		this.render();
	}

	private render(): void {
		try {
			if (this.crateItem) {
				this.crateItem.text = this.crateText;
				this.crateItem.show();
			}
			if (this.doctorItem) {
				this.doctorItem.text = this.doctorText;
				if (this.health === 'missing-rustc') {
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

	public getSnapshot(): RustStatusBarSnapshot {
		return {
			attachedCount: [this.crateItem, this.doctorItem].filter(Boolean).length,
			crateText: this.crateText,
			doctorText: this.doctorText,
			health: this.health,
		};
	}

	public dispose(): void {
		for (const item of [this.crateItem, this.doctorItem]) {
			try {
				item?.dispose();
			} catch {
				// Ignore.
			}
		}
	}
}

export function buildRustLaunchConfigurations(workspace: CargoWorkspaceSnapshot | null): DebugConfiguration[] {
	const pkgName = workspace?.primaryCrate?.package?.name ?? '${workspaceFolderBasename}';
	const binName = workspace?.primaryCrate?.bins[0]?.name ?? workspace?.primaryCrate?.package?.defaultRun ?? pkgName;
	return [
		{
			name: `Rust: Debug ${binName} (LLDB)`,
			type: 'awa-lldb',
			request: 'launch',
			cargo: {
				args: ['build', `--bin=${binName}`, `--package=${pkgName}`],
				filter: { name: binName, kind: 'bin' },
			},
			args: [],
			cwd: '${workspaceFolder}',
			sourceLanguages: ['rust'],
		},
		{
			name: `Rust: Debug Unit Tests in ${pkgName} (LLDB)`,
			type: 'awa-lldb',
			request: 'launch',
			cargo: {
				args: ['test', '--no-run', '--lib', `--package=${pkgName}`],
				filter: { name: pkgName, kind: 'lib' },
			},
			args: [],
			cwd: '${workspaceFolder}',
			sourceLanguages: ['rust'],
		},
	];
}

function runRustSubprocess(
	executable: string,
	args: string[],
	cwd: string,
	options?: { input?: string; timeoutMs?: number }
): RustCommandExecutionResult {
	const proc = spawnSync(executable, args, {
		cwd,
		encoding: 'utf8',
		input: options?.input,
		timeout: options?.timeoutMs ?? 90_000,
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

function resolveCargoBinary(settings: RustExtensionSettings): string | null {
	return detectRustTooling(settings).cargo.path;
}

function resolveCargoDirectory(runtime: HostRuntime, preferredPath?: string): string | null {
	const roots = runtime.getWorkspaceRoots();
	if (preferredPath) {
		const abs = resolve(preferredPath);
		const manifest = findEnclosingCargoManifest(abs, roots);
		if (manifest?.dir) return manifest.dir;
		return existsSync(abs) ? abs : dirname(abs);
	}
	const activeDoc = runtime.vscode.window?.activeTextEditor?.document;
	if (activeDoc?.fileName) {
		const manifest = findEnclosingCargoManifest(activeDoc.fileName, roots);
		if (manifest?.dir) return manifest.dir;
	}
	const snap = discoverCargoWorkspace(roots);
	if (snap.workspaceManifest?.dir) return snap.workspaceManifest.dir;
	if (snap.primaryCrate?.dir) return snap.primaryCrate.dir;
	return roots[0] ?? null;
}

export function activate(context: ExtensionContext) {
	const vscode = vscodeModule as unknown as VsCodeApi;
	const runtime = createHostRuntime(vscode, context);
	activeRuntime = runtime;

	const statusBar = new RustStatusBarManager(runtime);
	context.subscriptions.push({ dispose: () => statusBar.dispose() });

	let cachedWorkspace = discoverCargoWorkspace(runtime.getWorkspaceRoots());
	statusBar.updateFromWorkspace(cachedWorkspace);

	const debugProvider: DebugConfigurationProvider = {
		provideDebugConfigurations() {
			return buildRustLaunchConfigurations(cachedWorkspace);
		},
		resolveDebugConfiguration(_folder, config) {
			const next: DebugConfiguration = {
				...config,
				type: config.type || 'awa-lldb',
				name: config.name || 'Rust: Debug Binary (LLDB)',
				request: config.request || 'launch',
			};
			if (!next.sourceLanguages) {
				next.sourceLanguages = ['rust'];
			}
			if (next.request === 'launch' && !next.program && !next.cargo) {
				const pkgName = cachedWorkspace.primaryCrate?.package?.name ?? '${workspaceFolderBasename}';
				next.cargo = {
					args: ['build', `--bin=${pkgName}`, `--package=${pkgName}`],
					filter: { name: pkgName, kind: 'bin' },
				};
			}
			if (next.request === 'launch' && !next.cwd) {
				next.cwd = '${workspaceFolder}';
			}
			return next;
		},
	};
	runtime.safeRegisterDebugConfigurationProvider('awa-lldb', debugProvider);

	const register = (id: string, cb: (...args: unknown[]) => unknown) => {
		context.subscriptions.push(vscode.commands.registerCommand(id, cb));
	};

	const executeCargo = async (
		subcommand: string,
		extraArgs: string[],
		targetDir?: string
	): Promise<RustCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const cargoBin = resolveCargoBinary(settings);
		const cwd = resolveCargoDirectory(runtime, targetDir);
		const args = [subcommand, ...extraArgs];
		if (!cargoBin) {
			await runtime.notify('error', '`cargo` binary not found. Install Rust via rustup or run Rust Doctor.');
			return { ok: false, command: `cargo ${args.join(' ')}`, exitCode: 1, stdout: '', stderr: 'cargo not found', cwd: cwd ?? '', reason: 'missing-cargo' };
		}
		if (!cwd) {
			await runtime.notify('warning', `No Cargo.toml workspace directory available for \`cargo ${subcommand}\`.`);
			return { ok: false, command: `cargo ${args.join(' ')}`, exitCode: 1, stdout: '', stderr: 'no workspace', cwd: '', reason: 'no-workspace' };
		}
		runtime.log(`Running: ${cargoBin} ${args.join(' ')} (cwd=${cwd})`);
		const res = runRustSubprocess(cargoBin, args, cwd);
		if (res.stdout) runtime.log(res.stdout.trimEnd());
		if (res.stderr) runtime.log(res.stderr.trimEnd());
		return res;
	};

	// 1. awacode.rust.check
	register('awacode.rust.check', async (targetDir?: unknown): Promise<RustCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const extra = settings.allFeatures ? ['--all-features'] : [];
		const res = await executeCargo('check', extra, typeof targetDir === 'string' ? targetDir : undefined);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'cargo check succeeded.' : `cargo check failed (exit ${res.exitCode}).`);
		return res;
	});

	// 2. awacode.rust.build
	register('awacode.rust.build', async (targetDir?: unknown, releaseFlag?: unknown): Promise<RustCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const extra: string[] = [];
		if (settings.allFeatures) extra.push('--all-features');
		if (releaseFlag === true || (releaseFlag === undefined && settings.buildRelease)) {
			extra.push('--release');
		}
		const res = await executeCargo('build', extra, typeof targetDir === 'string' ? targetDir : undefined);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'cargo build succeeded.' : `cargo build failed (exit ${res.exitCode}).`);
		return res;
	});

	// 3. awacode.rust.testAll
	register('awacode.rust.testAll', async (targetDir?: unknown): Promise<RustCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const extra: string[] = [];
		if (settings.allFeatures) extra.push('--all-features');
		extra.push(...settings.testExtraArgs);
		const res = await executeCargo('test', extra, typeof targetDir === 'string' ? targetDir : undefined);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'cargo test passed.' : `cargo test failed (exit ${res.exitCode}).`);
		return res;
	});

	// 4. awacode.rust.testAtCursor
	register('awacode.rust.testAtCursor', async (targetUri?: unknown, explicitLine?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'Open a Rust file containing a `#[test]` function to run test at cursor.');
			return { ok: false, reason: 'no-document' };
		}
		const cursorLine = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const found = findRustTestAtLine(active.document.getText(), cursorLine);
		if (!found) {
			await runtime.notify('warning', `No Rust #[test] / #[tokio::test] function found enclosing line ${cursorLine + 1}.`);
			return { ok: false, reason: 'no-test-at-cursor', line: cursorLine };
		}

		const cwd = resolveCargoDirectory(runtime, active.document.fileName);
		const extra = [found.fullPath, '--', '--exact', '--nocapture'];
		const res = await executeCargo('test', extra, cwd ?? undefined);
		await runtime.notify(
			res.ok ? 'info' : 'error',
			res.ok ? `Rust test ${found.fullPath} passed.` : `Rust test ${found.fullPath} failed (exit ${res.exitCode}).`
		);
		return {
			...res,
			testName: found.name,
			fullPath: found.fullPath,
			isAsync: found.isAsync,
			attribute: found.attribute,
		};
	});

	// 5. awacode.rust.clippy
	register('awacode.rust.clippy', async (targetDir?: unknown): Promise<RustCommandExecutionResult> => {
		const settings = runtime.getSettings();
		const extra = [...settings.clippyExtraArgs];
		if (settings.allFeatures && !extra.includes('--all-features')) {
			extra.push('--all-features');
		}
		const res = await executeCargo('clippy', extra, typeof targetDir === 'string' ? targetDir : undefined);
		await runtime.notify(res.ok ? 'info' : 'warning', res.ok ? 'cargo clippy passed cleanly.' : `cargo clippy reported issues (exit ${res.exitCode}).`);
		return res;
	});

	// 6. awacode.rust.fmt
	register('awacode.rust.fmt', async (targetUri?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		const settings = runtime.getSettings();
		const tooling = detectRustTooling(settings);

		if (active && (active.document.languageId === 'rust' || active.document.fileName.endsWith('.rs'))) {
			if (!tooling.rustfmt.path) {
				await runtime.notify('error', '`rustfmt` not found. Install via `rustup component add rustfmt`.');
				return { ok: false, reason: 'missing-rustfmt' };
			}
			const manifest = active.document.fileName
				? findEnclosingCargoManifest(active.document.fileName, runtime.getWorkspaceRoots())
				: null;
			const edition = settings.rustfmtEdition !== 'auto'
				? settings.rustfmtEdition
				: (manifest?.package?.edition ?? cachedWorkspace.workspaceManifest?.workspace?.packageEdition ?? '2021');
			const origText = active.document.getText();
			const cwd = dirname(active.document.fileName || runtime.getWorkspaceRoots()[0] || process.cwd());
			const res = runRustSubprocess(tooling.rustfmt.path, ['--edition', edition], cwd, { input: origText });
			if (!res.ok) {
				await runtime.notify('error', `rustfmt failed: ${res.stderr.trim() || `exit ${res.exitCode}`}`);
				return { ok: false, exitCode: res.exitCode, stderr: res.stderr };
			}
			const formatted = res.stdout;
			const changed = formatted !== origText;
			if (changed) {
				await runtime.applyFullDocumentEdit(active.document, formatted);
			}
			await runtime.notify('info', changed ? `Formatted Rust file with rustfmt (edition ${edition}).` : 'Rust file is already rustfmt-clean.');
			return { ok: true, changed, edition, text: formatted };
		}

		// Fallback to workspace `cargo fmt`
		const res = await executeCargo('fmt', []);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'cargo fmt completed.' : `cargo fmt failed (exit ${res.exitCode}).`);
		return res;
	});

	// 7. awacode.rust.run
	register('awacode.rust.run', async (binOrDir?: unknown): Promise<RustCommandExecutionResult> => {
		const extra: string[] = [];
		let targetDir: string | undefined;
		if (typeof binOrDir === 'string' && binOrDir.trim()) {
			if (existsSync(binOrDir)) {
				targetDir = binOrDir;
			} else {
				extra.push('--bin', binOrDir.trim());
			}
		}
		const res = await executeCargo('run', extra, targetDir);
		await runtime.notify(res.ok ? 'info' : 'error', res.ok ? 'cargo run exited cleanly.' : `cargo run failed (exit ${res.exitCode}).`);
		return res;
	});

	// 8. awacode.rust.inspectCrate
	register('awacode.rust.inspectCrate', async (targetRoot?: unknown) => {
		const roots = typeof targetRoot === 'string' && targetRoot.trim()
			? [resolve(targetRoot.trim())]
			: runtime.getWorkspaceRoots();
		const snapshot = discoverCargoWorkspace(roots);
		cachedWorkspace = snapshot;
		statusBar.updateFromWorkspace(snapshot);
		const summaryLines = formatCargoCrateSummary(snapshot);
		for (const line of summaryLines) {
			runtime.log(line);
		}
		const pkg = snapshot.primaryCrate?.package;
		await runtime.notify(
			'info',
			pkg?.name
				? `Cargo Crate: ${pkg.name}@${pkg.version ?? 'workspace'} (edition ${pkg.edition ?? '2021'}, ${snapshot.primaryCrate!.dependencies.length} deps)`
				: (snapshot.workspaceManifest?.workspace
					? `Cargo Workspace (${snapshot.workspaceManifest.workspace.members.length} members)`
					: 'No Cargo.toml manifests found in workspace.')
		);
		return {
			ok: snapshot.manifests.length > 0,
			snapshot,
			summaryLines,
		};
	});

	// 9. awacode.rust.deriveCommon
	register('awacode.rust.deriveCommon', async (targetUri?: unknown, explicitLine?: unknown, explicitTraits?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'Open a Rust file and place cursor on a `struct` or `enum` to derive common traits.');
			return { ok: false, reason: 'no-document' };
		}
		const settings = runtime.getSettings();
		const cursorLine = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const traits = Array.isArray(explicitTraits)
			? explicitTraits.filter((t): t is string => typeof t === 'string' && t.trim().length > 0)
			: settings.deriveDefaultTraits;

		const result = insertOrMergeDeriveTraits(active.document.getText(), cursorLine, traits);
		if (!result.targetName) {
			await runtime.notify('warning', `No Rust struct or enum declaration found at line ${cursorLine + 1}.`);
			return { ok: false, reason: 'no-type-at-cursor', ...result };
		}
		if (result.changed) {
			await runtime.applyFullDocumentEdit(active.document, result.text);
			await runtime.notify(
				'info',
				`${result.merged ? 'Merged' : 'Inserted'} #[derive(${result.finalTraits.join(', ')})] on ${result.targetKind} ${result.targetName}.`
			);
		} else {
			await runtime.notify('info', `${result.targetKind} ${result.targetName} already derives ${traits.join(', ')}.`);
		}
		return { ok: true, ...result };
	});

	// 10. awacode.rust.expandMacroHint
	register('awacode.rust.expandMacroHint', async (targetUri?: unknown, explicitLine?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'Open a Rust file to inspect macro expansion hints.');
			return { ok: false, reason: 'no-document' };
		}
		const cursorLine = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const hint = findMacroInvocationAtLine(active.document.getText(), cursorLine);
		runtime.log(hint.summary);
		for (const d of hint.details) {
			runtime.log(`  ${d}`);
		}
		await runtime.notify('info', `${hint.summary} — run \`${hint.cargoExpandCommand}\``);
		return { ok: true, ...hint };
	});

	// 11. awacode.rust.generateLaunchJson
	register('awacode.rust.generateLaunchJson', async (targetRoot?: unknown) => {
		const root = typeof targetRoot === 'string' && targetRoot.trim()
			? resolve(targetRoot.trim())
			: (runtime.getWorkspaceRoots()[0] ?? null);
		if (!root) {
			await runtime.notify('warning', 'Open a workspace folder to generate `.vscode/launch.json`.');
			return { ok: false, reason: 'no-workspace' };
		}
		const snap = discoverCargoWorkspace([root]);
		const newConfigs = buildRustLaunchConfigurations(snap);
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
		await runtime.notify('info', `Generated Rust LLDB launch.json (${added.length} configuration(s) added).`);
		return {
			ok: true,
			filePath: launchPath,
			merged,
			addedCount: added.length,
			configurations: existing.configurations,
		};
	});

	// 12. awacode.rust.doctor
	register('awacode.rust.doctor', async (): Promise<RustDoctorReport> => {
		const settings = runtime.getSettings();
		cachedWorkspace = discoverCargoWorkspace(runtime.getWorkspaceRoots());
		const tooling = detectRustTooling(settings);
		const report = buildRustDoctorReport(tooling, cachedWorkspace);
		statusBar.updateFromWorkspace(cachedWorkspace);
		statusBar.updateFromDoctor(report);
		for (const line of report.summaryLines) {
			runtime.log(line);
		}
		await runtime.notify(
			report.health === 'missing-rustc' ? 'error' : (report.health === 'degraded' ? 'warning' : 'info'),
			`Rust Doctor: ${report.health} (rustc=${tooling.rustc.version ?? 'missing'}, cargo=${tooling.cargo.available ? 'ok' : 'missing'}, rust-analyzer=${tooling.rustAnalyzer.available ? 'ok' : 'missing'})`
		);
		return report;
	});

	try {
		if (typeof vscode.workspace?.onDidChangeConfiguration === 'function') {
			context.subscriptions.push(
				vscode.workspace.onDidChangeConfiguration(evt => {
					if (evt.affectsConfiguration(CONFIG_SECTION)) {
						cachedWorkspace = discoverCargoWorkspace(runtime.getWorkspaceRoots());
						statusBar.updateFromWorkspace(cachedWorkspace);
					}
				})
			);
		}
	} catch {
		// Guard optional configuration listener differences.
	}

	runtime.log(
		`Activated awacode.rust v0.1.0 (${REGISTERED_COMMANDS.length} commands, ${cachedWorkspace.manifests.length} Cargo.toml manifest(s), capabilities=${JSON.stringify(runtime.capabilities)}).`
	);

	context.subscriptions.push({
		dispose: () => runtime.dispose(),
	});

	return {
		id: 'awacode.rust',
		version: '0.1.0',
		commands: [...REGISTERED_COMMANDS],
		capabilities: { ...runtime.capabilities },
		statusBar,
		getWorkspaceSnapshot: () => cachedWorkspace,
		getSettings: () => runtime.getSettings(),
		getLogs: () => [...runtime.logs],
		cargo: {
			parseCargoToml,
			discoverCargoWorkspace,
			findEnclosingCargoManifest,
			formatCargoCrateSummary,
		},
		ast: {
			discoverRustTests,
			findRustTestAtLine,
			discoverRustTypeDecls,
			findRustTypeDeclAtLine,
			insertOrMergeDeriveTraits,
			findMacroInvocationAtLine,
		},
		debug: {
			buildRustLaunchConfigurations,
		},
		tooling: {
			detectRustTooling: () => detectRustTooling(runtime.getSettings()),
			buildRustDoctorReport,
			runDoctor: () => {
				const settings = runtime.getSettings();
				cachedWorkspace = discoverCargoWorkspace(runtime.getWorkspaceRoots());
				const report = buildRustDoctorReport(detectRustTooling(settings), cachedWorkspace);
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
