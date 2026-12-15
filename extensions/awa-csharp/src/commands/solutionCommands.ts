// Solution & Project Explorer + Build/Debug Assets generator commands:
// - awacode.csharp.selectSolution
// - awacode.csharp.inspectSolution
// - awacode.csharp.selectConfiguration
// - awacode.csharp.generateAssets (.vscode/tasks.json & .vscode/launch.json)

import { existsSync, mkdirSync, writeFileSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import {
	STATE_ACTIVE_CONFIGURATION,
	STATE_ACTIVE_SOLUTION,
	STATE_ACTIVE_TFM,
	type CSharpWorkspaceModel,
	type WorkspaceModelSnapshot,
} from '../solution/workspaceModel.ts';

export function buildTasksJson(snapshot: WorkspaceModelSnapshot, workspaceRoot: string): Record<string, unknown> {
	const targetArg = snapshot.activeSolution
		? `\${workspaceFolder}/${relative(workspaceRoot, snapshot.activeSolution.filePath).replace(/\\/g, '/')}`
		: '${workspaceFolder}';

	return {
		version: '2.0.0',
		tasks: [
			{
				label: 'dotnet: build',
				type: 'process',
				command: 'dotnet',
				args: ['build', targetArg, '-c', snapshot.selectedConfiguration, '/property:GenerateFullPaths=true'],
				group: { kind: 'build', isDefault: true },
				problemMatcher: '$awa-msCompile',
			},
			{
				label: 'dotnet: test',
				type: 'process',
				command: 'dotnet',
				args: ['test', targetArg, '-c', snapshot.selectedConfiguration],
				group: { kind: 'test', isDefault: true },
				problemMatcher: '$awa-msCompile',
			},
			{
				label: 'dotnet: clean',
				type: 'process',
				command: 'dotnet',
				args: ['clean', targetArg],
				problemMatcher: '$awa-msCompile',
			},
			{
				label: 'dotnet: watch',
				type: 'process',
				command: 'dotnet',
				args: ['watch', 'build', targetArg],
				isBackground: true,
				problemMatcher: '$awa-msCompile',
			},
		],
	};
}

export function buildLaunchJson(snapshot: WorkspaceModelSnapshot, workspaceRoot: string): Record<string, unknown> {
	const executables = snapshot.projects.filter(p => p.isExecutable && !p.isTestProject);
	const configurations: Array<Record<string, unknown>> = [];

	for (const proj of executables) {
		const projDirRel = relative(workspaceRoot, dirname(proj.filePath)).replace(/\\/g, '/');
		const tfm = snapshot.selectedTargetFramework || proj.targetFrameworks[0] || 'net11.0';
		const prefix = projDirRel && projDirRel !== '.' ? `\${workspaceFolder}/${projDirRel}` : '${workspaceFolder}';
		configurations.push({
			name: `Launch ${proj.name} (netcoredbg)`,
			type: 'awa-coreclr',
			request: 'launch',
			preLaunchTask: 'dotnet: build',
			program: `${prefix}/bin/${snapshot.selectedConfiguration}/${tfm}/${proj.assemblyName}.dll`,
			args: [],
			cwd: prefix,
			stopAtEntry: false,
			console: 'internalConsole',
		});
	}

	if (configurations.length === 0) {
		configurations.push({
			name: '.NET Launch (netcoredbg)',
			type: 'awa-coreclr',
			request: 'launch',
			preLaunchTask: 'dotnet: build',
			program: '${workspaceFolder}/bin/Debug/net11.0/${workspaceFolderBasename}.dll',
			args: [],
			cwd: '${workspaceFolder}',
			stopAtEntry: false,
		});
	}

	configurations.push({
		name: '.NET Attach (netcoredbg)',
		type: 'awa-coreclr',
		request: 'attach',
		processId: '${command:pickProcess}',
	});

	return {
		version: '0.2.0',
		configurations,
	};
}

export function registerSolutionCommands(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel,
	onWorkspaceUpdated?: (snapshot: WorkspaceModelSnapshot) => void
): void {
	const { vscode, context } = runtime;

	function refreshSnapshot(explicitRoot?: string): WorkspaceModelSnapshot {
		const settings = runtime.getSettings();
		const roots = explicitRoot ? [resolve(explicitRoot)] : runtime.getWorkspaceRoots();
		const snap = workspaceModel.scan(roots, {
			workspaceState: context.workspaceState,
			defaultSolutionSetting: settings.defaultSolution,
			defaultConfiguration: settings.buildConfiguration,
			defaultTargetFramework: settings.targetFramework,
		});
		onWorkspaceUpdated?.(snap);
		return snap;
	}

	// 11. Select Active Solution...
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.selectSolution', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				solutionPath?: string;
				workspaceRoot?: string;
			} | undefined;
			const snap = refreshSnapshot(args?.workspaceRoot);

			if (snap.solutions.length === 0) {
				await runtime.notify('info', 'No .slnx or .sln files found in this workspace.');
				return { ok: false, reason: 'no-solutions', solutions: [] };
			}

			let chosenPath = args?.solutionPath ? resolve(args.solutionPath) : undefined;
			if (!chosenPath) {
				const picked = await vscode.window.showQuickPick(
					snap.solutions.map(s => ({
						label: s.name,
						description: `${s.format.toUpperCase()} • ${s.projects.length} projects`,
						detail: s.filePath,
						filePath: s.filePath,
					})),
					{
						title: 'Select Active Solution (选择活动解决方案)',
						placeHolder: 'Choose a .slnx or .sln file',
						matchOnDetail: true,
					}
				);
				if (!picked) return { ok: false, cancelled: true };
				chosenPath = picked.filePath;
			}

			await context.workspaceState.update(STATE_ACTIVE_SOLUTION, chosenPath);
			await runtime.updateSetting('defaultSolution', chosenPath, 'workspace');
			const updated = refreshSnapshot(args?.workspaceRoot);
			await runtime.notify('info', `Active C# solution set to ${updated.activeSolution?.name ?? chosenPath}.`);

			return {
				ok: true,
				activeSolution: updated.activeSolution?.filePath ?? chosenPath,
				projectCount: updated.projects.length,
			};
		})
	);

	// 12. Inspect Solution & Projects (C# 项目详细信息)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.inspectSolution', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				workspaceRoot?: string;
				nonInteractive?: boolean;
			} | undefined;
			const snap = refreshSnapshot(args?.workspaceRoot);

			const projectItems = snap.projects.map(proj => {
				const slnEntry = snap.activeSolution?.projects.find(p => resolve(p.fullPath) === resolve(proj.filePath));
				const folderTag = slnEntry?.folderPath ? `[${slnEntry.folderPath}] ` : '';
				const tfms = proj.targetFrameworks.join(', ') || 'unspecified';
				const pkgSummary = proj.packageReferences
					.map(p => `${p.id}${p.resolvedVersion ? `@${p.resolvedVersion}` : ''}`)
					.join(', ');
				const refSummary = proj.projectReferences.map(r => r.name).join(', ');
				const detailParts = [
					`SDK: ${proj.sdk ?? 'legacy'}`,
					`Output: ${proj.outputType}`,
					proj.isTestProject ? 'Test' : null,
					refSummary ? `Refs: ${refSummary}` : null,
					pkgSummary ? `Packages: ${pkgSummary}` : null,
				].filter(Boolean);

				return {
					label: `${folderTag}${proj.name}`,
					description: `${tfms} • ${proj.packageReferences.length} pkgs • ${proj.projectReferences.length} refs`,
					detail: detailParts.join(' | '),
					filePath: proj.filePath,
				};
			});

			let openedProject: string | null = null;
			if (!args?.nonInteractive && projectItems.length > 0) {
				const picked = await vscode.window.showQuickPick(projectItems, {
					title: `C# 项目详细信息 — ${snap.activeSolution?.name ?? 'Workspace'} (${snap.selectedConfiguration})`,
					placeHolder: 'Select a project to open its .csproj file',
					matchOnDescription: true,
					matchOnDetail: true,
				});
				if (picked) {
					await runtime.openAndShowFile(picked.filePath);
					openedProject = picked.filePath;
				}
			}

			return {
				ok: true,
				activeSolution: snap.activeSolution,
				solutionCount: snap.solutions.length,
				projects: snap.projects,
				dependencyGraph: snap.dependencyGraph,
				globalJson: snap.globalJson,
				openedProject,
			};
		})
	);

	// 13. Select Build Configuration / Target Framework
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.selectConfiguration', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				configuration?: 'Debug' | 'Release';
				targetFramework?: string;
				workspaceRoot?: string;
				nonInteractive?: boolean;
			} | undefined;
			const snap = refreshSnapshot(args?.workspaceRoot);

			let config: 'Debug' | 'Release' | undefined = args?.configuration;
			if (!config && !args?.nonInteractive) {
				const pickedCfg = await vscode.window.showQuickPick(
					[
						{ label: 'Debug', description: 'Development build with debug symbols', value: 'Debug' as const },
						{ label: 'Release', description: 'Optimized production build', value: 'Release' as const },
					],
					{
						title: 'Select .NET Build Configuration (选择构建配置)',
						placeHolder: `Current: ${snap.selectedConfiguration}`,
					}
				);
				if (!pickedCfg) return { ok: false, cancelled: true };
				config = pickedCfg.value;
			}
			config = config ?? snap.selectedConfiguration;

			const allTfms = [...new Set(snap.projects.flatMap(p => p.targetFrameworks))].sort();
			let tfm = args?.targetFramework;
			if (tfm === undefined && !args?.nonInteractive && allTfms.length > 0) {
				const pickedTfm = await vscode.window.showQuickPick(
					[
						{ label: '(All Target Frameworks)', description: 'Do not pass -f filter', value: '' },
						...allTfms.map(t => ({ label: t, description: 'Filter dotnet build/test to this TFM', value: t })),
					],
					{
						title: 'Select Target Framework (选择目标框架)',
						placeHolder: snap.selectedTargetFramework || 'All target frameworks',
					}
				);
				if (pickedTfm) {
					tfm = pickedTfm.value;
				}
			}

			await context.workspaceState.update(STATE_ACTIVE_CONFIGURATION, config);
			await runtime.updateSetting('buildConfiguration', config, 'workspace');
			if (tfm !== undefined) {
				await context.workspaceState.update(STATE_ACTIVE_TFM, tfm);
				await runtime.updateSetting('targetFramework', tfm, 'workspace');
			}

			const updated = refreshSnapshot(args?.workspaceRoot);
			return {
				ok: true,
				configuration: updated.selectedConfiguration,
				targetFramework: updated.selectedTargetFramework,
			};
		})
	);

	// 14. Generate Build & Debug Assets (.vscode/tasks.json & launch.json)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.generateAssets', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				workspaceRoot?: string;
				overwrite?: boolean;
				nonInteractive?: boolean;
			} | undefined;
			const snap = refreshSnapshot(args?.workspaceRoot);
			const workspaceRoot = args?.workspaceRoot ? resolve(args.workspaceRoot) : snap.workspaceRoots[0];
			if (!workspaceRoot) {
				await runtime.notify('warning', 'Open a workspace folder before generating .vscode assets.');
				return { ok: false, reason: 'no-workspace' };
			}

			const vscodeDir = join(workspaceRoot, '.vscode');
			const tasksPath = join(vscodeDir, 'tasks.json');
			const launchPath = join(vscodeDir, 'launch.json');

			let allowOverwrite = Boolean(args?.overwrite);
			if (!allowOverwrite && (existsSync(tasksPath) || existsSync(launchPath)) && !args?.nonInteractive) {
				const choice = await vscode.window.showQuickPick(
					[
						{ label: 'Skip existing files', description: 'Only generate missing files', overwrite: false },
						{ label: 'Overwrite existing tasks.json / launch.json', description: 'Replace with fresh .NET assets', overwrite: true },
					],
					{
						title: '.vscode build/debug assets already exist',
						placeHolder: 'Choose whether to overwrite existing files',
					}
				);
				if (!choice) return { ok: false, cancelled: true };
				allowOverwrite = choice.overwrite;
			}

			mkdirSync(vscodeDir, { recursive: true });
			const written: string[] = [];
			const skipped: string[] = [];

			const tasksObj = buildTasksJson(snap, workspaceRoot);
			const launchObj = buildLaunchJson(snap, workspaceRoot);

			if (!existsSync(tasksPath) || allowOverwrite) {
				writeFileSync(tasksPath, JSON.stringify(tasksObj, null, 2) + '\n', 'utf8');
				written.push(tasksPath);
			} else {
				skipped.push(tasksPath);
			}

			if (!existsSync(launchPath) || allowOverwrite) {
				writeFileSync(launchPath, JSON.stringify(launchObj, null, 2) + '\n', 'utf8');
				written.push(launchPath);
			} else {
				skipped.push(launchPath);
			}

			runtime.log(`Generate Assets: written=${written.length}, skipped=${skipped.length}`);
			await runtime.notify('info', `Generated .NET assets: ${written.length} written, ${skipped.length} skipped.`);

			return {
				ok: true,
				written,
				skipped,
				tasksPath,
				launchPath,
				tasks: tasksObj,
				launch: launchObj,
			};
		})
	);
}
