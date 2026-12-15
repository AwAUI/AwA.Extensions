// Zero-Config F5 .NET Debug (awa-coreclr / netcoredbg), Startup Project, Launch Profile,
// Hot Reload (`dotnet watch run --non-interactive`), and Open-Source Tooling Manager.

import { spawn, type ChildProcess } from 'node:child_process';
import { dirname, join, resolve } from 'node:path';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type {
	DebugConfiguration,
	DebugConfigurationProvider,
	WorkspaceFolder,
} from '../host/vscodeTypes.ts';
import { detectCSharpTooling } from '../server/serverDetector.ts';
import {
	getSavedLaunchProfile,
	loadProjectLaunchSettings,
	saveLaunchProfile,
	splitCommandLineArgs,
	type LaunchProfileInfo,
} from '../solution/launchSettingsParser.ts';
import type { ParsedProject } from '../solution/solutionParser.ts';
import type { CSharpWorkspaceModel } from '../solution/workspaceModel.ts';
import { STATE_STARTUP_PROJECT } from '../views/solutionExplorerProvider.ts';

export interface ResolvedDotnetDebugConfig extends DebugConfiguration {
	type: 'awa-coreclr';
	name: string;
	request: 'launch' | 'attach';
	program?: string;
	args?: string[];
	cwd?: string;
	env?: Record<string, string>;
	preLaunchTask?: string;
	stopAtEntry?: boolean;
	console?: string;
	netcoredbgPath?: string;
	projectPath?: string;
	launchProfile?: string;
}

export class DotnetDebugManager implements DebugConfigurationProvider {
	private readonly runtime: HostRuntime;
	private readonly workspaceModel: CSharpWorkspaceModel;
	private activeHotReloadProc: ChildProcess | null = null;

