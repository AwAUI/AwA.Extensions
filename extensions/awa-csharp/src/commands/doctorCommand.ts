// Diagnostics & Language Server management commands:
// - awacode.csharp.doctor (C# & .NET Doctor)
// - awacode.csharp.selectLanguageServer (Auto / Roslyn / csharp-ls / Custom)

import { resolve } from 'node:path';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import { buildDoctorReport, detectCSharpTooling, type CSharpDoctorReport } from '../server/serverDetector.ts';
import type { CSharpWorkspaceModel } from '../solution/workspaceModel.ts';

export function registerDoctorCommands(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel,
	onDoctorUpdated?: (report: CSharpDoctorReport) => void
): void {
	const { vscode, context } = runtime;

	// 23. C# & .NET Doctor
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.doctor', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				workspaceRoot?: string;
				nonInteractive?: boolean;
			} | undefined;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snapshot = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
				defaultConfiguration: settings.buildConfiguration,
				defaultTargetFramework: settings.targetFramework,
			});

			const tooling = detectCSharpTooling(settings);
			const report = buildDoctorReport(tooling, snapshot);
			onDoctorUpdated?.(report);
			for (const line of report.summaryLines) {
				runtime.log(line);
			}

			if (!args?.nonInteractive) {
				const quickItems = [
					{
						label: `Health: ${report.health.toUpperCase()}`,
						description: `${tooling.platform}/${tooling.arch}`,
						detail: `Active LSP: ${tooling.selectedBackend} (configured: ${tooling.configuredBackend})`,
					},
					{
						label: `.NET SDK: ${tooling.dotnet.available ? (tooling.dotnet.latestSdk ?? 'detected') : 'NOT FOUND'}`,
						description: `${tooling.dotnet.sdks.length} SDKs, ${tooling.dotnet.runtimes.length} runtimes`,
						detail: tooling.dotnet.path ?? 'Configure awacode.csharp.dotnetPath',
					},
					{
						label: `Roslyn LS: ${tooling.roslyn.available ? 'Detected' : 'Not detected'}`,
						description: tooling.roslyn.source,
						detail: tooling.roslyn.path ?? 'Microsoft.CodeAnalysis.LanguageServer',
					},
					{
						label: `csharp-ls: ${tooling.csharpLs.available ? 'Detected' : 'Not detected'}`,
						description: tooling.csharpLs.source,
						detail: tooling.csharpLs.path ?? 'Install via: dotnet tool install -g csharp-ls',
					},
					{
						label: `netcoredbg: ${tooling.netcoredbg.available ? (tooling.netcoredbg.version ? `Detected (${tooling.netcoredbg.version})` : 'Detected') : 'Not detected (optional)'}`,
						description: tooling.netcoredbg.source,
						detail: tooling.netcoredbg.path ?? 'Optional CoreCLR debugger adapter',
					},
					{
						label: `Workspace: ${report.workspace.projectCount} projects (${report.workspace.testProjectCount} tests)`,
						description: `CPM: ${report.workspace.cpmEnabled ? 'enabled' : 'off'} • ${report.workspace.configuration}`,
						detail: report.workspace.activeSolution ?? 'No active solution file',
					},
				];
				await vscode.window.showQuickPick(quickItems, {
					title: 'AwA C# & .NET Doctor (环境诊断报告)',
					placeHolder: 'Inspect detected .NET SDKs, language servers, debugger, and workspace health',
					matchOnDetail: true,
				});
			}

			return {
				ok: true,
				report,
			};
		})
	);

	// 24. Select C# Language Server Backend
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.selectLanguageServer', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				backend?: 'auto' | 'roslyn' | 'csharp-ls' | 'custom';
				customPath?: string;
			} | undefined;

			const settings = runtime.getSettings();
			const tooling = detectCSharpTooling(settings);
			let backend = args?.backend;
			let customPath = args?.customPath;

			if (!backend) {
				const picked = await vscode.window.showQuickPick(
					[
						{
							label: 'Auto (自动选择)',
							description: `Current effective: ${tooling.selectedBackend}`,
							detail: 'Prefer Microsoft Roslyn Language Server, fallback to csharp-ls',
							value: 'auto' as const,
						},
						{
							label: 'Roslyn Language Server',
							description: tooling.roslyn.available ? 'Available' : 'Not detected',
							detail: tooling.roslyn.path ?? 'Microsoft.CodeAnalysis.LanguageServer (--stdio)',
							value: 'roslyn' as const,
						},
						{
							label: 'csharp-ls',
							description: tooling.csharpLs.available ? 'Available' : 'Not detected',
							detail: tooling.csharpLs.path ?? 'dotnet tool install -g csharp-ls',
							value: 'csharp-ls' as const,
						},
						{
							label: 'Custom Language Server Path',
							description: settings.serverPath || 'Not configured',
							detail: 'Specify an absolute path to a custom C# LSP binary',
							value: 'custom' as const,
						},
					],
					{
						title: 'Select C# Language Server Backend (选择 C# 语言服务器)',
						placeHolder: `Current setting: ${settings.serverBackend}`,
					}
				);
				if (!picked) return { ok: false, cancelled: true };
				backend = picked.value;
			}

			if (backend === 'custom' && customPath === undefined) {
				customPath = await vscode.window.showInputBox({
					title: 'Custom C# Language Server Path',
					prompt: 'Enter absolute path to the C# LSP executable',
					value: settings.serverPath,
					validateInput: val => {
						const t = (val ?? '').trim();
						if (!t) return 'Executable path is required for custom backend.';
						if (t.includes('..')) return 'Path must not contain parent traversal segments (..).';
						return undefined;
					},
				});
				if (!customPath) return { ok: false, cancelled: true };
			}

			const persistBackend = await runtime.updateSetting('server.backend', backend, 'workspace');
			let persistPath = null;
			if (customPath !== undefined) {
				persistPath = await runtime.updateSetting('server.path', customPath.trim(), 'global');
			}

			await runtime.notify('info', `C# Language Server backend updated to '${backend}'.`);
			return {
				ok: true,
				backend,
				customPath: customPath?.trim() ?? settings.serverPath,
				persistBackend,
				persistPath,
			};
		})
	);
}
