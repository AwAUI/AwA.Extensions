// Real .NET CLI & NuGet commands + MSBuild & dotnet test output parsers:
// - awacode.csharp.dotnetBuild
// - awacode.csharp.dotnetTest
// - awacode.csharp.dotnetRestore
// - awacode.csharp.dotnetClean
// - awacode.csharp.dotnetFormat
// - awacode.csharp.addPackage
// - awacode.csharp.addProjectReference
// - awacode.csharp.inspectPackages

import { execFile } from 'node:child_process';
import { dirname, relative, resolve } from 'node:path';
import { promisify } from 'node:util';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import { detectCSharpTooling } from '../server/serverDetector.ts';
import type { CSharpWorkspaceModel, WorkspaceModelSnapshot } from '../solution/workspaceModel.ts';

const execFileAsync = promisify(execFile);

export interface MsBuildDiagnostic {
	file: string;
	line: number;
	column: number;
	severity: 'error' | 'warning' | 'info';
	code: string;
	message: string;
	project: string | null;
}

export interface ParsedMsBuildResult {
	errorCount: number;
	warningCount: number;
	diagnostics: MsBuildDiagnostic[];
}

export interface ParsedDotnetTestResult {
	passed: number;
	failed: number;
	skipped: number;
	total: number;
}

export function parseMsBuildOutput(output: string): ParsedMsBuildResult {
	const diagnostics: MsBuildDiagnostic[] = [];
	const seen = new Set<string>();
	const lineRe = /^\s*([^\s(][^(]*?)\((\d+),(\d+)(?:,\d+,\d+)?\):\s+(error|warning|info)\s+([A-Za-z]+\d+)\s*:\s*(.+?)(?:\s*\[(.+)\])?$/;

	for (const rawLine of output.split(/\r?\n/)) {
		const m = rawLine.match(lineRe);
		if (!m) continue;
		const diag: MsBuildDiagnostic = {
			file: m[1].trim(),
			line: Number(m[2]),
			column: Number(m[3]),
			severity: m[4].toLowerCase() as MsBuildDiagnostic['severity'],
			code: m[5],
			message: m[6].trim(),
			project: m[7]?.trim() ?? null,
		};
		const dedup = `${diag.file}:${diag.line}:${diag.column}:${diag.code}:${diag.message}`;
		if (!seen.has(dedup)) {
			seen.add(dedup);
			diagnostics.push(diag);
		}
	}

	let errorCount = diagnostics.filter(d => d.severity === 'error').length;
	let warningCount = diagnostics.filter(d => d.severity === 'warning').length;

	const summaryErr = output.match(/(\d+)\s+Error\(s\)/i);
	const summaryWarn = output.match(/(\d+)\s+Warning\(s\)/i);
	if (summaryErr && errorCount === 0) errorCount = Number(summaryErr[1]);
	if (summaryWarn && warningCount === 0) warningCount = Number(summaryWarn[1]);

	return { errorCount, warningCount, diagnostics };
}

export function parseDotnetTestOutput(output: string): ParsedDotnetTestResult {
	let passed = 0;
	let failed = 0;
	let skipped = 0;
	let total = 0;

	// Standard VSTest summary line: "Passed!  - Failed:     0, Passed:    12, Skipped:     1, Total:    13"
	const vstestRe = /Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)/gi;
	let m: RegExpExecArray | null;
	let matched = false;
	while ((m = vstestRe.exec(output)) !== null) {
		matched = true;
		failed += Number(m[1]);
		passed += Number(m[2]);
		skipped += Number(m[3]);
		total += Number(m[4]);
	}

	// Microsoft Testing Platform (xUnit v3 / MTP) summary: "total: 10, failed: 0, succeeded: 10, skipped: 0"
	if (!matched) {
		const mtpRe = /total:\s*(\d+),\s*failed:\s*(\d+),\s*succeeded:\s*(\d+),\s*skipped:\s*(\d+)/gi;
		while ((m = mtpRe.exec(output)) !== null) {
			matched = true;
			total += Number(m[1]);
			failed += Number(m[2]);
			passed += Number(m[3]);
			skipped += Number(m[4]);
		}
	}

	return { passed, failed, skipped, total };
}

export function validateNuGetPackageId(input: string): string | undefined {
	const trimmed = (input ?? '').trim();
	if (!trimmed) return 'Package ID cannot be empty / 请输入 NuGet 包 ID。';
	if (!/^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/.test(trimmed) || trimmed.includes('..')) {
		return 'Invalid NuGet package ID format (e.g. Newtonsoft.Json or Serilog.AspNetCore).';
	}
	return undefined;
}

interface CliRunResult {
	ok: boolean;
	exitCode: number;
	command: string;
	args: string[];
	cwd: string;
	stdout: string;
	stderr: string;
	combinedOutput: string;
}

async function runDotnet(
	dotnetPath: string,
	args: string[],
	cwd: string,
	timeoutMs = 120_000
): Promise<CliRunResult> {
	try {
		const { stdout, stderr } = await execFileAsync(dotnetPath, args, {
			cwd,
			timeout: timeoutMs,
			maxBuffer: 10 * 1024 * 1024,
		});
		return {
			ok: true,
			exitCode: 0,
			command: dotnetPath,
			args,
			cwd,
			stdout,
			stderr,
			combinedOutput: `${stdout}\n${stderr}`.trim(),
		};
	} catch (err) {
		const e = err as { code?: number | string; stdout?: string; stderr?: string; message?: string };
		const stdout = typeof e.stdout === 'string' ? e.stdout : '';
		const stderr = typeof e.stderr === 'string' ? e.stderr : (e.message ?? String(err));
		return {
			ok: false,
			exitCode: typeof e.code === 'number' ? e.code : 1,
			command: dotnetPath,
			args,
			cwd,
			stdout,
			stderr,
			combinedOutput: `${stdout}\n${stderr}`.trim(),
		};
	}
}

export function registerDotnetCliCommands(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel,
	onDiagnosticsUpdated?: (errorCount: number, warningCount: number) => void
): void {
	const { vscode, context } = runtime;

	function resolveContext(explicitTarget?: string, workspaceRoot?: string): {
		dotnetPath: string | null;
		snapshot: WorkspaceModelSnapshot;
		targetPath: string | null;
		cwd: string;
	} {
		const settings = runtime.getSettings();
		const tooling = detectCSharpTooling(settings);
		const roots = workspaceRoot ? [resolve(workspaceRoot)] : runtime.getWorkspaceRoots();
		const snapshot = workspaceModel.scan(roots, {
			workspaceState: context.workspaceState,
			defaultSolutionSetting: settings.defaultSolution,
			defaultConfiguration: settings.buildConfiguration,
			defaultTargetFramework: settings.targetFramework,
		});
		const targetPath = explicitTarget
			? resolve(explicitTarget)
			: (snapshot.activeSolution?.filePath ?? snapshot.projects[0]?.filePath ?? null);
		const cwd = targetPath ? dirname(targetPath) : (roots[0] ?? process.cwd());
		return { dotnetPath: tooling.dotnet.path, snapshot, targetPath, cwd };
	}

	// 15. dotnet build
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.dotnetBuild', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				target?: string;
				configuration?: 'Debug' | 'Release';
				framework?: string;
				workspaceRoot?: string;
			} | undefined;
			const ctx = resolveContext(args?.target, args?.workspaceRoot);
			if (!ctx.dotnetPath) {
				await runtime.notify('error', 'dotnet CLI not found.');
				return { ok: false, reason: 'dotnet-not-found' };
			}
			const cfg = args?.configuration ?? ctx.snapshot.selectedConfiguration;
			const tfm = args?.framework ?? ctx.snapshot.selectedTargetFramework;
			const cliArgs = ['build'];
			if (ctx.targetPath) cliArgs.push(ctx.targetPath);
			cliArgs.push('-c', cfg, '--nologo');
			if (tfm) cliArgs.push('-f', tfm);

			runtime.log(`Running: dotnet ${cliArgs.join(' ')}`);
			const res = await runDotnet(ctx.dotnetPath, cliArgs, ctx.cwd);
			const parsed = parseMsBuildOutput(res.combinedOutput);
			onDiagnosticsUpdated?.(parsed.errorCount, parsed.warningCount);
			await runtime.notify(
				res.ok ? 'info' : 'error',
				`dotnet build ${res.ok ? 'succeeded' : 'failed'}: ${parsed.errorCount} error(s), ${parsed.warningCount} warning(s).`
			);
			return { ...res, ...parsed };
		})
	);

	// 16. dotnet test
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.dotnetTest', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				target?: string;
				configuration?: 'Debug' | 'Release';
				framework?: string;
				filter?: string;
				workspaceRoot?: string;
			} | undefined;
			const ctx = resolveContext(args?.target, args?.workspaceRoot);
			if (!ctx.dotnetPath) {
				await runtime.notify('error', 'dotnet CLI not found.');
				return { ok: false, reason: 'dotnet-not-found' };
			}
			const cfg = args?.configuration ?? ctx.snapshot.selectedConfiguration;
			const tfm = args?.framework ?? ctx.snapshot.selectedTargetFramework;
			const cliArgs = ['test'];
			if (ctx.targetPath) cliArgs.push(ctx.targetPath);
			cliArgs.push('-c', cfg, '--nologo');
			if (tfm) cliArgs.push('-f', tfm);
			if (args?.filter) cliArgs.push('--filter', args.filter);

			runtime.log(`Running: dotnet ${cliArgs.join(' ')}`);
			const res = await runDotnet(ctx.dotnetPath, cliArgs, ctx.cwd);
			const summary = parseDotnetTestOutput(res.combinedOutput);
			const buildDiag = parseMsBuildOutput(res.combinedOutput);
			onDiagnosticsUpdated?.(buildDiag.errorCount + summary.failed, buildDiag.warningCount);
			await runtime.notify(
				res.ok ? 'info' : 'error',
				`dotnet test ${res.ok ? 'passed' : 'failed'}: ${summary.passed} passed, ${summary.failed} failed, ${summary.skipped} skipped.`
			);
			return { ...res, summary, diagnostics: buildDiag.diagnostics };
		})
	);

	// 17. dotnet restore
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.dotnetRestore', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				target?: string;
				workspaceRoot?: string;
			} | undefined;
			const ctx = resolveContext(args?.target, args?.workspaceRoot);
			if (!ctx.dotnetPath) return { ok: false, reason: 'dotnet-not-found' };
			const cliArgs = ['restore'];
			if (ctx.targetPath) cliArgs.push(ctx.targetPath);
			cliArgs.push('--nologo');
			const res = await runDotnet(ctx.dotnetPath, cliArgs, ctx.cwd);
			await runtime.notify(res.ok ? 'info' : 'error', `dotnet restore ${res.ok ? 'completed' : 'failed'}.`);
			return res;
		})
	);

	// 18. dotnet clean
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.dotnetClean', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				target?: string;
				configuration?: 'Debug' | 'Release';
				workspaceRoot?: string;
			} | undefined;
			const ctx = resolveContext(args?.target, args?.workspaceRoot);
			if (!ctx.dotnetPath) return { ok: false, reason: 'dotnet-not-found' };
			const cliArgs = ['clean'];
			if (ctx.targetPath) cliArgs.push(ctx.targetPath);
			cliArgs.push('-c', args?.configuration ?? ctx.snapshot.selectedConfiguration, '--nologo');
			const res = await runDotnet(ctx.dotnetPath, cliArgs, ctx.cwd);
			await runtime.notify(res.ok ? 'info' : 'error', `dotnet clean ${res.ok ? 'completed' : 'failed'}.`);
			return res;
		})
	);

	// 19. dotnet format
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.dotnetFormat', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				target?: string;
				verifyNoChanges?: boolean;
				workspaceRoot?: string;
			} | undefined;
			const ctx = resolveContext(args?.target, args?.workspaceRoot);
			if (!ctx.dotnetPath) return { ok: false, reason: 'dotnet-not-found' };
			const cliArgs = ['format'];
			if (ctx.targetPath) cliArgs.push(ctx.targetPath);
			if (args?.verifyNoChanges) cliArgs.push('--verify-no-changes');
			const res = await runDotnet(ctx.dotnetPath, cliArgs, ctx.cwd);
			await runtime.notify(res.ok ? 'info' : 'error', `dotnet format ${res.ok ? 'completed' : 'failed'}.`);
			return res;
		})
	);

	// 20. Add NuGet Package...
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.addPackage', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				packageId?: string;
				version?: string;
				projectPath?: string;
				workspaceRoot?: string;
			} | undefined;
			const ctx = resolveContext(undefined, args?.workspaceRoot);
			if (!ctx.dotnetPath) return { ok: false, reason: 'dotnet-not-found' };
			if (ctx.snapshot.projects.length === 0) {
				await runtime.notify('warning', 'No .csproj / .fsproj projects found in workspace.');
				return { ok: false, reason: 'no-projects' };
			}

			let projectPath = args?.projectPath ? resolve(args.projectPath) : undefined;
			if (!projectPath) {
				const picked = await vscode.window.showQuickPick(
					ctx.snapshot.projects.map(p => ({
						label: p.name,
						description: p.targetFrameworks.join(', '),
						detail: p.filePath,
						filePath: p.filePath,
					})),
					{
						title: 'Add NuGet Package — Select Target Project',
						placeHolder: 'Choose a project (.csproj)',
					}
				);
				if (!picked) return { ok: false, cancelled: true };
				projectPath = picked.filePath;
			}

			let packageId = args?.packageId;
			if (!packageId) {
				packageId = await vscode.window.showInputBox({
					title: 'Add NuGet Package (添加 NuGet 包)',
					prompt: 'Enter NuGet package ID (e.g. Serilog, Humanizer, xunit.v3)',
					placeHolder: 'Package.Id',
					validateInput: val => validateNuGetPackageId(val),
				});
				if (!packageId) return { ok: false, cancelled: true };
			} else {
				const err = validateNuGetPackageId(packageId);
				if (err) return { ok: false, error: err };
			}

			const cliArgs = ['add', projectPath, 'package', packageId.trim()];
			if (args?.version && args.version.trim()) {
				cliArgs.push('--version', args.version.trim());
			}
			const res = await runDotnet(ctx.dotnetPath, cliArgs, dirname(projectPath));
			await runtime.notify(
				res.ok ? 'info' : 'error',
				res.ok ? `Added NuGet package '${packageId}' to project.` : `Failed to add NuGet package '${packageId}'.`
			);
			return { ...res, projectPath, packageId: packageId.trim() };
		})
	);

	// 21. Add Project Reference...
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.addProjectReference', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				sourceProject?: string;
				projectPath?: string;
				targetProject?: string;
				workspaceRoot?: string;
			} | undefined;
			const ctx = resolveContext(undefined, args?.workspaceRoot);
			if (!ctx.dotnetPath) return { ok: false, reason: 'dotnet-not-found' };
			if (ctx.snapshot.projects.length < 2) {
				await runtime.notify('warning', 'At least two projects are required to add a project reference.');
				return { ok: false, reason: 'insufficient-projects' };
			}

			const rawSource = args?.sourceProject ?? args?.projectPath;
			let sourceProject = rawSource ? resolve(rawSource) : undefined;
			if (!sourceProject) {
				const pickedSrc = await vscode.window.showQuickPick(
					ctx.snapshot.projects.map(p => ({ label: p.name, detail: p.filePath, filePath: p.filePath })),
					{
						title: 'Add Project Reference (1/2) — Source Project',
						placeHolder: 'Select the project that will reference another project',
					}
				);
				if (!pickedSrc) return { ok: false, cancelled: true };
				sourceProject = pickedSrc.filePath;
			}

			let targetProject = args?.targetProject ? resolve(args.targetProject) : undefined;
			if (!targetProject) {
				const candidates = ctx.snapshot.projects.filter(p => resolve(p.filePath) !== sourceProject);
				const pickedDst = await vscode.window.showQuickPick(
					candidates.map(p => ({ label: p.name, detail: p.filePath, filePath: p.filePath })),
					{
						title: 'Add Project Reference (2/2) — Referenced Project',
						placeHolder: 'Select the target library project to reference',
					}
				);
				if (!pickedDst) return { ok: false, cancelled: true };
				targetProject = pickedDst.filePath;
			}

			const cliArgs = ['add', sourceProject, 'reference', targetProject];
			const res = await runDotnet(ctx.dotnetPath, cliArgs, dirname(sourceProject));
			await runtime.notify(
				res.ok ? 'info' : 'error',
				res.ok ? 'Added project reference.' : 'Failed to add project reference.'
			);
			return { ...res, sourceProject, targetProject };
		})
	);

	// 22. Inspect Solution NuGet Packages
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.inspectPackages', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				workspaceRoot?: string;
				nonInteractive?: boolean;
			} | undefined;
			const ctx = resolveContext(undefined, args?.workspaceRoot);

			const packages: Array<{
				id: string;
				resolvedVersion: string | null;
				versionSource: string;
				projectName: string;
				projectFile: string;
				sourceFile: string;
			}> = [];

			for (const proj of ctx.snapshot.projects) {
				for (const pkg of proj.packageReferences) {
					packages.push({
						id: pkg.id,
						resolvedVersion: pkg.resolvedVersion,
						versionSource: pkg.versionSource,
						projectName: proj.name,
						projectFile: proj.filePath,
						sourceFile: (pkg.versionSource === 'cpm' || pkg.versionSource === 'global') && proj.directoryPackagesPropsPath
							? proj.directoryPackagesPropsPath
							: proj.filePath,
					});
				}
			}

			packages.sort((a, b) => a.id.localeCompare(b.id) || a.projectName.localeCompare(b.projectName));

			let openedFile: string | null = null;
			if (!args?.nonInteractive && packages.length > 0) {
				const root = ctx.snapshot.workspaceRoots[0] ?? '';
				const picked = await vscode.window.showQuickPick(
					packages.map(p => ({
						label: `${p.id} ${p.resolvedVersion ?? '(unversioned)'}`,
						description: `${p.projectName} [${p.versionSource}]`,
						detail: root ? relative(root, p.sourceFile) : p.sourceFile,
						sourceFile: p.sourceFile,
					})),
					{
						title: `Solution NuGet Packages (${packages.length})`,
						placeHolder: 'Select a package to open its declaring project or Directory.Packages.props',
						matchOnDescription: true,
					}
				);
				if (picked) {
					await runtime.openAndShowFile(picked.sourceFile);
					openedFile = picked.sourceFile;
				}
			}

			return {
				ok: true,
				count: packages.length,
				packages,
				openedFile,
			};
		})
	);
}