	constructor(runtime: HostRuntime, workspaceModel: CSharpWorkspaceModel) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
	}

	public resolveStartupProject(explicitProjectPath?: string): ParsedProject | null {
		const settings = this.runtime.getSettings();
		const snap = this.workspaceModel.getSnapshot() ?? this.workspaceModel.scan(this.runtime.getWorkspaceRoots(), {
			workspaceState: this.runtime.context.workspaceState,
			defaultSolutionSetting: settings.defaultSolution,
			defaultConfiguration: settings.buildConfiguration,
			defaultTargetFramework: settings.targetFramework,
		});

		const preferred = explicitProjectPath
			|| this.runtime.context.workspaceState?.get<string>(STATE_STARTUP_PROJECT)
			|| settings.startupProject;

		if (preferred) {
			const resolved = resolve(preferred);
			const exact = snap.projects.find(p => resolve(p.filePath) === resolved);
			if (exact) return exact;
		}

		return snap.projects.find(p => p.isExecutable && !p.isTestProject) ?? snap.projects[0] ?? null;
	}

	public resolveActiveLaunchProfile(project: ParsedProject, explicitProfileName?: string): LaunchProfileInfo | null {
		const ls = loadProjectLaunchSettings(project.filePath);
		if (!ls.exists || ls.profiles.length === 0) return null;
		const wanted = explicitProfileName
			?? getSavedLaunchProfile(this.runtime.context.workspaceState, project.filePath)
			?? ls.defaultProfileName;
		return ls.profiles.find(p => p.name === wanted) ?? ls.profiles[0] ?? null;
	}

	public buildLaunchConfigurationForProject(
		project: ParsedProject,
		options?: {
			configuration?: 'Debug' | 'Release';
			targetFramework?: string;
			profileName?: string;
		}
	): ResolvedDotnetDebugConfig {
		const settings = this.runtime.getSettings();
		const tooling = detectCSharpTooling(settings);
		const cfg = options?.configuration ?? settings.buildConfiguration;
		const tfm = options?.targetFramework || settings.targetFramework || project.targetFrameworks[0] || 'net11.0';
		const projDir = dirname(resolve(project.filePath));
		const program = join(projDir, 'bin', cfg, tfm, `${project.assemblyName}.dll`);

		const profile = this.resolveActiveLaunchProfile(project, options?.profileName);
		const env: Record<string, string> = {};
		if (profile) {
			for (const [k, v] of Object.entries(profile.environmentVariables)) {
				env[k] = v;
			}
			if (profile.applicationUrl && !env.ASPNETCORE_URLS) {
				env.ASPNETCORE_URLS = profile.applicationUrl;
			}
		}

		const args = profile ? splitCommandLineArgs(profile.commandLineArgs) : [];
		const cwd = profile?.workingDirectory ? resolve(projDir, profile.workingDirectory) : projDir;

		const resolved: ResolvedDotnetDebugConfig = {
			name: profile ? `Launch ${project.name} (${profile.name})` : `Launch ${project.name} (netcoredbg)`,
			type: 'awa-coreclr',
			request: 'launch',
			preLaunchTask: 'dotnet: build',
			program,
			args,
			cwd,
			env,
			stopAtEntry: false,
			console: 'internalConsole',
			projectPath: project.filePath,
		};
		if (profile) resolved.launchProfile = profile.name;
		if (tooling.netcoredbg.path) resolved.netcoredbgPath = tooling.netcoredbg.path;

		return resolved;
	}

	public buildTestDebugConfiguration(projectPath: string, filterFqn: string): ResolvedDotnetDebugConfig {
		const settings = this.runtime.getSettings();
		const tooling = detectCSharpTooling(settings);
		const resolvedProj = projectPath ? resolve(projectPath) : '';
		const cfg: ResolvedDotnetDebugConfig = {
			name: `Debug Test: ${filterFqn.split('.').pop() ?? filterFqn}`,
			type: 'awa-coreclr',
			request: 'launch',
			program: tooling.dotnet.path ?? 'dotnet',
			args: ['test', ...(resolvedProj ? [resolvedProj] : []), '--filter', `FullyQualifiedName~${filterFqn}`],
			cwd: resolvedProj ? dirname(resolvedProj) : (this.runtime.getWorkspaceRoots()[0] ?? process.cwd()),
			env: { VSTEST_HOST_DEBUG: '1' },
			stopAtEntry: false,
			projectPath: resolvedProj || undefined,
		};
		if (tooling.netcoredbg.path) cfg.netcoredbgPath = tooling.netcoredbg.path;
		return cfg;
	}

	public provideDebugConfigurations(_folder: WorkspaceFolder | undefined): DebugConfiguration[] {
		const startup = this.resolveStartupProject();
		const configs: DebugConfiguration[] = [];
		if (startup) {
			configs.push(this.buildLaunchConfigurationForProject(startup));
		}
		configs.push({
			name: '.NET Attach (netcoredbg)',
			type: 'awa-coreclr',
			request: 'attach',
			processId: '${command:pickProcess}',
		});
		return configs;
	}

	public async resolveDebugConfiguration(
		_folder: WorkspaceFolder | undefined,
		debugConfiguration: DebugConfiguration
	): Promise<DebugConfiguration | undefined> {
		if (debugConfiguration.request === 'attach') {
			const tooling = detectCSharpTooling(this.runtime.getSettings());
			return {
				...debugConfiguration,
				type: 'awa-coreclr',
				...(tooling.netcoredbg.path && !debugConfiguration.netcoredbgPath
					? { netcoredbgPath: tooling.netcoredbg.path }
					: {}),
			};
		}

		const explicitProj = typeof debugConfiguration.projectPath === 'string'
			? debugConfiguration.projectPath
			: undefined;
		let project = this.resolveStartupProject(explicitProj);

		if (!project) {
			const snap = this.workspaceModel.getSnapshot() ?? this.workspaceModel.scan(this.runtime.getWorkspaceRoots());
			const executables = snap.projects.filter(p => p.isExecutable && !p.isTestProject);
			if (executables.length > 1) {
				const picked = await this.runtime.vscode.window.showQuickPick(
					executables.map(p => ({ label: p.name, detail: p.filePath, project: p })),
					{ title: 'Select Startup Project for Debugging', placeHolder: 'Choose executable .csproj' }
				);
				project = picked?.project ?? null;
			}
		}

		if (!project) {
			return debugConfiguration;
		}

		const generated = this.buildLaunchConfigurationForProject(project, {
			profileName: typeof debugConfiguration.launchProfile === 'string' ? debugConfiguration.launchProfile : undefined,
		});

		const mergedEnv = {
			...(generated.env ?? {}),
			...(debugConfiguration.env && typeof debugConfiguration.env === 'object'
				? (debugConfiguration.env as Record<string, string>)
				: {}),
		};

		return {
			...generated,
			...debugConfiguration,
			type: 'awa-coreclr',
			request: 'launch',
			program: typeof debugConfiguration.program === 'string' && debugConfiguration.program.trim()
				? debugConfiguration.program
				: generated.program,
			args: Array.isArray(debugConfiguration.args) && debugConfiguration.args.length > 0
				? debugConfiguration.args
				: generated.args,
			cwd: typeof debugConfiguration.cwd === 'string' && debugConfiguration.cwd.trim()
				? debugConfiguration.cwd
				: generated.cwd,
			preLaunchTask: typeof debugConfiguration.preLaunchTask === 'string'
				? debugConfiguration.preLaunchTask
				: generated.preLaunchTask,
			env: mergedEnv,
			netcoredbgPath: typeof debugConfiguration.netcoredbgPath === 'string'
				? debugConfiguration.netcoredbgPath
				: generated.netcoredbgPath,
		};
	}

	public buildHotReloadCommand(project: ParsedProject, profileName?: string): {
		command: string;
		args: string[];
		cwd: string;
		launchProfile: string | null;
	} {
		const settings = this.runtime.getSettings();
		const tooling = detectCSharpTooling(settings);
		const activeProfile = this.resolveActiveLaunchProfile(project, profileName);
		const args = ['watch', 'run', '--non-interactive', '--project', project.filePath];
		if (activeProfile && activeProfile.commandName === 'Project') {
			args.push('--launch-profile', activeProfile.name);
		}
		if (settings.buildConfiguration !== 'Debug') {
			args.push('-c', settings.buildConfiguration);
		}
		return {
			command: tooling.dotnet.path ?? 'dotnet',
			args,
			cwd: dirname(resolve(project.filePath)),
			launchProfile: activeProfile?.name ?? null,
		};
	}

	public startHotReloadProcess(cmd: { command: string; args: string[]; cwd: string }): { started: boolean; pid?: number } {
		this.stopHotReload();
		const child = spawn(cmd.command, cmd.args, {
			cwd: cmd.cwd,
			stdio: ['ignore', 'pipe', 'pipe'],
		});
		this.activeHotReloadProc = child;
		child.stdout?.on('data', chunk => this.runtime.log(`[HotReload] ${String(chunk).trimEnd()}`));
		child.stderr?.on('data', chunk => this.runtime.log(`[HotReload:err] ${String(chunk).trimEnd()}`));
		child.on('exit', () => {
			if (this.activeHotReloadProc === child) this.activeHotReloadProc = null;
		});
		return { started: true, pid: child.pid };
	}

	public stopHotReload(): void {
		if (this.activeHotReloadProc) {
			try {
				this.activeHotReloadProc.kill('SIGTERM');
			} catch {
				// Ignore.
			}
			this.activeHotReloadProc = null;
		}
	}

	public dispose(): void {
		this.stopHotReload();
	}
}

