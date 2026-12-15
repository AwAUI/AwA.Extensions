// Command registrations for all 15 awacode.typescript.* commands.

import { spawnSync } from 'node:child_process';
import { existsSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import type { HostRuntime, PackageManagerSetting } from '../host/vscodeSafe.ts';
import type { QuickPickItem } from '../host/vscodeTypes.ts';
import {
	buildTsConfigTemplate,
	convertToArrowFunctionText,
	organizeImportsText,
	toggleAsyncAwaitText,
	type TsConfigPreset,
} from '../refactor/tsRefactorEngine.ts';
import {
	buildTypeScriptDoctorReport,
	detectTypeScriptTooling,
	type TypeScriptDoctorReport,
} from '../server/tsToolingDetector.ts';
import {
	buildTestRunCommand,
	detectTestRunner,
	discoverTestsInTsSource,
	discoverTestsInTsWorkspace,
	findTestAtLine,
} from '../testing/tsTestDiscovery.ts';
import type { NpmPackageNode, NpmScriptNode, NpmScriptsTreeProvider } from '../views/npmScriptsTreeProvider.ts';
import type { TypeScriptStatusBarManager } from '../views/statusBarManager.ts';
import {
	buildScriptCommandArgs,
	type ParsedPackageJson,
	type TsWorkspaceModel,
} from '../workspace/packageWorkspace.ts';

export interface CommandRunOutcome {
	ok: boolean;
	command: string;
	exitCode: number;
	stdout: string;
	stderr: string;
	cwd: string;
}

function runSubprocessSync(executable: string, args: string[], cwd: string, timeoutMs = 60_000): CommandRunOutcome {
	const proc = spawnSync(executable, args, {
		cwd,
		encoding: 'utf8',
		timeout: timeoutMs,
		stdio: ['ignore', 'pipe', 'pipe'],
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

export function registerTypeScriptCommands(
	runtime: HostRuntime,
	workspaceModel: TsWorkspaceModel,
	npmScriptsProvider: NpmScriptsTreeProvider,
	statusBar: TypeScriptStatusBarManager
): void {
	const register = (id: string, cb: (...args: unknown[]) => unknown) => {
		runtime.context.subscriptions.push(runtime.vscode.commands.registerCommand(id, cb));
	};

	const ensureSnapshot = () => {
		const settings = runtime.getSettings();
		return workspaceModel.getSnapshot() ?? workspaceModel.scan(runtime.getWorkspaceRoots(), {
			packageManagerSetting: settings.packageManager,
			tsdk: settings.tsdk,
		});
	};

	// 1. doctor
	register('awacode.typescript.doctor', async (): Promise<TypeScriptDoctorReport> => {
		const settings = runtime.getSettings();
		const snap = npmScriptsProvider.refresh();
		const tooling = detectTypeScriptTooling(settings, snap.roots);
		const report = buildTypeScriptDoctorReport(tooling, snap);
		statusBar.updateFromWorkspace(snap);
		statusBar.updateFromDoctor(report);
		for (const line of report.summaryLines) {
			runtime.log(line);
		}
		await runtime.notify(
			report.health === 'missing-runtime' ? 'error' : (report.health === 'degraded' ? 'warning' : 'info'),
			`TypeScript Doctor: ${report.health} (node=${tooling.node.version ?? 'missing'}, pm=${report.workspace.packageManager}, packages=${report.workspace.packageCount})`
		);
		return report;
	});

	// 2. refreshScripts
	register('awacode.typescript.refreshScripts', () => {
		const snap = npmScriptsProvider.refresh();
		statusBar.updateFromWorkspace(snap);
		runtime.log(`Refreshed NPM scripts: ${snap.packages.length} package(s), pm=${snap.packageManager.packageManager}`);
		return snap;
	});

	// 3. runNpmScript
	register('awacode.typescript.runNpmScript', async (arg?: unknown) => {
		const snap = ensureSnapshot();
		const pm = snap.packageManager.packageManager;

		let targetPkg: ParsedPackageJson | undefined;
		let scriptName: string | undefined;

		if (arg && typeof arg === 'object') {
			const maybeNode = arg as Partial<NpmScriptNode> & { pkg?: ParsedPackageJson; scriptName?: string; cwd?: string };
			if (maybeNode.scriptName && maybeNode.pkg) {
				targetPkg = maybeNode.pkg;
				scriptName = maybeNode.scriptName;
			} else if (typeof maybeNode.scriptName === 'string') {
				scriptName = maybeNode.scriptName;
				targetPkg = snap.packages[0];
			}
		} else if (typeof arg === 'string' && arg.trim()) {
			scriptName = arg.trim();
			targetPkg = snap.packages.find(p => Object.prototype.hasOwnProperty.call(p.scripts, scriptName!)) ?? snap.packages[0];
		}

		if (!scriptName) {
			const picks: Array<QuickPickItem & { pkg: ParsedPackageJson; scriptName: string }> = [];
			for (const pkg of snap.packages) {
				for (const [name, cmd] of Object.entries(pkg.scripts)) {
					picks.push({
						label: name,
						description: pkg.relativeDir === '.' ? pkg.name : `${pkg.name} (${pkg.relativeDir})`,
						detail: cmd,
						pkg,
						scriptName: name,
					});
				}
			}
			if (picks.length === 0) {
				await runtime.notify('warning', 'No NPM scripts found in workspace package.json files.');
				return { ok: false, reason: 'no-scripts' };
			}
			const chosen = await runtime.vscode.window.showQuickPick(picks, {
				title: 'Run NPM Script',
				placeHolder: `Select a script to run with ${pm}`,
			});
			if (!chosen) return { ok: false, cancelled: true };
			targetPkg = chosen.pkg;
			scriptName = chosen.scriptName;
		}

		if (!targetPkg) {
			await runtime.notify('warning', 'No package.json found to run script.');
			return { ok: false, reason: 'no-package' };
		}

		const { executable, args } = buildScriptCommandArgs(pm, scriptName);
		runtime.log(`Running '${executable} ${args.join(' ')}' in ${targetPkg.dirPath}`);
		const outcome = runSubprocessSync(executable, args, targetPkg.dirPath);
		if (outcome.stdout.trim()) runtime.log(outcome.stdout.trim());
		if (outcome.stderr.trim()) runtime.log(outcome.stderr.trim());
		await runtime.notify(
			outcome.ok ? 'info' : 'error',
			outcome.ok
				? `Script '${scriptName}' completed (${pm}).`
				: `Script '${scriptName}' failed (exit ${outcome.exitCode}).`
		);
		return outcome;
	});

	// 4. typecheck (tsc --noEmit)
	register('awacode.typescript.typecheck', async (arg?: unknown) => {
		const settings = runtime.getSettings();
		const snap = ensureSnapshot();
		const tooling = detectTypeScriptTooling(settings, snap.roots);

		let targetDir = snap.roots[0] ?? process.cwd();
		let tsconfigFile: string | undefined;
		if (arg && typeof arg === 'object' && 'pkg' in arg) {
			const pkg = (arg as NpmPackageNode).pkg;
			targetDir = pkg.dirPath;
			if (pkg.tsconfigPath) tsconfigFile = pkg.tsconfigPath;
		} else if (typeof arg === 'string' && existsSync(arg)) {
			tsconfigFile = resolve(arg);
		} else if (snap.tsconfigs[0]) {
			tsconfigFile = snap.tsconfigs[0].filePath;
			targetDir = snap.tsconfigs[0].dirPath;
		}

		if (!tooling.tsc.available || !tooling.tsc.path) {
			const msg = 'tsc not found. Install TypeScript (`npm i -D typescript`) or set awacode.typescript.tsdk.';
			await runtime.notify('warning', msg);
			return { ok: false, missingTool: 'tsc', message: msg };
		}

		const args = ['--noEmit', '--pretty', 'false'];
		if (tsconfigFile) {
			args.push('-p', tsconfigFile);
		}
		const outcome = runSubprocessSync(tooling.tsc.path, args, targetDir);
		if (outcome.stdout.trim()) runtime.log(outcome.stdout.trim());
		if (outcome.stderr.trim()) runtime.log(outcome.stderr.trim());
		await runtime.notify(
			outcome.ok ? 'info' : 'warning',
			outcome.ok ? 'TypeScript typecheck passed with 0 errors.' : `TypeScript typecheck reported errors (exit ${outcome.exitCode}).`
		);
		return outcome;
	});

	// 5. organizeImports
	register('awacode.typescript.organizeImports', async (targetUri?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'No active TypeScript/JavaScript document to organize imports.');
			return { ok: false, changed: false };
		}
		const settings = runtime.getSettings();
		const original = active.document.getText();
		const organized = organizeImportsText(original, {
			singleQuote: settings.formatSingleQuote,
			semicolons: settings.formatSemicolons,
		});
		if (organized === original) {
			return { ok: true, changed: false };
		}
		const applied = await runtime.applyFullDocumentEdit(active.document, organized);
		runtime.log(`Organized imports in ${active.document.fileName} (applied=${applied})`);
		return { ok: applied, changed: applied };
	});

	// 6. convertToArrowFunction
	register('awacode.typescript.convertToArrowFunction', async (targetUri?: unknown, explicitLine?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'No active TypeScript/JavaScript document.');
			return { ok: false, changed: false };
		}
		const line = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const res = convertToArrowFunctionText(active.document.getText(), line);
		if (!res.changed) {
			await runtime.notify('info', 'No function declaration found near cursor to convert.');
			return { ok: false, changed: false };
		}
		const applied = await runtime.applyFullDocumentEdit(active.document, res.text);
		runtime.log(`Converted function '${res.functionName}' to arrow function (applied=${applied})`);
		return { ok: applied, changed: applied, functionName: res.functionName };
	});

	// 7. toggleAsyncAwait
	register('awacode.typescript.toggleAsyncAwait', async (targetUri?: unknown, explicitLine?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'No active TypeScript/JavaScript document.');
			return { ok: false, changed: false };
		}
		const line = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const res = toggleAsyncAwaitText(active.document.getText(), line);
		if (!res.changed) {
			await runtime.notify('info', 'No function or method found near cursor to toggle async.');
			return { ok: false, changed: false };
		}
		const applied = await runtime.applyFullDocumentEdit(active.document, res.text);
		runtime.log(`Toggled async (${res.isAsync ? 'added' : 'removed'}) in ${active.document.fileName}`);
		return { ok: applied, changed: applied, isAsync: res.isAsync };
	});

	// 8. scaffoldTsConfig
	register('awacode.typescript.scaffoldTsConfig', async (presetArg?: unknown, targetDirArg?: unknown) => {
		const snap = ensureSnapshot();
		const targetDir = typeof targetDirArg === 'string' && targetDirArg.trim()
			? resolve(targetDirArg.trim())
			: (snap.roots[0] ?? process.cwd());

		let preset: TsConfigPreset | undefined;
		if (presetArg === 'node-esm' || presetArg === 'react-app' || presetArg === 'library' || presetArg === 'strict-ts5') {
			preset = presetArg;
		} else {
			const picked = await runtime.vscode.window.showQuickPick<QuickPickItem & { preset: TsConfigPreset }>(
				[
					{ label: 'Node.js ESM (ES2024 + NodeNext)', description: 'node-esm', preset: 'node-esm' },
					{ label: 'React / Vite App (react-jsx + Bundler)', description: 'react-app', preset: 'react-app' },
					{ label: 'Library Package (declaration + verbatimModuleSyntax)', description: 'library', preset: 'library' },
					{ label: 'Strict TypeScript 5.x (erasableSyntaxOnly)', description: 'strict-ts5', preset: 'strict-ts5' },
				],
				{ title: 'Scaffold tsconfig.json', placeHolder: 'Choose a TypeScript configuration preset' }
			);
			preset = picked?.preset;
		}

		if (!preset) {
			return { ok: false, cancelled: true };
		}

		const outPath = join(targetDir, 'tsconfig.json');
		const content = buildTsConfigTemplate(preset);
		writeFileSync(outPath, content, 'utf8');
		npmScriptsProvider.refresh();
		await runtime.openAndShowFile(outPath);
		await runtime.notify('info', `Generated tsconfig.json (${preset}) at ${outPath}`);
		return { ok: true, filePath: outPath, preset };
	});

	// 9. discoverTests
	register('awacode.typescript.discoverTests', async () => {
		const settings = runtime.getSettings();
		const snap = ensureSnapshot();
		const runner = detectTestRunner(snap, settings.testRunner);
		const discovered = discoverTestsInTsWorkspace(snap.roots, runner);
		runtime.log(`Discovered ${discovered.totalTests} test(s) across ${discovered.files.length} file(s) [runner=${runner}]`);
		await runtime.notify('info', `Discovered ${discovered.totalTests} TS/JS test(s) in ${discovered.files.length} file(s) (${runner}).`);
		return discovered;
	});

	// 10. runAllTests
	register('awacode.typescript.runAllTests', async () => {
		const settings = runtime.getSettings();
		const snap = ensureSnapshot();
		const runner = detectTestRunner(snap, settings.testRunner);
		const cwd = snap.roots[0] ?? process.cwd();
		const cmd = buildTestRunCommand(runner, { workspaceRoot: cwd });
		runtime.log(`Running all tests (${runner}): ${cmd.executable} ${cmd.args.join(' ')}`);
		const outcome = runSubprocessSync(cmd.executable, cmd.args, cwd);
		if (outcome.stdout.trim()) runtime.log(outcome.stdout.trim());
		if (outcome.stderr.trim()) runtime.log(outcome.stderr.trim());
		await runtime.notify(
			outcome.ok ? 'info' : 'error',
			outcome.ok ? `All ${runner} tests passed.` : `${runner} test run failed (exit ${outcome.exitCode}).`
		);
		return { ...outcome, runner };
	});

	// 11. runTestAtCursor
	register('awacode.typescript.runTestAtCursor', async (targetUri?: unknown, explicitLine?: unknown) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'No active test file open.');
			return { ok: false, reason: 'no-document' };
		}
		const settings = runtime.getSettings();
		const snap = ensureSnapshot();
		const runner = detectTestRunner(snap, settings.testRunner);
		const oneBasedLine = (typeof explicitLine === 'number' ? explicitLine : (active.editor?.selection?.active?.line ?? 0)) + 1;
		const parsed = discoverTestsInTsSource(active.document.getText(), active.document.fileName, snap.roots[0], runner);
		const testCase = findTestAtLine(parsed, oneBasedLine);
		if (!testCase) {
			await runtime.notify('warning', `No test case found in ${active.document.fileName}.`);
			return { ok: false, reason: 'no-test-found' };
		}

		const cwd = snap.roots[0] ?? process.cwd();
		const cmd = buildTestRunCommand(runner, {
			filePath: active.document.fileName,
			testName: testCase.name,
			workspaceRoot: cwd,
		});
		runtime.log(`Running test '${testCase.fullName}' at line ${testCase.line}: ${cmd.executable} ${cmd.args.join(' ')}`);
		const outcome = runSubprocessSync(cmd.executable, cmd.args, cwd);
		return { ...outcome, runner, testCase };
	});

	// 12. selectPackageManager
	register('awacode.typescript.selectPackageManager', async (explicitPm?: unknown) => {
		let chosen: PackageManagerSetting | undefined;
		if (
			explicitPm === 'auto' ||
			explicitPm === 'npm' ||
			explicitPm === 'pnpm' ||
			explicitPm === 'yarn' ||
			explicitPm === 'bun'
		) {
			chosen = explicitPm;
		} else {
			const picked = await runtime.vscode.window.showQuickPick<QuickPickItem & { value: PackageManagerSetting }>(
				[
					{ label: 'auto', description: 'Detect automatically from lockfiles', value: 'auto' },
					{ label: 'npm', description: 'Node Package Manager (package-lock.json)', value: 'npm' },
					{ label: 'pnpm', description: 'Performant NPM (pnpm-lock.yaml)', value: 'pnpm' },
					{ label: 'yarn', description: 'Yarn (yarn.lock)', value: 'yarn' },
					{ label: 'bun', description: 'Bun (bun.lockb / bun.lock)', value: 'bun' },
				],
				{ title: 'Select Package Manager', placeHolder: 'Choose package manager for NPM scripts' }
			);
			chosen = picked?.value;
		}

		if (!chosen) return { ok: false, cancelled: true };
		const persisted = await runtime.updateSetting('packageManager', chosen, 'workspace');
		const snap = npmScriptsProvider.refresh();
		statusBar.updateFromWorkspace(snap);
		await runtime.notify('info', `Package manager set to '${chosen}' (active: ${snap.packageManager.packageManager}).`);
		return { ok: true, setting: chosen, active: snap.packageManager.packageManager, persisted };
	});

	// 13. inspectDependencies
	register('awacode.typescript.inspectDependencies', async (arg?: unknown) => {
		const snap = ensureSnapshot();
		const targetPkg = (arg && typeof arg === 'object' && 'pkg' in arg)
			? (arg as NpmPackageNode).pkg
			: snap.packages[0];

		if (!targetPkg) {
			await runtime.notify('warning', 'No package.json found in workspace.');
			return { ok: false, dependencies: [] };
		}

		const summary = {
			ok: true,
			packageName: targetPkg.name,
			version: targetPkg.version,
			filePath: targetPkg.filePath,
			counts: {
				dependencies: Object.keys(targetPkg.dependencies).length,
				devDependencies: Object.keys(targetPkg.devDependencies).length,
				peerDependencies: Object.keys(targetPkg.peerDependencies).length,
				optionalDependencies: Object.keys(targetPkg.optionalDependencies).length,
				total: targetPkg.allDependencies.length,
			},
			dependencies: targetPkg.allDependencies,
		};

		runtime.log(
			`Dependencies for ${targetPkg.name}@${targetPkg.version}: ${summary.counts.dependencies} runtime, ${summary.counts.devDependencies} dev, ${summary.counts.peerDependencies} peer (${summary.counts.total} total)`
		);
		await runtime.notify(
			'info',
			`${targetPkg.name}: ${summary.counts.dependencies} deps, ${summary.counts.devDependencies} devDeps (${summary.counts.total} total).`
		);
		return summary;
	});

	// 14. openTsConfig
	register('awacode.typescript.openTsConfig', async (arg?: unknown) => {
		const snap = ensureSnapshot();
		let targetPath: string | null = null;
		if (arg && typeof arg === 'object' && 'pkg' in arg) {
			targetPath = (arg as NpmPackageNode).pkg.tsconfigPath;
		} else if (typeof arg === 'string' && existsSync(arg)) {
			targetPath = resolve(arg);
		}
		if (!targetPath) {
			targetPath = snap.tsconfigs[0]?.filePath ?? null;
		}
		if (!targetPath) {
			await runtime.notify('warning', 'No tsconfig.json found in workspace. Run "Scaffold tsconfig.json" to create one.');
			return { ok: false, opened: false };
		}
		const res = await runtime.openAndShowFile(targetPath);
		return { ok: res.opened, filePath: targetPath, ...res };
	});

	// 15. showOutput
	register('awacode.typescript.showOutput', () => {
		const shown = runtime.showOutput();
		return { ok: true, shown, logCount: runtime.logs.length };
	});
}