export function registerDebugAndToolingCommands(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel,
	onMutated?: () => void
): { manager: DotnetDebugManager; registered: boolean } {
	const manager = new DotnetDebugManager(runtime, workspaceModel);
	const reg = runtime.safeRegisterDebugConfigurationProvider('awa-coreclr', manager);
	const { vscode, context } = runtime;

	context.subscriptions.push({ dispose: () => manager.dispose() });

	// 1. Set Startup Project
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.setStartupProject', async (rawArg?: unknown) => {
			const argObj = (rawArg && typeof rawArg === 'object' ? rawArg : undefined) as {
				projectPath?: string;
				filePath?: string;
				workspaceRoot?: string;
			} | undefined;

			const snap = workspaceModel.scan(
				argObj?.workspaceRoot ? [resolve(argObj.workspaceRoot)] : runtime.getWorkspaceRoots(),
				{ workspaceState: context.workspaceState }
			);

			let chosenPath = typeof rawArg === 'string'
				? resolve(rawArg)
				: (argObj?.projectPath ? resolve(argObj.projectPath) : undefined);

			if (!chosenPath) {
				const candidates = snap.projects.filter(p => p.isExecutable && !p.isTestProject);
				const list = candidates.length > 0 ? candidates : snap.projects;
				if (list.length === 0) {
					await runtime.notify('warning', 'No .NET projects found in workspace.');
					return { ok: false, reason: 'no-projects' };
				}
				const picked = await vscode.window.showQuickPick(
					list.map(p => ({
						label: p.name,
						description: `${p.outputType} • ${p.targetFrameworks.join(', ')}`,
						detail: p.filePath,
						filePath: p.filePath,
					})),
					{ title: 'Set Startup Project (设为启动项目)', placeHolder: 'Select startup .csproj' }
				);
				if (!picked) return { ok: false, cancelled: true };
				chosenPath = picked.filePath;
			}

			await context.workspaceState.update(STATE_STARTUP_PROJECT, chosenPath);
			await runtime.updateSetting('startupProject', chosenPath, 'workspace');
			onMutated?.();
			await runtime.notify('info', `Startup project set to ${chosenPath}.`);
			return { ok: true, startupProject: chosenPath };
		})
	);

	// 2. Select Launch Profile (from Properties/launchSettings.json)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.selectLaunchProfile', async (rawArg?: unknown) => {
			const arg = (rawArg && typeof rawArg === 'object' ? rawArg : undefined) as {
				projectPath?: string;
				profileName?: string;
				workspaceRoot?: string;
			} | undefined;

			if (arg?.workspaceRoot) {
				workspaceModel.scan([resolve(arg.workspaceRoot)], { workspaceState: context.workspaceState });
			}
			const project = manager.resolveStartupProject(arg?.projectPath);
			if (!project) {
				await runtime.notify('warning', 'No startup project found.');
				return { ok: false, reason: 'no-project' };
			}

			const ls = loadProjectLaunchSettings(project.filePath);
			if (!ls.exists || ls.profiles.length === 0) {
				await runtime.notify('info', `No Properties/launchSettings.json profiles found for ${project.name}.`);
				return { ok: false, reason: 'no-launch-profiles', projectPath: project.filePath };
			}

			let chosenName = arg?.profileName;
			if (!chosenName) {
				const picked = await vscode.window.showQuickPick(
					ls.profiles.map(p => ({
						label: p.name,
						description: `${p.commandName}${p.applicationUrl ? ` • ${p.applicationUrl}` : ''}`,
						detail: p.commandLineArgs ? `Args: ${p.commandLineArgs}` : ls.filePath,
						profile: p,
					})),
					{ title: `Select Launch Profile — ${project.name}`, placeHolder: 'Choose profile from launchSettings.json' }
				);
				if (!picked) return { ok: false, cancelled: true };
				chosenName = picked.profile.name;
			}

			const matched = ls.profiles.find(p => p.name === chosenName);
			if (!matched) {
				return { ok: false, reason: 'profile-not-found', profileName: chosenName };
			}

			await saveLaunchProfile(context.workspaceState, project.filePath, matched.name);
			onMutated?.();
			await runtime.notify('info', `Launch profile for ${project.name} set to '${matched.name}'.`);
			return { ok: true, projectPath: project.filePath, profile: matched };
		})
	);

	// 3. .NET Hot Reload (`dotnet watch run --non-interactive`)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.hotReload', async (rawArg?: unknown) => {
			const arg = (rawArg && typeof rawArg === 'object' ? rawArg : undefined) as {
				projectPath?: string;
				profileName?: string;
				launch?: boolean;
				stop?: boolean;
				workspaceRoot?: string;
			} | undefined;

			if (arg?.stop) {
				manager.stopHotReload();
				return { ok: true, stopped: true };
			}

			if (arg?.workspaceRoot) {
				workspaceModel.scan([resolve(arg.workspaceRoot)], { workspaceState: context.workspaceState });
			}
			const project = manager.resolveStartupProject(arg?.projectPath);
			if (!project) {
				await runtime.notify('warning', 'No executable .NET project found for Hot Reload.');
				return { ok: false, reason: 'no-project' };
			}

			const cmd = manager.buildHotReloadCommand(project, arg?.profileName);
			if (arg?.launch === true) {
				const proc = manager.startHotReloadProcess(cmd);
				await runtime.notify('info', `Started .NET Hot Reload for ${project.name} (PID ${proc.pid ?? 'unknown'}).`);
				return { ok: true, projectPath: project.filePath, ...cmd, ...proc };
			}

			runtime.log(`Hot Reload command ready: ${cmd.command} ${cmd.args.join(' ')}`);
			return { ok: true, projectPath: project.filePath, launched: false, ...cmd };
		})
	);

	// 4. Manage Open-Source C# Tooling (never modifies global state without explicit user confirmation)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.manageTools', async (rawArg?: unknown) => {
			const arg = (rawArg && typeof rawArg === 'object' ? rawArg : undefined) as { nonInteractive?: boolean } | undefined;
			const settings = runtime.getSettings();
			const tooling = detectCSharpTooling(settings);

			const guide = [
				{
					id: 'dotnet',
					name: '.NET SDK (dotnet CLI)',
					available: tooling.dotnet.available,
					path: tooling.dotnet.path,
					settingKey: 'dotnetPath',
					installHint: 'https://dot.net/download (MIT / open-source .NET SDK)',
				},
				{
					id: 'roslyn',
					name: 'Microsoft Roslyn Language Server (MIT)',
					available: tooling.roslyn.available,
					path: tooling.roslyn.path,
					settingKey: 'server.path',
					installHint: 'Configure absolute path to Microsoft.CodeAnalysis.LanguageServer (--stdio)',
				},
				{
					id: 'csharp-ls',
					name: 'csharp-ls (MIT Open-Source LSP)',
					available: tooling.csharpLs.available,
					path: tooling.csharpLs.path,
					settingKey: 'server.path',
					installHint: 'dotnet tool install -g csharp-ls',
				},
				{
					id: 'netcoredbg',
					name: 'Samsung netcoredbg (MIT Open-Source Debugger)',
					available: tooling.netcoredbg.available,
					path: tooling.netcoredbg.path,
					settingKey: 'netcoredbgPath',
					installHint: 'https://github.com/Samsung/netcoredbg/releases (or brew/package manager)',
				},
			];

			let configuredTool: string | null = null;
			if (!arg?.nonInteractive) {
				const picked = await vscode.window.showQuickPick(
					guide.map(t => ({
						label: `${t.available ? '✓' : '○'} ${t.name}`,
						description: t.available ? 'Detected' : 'Not installed',
						detail: t.path ?? `Install: ${t.installHint}`,
						tool: t,
					})),
					{
						title: 'Manage Open-Source C# & .NET Tooling (管理 C# 工具链)',
						placeHolder: 'Select a tool to configure its local executable path',
						matchOnDetail: true,
					}
				);
				if (picked) {
					const inputPath = await vscode.window.showInputBox({
						title: `Configure ${picked.tool.name}`,
						prompt: `Enter absolute path (or leave cancelled). Open-source install: ${picked.tool.installHint}`,
						value: picked.tool.path ?? '',
					});
					if (inputPath && inputPath.trim()) {
						await runtime.updateSetting(picked.tool.settingKey, inputPath.trim(), 'global');
						configuredTool = picked.tool.id;
					}
				}
			}

			return {
				ok: true,
				tools: guide,
				configuredTool,
			};
		})
	);

	return { manager, registered: reg.registered };
}
