'use strict';
// Built deterministically by AwA.Extensions tools/build-extensions.mjs
// Extension: awacode.csharp@0.3.0

const __awaModules = Object.create(null);
const __awaCache = Object.create(null);
function __awaDefault(mod) { return mod && mod.__esModule && "default" in mod ? mod.default : mod; }
function __awaExportStar(from, to) {
  if (!from || typeof from !== "object") return;
  for (const k of Object.keys(from)) {
    if (k !== "default" && !Object.prototype.hasOwnProperty.call(to, k)) {
      Object.defineProperty(to, k, { enumerable: true, get: () => from[k] });
    }
  }
}
function __awaRequire(id) {
  if (Object.prototype.hasOwnProperty.call(__awaModules, id)) {
    if (Object.prototype.hasOwnProperty.call(__awaCache, id)) return __awaCache[id].exports;
    const mod = { exports: {} };
    Object.defineProperty(mod.exports, "__esModule", { value: true });
    __awaCache[id] = mod;
    __awaModules[id](mod, mod.exports, __awaRequire);
    return mod.exports;
  }
  return require(id);
}

__awaModules["src/commands/doctorCommand.ts"] = function(module, exports, require) {
// Diagnostics & Language Server management commands:
// - awacode.csharp.doctor (C# & .NET Doctor)
// - awacode.csharp.selectLanguageServer (Auto / Roslyn / csharp-ls / Custom)

const { resolve } = __awaRequire("node:path");
                                                         
const { buildDoctorReport, detectCSharpTooling } = __awaRequire("src/server/serverDetector.ts");
                                                                          

function registerDoctorCommands(
	runtime             ,
	workspaceModel                      ,
	onDoctorUpdated                                       
)       {
	const { vscode, context } = runtime;

	// 23. C# & .NET Doctor
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.doctor', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                       
				                         
			             ;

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
		vscode.commands.registerCommand('awacode.csharp.selectLanguageServer', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                                                     
				                    
			             ;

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
							value: 'auto'         ,
						},
						{
							label: 'Roslyn Language Server',
							description: tooling.roslyn.available ? 'Available' : 'Not detected',
							detail: tooling.roslyn.path ?? 'Microsoft.CodeAnalysis.LanguageServer (--stdio)',
							value: 'roslyn'         ,
						},
						{
							label: 'csharp-ls',
							description: tooling.csharpLs.available ? 'Available' : 'Not detected',
							detail: tooling.csharpLs.path ?? 'dotnet tool install -g csharp-ls',
							value: 'csharp-ls'         ,
						},
						{
							label: 'Custom Language Server Path',
							description: settings.serverPath || 'Not configured',
							detail: 'Specify an absolute path to a custom C# LSP binary',
							value: 'custom'         ,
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

Object.defineProperty(exports, "registerDoctorCommands", { enumerable: true, get: () => registerDoctorCommands });

};

__awaModules["src/commands/dotnetCliCommands.ts"] = function(module, exports, require) {
// Real .NET CLI & NuGet commands + MSBuild & dotnet test output parsers:
// - awacode.csharp.dotnetBuild
// - awacode.csharp.dotnetTest
// - awacode.csharp.dotnetRestore
// - awacode.csharp.dotnetClean
// - awacode.csharp.dotnetFormat
// - awacode.csharp.addPackage
// - awacode.csharp.addProjectReference
// - awacode.csharp.inspectPackages

const { execFile } = __awaRequire("node:child_process");
const { dirname, relative, resolve } = __awaRequire("node:path");
const { promisify } = __awaRequire("node:util");
                                                         
const { detectCSharpTooling } = __awaRequire("src/server/serverDetector.ts");
                                                                                                  

const execFileAsync = promisify(execFile);

                                    
	             
	             
	               
	                                       
	             
	                
	                       
 

                                      
	                   
	                     
	                                 
 

                                         
	               
	               
	                
	              
 

function parseMsBuildOutput(output        )                      {
	const diagnostics                      = [];
	const seen = new Set        ();
	const lineRe = /^\s*([^\s(][^(]*?)\((\d+),(\d+)(?:,\d+,\d+)?\):\s+(error|warning|info)\s+([A-Za-z]+\d+)\s*:\s*(.+?)(?:\s*\[(.+)\])?$/;

	for (const rawLine of output.split(/\r?\n/)) {
		const m = rawLine.match(lineRe);
		if (!m) continue;
		const diag                    = {
			file: m[1].trim(),
			line: Number(m[2]),
			column: Number(m[3]),
			severity: m[4].toLowerCase()                                 ,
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

function parseDotnetTestOutput(output        )                         {
	let passed = 0;
	let failed = 0;
	let skipped = 0;
	let total = 0;

	// Standard VSTest summary line: "Passed!  - Failed:     0, Passed:    12, Skipped:     1, Total:    13"
	const vstestRe = /Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)/gi;
	let m                        ;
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

function validateNuGetPackageId(input        )                     {
	const trimmed = (input ?? '').trim();
	if (!trimmed) return 'Package ID cannot be empty / 请输入 NuGet 包 ID。';
	if (!/^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/.test(trimmed) || trimmed.includes('..')) {
		return 'Invalid NuGet package ID format (e.g. Newtonsoft.Json or Serilog.AspNetCore).';
	}
	return undefined;
}

                        
	            
	                 
	                
	               
	            
	               
	               
	                       
 

async function runDotnet(
	dotnetPath        ,
	args          ,
	cwd        ,
	timeoutMs = 120_000
)                        {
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
		const e = err                                                                                  ;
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

function registerDotnetCliCommands(
	runtime             ,
	workspaceModel                      ,
	onDiagnosticsUpdated                                                     
)       {
	const { vscode, context } = runtime;

	function resolveContext(explicitTarget         , workspaceRoot         )   
		                          
		                                 
		                          
		            
	  {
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
		vscode.commands.registerCommand('awacode.csharp.dotnetBuild', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                
				                                    
				                   
				                       
			             ;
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
		vscode.commands.registerCommand('awacode.csharp.dotnetTest', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                
				                                    
				                   
				                
				                       
			             ;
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
		vscode.commands.registerCommand('awacode.csharp.dotnetRestore', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                
				                       
			             ;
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
		vscode.commands.registerCommand('awacode.csharp.dotnetClean', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                
				                                    
				                       
			             ;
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
		vscode.commands.registerCommand('awacode.csharp.dotnetFormat', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                
				                          
				                       
			             ;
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
		vscode.commands.registerCommand('awacode.csharp.addPackage', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                   
				                 
				                     
				                       
			             ;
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
		vscode.commands.registerCommand('awacode.csharp.addProjectReference', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                       
				                     
				                       
				                       
			             ;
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
		vscode.commands.registerCommand('awacode.csharp.inspectPackages', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                       
				                         
			             ;
			const ctx = resolveContext(undefined, args?.workspaceRoot);

			const packages         
				           
				                               
				                      
				                    
				                    
				                   
			   = [];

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

			let openedFile                = null;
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

Object.defineProperty(exports, "parseMsBuildOutput", { enumerable: true, get: () => parseMsBuildOutput });
Object.defineProperty(exports, "parseDotnetTestOutput", { enumerable: true, get: () => parseDotnetTestOutput });
Object.defineProperty(exports, "validateNuGetPackageId", { enumerable: true, get: () => validateNuGetPackageId });
Object.defineProperty(exports, "registerDotnetCliCommands", { enumerable: true, get: () => registerDotnetCliCommands });

};

__awaModules["src/commands/nugetCommands.ts"] = function(module, exports, require) {
// Real NuGet v3 Search & Install, Outdated Package Scanner, and CPM-Aware Package Removal commands:
// - awacode.csharp.nuget.searchAndInstall
// - awacode.csharp.nuget.checkOutdated
// - awacode.csharp.nuget.removePackage

const { execFile } = __awaRequire("node:child_process");
const { existsSync, readFileSync, writeFileSync } = __awaRequire("node:fs");
const { dirname, resolve } = __awaRequire("node:path");
const { promisify } = __awaRequire("node:util");
                                                         
                                                            
const { compareNuGetVersions, discoverNuGetConfigSources, fetchNuGetPackageVersions, formatDownloadCount, removeCpmPackageVersion, removeCsprojPackageReference, searchNuGetPackages, upsertCpmPackageVersion, upsertCsprojPackageReference } = __awaRequire("src/nuget/nugetClient.ts");
const { detectCSharpTooling } = __awaRequire("src/server/serverDetector.ts");
                                                                   
                                                                          

const execFileAsync = promisify(execFile);

                                                
	                            
 

                                       
	           
	                         
	                      
	                       
	                       
	                            
	                    
 

function isCpmEnabledForProject(project               , snap                                          )                {
	if (!project.directoryPackagesPropsPath) return null;
	const found = snap.directoryPackagesProps.find(
		d => resolve(d.filePath) === resolve(project.directoryPackagesPropsPath )
	);
	return found?.managePackageVersionsCentrally ? found.filePath : null;
}

async function installPackageWithCpmAwareness(options   
	                       
	                  
	                
	                            
	                          
	                       
 )           
	            
	                                              
	                            
	                    
	                  
	                
	               
   {
	const { project, packageId, version, cpmPropsPath, dotnetPath } = options;

	if (cpmPropsPath && existsSync(cpmPropsPath)) {
		const rawProps = readFileSync(cpmPropsPath, 'utf8');
		const updatedProps = upsertCpmPackageVersion(rawProps, packageId, version);
		if (updatedProps.changed) {
			writeFileSync(cpmPropsPath, updatedProps.xml, 'utf8');
		}
		const rawProj = readFileSync(project.filePath, 'utf8');
		const updatedProj = upsertCsprojPackageReference(rawProj, packageId, null);
		if (updatedProj.changed) {
			writeFileSync(project.filePath, updatedProj.xml, 'utf8');
		}
		return {
			ok: true,
			mode: 'cpm-xml',
			cpmPropsPath,
			projectPath: project.filePath,
			packageId,
			version,
		};
	}

	if (options.useDotnetCli !== false && dotnetPath) {
		try {
			await execFileAsync(
				dotnetPath,
				['add', project.filePath, 'package', packageId, '--version', version, '--no-restore'],
				{ cwd: dirname(project.filePath), timeout: 60_000 }
			);
			return {
				ok: true,
				mode: 'dotnet-cli',
				cpmPropsPath: null,
				projectPath: project.filePath,
				packageId,
				version,
			};
		} catch {
			// Fallback cleanly to deterministic XML update below
		}
	}

	const rawProj = readFileSync(project.filePath, 'utf8');
	const updatedProj = upsertCsprojPackageReference(rawProj, packageId, version);
	if (updatedProj.changed) {
		writeFileSync(project.filePath, updatedProj.xml, 'utf8');
	}
	return {
		ok: true,
		mode: 'csproj-xml',
		cpmPropsPath: null,
		projectPath: project.filePath,
		packageId,
		version,
	};
}

function registerNuGetCommands(
	runtime             ,
	workspaceModel                      ,
	onMutated             
)       {
	const { vscode, context } = runtime;

	function getNuGetEndpoints(overrides                                                    ) {
		const settings = runtime.getSettings();
		return {
			searchUrl: overrides?.searchUrl || settings.nugetSearchUrl || undefined,
			flatContainerUrl: overrides?.flatContainerUrl || settings.nugetFlatContainerUrl || undefined,
		};
	}

	async function pickPackageInteractively(searchUrl         )                                             {
		if (typeof vscode.window.createQuickPick === 'function') {
			return await new Promise                                   (resolvePromise => {
				const qp = vscode.window.createQuickPick                 ();
				qp.title = 'NuGet Search & Install (搜索并安装 NuGet 包)';
				qp.placeholder = 'Type NuGet package name (e.g. Serilog, Humanizer, Dapper)...';
				qp.matchOnDescription = true;
				qp.matchOnDetail = true;

				let activeAbort                         = null;
				let debounceTimer                                       = null;
				let settled = false;

				const finish = (val                                   ) => {
					if (settled) return;
					settled = true;
					if (debounceTimer) clearTimeout(debounceTimer);
					activeAbort?.abort();
					qp.dispose();
					resolvePromise(val);
				};

				const runQuery = async (text        ) => {
					const trimmed = text.trim();
					if (!trimmed) {
						qp.items = [];
						qp.busy = false;
						return;
					}
					activeAbort?.abort();
					activeAbort = new AbortController();
					qp.busy = true;
					try {
						const results = await searchNuGetPackages(trimmed, {
							searchUrl,
							signal: activeAbort.signal,
							take: 20,
						});
						qp.items = results.map(pkg => ({
							label: `${pkg.verified ? '✓ ' : ''}${pkg.id}`,
							description: `${pkg.version} • ${formatDownloadCount(pkg.totalDownloads)} downloads`,
							detail: pkg.description || undefined,
							pkg,
						}));
					} catch {
						if (!activeAbort.signal.aborted) {
							qp.items = [{ label: 'NuGet search failed or timed out', description: trimmed }];
						}
					} finally {
						qp.busy = false;
					}
				};

				qp.onDidChangeValue(val => {
					if (debounceTimer) clearTimeout(debounceTimer);
					debounceTimer = setTimeout(() => { void runQuery(val); }, 180);
				});
				qp.onDidAccept(() => {
					const selected = qp.selectedItems[0] ?? qp.activeItems[0];
					finish(selected?.pkg);
				});
				qp.onDidHide(() => finish(undefined));
				qp.show();
			});
		}

		// Fallback for minimal hosts without createQuickPick
		const query = await vscode.window.showInputBox({
			title: 'NuGet Search & Install (搜索 NuGet 包)',
			prompt: 'Enter NuGet search query',
			placeHolder: 'Serilog',
		});
		if (!query) return undefined;
		const results = await searchNuGetPackages(query, { searchUrl, take: 20 });
		if (results.length === 0) return undefined;
		const picked = await vscode.window.showQuickPick(
			results.map(pkg => ({
				label: `${pkg.verified ? '✓ ' : ''}${pkg.id}`,
				description: `${pkg.version} • ${formatDownloadCount(pkg.totalDownloads)} downloads`,
				detail: pkg.description || undefined,
				pkg,
			})),
			{ title: `NuGet Results for '${query}'`, matchOnDetail: true }
		);
		return picked?.pkg;
	}

	// 1. NuGet v3 Search & Install (CPM-aware)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.nuget.searchAndInstall', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				               
				                   
				                 
				                     
				                       
				                   
				                          
				                       
				                         
			             ;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snap = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
			});
			const endpoints = getNuGetEndpoints(args);
			const sourcesInfo = discoverNuGetConfigSources(roots);

			if (snap.projects.length === 0) {
				await runtime.notify('warning', 'No .csproj / .fsproj projects found in workspace.');
				return { ok: false, reason: 'no-projects' };
			}

			// Select target project
			let project                            = args?.projectPath
				? snap.projects.find(p => resolve(p.filePath) === resolve(args.projectPath ))
				: undefined;
			if (!project) {
				if (snap.projects.length === 1 || args?.nonInteractive) {
					project = snap.projects[0];
				} else {
					const pickedProj = await vscode.window.showQuickPick(
						snap.projects.map(p => ({ label: p.name, detail: p.filePath, project: p })),
						{ title: 'NuGet Install — Select Target Project', placeHolder: 'Choose target .csproj' }
					);
					if (!pickedProj) return { ok: false, cancelled: true };
					project = pickedProj.project;
				}
			}

			// Search NuGet v3 if packageId not provided directly
			let selectedId = args?.packageId;
			let selectedVersion = args?.version;
			let searchResults                          = [];

			if (!selectedId) {
				if (args?.query && args?.nonInteractive) {
					searchResults = await searchNuGetPackages(args.query, { searchUrl: endpoints.searchUrl, take: 20 });
					if (searchResults.length === 0) {
						return { ok: false, reason: 'no-search-results', query: args.query };
					}
					selectedId = searchResults[0].id;
					selectedVersion = selectedVersion ?? searchResults[0].version;
				} else {
					const pickedPkg = await pickPackageInteractively(endpoints.searchUrl);
					if (!pickedPkg) return { ok: false, cancelled: true };
					selectedId = pickedPkg.id;
					selectedVersion = selectedVersion ?? pickedPkg.version;
				}
			}

			// Fetch available versions from flatcontainer if version not pinned
			if (!selectedVersion) {
				const verInfo = await fetchNuGetPackageVersions(selectedId, { flatContainerUrl: endpoints.flatContainerUrl });
				if (args?.nonInteractive) {
					selectedVersion = verInfo.latestStable ?? verInfo.latestPrerelease ?? '';
				} else {
					const sortedDesc = [...verInfo.versions].reverse().slice(0, 30);
					const pickedVer = await vscode.window.showQuickPick(
						sortedDesc.map(v => ({
							label: v,
							description: v === verInfo.latestStable ? 'Latest Stable' : (v.includes('-') ? 'Prerelease' : ''),
						})),
						{ title: `Select Version for ${selectedId}`, placeHolder: 'Choose package version' }
					);
					if (!pickedVer) return { ok: false, cancelled: true };
					selectedVersion = pickedVer.label;
				}
			}

			if (!selectedVersion) {
				return { ok: false, reason: 'no-version-found', packageId: selectedId };
			}

			const cpmPropsPath = isCpmEnabledForProject(project, snap);
			const tooling = detectCSharpTooling(settings);
			const installRes = await installPackageWithCpmAwareness({
				project,
				packageId: selectedId,
				version: selectedVersion,
				cpmPropsPath,
				dotnetPath: tooling.dotnet.path,
				useDotnetCli: args?.useDotnetCli,
			});

			onMutated?.();
			await runtime.notify(
				'info',
				`Installed ${selectedId} ${selectedVersion} into ${project.name} (${installRes.mode}).`
			);

			return {
				...installRes,
				nugetConfigPath: sourcesInfo.configPath,
				searchResultCount: searchResults.length,
			};
		})
	);

	// 2. Check Outdated NuGet Packages + One-Click Upgrade
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.nuget.checkOutdated', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                       
				                          
				                          
				                     
				                       
				                         
			             ;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snap = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
			});
			const endpoints = getNuGetEndpoints(args);

			// Group installed packages by ID
			const installedMap = new Map          
				           
				                         
				                       
				                       
				                            
			  ();

			for (const proj of snap.projects) {
				const cpmPath = isCpmEnabledForProject(proj, snap);
				for (const pkg of proj.packageReferences) {
					if (!pkg.resolvedVersion || pkg.versionSource === 'global') continue;
					const key = pkg.id.toLowerCase();
					let entry = installedMap.get(key);
					if (!entry) {
						entry = {
							id: pkg.id,
							installedVersion: pkg.resolvedVersion,
							projectNames: [],
							projectPaths: [],
							cpmPropsPath: cpmPath,
						};
						installedMap.set(key, entry);
					}
					if (!entry.projectPaths.includes(proj.filePath)) {
						entry.projectNames.push(proj.name);
						entry.projectPaths.push(proj.filePath);
					}
					if (!entry.cpmPropsPath && cpmPath) entry.cpmPropsPath = cpmPath;
				}
			}

			const entries                         = [];
			const list = [...installedMap.values()];
			// Bounded concurrency (6 parallel requests)
			const concurrency = 6;
			for (let i = 0; i < list.length; i += concurrency) {
				const slice = list.slice(i, i + concurrency);
				const batch = await Promise.all(
					slice.map(async item => {
						try {
							const verInfo = await fetchNuGetPackageVersions(item.id, {
								flatContainerUrl: endpoints.flatContainerUrl,
							});
							const latest = verInfo.latestStable ?? verInfo.latestPrerelease ?? item.installedVersion;
							const isOutdated = compareNuGetVersions(item.installedVersion, latest) < 0;
							return {
								...item,
								latestVersion: latest,
								isOutdated,
							};
						} catch {
							return {
								...item,
								latestVersion: item.installedVersion,
								isOutdated: false,
							};
						}
					})
				);
				entries.push(...batch);
			}

			const outdated = entries.filter(e => e.isOutdated).sort((a, b) => a.id.localeCompare(b.id));
			const upgraded                                                  = [];
			const tooling = detectCSharpTooling(settings);

			const applyUpgrade = async (target                      ) => {
				for (const projPath of target.projectPaths) {
					const proj = snap.projects.find(p => p.filePath === projPath);
					if (!proj) continue;
					await installPackageWithCpmAwareness({
						project: proj,
						packageId: target.id,
						version: target.latestVersion,
						cpmPropsPath: target.cpmPropsPath,
						dotnetPath: tooling.dotnet.path,
						useDotnetCli: args?.useDotnetCli,
					});
				}
				upgraded.push({ id: target.id, from: target.installedVersion, to: target.latestVersion });
			};

			if (args?.upgradeAll) {
				for (const item of outdated) {
					await applyUpgrade(item);
				}
			} else if (args?.upgradePackageId) {
				const found = outdated.find(o => o.id.toLowerCase() === args.upgradePackageId .toLowerCase());
				if (found) await applyUpgrade(found);
			} else if (!args?.nonInteractive && outdated.length > 0) {
				const picked = await vscode.window.showQuickPick(
					outdated.map(o => ({
						label: `${o.id}: ${o.installedVersion} → ${o.latestVersion}`,
						description: o.projectNames.join(', '),
						detail: o.cpmPropsPath ? `CPM: ${o.cpmPropsPath}` : o.projectPaths[0],
						entry: o,
					})),
					{
						title: `Outdated NuGet Packages (${outdated.length}) — Select to Upgrade`,
						placeHolder: 'Pick a package to upgrade to latest stable version',
					}
				);
				if (picked) {
					await applyUpgrade(picked.entry);
				}
			}

			if (upgraded.length > 0) {
				onMutated?.();
			}

			return {
				ok: true,
				checkedCount: entries.length,
				outdatedCount: outdated.length,
				outdated,
				upgraded,
			};
		})
	);

	// 3. Remove NuGet Package (CPM-aware)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.nuget.removePackage', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                     
				                   
				                         
				                       
			             ;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snap = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
			});

			const allInstalled                                                                        = [];
			for (const proj of snap.projects) {
				for (const pkg of proj.packageReferences) {
					if (pkg.versionSource === 'global') continue;
					allInstalled.push({ project: proj, id: pkg.id, version: pkg.resolvedVersion });
				}
			}

			let targetProject                            = args?.projectPath
				? snap.projects.find(p => resolve(p.filePath) === resolve(args.projectPath ))
				: undefined;
			let packageId = args?.packageId;

			if (!targetProject || !packageId) {
				const candidates = targetProject
					? allInstalled.filter(i => i.project.filePath === targetProject .filePath)
					: allInstalled;
				if (candidates.length === 0) {
					await runtime.notify('info', 'No removable NuGet packages found.');
					return { ok: false, reason: 'no-packages' };
				}
				const picked = await vscode.window.showQuickPick(
					candidates.map(c => ({
						label: `${c.id} ${c.version ?? ''}`.trim(),
						description: c.project.name,
						detail: c.project.filePath,
						item: c,
					})),
					{ title: 'Remove NuGet Package (移除 NuGet 包)', placeHolder: 'Select package to remove' }
				);
				if (!picked) return { ok: false, cancelled: true };
				targetProject = picked.item.project;
				packageId = picked.item.id;
			}

			const rawProj = readFileSync(targetProject.filePath, 'utf8');
			const removedProj = removeCsprojPackageReference(rawProj, packageId);
			if (removedProj.changed) {
				writeFileSync(targetProject.filePath, removedProj.xml, 'utf8');
			}

			let prunedFromCpm = false;
			const cpmPath = isCpmEnabledForProject(targetProject, snap);
			if (cpmPath && (args?.pruneUnusedCpm ?? true)) {
				const stillUsedElsewhere = snap.projects.some(
					p => resolve(p.filePath) !== resolve(targetProject .filePath)
						&& p.packageReferences.some(pr => pr.id.toLowerCase() === packageId .toLowerCase())
				);
				if (!stillUsedElsewhere && existsSync(cpmPath)) {
					const rawProps = readFileSync(cpmPath, 'utf8');
					const pruned = removeCpmPackageVersion(rawProps, packageId);
					if (pruned.changed) {
						writeFileSync(cpmPath, pruned.xml, 'utf8');
						prunedFromCpm = true;
					}
				}
			}

			onMutated?.();
			await runtime.notify(
				'info',
				`Removed ${packageId} from ${targetProject.name}${prunedFromCpm ? ' (and pruned Directory.Packages.props)' : ''}.`
			);

			return {
				ok: true,
				removedFromProject: removedProj.changed,
				prunedFromCpm,
				projectPath: targetProject.filePath,
				packageId,
			};
		})
	);
}

Object.defineProperty(exports, "installPackageWithCpmAwareness", { enumerable: true, get: () => installPackageWithCpmAwareness });
Object.defineProperty(exports, "registerNuGetCommands", { enumerable: true, get: () => registerNuGetCommands });

};

__awaModules["src/commands/projectCommands.ts"] = function(module, exports, require) {
// Project item scaffolding command:
// - awacode.csharp.newItem (10 C# / C# 15 / xUnit item templates with exact .csproj RootNamespace calculation)
// (Project & solution wizard commands live in projectWizardCommands.ts)

const { existsSync, mkdirSync, writeFileSync } = __awaRequire("node:fs");
const { dirname, join, resolve } = __awaRequire("node:path");
                                                         
                                                                          
const { resolveCSharpNamespace, validateCSharpItemName } = __awaRequire("src/utils/namespaceResolver.ts");

                                  
	         
	             
	          
	                 
	          
	        
	         
	                
	             
	          

                                     
	                         
	              
	                    
	                    
 

const ITEM_TEMPLATES                                = [
	{ id: 'class', label: 'Class (类)', description: 'public sealed class', defaultName: 'NewClass' },
	{ id: 'interface', label: 'Interface (接口)', description: 'public interface I...', defaultName: 'INewService' },
	{ id: 'record', label: 'Record (记录类)', description: 'public sealed record', defaultName: 'NewRecord' },
	{ id: 'record-struct', label: 'Record Struct (只读记录结构体)', description: 'public readonly record struct', defaultName: 'NewValue' },
	{ id: 'struct', label: 'Struct (结构体)', description: 'public readonly struct', defaultName: 'NewStruct' },
	{ id: 'enum', label: 'Enum (枚举)', description: 'public enum', defaultName: 'NewKind' },
	{ id: 'union', label: 'C# 15 Union (联合类型)', description: 'public union (C# 15 / .NET 11)', defaultName: 'OperationResult' },
	{ id: 'static-class', label: 'Static Class (静态工具类)', description: 'public static class', defaultName: 'NewHelpers' },
	{ id: 'exception', label: 'Exception (自定义异常)', description: 'public sealed class : Exception', defaultName: 'DomainException' },
	{ id: 'xunit', label: 'xUnit Test Class (xUnit 测试类)', description: 'xUnit [Fact] test fixture', defaultName: 'FeatureTests' },
];

                                        
	                                                
	              
	                    
 

const PROJECT_TEMPLATES                                   = [
	{ id: 'classlib', label: 'Class Library (classlib)', description: 'Reusable .NET class library' },
	{ id: 'console', label: 'Console App (console)', description: 'Command-line .NET application' },
	{ id: 'xunit', label: 'xUnit Test Project (xunit)', description: 'Unit test project using xUnit' },
	{ id: 'webapi', label: 'ASP.NET Core Web API (webapi)', description: 'Minimal / HTTP API service' },
];

function renderCSharpItemTemplate(
	templateId                      ,
	rawTypeName        ,
	namespaceName        ,
	options    
		                                 
		                             
	 
)         {
	const typeName = rawTypeName.endsWith('.cs') ? rawTypeName.slice(0, -3) : rawTypeName;
	const fileScoped = options?.useFileScopedNamespace ?? true;
	const xmlDoc = options?.insertXmlDocHeader ?? true;

	const usings           = [];
	if (templateId === 'xunit') usings.push('using Xunit;');
	if (templateId === 'exception') usings.push('using System;');

	const docLines = xmlDoc
		? [
			'/// <summary>',
			`/// Represents <see cref="${typeName}"/>.`,
			'/// </summary>',
		]
		: [];

	let bodyLines          ;
	switch (templateId) {
		case 'interface':
			bodyLines = [
				...docLines,
				`public interface ${typeName}`,
				'{',
				'}',
			];
			break;
		case 'record':
			bodyLines = [
				...docLines,
				`public sealed record ${typeName}(string Name);`,
			];
			break;
		case 'record-struct':
			bodyLines = [
				...docLines,
				`public readonly record struct ${typeName}(int Value);`,
			];
			break;
		case 'struct':
			bodyLines = [
				...docLines,
				`public readonly struct ${typeName}`,
				'{',
				'}',
			];
			break;
		case 'enum':
			bodyLines = [
				...docLines,
				`public enum ${typeName}`,
				'{',
				'    None = 0,',
				'}',
			];
			break;
		case 'union':
			bodyLines = [
				...docLines,
				`public union ${typeName}(${typeName}Success, ${typeName}Failure);`,
				'',
				`public sealed record ${typeName}Success(string Value);`,
				`public sealed record ${typeName}Failure(string Error);`,
			];
			break;
		case 'static-class':
			bodyLines = [
				...docLines,
				`public static class ${typeName}`,
				'{',
				'}',
			];
			break;
		case 'exception':
			bodyLines = [
				...docLines,
				`public sealed class ${typeName} : Exception`,
				'{',
				`    public ${typeName}(string message) : base(message)`,
				'    {',
				'    }',
				'',
				`    public ${typeName}(string message, Exception innerException) : base(message, innerException)`,
				'    {',
				'    }',
				'}',
			];
			break;
		case 'xunit':
			bodyLines = [
				...docLines,
				`public sealed class ${typeName}`,
				'{',
				'    [Fact]',
				'    public void ShouldPassBaselineCheck()',
				'    {',
				'        Assert.True(true);',
				'    }',
				'}',
			];
			break;
		case 'class':
		default:
			bodyLines = [
				...docLines,
				`public sealed class ${typeName}`,
				'{',
				'}',
			];
			break;
	}

	const sections           = [];
	if (usings.length > 0) {
		sections.push(usings.join('\n'));
	}

	if (fileScoped) {
		sections.push(`namespace ${namespaceName};`);
		sections.push(bodyLines.join('\n'));
	} else {
		const indented = bodyLines.map(l => (l.length > 0 ? `    ${l}` : '')).join('\n');
		sections.push(`namespace ${namespaceName}\n{\n${indented}\n}`);
	}

	return sections.join('\n\n') + '\n';
}

                       
	                                  
	              
	                   
	                    
 

                          
	                                       
	              
	                         
	                        
 

function registerProjectCommands(
	runtime             ,
	workspaceModel                      
)       {
	const { vscode, context } = runtime;

	// 9. New C# Item...
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.newItem', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)                           ;
			const settings = runtime.getSettings();
			const roots = runtime.getWorkspaceRoots();
			const snapshot = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
				defaultConfiguration: settings.buildConfiguration,
				defaultTargetFramework: settings.targetFramework,
			});

			let templateId                                   = args?.templateId;
			let defaultName = 'NewClass';
			if (!templateId) {
				const picked = await vscode.window.showQuickPick(
					ITEM_TEMPLATES.map(t => ({
						label: t.label,
						description: t.description,
						template: t,
					})),
					{
						title: 'New C# Item (新建 C# 项)',
						placeHolder: 'Select C# item template',
					}
				);
				if (!picked) return { ok: false, cancelled: true };
				templateId = picked.template.id;
				defaultName = picked.template.defaultName;
			} else {
				defaultName = ITEM_TEMPLATES.find(t => t.id === templateId)?.defaultName ?? 'NewClass';
			}

			let rawName = args?.name;
			if (!rawName) {
				rawName = await vscode.window.showInputBox({
					title: `New C# ${templateId}`,
					prompt: 'Enter C# type name (e.g. OrderService)',
					placeHolder: defaultName,
					value: defaultName,
					validateInput: value => validateCSharpItemName(value),
				});
				if (!rawName) return { ok: false, cancelled: true };
			} else {
				const err = validateCSharpItemName(rawName);
				if (err) {
					return { ok: false, error: err };
				}
			}

			const typeName = rawName.trim().endsWith('.cs') ? rawName.trim().slice(0, -3) : rawName.trim();
			const treeNodeArg = args                                                                                          ;
			let targetDir = args?.directory;
			if (!targetDir && treeNodeArg?.kind === 'directory' && treeNodeArg.filePath) {
				targetDir = treeNodeArg.filePath;
			} else if (!targetDir && treeNodeArg?.projectPath) {
				targetDir = dirname(treeNodeArg.projectPath);
			}
			if (!targetDir) {
				const activeFile = vscode.window.activeTextEditor?.document.fileName;
				if (activeFile && !activeFile.startsWith('untitled')) {
					targetDir = dirname(activeFile);
				} else if (roots.length > 0) {
					targetDir = roots[0];
				}
			}
			if (!targetDir) {
				await runtime.notify('warning', 'Open a workspace folder or C# file before creating a new C# item.');
				return { ok: false, reason: 'no-target-directory' };
			}

			const absDir = resolve(targetDir);
			const filePath = join(absDir, `${typeName}.cs`);
			if (existsSync(filePath) && !args?.overwrite) {
				await runtime.notify('warning', `File already exists: ${filePath}`);
				return { ok: false, reason: 'already-exists', filePath };
			}

			const owningProject = workspaceModel.findOwningProject(filePath, snapshot);
			const namespaceName = resolveCSharpNamespace(filePath, owningProject);
			const content = renderCSharpItemTemplate(templateId, typeName, namespaceName, {
				useFileScopedNamespace: settings.useFileScopedNamespaces,
				insertXmlDocHeader: settings.insertXmlDocHeaders,
			});

			mkdirSync(absDir, { recursive: true });
			writeFileSync(filePath, content, 'utf8');
			const opened = await runtime.openAndShowFile(filePath);
			runtime.log(`Created ${templateId} '${typeName}' in namespace '${namespaceName}' at ${filePath}`);

			return {
				ok: true,
				templateId,
				typeName,
				namespaceName,
				filePath,
				owningProject: owningProject?.name ?? null,
				content,
				...opened,
			};
		})
	);
}

Object.defineProperty(exports, "ITEM_TEMPLATES", { enumerable: true, get: () => ITEM_TEMPLATES });
Object.defineProperty(exports, "PROJECT_TEMPLATES", { enumerable: true, get: () => PROJECT_TEMPLATES });
Object.defineProperty(exports, "renderCSharpItemTemplate", { enumerable: true, get: () => renderCSharpItemTemplate });
Object.defineProperty(exports, "registerProjectCommands", { enumerable: true, get: () => registerProjectCommands });

};

__awaModules["src/commands/projectWizardCommands.ts"] = function(module, exports, require) {
// .NET Project & Solution Scaffolding Wizard:
// - awacode.csharp.newProject (runs `dotnet new list` with built-in fallback -> dotnet new -> optional sln add)
// - awacode.csharp.newSolution (creates .slnx or .sln and activates it)
// - awacode.csharp.addProjectToSolution (adds .csproj to active .slnx / .sln)
// - awacode.csharp.removeProjectFromSolution (removes .csproj from active .slnx / .sln)
// - awacode.csharp.generateEditorConfig (generates standard Roslyn-aligned C#/.NET .editorconfig)

const { execFile } = __awaRequire("node:child_process");
const { existsSync, mkdirSync, readFileSync, writeFileSync } = __awaRequire("node:fs");
const { basename, dirname, extname, join, relative, resolve } = __awaRequire("node:path");
const { promisify } = __awaRequire("node:util");
                                                         
const { detectCSharpTooling } = __awaRequire("src/server/serverDetector.ts");
const { STATE_ACTIVE_SOLUTION } = __awaRequire("src/solution/workspaceModel.ts");

const execFileAsync = promisify(execFile);

                                           
	                  
	                    
	                    
	                    
	             
	                         
 

const BUILTIN_DOTNET_TEMPLATES                                      = [
	{ shortName: 'console', displayName: 'Console App', description: 'Command-line .NET application', languages: ['C#'], tags: 'Common/Console' },
	{ shortName: 'classlib', displayName: 'Class Library', description: 'Reusable .NET class library', languages: ['C#'], tags: 'Common/Library' },
	{ shortName: 'webapi', displayName: 'ASP.NET Core Web API', description: 'RESTful / Minimal HTTP API service', languages: ['C#'], tags: 'Web/WebAPI' },
	{ shortName: 'mvc', displayName: 'ASP.NET Core Web App (MVC)', description: 'Model-View-Controller web application', languages: ['C#'], tags: 'Web/MVC' },
	{ shortName: 'blazor', displayName: 'Blazor Web App', description: 'Interactive Razor / Blazor web app', languages: ['C#'], tags: 'Web/Blazor' },
	{ shortName: 'xunit', displayName: 'xUnit Test Project', description: 'Unit test project using xUnit', languages: ['C#'], tags: 'Test/xUnit', isTestTemplate: true },
	{ shortName: 'nunit', displayName: 'NUnit 3 Test Project', description: 'Unit test project using NUnit', languages: ['C#'], tags: 'Test/NUnit', isTestTemplate: true },
	{ shortName: 'mstest', displayName: 'MSTest Test Project', description: 'Unit test project using MSTest', languages: ['C#'], tags: 'Test/MSTest', isTestTemplate: true },
	{ shortName: 'worker', displayName: 'Worker Service', description: 'Background hosted worker service', languages: ['C#'], tags: 'Common/Worker' },
];

function parseDotnetNewListOutput(stdout        )                             {
	const lines = stdout.split(/\r?\n/);
	const templates                             = [];
	const seen = new Set        ();
	let passedSeparator = false;

	for (const rawLine of lines) {
		const trimmed = rawLine.trim();
		if (!trimmed) continue;
		if (/^-{3,}/.test(trimmed)) {
			passedSeparator = true;
			continue;
		}
		if (!passedSeparator) continue;

		// Columns are separated by 2+ spaces: Template Name | Short Name | Language | Tags
		const cols = rawLine.trim().split(/\s{2,}/);
		if (cols.length < 2) continue;
		const displayName = cols[0].trim();
		const shortNames = cols[1].split(',').map(s => s.trim()).filter(Boolean);
		const langCol = (cols[2] ?? '').trim();
		const tags = (cols[3] ?? '').trim();
		const shortName = shortNames[0];
		if (!shortName || seen.has(shortName.toLowerCase())) continue;

		// Keep C#-compatible templates (or language-agnostic templates like sln/editorconfig excluded if not project)
		const langs = langCol
			? langCol.split(',').map(l => l.replace(/^\[|\]$/g, '').trim()).filter(Boolean)
			: [];
		if (langs.length > 0 && !langs.some(l => l.toLowerCase() === 'c#')) {
			continue;
		}

		seen.add(shortName.toLowerCase());
		const isTest = /\btest\b/i.test(tags) || /^(xunit|nunit|mstest)/i.test(shortName);
		templates.push({
			shortName,
			displayName,
			description: tags || displayName,
			languages: langs.length > 0 ? langs : ['C#'],
			tags,
			isTestTemplate: isTest,
		});
	}

	return templates;
}

async function discoverDotnetTemplates(dotnetPath               )           
	                                               
	                                      
   {
	if (dotnetPath) {
		try {
			const { stdout } = await execFileAsync(dotnetPath, ['new', 'list', '--language', 'C#'], {
				timeout: 10_000,
				maxBuffer: 4 * 1024 * 1024,
			});
			const parsed = parseDotnetNewListOutput(stdout);
			if (parsed.length > 0) {
				// Prioritize well-known templates at the top while keeping all discovered C# templates
				const priorityOrder = new Map(BUILTIN_DOTNET_TEMPLATES.map((t, idx) => [t.shortName, idx]));
				parsed.sort((a, b) => {
					const pa = priorityOrder.has(a.shortName) ? priorityOrder.get(a.shortName)  : 999;
					const pb = priorityOrder.has(b.shortName) ? priorityOrder.get(b.shortName)  : 999;
					if (pa !== pb) return pa - pb;
					return a.shortName.localeCompare(b.shortName);
				});
				return { source: 'dotnet-new-list', templates: parsed };
			}
		} catch {
			// Fall back cleanly to built-in catalog below.
		}
	}
	return { source: 'builtin-fallback', templates: [...BUILTIN_DOTNET_TEMPLATES] };
}

function validateDotnetProjectOrSolutionName(input        )                     {
	const t = (input ?? '').trim();
	if (!t) return 'Name cannot be empty / 名称不能为空。';
	if (!/^[A-Za-z_][A-Za-z0-9_.-]*$/.test(t) || t.includes('..')) {
		return 'Invalid .NET name (letters, digits, dot, underscore, hyphen; no "..").';
	}
	return undefined;
}

function buildEmptySlnxXml(projectRelativePaths           = [])         {
	if (projectRelativePaths.length === 0) {
		return '<Solution>\n</Solution>\n';
	}
	const lines = ['<Solution>'];
	for (const rel of projectRelativePaths) {
		const normalized = rel.replace(/\\/g, '/').replace(/^\.\//, '');
		lines.push(`  <Project Path="${normalized}" />`);
	}
	lines.push('</Solution>');
	return lines.join('\n') + '\n';
}

function buildEmptySlnContent()         {
	return [
		'',
		'Microsoft Visual Studio Solution File, Format Version 12.00',
		'# Visual Studio Version 17',
		'VisualStudioVersion = 17.0.31903.59',
		'MinimumVisualStudioVersion = 10.0.40219.1',
		'Global',
		'\tGlobalSection(SolutionConfigurationPlatforms) = preSolution',
		'\t\tDebug|Any CPU = Debug|Any CPU',
		'\t\tRelease|Any CPU = Release|Any CPU',
		'\tEndGlobalSection',
		'\tGlobalSection(SolutionProperties) = preSolution',
		'\t\tHideSolutionNode = FALSE',
		'\tEndGlobalSection',
		'EndGlobal',
		'',
	].join('\n');
}

function addProjectToSlnxXml(
	xml        ,
	relativeProjectPath        ,
	folderName                
)                                                             {
	const normalized = relativeProjectPath.replace(/\\/g, '/').replace(/^\.\//, '');
	const escapedCheck = normalized.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
	if (new RegExp(`<Project\\b[^>]*?Path\\s*=\\s*"${escapedCheck}"`, 'i').test(xml)) {
		return { changed: false, xml, alreadyPresent: true };
	}

	const eol = xml.includes('\r\n') ? '\r\n' : '\n';
	if (folderName) {
		const cleanFolder = `/${folderName.replace(/^\/+|\/+$/g, '')}/`;
		const escapedFolder = cleanFolder.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
		const folderRe = new RegExp(`(<Folder\\b[^>]*?Name\\s*=\\s*"${escapedFolder}"[^>]*>)([\\s\\S]*?)([ \\t]*</Folder>)`, 'i');
		if (folderRe.test(xml)) {
			const next = xml.replace(folderRe, `$1$2    <Project Path="${normalized}" />${eol}$3`);
			return { changed: true, xml: next, alreadyPresent: false };
		}
		const closeSolRe = /([ \t]*<\/Solution>)/i;
		if (closeSolRe.test(xml)) {
			const folderBlock = `  <Folder Name="${cleanFolder}">${eol}    <Project Path="${normalized}" />${eol}  </Folder>${eol}`;
			return { changed: true, xml: xml.replace(closeSolRe, `${folderBlock}$1`), alreadyPresent: false };
		}
	}

	const closeSolRe = /([ \t]*<\/Solution>)/i;
	if (closeSolRe.test(xml)) {
		const next = xml.replace(closeSolRe, `  <Project Path="${normalized}" />${eol}$1`);
		return { changed: true, xml: next, alreadyPresent: false };
	}

	return { changed: false, xml, alreadyPresent: false };
}

function removeProjectFromSlnxXml(
	xml        ,
	relativeProjectPath        
)                                    {
	const normalized = relativeProjectPath.replace(/\\/g, '/').replace(/^\.\//, '');
	const escaped = normalized.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
	const lineRe = new RegExp(`^[ \\t]*<Project\\b[^>]*?Path\\s*=\\s*"${escaped}"[^>]*/?>[ \\t]*\\r?\\n?`, 'gim');
	const next = xml.replace(lineRe, '');
	return { changed: next !== xml, xml: next };
}

function buildStandardCSharpEditorConfig(options    
	                                  
	                                
 )         {
	const nsStyle = (options?.useFileScopedNamespaces ?? true) ? 'file_scoped:suggestion' : 'block_scoped:suggestion';
	const sortSys = (options?.sortSystemUsingsFirst ?? true) ? 'true' : 'false';

	return `# Standard C# / .NET Roslyn .editorconfig (generated by AwA C# v0.3.0)
root = true

[*]
charset = utf-8
end_of_line = lf
insert_final_newline = true
trim_trailing_whitespace = true
indent_style = space
indent_size = 4

[*.{json,yml,yaml,xml,csproj,fsproj,vbproj,props,targets,slnx,razor,cshtml,awaui}]
indent_size = 2

[*.md]
trim_trailing_whitespace = false

[*.{cs,csx}]
indent_style = space
indent_size = 4

# Organize usings
dotnet_sort_system_directives_first = ${sortSys}
dotnet_separate_import_directive_groups = false
csharp_using_directive_placement = outside_namespace:silent

# Namespace & code-block preferences
csharp_style_namespace_declarations = ${nsStyle}
csharp_prefer_braces = when_multiline:silent
csharp_new_line_before_open_brace = all
csharp_new_line_before_else = true
csharp_new_line_before_catch = true
csharp_new_line_before_finally = true

# Language keywords & var preferences
dotnet_style_predefined_type_for_locals_parameters_members = true:suggestion
dotnet_style_predefined_type_for_member_access = true:suggestion
csharp_style_var_for_built_in_types = false:silent
csharp_style_var_when_type_is_apparent = true:suggestion
csharp_style_var_elsewhere = false:silent

# Modern C# expression & pattern matching preferences
csharp_style_expression_bodied_methods = when_on_single_line:silent
csharp_style_expression_bodied_constructors = false:silent
csharp_style_expression_bodied_properties = true:silent
csharp_style_expression_bodied_accessors = true:silent
csharp_style_pattern_matching_over_is_with_cast_check = true:suggestion
csharp_style_pattern_matching_over_as_with_null_check = true:suggestion
csharp_style_prefer_switch_expression = true:suggestion
csharp_style_prefer_pattern_matching = true:suggestion
csharp_style_prefer_not_pattern = true:suggestion
csharp_style_prefer_index_operator = true:suggestion
csharp_style_prefer_range_operator = true:suggestion
csharp_prefer_simple_using_statement = true:suggestion
csharp_style_implicit_object_creation_when_type_is_apparent = true:suggestion
dotnet_style_collection_initializer = true:suggestion
dotnet_style_object_initializer = true:suggestion
dotnet_style_coalesce_expression = true:suggestion
dotnet_style_null_propagation = true:suggestion
dotnet_style_prefer_is_null_check_over_reference_equality_method = true:suggestion

# Qualification & modifier preferences
dotnet_style_qualification_for_field = false:silent
dotnet_style_qualification_for_property = false:silent
dotnet_style_qualification_for_method = false:silent
dotnet_style_qualification_for_event = false:silent
dotnet_style_require_accessibility_modifiers = for_non_interface_members:suggestion
dotnet_style_readonly_field = true:suggestion
csharp_preferred_modifier_order = public,private,protected,internal,file,static,extern,new,virtual,abstract,sealed,override,readonly,unsafe,required,volatile,async:suggestion

# Naming conventions
dotnet_naming_style.pascal_case.capitalization = pascal_case
dotnet_naming_style.camel_case.capitalization = camel_case
dotnet_naming_style.interface_style.capitalization = pascal_case
dotnet_naming_style.interface_style.required_prefix = I
dotnet_naming_style.private_field_style.capitalization = camel_case
dotnet_naming_style.private_field_style.required_prefix = _

dotnet_naming_symbols.interfaces.applicable_kinds = interface
dotnet_naming_rule.interfaces_begin_with_i.severity = suggestion
dotnet_naming_rule.interfaces_begin_with_i.symbols = interfaces
dotnet_naming_rule.interfaces_begin_with_i.style = interface_style

dotnet_naming_symbols.private_fields.applicable_kinds = field
dotnet_naming_symbols.private_fields.applicable_accessibilities = private
dotnet_naming_rule.private_fields_camel_underscore.severity = silent
dotnet_naming_rule.private_fields_camel_underscore.symbols = private_fields
dotnet_naming_rule.private_fields_camel_underscore.style = private_field_style

dotnet_naming_symbols.types_and_members.applicable_kinds = class,struct,enum,property,method,event
dotnet_naming_symbols.types_and_members.applicable_accessibilities = public,internal,protected
dotnet_naming_rule.public_members_pascal_case.severity = suggestion
dotnet_naming_rule.public_members_pascal_case.symbols = types_and_members
dotnet_naming_rule.public_members_pascal_case.style = pascal_case
`;
}

function registerProjectWizardCommands(
	runtime             ,
	workspaceModel                      ,
	onMutated             
)       {
	const { vscode, context } = runtime;

	async function addProjectFileToSolutionFile(
		solutionPath        ,
		projectPath        ,
		dotnetPath               
	)                                                                                                        {
		const slnAbs = resolve(solutionPath);
		const projAbs = resolve(projectPath);
		const relPath = relative(dirname(slnAbs), projAbs).replace(/\\/g, '/');

		if (slnAbs.toLowerCase().endsWith('.slnx')) {
			const raw = readFileSync(slnAbs, 'utf8');
			const folderHint = relPath.startsWith('src/') ? 'src' : (relPath.startsWith('tests/') ? 'tests' : null);
			const updated = addProjectToSlnxXml(raw, relPath, folderHint);
			if (updated.changed) {
				writeFileSync(slnAbs, updated.xml, 'utf8');
			}
			return { ok: true, method: 'slnx-xml', alreadyPresent: updated.alreadyPresent };
		}

		if (!dotnetPath) {
			return { ok: false, method: 'dotnet-sln', error: 'dotnet CLI not found to modify classic .sln file.' };
		}
		try {
			await execFileAsync(dotnetPath, ['sln', slnAbs, 'add', projAbs], {
				cwd: dirname(slnAbs),
				timeout: 30_000,
			});
			return { ok: true, method: 'dotnet-sln' };
		} catch (err) {
			return { ok: false, method: 'dotnet-sln', error: String(err) };
		}
	}

	async function removeProjectFileFromSolutionFile(
		solutionPath        ,
		projectPath        ,
		dotnetPath               
	)                                                                                                 {
		const slnAbs = resolve(solutionPath);
		const projAbs = resolve(projectPath);
		const relPath = relative(dirname(slnAbs), projAbs).replace(/\\/g, '/');

		if (slnAbs.toLowerCase().endsWith('.slnx')) {
			const raw = readFileSync(slnAbs, 'utf8');
			const updated = removeProjectFromSlnxXml(raw, relPath);
			if (updated.changed) {
				writeFileSync(slnAbs, updated.xml, 'utf8');
			}
			return { ok: true, method: 'slnx-xml', changed: updated.changed };
		}

		if (!dotnetPath) {
			return { ok: false, method: 'dotnet-sln', error: 'dotnet CLI not found to modify classic .sln file.' };
		}
		try {
			await execFileAsync(dotnetPath, ['sln', slnAbs, 'remove', projAbs], {
				cwd: dirname(slnAbs),
				timeout: 30_000,
			});
			return { ok: true, method: 'dotnet-sln', changed: true };
		} catch (err) {
			return { ok: false, method: 'dotnet-sln', error: String(err) };
		}
	}

	// 1. New .NET Project from `dotnet new list` templates
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.newProject', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                  
				              
				                         
				                        
				                       
				                 
				                                
			             ;

			const settings = runtime.getSettings();
			const tooling = detectCSharpTooling(settings);
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const baseRoot = args?.parentDirectory ? resolve(args.parentDirectory) : roots[0];
			if (!baseRoot) {
				await runtime.notify('warning', 'Open a workspace folder before creating a new .NET project.');
				return { ok: false, reason: 'no-workspace' };
			}

			const discovered = args?.skipTemplateDiscovery
				? { source: 'builtin-fallback'         , templates: [...BUILTIN_DOTNET_TEMPLATES] }
				: await discoverDotnetTemplates(tooling.dotnet.path);

			let template = args?.template;
			if (!template) {
				const picked = await vscode.window.showQuickPick(
					discovered.templates.map(t => ({
						label: `${t.displayName} (${t.shortName})`,
						description: t.tags,
						detail: t.description,
						shortName: t.shortName,
					})),
					{
						title: 'C#: 从 dotnet 模板新建项目 (New .NET Project)',
						placeHolder: `Select template (${discovered.templates.length} available via ${discovered.source})`,
						matchOnDescription: true,
						matchOnDetail: true,
					}
				);
				if (!picked) return { ok: false, cancelled: true };
				template = picked.shortName;
			}

			let projectName = args?.name;
			if (!projectName) {
				projectName = await vscode.window.showInputBox({
					title: `New .NET ${template} Project`,
					prompt: 'Enter project name (e.g. MyApp.Core)',
					placeHolder: 'MyApp.Core',
					validateInput: val => validateDotnetProjectOrSolutionName(val),
				});
				if (!projectName) return { ok: false, cancelled: true };
			} else {
				const err = validateDotnetProjectOrSolutionName(projectName);
				if (err) return { ok: false, error: err };
			}

			const trimmedName = projectName.trim();
			const isTestTemplate = /^(xunit|nunit|mstest)/i.test(template);
			let targetParent = baseRoot;
			if (!args?.parentDirectory) {
				if (isTestTemplate && existsSync(join(baseRoot, 'tests'))) {
					targetParent = join(baseRoot, 'tests');
				} else if (!isTestTemplate && existsSync(join(baseRoot, 'src'))) {
					targetParent = join(baseRoot, 'src');
				}
			}

			const outDir = join(targetParent, trimmedName);
			const expectedCsproj = join(outDir, `${trimmedName}.csproj`);

			if (args?.dryRun) {
				return {
					ok: true,
					dryRun: true,
					template,
					templateSource: discovered.source,
					availableTemplateCount: discovered.templates.length,
					projectName: trimmedName,
					projectDirectory: outDir,
					csprojPath: expectedCsproj,
				};
			}

			if (!tooling.dotnet.available || !tooling.dotnet.path) {
				await runtime.notify('error', 'dotnet CLI was not found. Configure awacode.csharp.dotnetPath or install the .NET SDK.');
				return { ok: false, reason: 'dotnet-not-found' };
			}

			try {
				const { stdout, stderr } = await execFileAsync(
					tooling.dotnet.path,
					['new', template, '-n', trimmedName, '-o', outDir],
					{ cwd: baseRoot, timeout: 60_000 }
				);

				let addedToSolution                = null;
				const snapshot = workspaceModel.scan(roots.length > 0 ? roots : [baseRoot], {
					workspaceState: context.workspaceState,
					defaultSolutionSetting: settings.defaultSolution,
				});

				let shouldAdd = args?.addToSolution;
				if (shouldAdd === undefined && snapshot.activeSolution && existsSync(expectedCsproj)) {
					const choice = await vscode.window.showQuickPick(
						[
							{ label: `Add to ${basename(snapshot.activeSolution.filePath)}`, description: 'Recommended', add: true },
							{ label: 'Skip adding to solution', description: 'Keep standalone project', add: false },
						],
						{ title: 'Add New Project to Active Solution?', placeHolder: snapshot.activeSolution.filePath }
					);
					shouldAdd = choice ? choice.add : false;
				}

				if (shouldAdd && snapshot.activeSolution && existsSync(expectedCsproj)) {
					const addRes = await addProjectFileToSolutionFile(
						snapshot.activeSolution.filePath,
						expectedCsproj,
						tooling.dotnet.path
					);
					if (addRes.ok) {
						addedToSolution = snapshot.activeSolution.filePath;
					}
				}

				onMutated?.();
				const opened = existsSync(expectedCsproj)
					? await runtime.openAndShowFile(expectedCsproj)
					: { opened: false, shown: false };

				await runtime.notify('info', `Created .NET ${template} project '${trimmedName}'.`);
				return {
					ok: true,
					template,
					templateSource: discovered.source,
					projectName: trimmedName,
					projectDirectory: outDir,
					csprojPath: expectedCsproj,
					addedToSolution,
					stdout,
					stderr,
					...opened,
				};
			} catch (err) {
				const e = err                                                          ;
				await runtime.notify('error', `dotnet new failed: ${e.message ?? String(err)}`);
				return {
					ok: false,
					error: e.message ?? String(err),
					stdout: e.stdout ?? '',
					stderr: e.stderr ?? '',
				};
			}
		})
	);

	// 2. New Solution (.slnx / .sln)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.newSolution', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				              
				                        
				                   
				                                   
				                    
			             ;

			const roots = runtime.getWorkspaceRoots();
			const targetDir = args?.directory ? resolve(args.directory) : roots[0];
			if (!targetDir) {
				await runtime.notify('warning', 'Open a workspace folder before creating a solution.');
				return { ok: false, reason: 'no-workspace' };
			}

			let format = args?.format;
			if (!format) {
				const picked = await vscode.window.showQuickPick(
					[
						{ label: '.slnx (Modern XML Solution — Recommended)', description: '.NET 9/10/11', value: 'slnx'          },
						{ label: '.sln (Classic Visual Studio Solution)', description: 'Legacy compatibility', value: 'sln'          },
					],
					{ title: 'C#: 新建解决方案 (.slnx / .sln)', placeHolder: 'Select solution format' }
				);
				if (!picked) return { ok: false, cancelled: true };
				format = picked.value;
			}

			let rawName = args?.name;
			if (!rawName) {
				rawName = await vscode.window.showInputBox({
					title: `New .${format} Solution`,
					prompt: 'Enter solution name',
					value: basename(targetDir),
					validateInput: val => validateDotnetProjectOrSolutionName(val),
				});
				if (!rawName) return { ok: false, cancelled: true };
			} else {
				const err = validateDotnetProjectOrSolutionName(rawName);
				if (err) return { ok: false, error: err };
			}

			const cleanName = rawName.trim().replace(/\.(slnx|sln)$/i, '');
			const filePath = join(targetDir, `${cleanName}.${format}`);
			if (existsSync(filePath) && !args?.overwrite) {
				await runtime.notify('warning', `Solution already exists: ${filePath}`);
				return { ok: false, reason: 'already-exists', filePath };
			}

			mkdirSync(targetDir, { recursive: true });
			const snap = workspaceModel.scan([targetDir]);
			const relProjects = args?.includeWorkspaceProjects
				? snap.projects.map(p => relative(targetDir, p.filePath).replace(/\\/g, '/'))
				: [];

			if (format === 'slnx') {
				writeFileSync(filePath, buildEmptySlnxXml(relProjects), 'utf8');
			} else {
				writeFileSync(filePath, buildEmptySlnContent(), 'utf8');
				if (relProjects.length > 0) {
					const tooling = detectCSharpTooling(runtime.getSettings());
					for (const p of snap.projects) {
						await addProjectFileToSolutionFile(filePath, p.filePath, tooling.dotnet.path);
					}
				}
			}

			await context.workspaceState.update(STATE_ACTIVE_SOLUTION, filePath);
			await runtime.updateSetting('defaultSolution', filePath, 'workspace');
			onMutated?.();
			const opened = await runtime.openAndShowFile(filePath);
			await runtime.notify('info', `Created solution '${basename(filePath)}'.`);

			return {
				ok: true,
				format,
				name: cleanName,
				filePath,
				includedProjects: relProjects.length,
				...opened,
			};
		})
	);

	// 3. Add Project to Active Solution
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.addProjectToSolution', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                      
				                     
				                       
			             ;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snap = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
			});

			const solutionPath = args?.solutionPath ? resolve(args.solutionPath) : snap.activeSolution?.filePath;
			if (!solutionPath || !existsSync(solutionPath)) {
				await runtime.notify('warning', 'No active .slnx or .sln solution found.');
				return { ok: false, reason: 'no-active-solution' };
			}

			let projectPath = args?.projectPath ? resolve(args.projectPath) : undefined;
			if (!projectPath) {
				const existingInSln = new Set(
					(snap.activeSolution?.projects ?? []).map(p => resolve(p.fullPath))
				);
				const unadded = snap.projects.filter(p => !existingInSln.has(resolve(p.filePath)));
				const candidates = unadded.length > 0 ? unadded : snap.projects;
				if (candidates.length === 0) {
					await runtime.notify('info', 'No .csproj / .fsproj projects found in workspace.');
					return { ok: false, reason: 'no-projects' };
				}
				const picked = await vscode.window.showQuickPick(
					candidates.map(p => ({
						label: p.name,
						description: existingInSln.has(resolve(p.filePath)) ? 'Already in solution' : 'Not yet in solution',
						detail: p.filePath,
						filePath: p.filePath,
					})),
					{ title: `Add Project to ${basename(solutionPath)}`, placeHolder: 'Select project to add' }
				);
				if (!picked) return { ok: false, cancelled: true };
				projectPath = picked.filePath;
			}

			const tooling = detectCSharpTooling(settings);
			const res = await addProjectFileToSolutionFile(solutionPath, projectPath, tooling.dotnet.path);
			if (res.ok) {
				onMutated?.();
				await runtime.notify('info', `Added ${basename(projectPath, extname(projectPath))} to ${basename(solutionPath)}.`);
			}
			return { ...res, solutionPath, projectPath };
		})
	);

	// 4. Remove Project from Active Solution
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.removeProjectFromSolution', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                      
				                     
				                  
				                       
			             ;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snap = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
			});

			const solutionPath = args?.solutionPath ? resolve(args.solutionPath) : snap.activeSolution?.filePath;
			if (!solutionPath || !existsSync(solutionPath)) {
				await runtime.notify('warning', 'No active .slnx or .sln solution found.');
				return { ok: false, reason: 'no-active-solution' };
			}

			let projectPath = args?.projectPath ? resolve(args.projectPath) : undefined;
			if (!projectPath) {
				const slnProjects = snap.activeSolution?.projects ?? [];
				if (slnProjects.length === 0) {
					await runtime.notify('info', 'Active solution has no projects to remove.');
					return { ok: false, reason: 'no-solution-projects' };
				}
				const picked = await vscode.window.showQuickPick(
					slnProjects.map(p => ({
						label: p.name,
						description: p.relativePath,
						detail: p.fullPath,
						fullPath: p.fullPath,
					})),
					{ title: `Remove Project from ${basename(solutionPath)}`, placeHolder: 'Select project to remove' }
				);
				if (!picked) return { ok: false, cancelled: true };
				projectPath = picked.fullPath;
			}

			const tooling = detectCSharpTooling(settings);
			const res = await removeProjectFileFromSolutionFile(solutionPath, projectPath, tooling.dotnet.path);
			if (res.ok) {
				onMutated?.();
				await runtime.notify('info', `Removed ${basename(projectPath, extname(projectPath))} from ${basename(solutionPath)}.`);
			}
			return { ...res, solutionPath, projectPath };
		})
	);

	// 5. Generate Standard Roslyn .editorconfig
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.generateEditorConfig', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                       
				                    
				                         
			             ;

			const roots = runtime.getWorkspaceRoots();
			const targetRoot = args?.workspaceRoot ? resolve(args.workspaceRoot) : roots[0];
			if (!targetRoot) {
				await runtime.notify('warning', 'Open a workspace folder before generating .editorconfig.');
				return { ok: false, reason: 'no-workspace' };
			}

			const filePath = join(targetRoot, '.editorconfig');
			let allowOverwrite = Boolean(args?.overwrite);
			if (existsSync(filePath) && !allowOverwrite) {
				if (args?.nonInteractive) {
					return { ok: true, filePath, written: false, skipped: true };
				}
				const choice = await vscode.window.showQuickPick(
					[
						{ label: 'Open existing .editorconfig', description: 'Keep current file', overwrite: false },
						{ label: 'Overwrite with standard Roslyn .editorconfig', description: 'Replace file contents', overwrite: true },
					],
					{ title: '.editorconfig already exists', placeHolder: filePath }
				);
				if (!choice) return { ok: false, cancelled: true };
				allowOverwrite = choice.overwrite;
				if (!allowOverwrite) {
					const opened = await runtime.openAndShowFile(filePath);
					return { ok: true, filePath, written: false, skipped: true, ...opened };
				}
			}

			const settings = runtime.getSettings();
			const content = buildStandardCSharpEditorConfig({
				useFileScopedNamespaces: settings.useFileScopedNamespaces,
				sortSystemUsingsFirst: settings.sortSystemUsingsFirst,
			});
			mkdirSync(targetRoot, { recursive: true });
			writeFileSync(filePath, content, 'utf8');
			const opened = await runtime.openAndShowFile(filePath);
			runtime.log(`Generated standard C#/.NET .editorconfig at ${filePath}`);
			await runtime.notify('info', 'Generated standard C# / .NET .editorconfig.');

			return {
				ok: true,
				filePath,
				written: true,
				skipped: false,
				content,
				...opened,
			};
		})
	);
}

Object.defineProperty(exports, "BUILTIN_DOTNET_TEMPLATES", { enumerable: true, get: () => BUILTIN_DOTNET_TEMPLATES });
Object.defineProperty(exports, "parseDotnetNewListOutput", { enumerable: true, get: () => parseDotnetNewListOutput });
Object.defineProperty(exports, "discoverDotnetTemplates", { enumerable: true, get: () => discoverDotnetTemplates });
Object.defineProperty(exports, "validateDotnetProjectOrSolutionName", { enumerable: true, get: () => validateDotnetProjectOrSolutionName });
Object.defineProperty(exports, "buildEmptySlnxXml", { enumerable: true, get: () => buildEmptySlnxXml });
Object.defineProperty(exports, "buildEmptySlnContent", { enumerable: true, get: () => buildEmptySlnContent });
Object.defineProperty(exports, "addProjectToSlnxXml", { enumerable: true, get: () => addProjectToSlnxXml });
Object.defineProperty(exports, "removeProjectFromSlnxXml", { enumerable: true, get: () => removeProjectFromSlnxXml });
Object.defineProperty(exports, "buildStandardCSharpEditorConfig", { enumerable: true, get: () => buildStandardCSharpEditorConfig });
Object.defineProperty(exports, "registerProjectWizardCommands", { enumerable: true, get: () => registerProjectWizardCommands });

};

__awaModules["src/commands/refactorCommands.ts"] = function(module, exports, require) {
// Registers all 8 C# refactoring & code generation commands backed by csharpRefactorEngine.

const { readFileSync } = __awaRequire("node:fs");
                                                         
const { addMissingUsingText, convertNamespaceStyleText, extractInterfaceText, generateConstructorText, generateXmlDocText, implementInterfaceText, organizeUsingsText, resolveNamespaceCandidatesForSymbol, toggleAsyncMethodText } = __awaRequire("src/refactor/csharpRefactorEngine.ts");
                                                                          
const { extractIdentifierAtPosition, findEnclosingType, parseCSharpDocument } = __awaRequire("src/utils/csharpAstLite.ts");

                                       
	                                          
	                                           
	                             
 

function indexWorkspaceCSharpSymbols(
	workspaceModel                      ,
	workspaceRoots          ,
	openDocuments                                                           
)                       {
	const symbolToNamespaces = new Map                  ();
	const namespaceToTypes = new Map                     ();
	const interfaces                   = [];

	function ingestSource(src        )       {
		const parsed = parseCSharpDocument(src);
		const ns = parsed.namespaceDecl?.name ?? '';
		for (const t of parsed.types) {
			if (t.kind === 'interface') {
				interfaces.push(t);
			}
			if (ns) {
				let list = symbolToNamespaces.get(t.name);
				if (!list) {
					list = [];
					symbolToNamespaces.set(t.name, list);
				}
				if (!list.includes(ns)) list.push(ns);

				let set = namespaceToTypes.get(ns);
				if (!set) {
					set = new Set        ();
					namespaceToTypes.set(ns, set);
				}
				set.add(t.name);
			}
		}
	}

	const csFiles = workspaceModel.findAllCSharpFiles(workspaceRoots, 400);
	for (const file of csFiles) {
		try {
			ingestSource(readFileSync(file, 'utf8'));
		} catch {
			// Skip unreadable files.
		}
	}

	for (const doc of openDocuments ?? []) {
		if (doc.languageId === 'csharp') {
			ingestSource(doc.getText());
		}
	}

	return { symbolToNamespaces, namespaceToTypes, interfaces };
}

                               
	                   
	                    
	                         
	                   
	                
	                   
	                       
	                         
 

function registerRefactorCommands(
	runtime             ,
	workspaceModel                      
)       {
	const { vscode, context } = runtime;

	async function resolveTarget(args                      ) {
		const resolved = await runtime.getActiveDocument(args?.targetUri);
		if (!resolved) {
			await runtime.notify('warning', 'No active C# document found.');
			return undefined;
		}
		const cursorLine = typeof args?.cursorLine === 'number'
			? args.cursorLine
			: (resolved.editor?.selection?.active?.line ?? 0);
		const cursorCharacter = typeof args?.cursorCharacter === 'number'
			? args.cursorCharacter
			: (resolved.editor?.selection?.active?.character ?? 0);
		return { ...resolved, cursorLine, cursorCharacter };
	}

	// 1. Organize Usings
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.organizeUsings', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)                                   ;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const settings = runtime.getSettings();
			const idx = indexWorkspaceCSharpSymbols(
				workspaceModel,
				runtime.getWorkspaceRoots(),
				vscode.workspace.textDocuments
			);

			const res = organizeUsingsText(target.document.getText(), {
				sortSystemFirst: settings.sortSystemUsingsFirst,
				removeUnused: settings.removeUnusedUsingsOnOrganize,
				workspaceNamespaceTypes: idx.namespaceToTypes,
			});

			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Organize Usings: kept=${res.keptCount}, removed=${res.removedCount}, applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 2. Convert Namespace Style
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.convertNamespaceStyle', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)                                   ;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const res = convertNamespaceStyleText(target.document.getText());
			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Convert Namespace Style: ${res.fromStyle} -> ${res.toStyle}, applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 3. Generate Constructor
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.generateConstructor', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)                                   ;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const source = target.document.getText();
			const parsed = parseCSharpDocument(source);
			const enclosing = findEnclosingType(parsed, target.cursorLine);
			if (!enclosing) {
				await runtime.notify('warning', 'No enclosing C# type declaration found.');
				return { ok: false, reason: 'no-enclosing-type' };
			}

			const eligible = enclosing.members.filter(
				m => (m.kind === 'field' || m.kind === 'property') && !m.isStatic
			);
			if (eligible.length === 0) {
				await runtime.notify('info', `Type '${enclosing.name}' has no instance fields or properties.`);
				return { ok: false, reason: 'no-members', typeName: enclosing.name };
			}

			let selectedMemberNames                       = args?.members;
			if (!selectedMemberNames && !args?.nonInteractive) {
				const picked = await vscode.window.showQuickPick(
					eligible.map(m => ({
						label: m.name,
						description: `${m.type} (${m.kind})`,
						picked: true,
					})),
					{
						title: `Generate Constructor for ${enclosing.name}`,
						placeHolder: 'Select fields/properties to initialize',
						canPickMany: true,
					}
				);
				if (!picked || picked.length === 0) {
					return { ok: false, cancelled: true };
				}
				selectedMemberNames = picked.map(p => p.label);
			}

			const settings = runtime.getSettings();
			const res = generateConstructorText(source, {
				cursorLine: target.cursorLine,
				selectedMemberNames,
				generateNullChecks: settings.generateNullChecksInConstructors,
			});

			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Generate Constructor for ${res.typeName}: members=[${res.memberNames.join(', ')}], applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 4. Generate XML Documentation Comment
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.generateXmlDoc', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)                                   ;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const res = generateXmlDocText(target.document.getText(), target.cursorLine);
			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Generate XML Doc: target=${res.targetKind} ${res.targetName}, applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 5. Extract Interface
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.extractInterface', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)                                   ;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const res = extractInterfaceText(target.document.getText(), target.cursorLine, {
				interfaceName: args?.interfaceName,
			});
			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Extract Interface: ${res.interfaceName} (${res.extractedMembers.length} members), applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 6. Implement Interface
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.implementInterface', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)                                   ;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const idx = indexWorkspaceCSharpSymbols(
				workspaceModel,
				runtime.getWorkspaceRoots(),
				vscode.workspace.textDocuments
			);

			const res = implementInterfaceText(target.document.getText(), target.cursorLine, idx.interfaces);
			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Implement Interface: added=[${res.addedMembers.join(', ')}], applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 7. Add Missing Using
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.addMissingUsing', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)                                   ;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const source = target.document.getText();
			const symbol = args?.symbol
				?? extractIdentifierAtPosition(source, target.cursorLine, target.cursorCharacter)
				?? '';
			if (!symbol) {
				await runtime.notify('warning', 'Place the cursor on a C# type symbol to resolve its namespace.');
				return { ok: false, reason: 'no-symbol-at-cursor' };
			}

			const idx = indexWorkspaceCSharpSymbols(
				workspaceModel,
				runtime.getWorkspaceRoots(),
				vscode.workspace.textDocuments
			);
			const candidates = resolveNamespaceCandidatesForSymbol(symbol, idx.symbolToNamespaces);
			if (candidates.length === 0) {
				await runtime.notify('info', `No namespace found for symbol '${symbol}'.`);
				return { ok: false, reason: 'not-found', symbol, candidates: [] };
			}

			let chosenNs = args?.namespace;
			if (!chosenNs && candidates.length > 1 && !args?.nonInteractive) {
				const picked = await vscode.window.showQuickPick(
					candidates.map(ns => ({ label: `using ${ns};`, description: symbol, ns })),
					{
						title: `Add Missing Using for '${symbol}'`,
						placeHolder: 'Select namespace to import',
					}
				);
				if (!picked) {
					return { ok: false, cancelled: true, symbol, candidates };
				}
				chosenNs = picked.ns;
			}

			const settings = runtime.getSettings();
			const res = addMissingUsingText(source, symbol, {
				preferredNamespace: chosenNs ?? candidates[0],
				workspaceSymbolToNamespaces: idx.symbolToNamespaces,
				sortSystemFirst: settings.sortSystemUsingsFirst,
			});

			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Add Missing Using (${symbol}): ns=${res.resolvedNamespace}, applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 8. Toggle Async / Sync Method
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.toggleAsyncMethod', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)                                   ;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const settings = runtime.getSettings();
			const res = toggleAsyncMethodText(target.document.getText(), target.cursorLine, {
				sortSystemFirst: settings.sortSystemUsingsFirst,
			});

			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Toggle Async Method (${res.methodName}): ${res.direction}, applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);
}

Object.defineProperty(exports, "indexWorkspaceCSharpSymbols", { enumerable: true, get: () => indexWorkspaceCSharpSymbols });
Object.defineProperty(exports, "registerRefactorCommands", { enumerable: true, get: () => registerRefactorCommands });

};

__awaModules["src/commands/solutionCommands.ts"] = function(module, exports, require) {
// Solution & Project Explorer + Build/Debug Assets generator commands:
// - awacode.csharp.selectSolution
// - awacode.csharp.inspectSolution
// - awacode.csharp.selectConfiguration
// - awacode.csharp.generateAssets (.vscode/tasks.json & .vscode/launch.json)

const { existsSync, mkdirSync, writeFileSync } = __awaRequire("node:fs");
const { dirname, join, relative, resolve } = __awaRequire("node:path");
                                                         
const { STATE_ACTIVE_CONFIGURATION, STATE_ACTIVE_SOLUTION, STATE_ACTIVE_TFM } = __awaRequire("src/solution/workspaceModel.ts");

function buildTasksJson(snapshot                        , workspaceRoot        )                          {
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

function buildLaunchJson(snapshot                        , workspaceRoot        )                          {
	const executables = snapshot.projects.filter(p => p.isExecutable && !p.isTestProject);
	const configurations                                 = [];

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

function registerSolutionCommands(
	runtime             ,
	workspaceModel                      ,
	onWorkspaceUpdated                                             
)       {
	const { vscode, context } = runtime;

	function refreshSnapshot(explicitRoot         )                         {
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
		vscode.commands.registerCommand('awacode.csharp.selectSolution', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                      
				                       
			             ;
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
		vscode.commands.registerCommand('awacode.csharp.inspectSolution', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                       
				                         
			             ;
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

			let openedProject                = null;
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
		vscode.commands.registerCommand('awacode.csharp.selectConfiguration', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                                    
				                         
				                       
				                         
			             ;
			const snap = refreshSnapshot(args?.workspaceRoot);

			let config                                  = args?.configuration;
			if (!config && !args?.nonInteractive) {
				const pickedCfg = await vscode.window.showQuickPick(
					[
						{ label: 'Debug', description: 'Development build with debug symbols', value: 'Debug'          },
						{ label: 'Release', description: 'Optimized production build', value: 'Release'          },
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
		vscode.commands.registerCommand('awacode.csharp.generateAssets', async (rawArgs          ) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined)     
				                       
				                    
				                         
			             ;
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
			const written           = [];
			const skipped           = [];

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

Object.defineProperty(exports, "buildTasksJson", { enumerable: true, get: () => buildTasksJson });
Object.defineProperty(exports, "buildLaunchJson", { enumerable: true, get: () => buildLaunchJson });
Object.defineProperty(exports, "registerSolutionCommands", { enumerable: true, get: () => registerSolutionCommands });

};

__awaModules["src/debug/dotnetDebugManager.ts"] = function(module, exports, require) {
// Zero-Config F5 .NET Debug (awa-coreclr / netcoredbg), Startup Project, Launch Profile,
// Hot Reload (`dotnet watch run --non-interactive`), and Open-Source Tooling Manager.

const { spawn } = __awaRequire("node:child_process");
const { dirname, join, resolve } = __awaRequire("node:path");
                                                         
             
	                   
	                           
	                
                                
const { detectCSharpTooling } = __awaRequire("src/server/serverDetector.ts");
const { getSavedLaunchProfile, loadProjectLaunchSettings, saveLaunchProfile, splitCommandLineArgs } = __awaRequire("src/solution/launchSettingsParser.ts");
                                                                   
                                                                          
const { STATE_STARTUP_PROJECT } = __awaRequire("src/views/solutionExplorerProvider.ts");

                                                                       
	                    
	             
	                             
	                 
	                
	             
	                             
	                       
	                      
	                 
	                        
	                     
	                       
 

class DotnetDebugManager                                       {
	                 runtime             ;
	                 workspaceModel                      ;
	        activeHotReloadProc                      = null;

	constructor(runtime             , workspaceModel                      ) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
	}

	       resolveStartupProject(explicitProjectPath         )                       {
		const settings = this.runtime.getSettings();
		const snap = this.workspaceModel.getSnapshot() ?? this.workspaceModel.scan(this.runtime.getWorkspaceRoots(), {
			workspaceState: this.runtime.context.workspaceState,
			defaultSolutionSetting: settings.defaultSolution,
			defaultConfiguration: settings.buildConfiguration,
			defaultTargetFramework: settings.targetFramework,
		});

		const preferred = explicitProjectPath
			|| this.runtime.context.workspaceState?.get        (STATE_STARTUP_PROJECT)
			|| settings.startupProject;

		if (preferred) {
			const resolved = resolve(preferred);
			const exact = snap.projects.find(p => resolve(p.filePath) === resolved);
			if (exact) return exact;
		}

		return snap.projects.find(p => p.isExecutable && !p.isTestProject) ?? snap.projects[0] ?? null;
	}

	       resolveActiveLaunchProfile(project               , explicitProfileName         )                           {
		const ls = loadProjectLaunchSettings(project.filePath);
		if (!ls.exists || ls.profiles.length === 0) return null;
		const wanted = explicitProfileName
			?? getSavedLaunchProfile(this.runtime.context.workspaceState, project.filePath)
			?? ls.defaultProfileName;
		return ls.profiles.find(p => p.name === wanted) ?? ls.profiles[0] ?? null;
	}

	       buildLaunchConfigurationForProject(
		project               ,
		options    
			                                    
			                         
			                     
		 
	)                            {
		const settings = this.runtime.getSettings();
		const tooling = detectCSharpTooling(settings);
		const cfg = options?.configuration ?? settings.buildConfiguration;
		const tfm = options?.targetFramework || settings.targetFramework || project.targetFrameworks[0] || 'net11.0';
		const projDir = dirname(resolve(project.filePath));
		const program = join(projDir, 'bin', cfg, tfm, `${project.assemblyName}.dll`);

		const profile = this.resolveActiveLaunchProfile(project, options?.profileName);
		const env                         = {};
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

		const resolved                            = {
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

	       buildTestDebugConfiguration(projectPath        , filterFqn        )                            {
		const settings = this.runtime.getSettings();
		const tooling = detectCSharpTooling(settings);
		const resolvedProj = projectPath ? resolve(projectPath) : '';
		const cfg                            = {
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

	       provideDebugConfigurations(_folder                             )                       {
		const startup = this.resolveStartupProject();
		const configs                       = [];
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

	       async resolveDebugConfiguration(
		_folder                             ,
		debugConfiguration                    
	)                                          {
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
				? (debugConfiguration.env                          )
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

	       buildHotReloadCommand(project               , profileName         )   
		                
		               
		            
		                             
	  {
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

	       startHotReloadProcess(cmd                                                  )                                     {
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

	       stopHotReload()       {
		if (this.activeHotReloadProc) {
			try {
				this.activeHotReloadProc.kill('SIGTERM');
			} catch {
				// Ignore.
			}
			this.activeHotReloadProc = null;
		}
	}

	       dispose()       {
		this.stopHotReload();
	}
}

function registerDebugAndToolingCommands(
	runtime             ,
	workspaceModel                      ,
	onMutated             
)                                                       {
	const manager = new DotnetDebugManager(runtime, workspaceModel);
	const reg = runtime.safeRegisterDebugConfigurationProvider('awa-coreclr', manager);
	const { vscode, context } = runtime;

	context.subscriptions.push({ dispose: () => manager.dispose() });

	// 1. Set Startup Project
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.setStartupProject', async (rawArg          ) => {
			const argObj = (rawArg && typeof rawArg === 'object' ? rawArg : undefined)     
				                     
				                  
				                       
			             ;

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
		vscode.commands.registerCommand('awacode.csharp.selectLaunchProfile', async (rawArg          ) => {
			const arg = (rawArg && typeof rawArg === 'object' ? rawArg : undefined)     
				                     
				                     
				                       
			             ;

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
		vscode.commands.registerCommand('awacode.csharp.hotReload', async (rawArg          ) => {
			const arg = (rawArg && typeof rawArg === 'object' ? rawArg : undefined)     
				                     
				                     
				                 
				               
				                       
			             ;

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
		vscode.commands.registerCommand('awacode.csharp.manageTools', async (rawArg          ) => {
			const arg = (rawArg && typeof rawArg === 'object' ? rawArg : undefined)                                            ;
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

			let configuredTool                = null;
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

Object.defineProperty(exports, "DotnetDebugManager", { enumerable: true, get: () => DotnetDebugManager });
Object.defineProperty(exports, "registerDebugAndToolingCommands", { enumerable: true, get: () => registerDebugAndToolingCommands });

};

__awaModules["src/extension.ts"] = function(module, exports, require) {
// Flagship AwA C# (.NET & Roslyn — Dev Kit Edition) v0.3.0 entry point (`awacode.csharp`).
// 100% open-source MIT, zero external runtime dependencies.
// Compatible with both AwA.Code (MIT Code OSS 1.150.0 Host) and Visual Studio Code.

const vscodeModule = __awaRequire("vscode");
const { registerDoctorCommands } = __awaRequire("src/commands/doctorCommand.ts");
const { parseDotnetTestOutput, parseMsBuildOutput, registerDotnetCliCommands, validateNuGetPackageId } = __awaRequire("src/commands/dotnetCliCommands.ts");
const { registerNuGetCommands } = __awaRequire("src/commands/nugetCommands.ts");
const { ITEM_TEMPLATES, PROJECT_TEMPLATES, registerProjectCommands, renderCSharpItemTemplate } = __awaRequire("src/commands/projectCommands.ts");
const { addProjectToSlnxXml, buildEmptySlnContent, buildEmptySlnxXml, buildStandardCSharpEditorConfig, BUILTIN_DOTNET_TEMPLATES, discoverDotnetTemplates, parseDotnetNewListOutput, registerProjectWizardCommands, removeProjectFromSlnxXml, validateDotnetProjectOrSolutionName } = __awaRequire("src/commands/projectWizardCommands.ts");
const { registerRefactorCommands } = __awaRequire("src/commands/refactorCommands.ts");
const { buildLaunchJson, buildTasksJson, registerSolutionCommands } = __awaRequire("src/commands/solutionCommands.ts");
const { registerDebugAndToolingCommands } = __awaRequire("src/debug/dotnetDebugManager.ts");
const { CONFIG_SECTION, createHostRuntime } = __awaRequire("src/host/vscodeSafe.ts");
                                                                         
const { compareNuGetVersions, discoverNuGetConfigSources, fetchNuGetPackageVersions, parseNuGetConfig, removeCpmPackageVersion, removeCsprojPackageReference, searchNuGetPackages, upsertCpmPackageVersion, upsertCsprojPackageReference } = __awaRequire("src/nuget/nugetClient.ts");
const { addMissingUsingText, BCL_TYPE_TO_NAMESPACE, convertNamespaceStyleText, extractInterfaceText, generateConstructorText, generateXmlDocText, implementInterfaceText, organizeUsingsText, toggleAsyncMethodText } = __awaRequire("src/refactor/csharpRefactorEngine.ts");
const { buildDoctorReport, detectCSharpTooling, parseNetCoreDbgVersion } = __awaRequire("src/server/serverDetector.ts");
const { loadProjectAssetsGraph, parseProjectAssetsJson } = __awaRequire("src/solution/assetsGraphParser.ts");
const { loadProjectLaunchSettings, parseLaunchSettingsJson, splitCommandLineArgs, stripJsonCommentsAndTrailingCommas } = __awaRequire("src/solution/launchSettingsParser.ts");
const { parseCsproj, parseDirectoryBuildProps, parseDirectoryPackagesProps, parseGlobalJson, parseSln, parseSlnx } = __awaRequire("src/solution/solutionParser.ts");
const { CSharpWorkspaceModel } = __awaRequire("src/solution/workspaceModel.ts");
const { registerTestCodeLens } = __awaRequire("src/testing/testCodeLensProvider.ts");
const { discoverTestsInSource, discoverTestsInWorkspace, parseDotnetListTestsOutput, reconcileWithDotnetListTests } = __awaRequire("src/testing/testDiscovery.ts");
const { CSharpTestManager, registerTestCommands } = __awaRequire("src/testing/testRunner.ts");
const { parseStackTraceFrames, parseTrxDurationMs, parseTrxXml } = __awaRequire("src/testing/trxParser.ts");
const { extractIdentifierAtPosition, maskCommentsAndStrings, parseCSharpDocument } = __awaRequire("src/utils/csharpAstLite.ts");
const { resolveCSharpNamespace, sanitizeNamespaceSegment, validateCSharpItemName } = __awaRequire("src/utils/namespaceResolver.ts");
const { registerSolutionExplorerView } = __awaRequire("src/views/solutionExplorerProvider.ts");
const { CSharpStatusBarManager } = __awaRequire("src/views/statusBarManager.ts");
const { registerTestExplorerView } = __awaRequire("src/views/testExplorerProvider.ts");

let activeRuntime                     = null;

const REGISTERED_COMMANDS = [
	'awacode.csharp.organizeUsings',
	'awacode.csharp.convertNamespaceStyle',
	'awacode.csharp.generateConstructor',
	'awacode.csharp.generateXmlDoc',
	'awacode.csharp.extractInterface',
	'awacode.csharp.implementInterface',
	'awacode.csharp.addMissingUsing',
	'awacode.csharp.toggleAsyncMethod',
	'awacode.csharp.newItem',
	'awacode.csharp.newProject',
	'awacode.csharp.newSolution',
	'awacode.csharp.addProjectToSolution',
	'awacode.csharp.removeProjectFromSolution',
	'awacode.csharp.generateEditorConfig',
	'awacode.csharp.selectSolution',
	'awacode.csharp.inspectSolution',
	'awacode.csharp.selectConfiguration',
	'awacode.csharp.generateAssets',
	'awacode.csharp.dotnetBuild',
	'awacode.csharp.dotnetTest',
	'awacode.csharp.dotnetRestore',
	'awacode.csharp.dotnetClean',
	'awacode.csharp.dotnetFormat',
	'awacode.csharp.addPackage',
	'awacode.csharp.addProjectReference',
	'awacode.csharp.doctor',
	'awacode.csharp.selectLanguageServer',
	'awacode.csharp.inspectPackages',
	'awacode.csharp.solutionExplorer.refresh',
	'awacode.csharp.solutionExplorer.openFile',
	'awacode.csharp.solutionExplorer.openProjectFile',
	'awacode.csharp.solutionExplorer.buildProject',
	'awacode.csharp.solutionExplorer.rebuildProject',
	'awacode.csharp.solutionExplorer.cleanProject',
	'awacode.csharp.solutionExplorer.runProject',
	'awacode.csharp.test.discover',
	'awacode.csharp.test.runAll',
	'awacode.csharp.test.runProject',
	'awacode.csharp.test.runAtCursor',
	'awacode.csharp.test.runFailed',
	'awacode.csharp.test.debugAtCursor',
	'awacode.csharp.test.goToTest',
	'awacode.csharp.test.openStackFrame',
	'awacode.csharp.nuget.searchAndInstall',
	'awacode.csharp.nuget.checkOutdated',
	'awacode.csharp.nuget.removePackage',
	'awacode.csharp.setStartupProject',
	'awacode.csharp.selectLaunchProfile',
	'awacode.csharp.hotReload',
	'awacode.csharp.manageTools',
]         ;

function activate(context                  ) {
	const vscode = vscodeModule                        ;
	const runtime = createHostRuntime(vscode, context);
	activeRuntime = runtime;

	const workspaceModel = new CSharpWorkspaceModel();
	const statusBar = new CSharpStatusBarManager(runtime);
	context.subscriptions.push({ dispose: () => statusBar.dispose() });

	// Register Solution Explorer TreeView ("C# 项目详细信息")
	const solutionExplorer = registerSolutionExplorerView(runtime, workspaceModel);

	const refreshWorkspaceViews = () => {
		const snap = solutionExplorer.provider.refresh();
		statusBar.updateFromWorkspace(snap);
	};

	// Register Zero-Config Debug Provider (awa-coreclr / netcoredbg), Hot Reload & Tooling Manager
	const debugSetup = registerDebugAndToolingCommands(runtime, workspaceModel, refreshWorkspaceViews);

	// Register Test Explorer TreeView, TRX Runner & Test CodeLens
	const testManager = new CSharpTestManager(runtime, workspaceModel);
	const testExplorer = registerTestExplorerView(runtime, testManager);
	const testCodeLens = registerTestCodeLens(runtime, workspaceModel, testManager);
	registerTestCommands(runtime, workspaceModel, testManager, (proj, fqn) =>
		debugSetup.manager.buildTestDebugConfiguration(proj, fqn)
	);

	// Register NuGet v3 Search/Outdated/CPM-Aware Package Manager
	registerNuGetCommands(runtime, workspaceModel, refreshWorkspaceViews);

	// Register .NET Project & Solution Scaffolding Wizard + .editorconfig generator
	registerProjectWizardCommands(runtime, workspaceModel, refreshWorkspaceViews);

	// Register core refactoring, item scaffolding, solution, CLI, and Doctor commands
	registerRefactorCommands(runtime, workspaceModel);
	registerProjectCommands(runtime, workspaceModel);
	registerSolutionCommands(runtime, workspaceModel, snap => {
		statusBar.updateFromWorkspace(snap);
		solutionExplorer.provider.refresh();
	});
	registerDotnetCliCommands(runtime, workspaceModel, (errors, warnings) => {
		statusBar.updateDiagnostics(errors, warnings);
	});
	registerDoctorCommands(runtime, workspaceModel, report => {
		statusBar.updateFromDoctor(report);
	});

	// React cleanly to configuration changes
	try {
		if (typeof vscode.workspace?.onDidChangeConfiguration === 'function') {
			context.subscriptions.push(
				vscode.workspace.onDidChangeConfiguration(evt => {
					if (evt.affectsConfiguration(CONFIG_SECTION)) {
						const settings = runtime.getSettings();
						runtime.log(`Configuration updated: backend=${settings.serverBackend}, config=${settings.buildConfiguration}`);
						refreshWorkspaceViews();
					}
				})
			);
		}
	} catch {
		// Guard optional config listener transport differences.
	}

	// Initial non-blocking workspace scan + status bar hydration + fast test discovery
	const initialSnap = solutionExplorer.provider.refresh();
	statusBar.updateFromWorkspace(initialSnap);
	if (initialSnap.projects.length > 0) {
		testManager.discoverWorkspaceTests();
	}

	runtime.log(
		`Activated awacode.csharp v0.3.0 (${REGISTERED_COMMANDS.length} commands, ${initialSnap.projects.length} projects, capabilities=${JSON.stringify(runtime.capabilities)}).`
	);

	context.subscriptions.push({
		dispose: () => runtime.dispose(),
	});

	// Rich public API exported to peer extensions and integration tests
	return {
		id: 'awacode.csharp',
		version: '0.3.0',
		commands: [...REGISTERED_COMMANDS],
		capabilities: { ...runtime.capabilities },
		workspaceModel,
		statusBar,
		solutionExplorer: solutionExplorer.provider,
		testExplorer: testExplorer.provider,
		testManager,
		testCodeLens: testCodeLens.provider,
		debugManager: debugSetup.manager,
		getSettings: () => runtime.getSettings(),
		getLogs: () => [...runtime.logs],
		parsers: {
			parseSlnx,
			parseSln,
			parseCsproj,
			parseDirectoryBuildProps,
			parseDirectoryPackagesProps,
			parseGlobalJson,
			parseProjectAssetsJson,
			loadProjectAssetsGraph,
			parseLaunchSettingsJson,
			loadProjectLaunchSettings,
			stripJsonCommentsAndTrailingCommas,
			splitCommandLineArgs,
			parseCSharpDocument,
			maskCommentsAndStrings,
			extractIdentifierAtPosition,
			parseMsBuildOutput,
			parseDotnetTestOutput,
			parseTrxXml,
			parseTrxDurationMs,
			parseStackTraceFrames,
			parseDotnetNewListOutput,
			parseNetCoreDbgVersion,
		},
		namespaceResolver: {
			resolveCSharpNamespace,
			sanitizeNamespaceSegment,
			validateCSharpItemName,
			validateNuGetPackageId,
			validateDotnetProjectOrSolutionName,
		},
		refactor: {
			organizeUsingsText,
			convertNamespaceStyleText,
			generateConstructorText,
			generateXmlDocText,
			extractInterfaceText,
			implementInterfaceText,
			addMissingUsingText,
			toggleAsyncMethodText,
			BCL_TYPE_TO_NAMESPACE,
		},
		testing: {
			discoverTestsInSource,
			discoverTestsInWorkspace,
			parseDotnetListTestsOutput,
			reconcileWithDotnetListTests,
		},
		nuget: {
			parseNuGetConfig,
			discoverNuGetConfigSources,
			searchNuGetPackages,
			fetchNuGetPackageVersions,
			compareNuGetVersions,
			upsertCpmPackageVersion,
			upsertCsprojPackageReference,
			removeCsprojPackageReference,
			removeCpmPackageVersion,
		},
		scaffolding: {
			ITEM_TEMPLATES,
			PROJECT_TEMPLATES,
			BUILTIN_DOTNET_TEMPLATES,
			discoverDotnetTemplates,
			renderCSharpItemTemplate,
			buildTasksJson,
			buildLaunchJson,
			buildEmptySlnxXml,
			buildEmptySlnContent,
			addProjectToSlnxXml,
			removeProjectFromSlnxXml,
			buildStandardCSharpEditorConfig,
		},
		tooling: {
			detectCSharpTooling: () => detectCSharpTooling(runtime.getSettings()),
			runDoctor: () => {
				const settings = runtime.getSettings();
				const snap = workspaceModel.scan(runtime.getWorkspaceRoots(), {
					workspaceState: context.workspaceState,
					defaultSolutionSetting: settings.defaultSolution,
					defaultConfiguration: settings.buildConfiguration,
					defaultTargetFramework: settings.targetFramework,
				});
				const report = buildDoctorReport(detectCSharpTooling(settings), snap);
				statusBar.updateFromDoctor(report);
				return report;
			},
		},
	};
}

function deactivate()       {
	if (activeRuntime) {
		activeRuntime.dispose();
		activeRuntime = null;
	}
}

Object.defineProperty(exports, "REGISTERED_COMMANDS", { enumerable: true, get: () => REGISTERED_COMMANDS });
Object.defineProperty(exports, "activate", { enumerable: true, get: () => activate });
Object.defineProperty(exports, "deactivate", { enumerable: true, get: () => deactivate });

};

__awaModules["src/host/vscodeSafe.ts"] = function(module, exports, require) {
// Cross-host compatibility wrapper ensuring every v0.2.0 C# Dev Kit feature works seamlessly in BOTH
// AwA.Code (MIT Code OSS 1.150.0 Bridge) and original Visual Studio Code without ever throwing
// "Unsupported MainThread RPC" errors for optional UI/TreeView/StatusBar/CodeLens/Debug APIs.

             
	         
	                 
	        
	                   
	                           
	           
	                 
	             
	                 
	              
	      
	              
	             
	           
	           
	          
	                 
	         
	         
	          
                          

const CONFIG_SECTION = 'awacode.csharp';

                                    
	                                                          
	                   
	                                            
	                        
	                       
	                                        
	                        
	                                 
	                               
	                                      
	                             
	                                          
	                                  
	                            
	                                       
	                                  
	             
		                                       
		                                              
		                                                     
		                                  
		                                                  
		                                                 
	  
	                               
	                      
	                   
	                       
	                       
	                              
 

                                   
	                       
	                   
	                   
	                  
	                       
 

                              
	                           
	                                   
	                        
	                                        
	                           
	                                                                            
	                                 
	                                                                                                                                                 
	                              
	                                                                                                            
	                                                                                 
	                                                                                                             
	                                         
	                                                                   
	                                                         
	                                                     
	                                                          
	                                                                                          
	                                                                                                                                                                        
	                                                                                                                                                            
	                                                                                                                                                  
	                                                                 
	                
 

const MAX_LOG_ENTRIES = 600;
const STATE_CONFIG_PREFIX = 'awacode.csharp.override.';

// Zero-dep fallback EventEmitter when running in hosts without vscode.EventEmitter
function createSimpleEventEmitter   ()                  {
	const listeners = new Set                   ();
	return {
		event(listener                   , thisArgs          )             {
			const bound = thisArgs !== undefined ? listener.bind(thisArgs) : listener;
			listeners.add(bound);
			return {
				dispose() {
					listeners.delete(bound);
				},
			};
		},
		fire(data   )       {
			for (const listener of [...listeners]) {
				try {
					listener(data);
				} catch {
					// Keep firing remaining listeners.
				}
			}
		},
		dispose()       {
			listeners.clear();
		},
	};
}

function createHostRuntime(vscode           , context                  )              {
	const logs           = [];
	const ownedDisposables               = [];
	const capabilities                   = {
		outputChannel: false,
		statusBar: false,
		treeViews: false,
		codeLens: false,
		debugProvider: false,
	};

	let outputChannel                           ;
	try {
		if (typeof vscode.window?.createOutputChannel === 'function') {
			outputChannel = vscode.window.createOutputChannel('AwA C# (.NET & Roslyn)');
			capabilities.outputChannel = true;
		}
	} catch {
		outputChannel = undefined;
	}

	function log(message        )       {
		const line = `[AwA C#] ${message}`;
		logs.push(line);
		if (logs.length > MAX_LOG_ENTRIES) {
			logs.shift();
		}
		if (outputChannel) {
			try {
				outputChannel.appendLine(line);
			} catch {
				// Swallow optional UI transport failures cleanly.
			}
		}
	}

	async function notify(level                              , message        )                {
		log(`[${level.toUpperCase()}] ${message}`);
		try {
			if (level === 'error' && typeof vscode.window?.showErrorMessage === 'function') {
				await vscode.window.showErrorMessage(message);
			} else if (level === 'warning' && typeof vscode.window?.showWarningMessage === 'function') {
				await vscode.window.showWarningMessage(message);
			} else if (typeof vscode.window?.showInformationMessage === 'function') {
				await vscode.window.showInformationMessage(message);
			}
		} catch {
			// AwA.Code bridge may not implement MainThreadMessageService; log buffer preserves output.
		}
	}

	function readConfigOrState   (key        , defaultValue   , scope                         = 'workspace')    {
		const stateStore = scope === 'global' ? context.globalState : context.workspaceState;
		const overrideVal = stateStore?.get   (`${STATE_CONFIG_PREFIX}${key}`);
		if (overrideVal !== undefined) {
			return overrideVal;
		}
		try {
			const cfg = vscode.workspace?.getConfiguration?.(CONFIG_SECTION);
			const val = cfg?.get   (key);
			if (val !== undefined) {
				return val;
			}
		} catch {
			// Fallback to default.
		}
		return defaultValue;
	}

	function getSettings()                    {
		const rawBackend = readConfigOrState        ('server.backend', 'auto', 'workspace');
		const serverBackend = (rawBackend === 'roslyn' || rawBackend === 'csharp-ls' || rawBackend === 'custom')
			? rawBackend
			: 'auto';
		const rawTrace = readConfigOrState        ('server.trace', 'off', 'workspace');
		const serverTrace = (rawTrace === 'messages' || rawTrace === 'verbose') ? rawTrace : 'off';
		const rawBuildConfig = readConfigOrState        ('buildConfiguration', 'Debug', 'workspace');
		const buildConfiguration = rawBuildConfig === 'Release' ? 'Release' : 'Debug';

		return {
			serverBackend,
			serverPath: readConfigOrState        ('server.path', '', 'global'),
			serverTrace,
			defaultSolution: readConfigOrState        ('defaultSolution', '', 'workspace'),
			startupProject: readConfigOrState        ('startupProject', '', 'workspace'),
			buildConfiguration,
			targetFramework: readConfigOrState        ('targetFramework', '', 'workspace'),
			useFileScopedNamespaces: Boolean(readConfigOrState         ('useFileScopedNamespaces', true, 'workspace')),
			sortSystemUsingsFirst: Boolean(readConfigOrState         ('sortSystemUsingsFirst', true, 'workspace')),
			removeUnusedUsingsOnOrganize: Boolean(readConfigOrState         ('removeUnusedUsingsOnOrganize', true, 'workspace')),
			insertXmlDocHeaders: Boolean(readConfigOrState         ('insertXmlDocHeaders', true, 'workspace')),
			generateNullChecksInConstructors: Boolean(readConfigOrState         ('generateNullChecksInConstructors', true, 'workspace')),
			enableCodeLensReferences: Boolean(readConfigOrState         ('enableCodeLensReferences', true, 'workspace')),
			enableTestCodeLens: Boolean(readConfigOrState         ('testing.enableCodeLens', true, 'workspace')),
			enableInlayHintsForParameters: Boolean(readConfigOrState         ('enableInlayHintsForParameters', true, 'workspace')),
			enableInlayHintsForTypes: Boolean(readConfigOrState         ('enableInlayHintsForTypes', true, 'workspace')),
			inlayHints: {
				enableInlayHintsForParameters: Boolean(readConfigOrState         ('inlayHints.enableInlayHintsForParameters', true, 'workspace')),
				enableInlayHintsForLiteralParameters: Boolean(readConfigOrState         ('inlayHints.enableInlayHintsForLiteralParameters', true, 'workspace')),
				enableInlayHintsForObjectCreationParameters: Boolean(readConfigOrState         ('inlayHints.enableInlayHintsForObjectCreationParameters', true, 'workspace')),
				enableInlayHintsForTypes: Boolean(readConfigOrState         ('inlayHints.enableInlayHintsForTypes', true, 'workspace')),
				enableInlayHintsForImplicitVariableTypes: Boolean(readConfigOrState         ('inlayHints.enableInlayHintsForImplicitVariableTypes', true, 'workspace')),
				enableInlayHintsForLambdaParameterTypes: Boolean(readConfigOrState         ('inlayHints.enableInlayHintsForLambdaParameterTypes', true, 'workspace')),
			},
			enableRoslynAnalyzers: Boolean(readConfigOrState         ('enableRoslynAnalyzers', true, 'workspace')),
			formatOnSave: Boolean(readConfigOrState         ('formatOnSave', false, 'workspace')),
			dotnetPath: readConfigOrState        ('dotnetPath', '', 'global'),
			netcoredbgPath: readConfigOrState        ('netcoredbgPath', '', 'global'),
			nugetSearchUrl: readConfigOrState        ('nuget.searchUrl', '', 'workspace'),
			nugetFlatContainerUrl: readConfigOrState        ('nuget.flatContainerUrl', '', 'workspace'),
		};
	}

	async function updateSetting(
		key        ,
		value         ,
		scope                         = 'workspace'
	)                                                                       {
		let persistedViaConfig = false;
		let persistedViaState = false;

		const stateStore = scope === 'global' ? context.globalState : context.workspaceState;
		try {
			await stateStore?.update(`${STATE_CONFIG_PREFIX}${key}`, value);
			persistedViaState = true;
		} catch {
			persistedViaState = false;
		}

		try {
			const cfg = vscode.workspace?.getConfiguration?.(CONFIG_SECTION);
			if (typeof cfg?.update === 'function') {
				const target = scope === 'global'
					? (vscode.ConfigurationTarget?.Global ?? 1)
					: (vscode.ConfigurationTarget?.Workspace ?? 2);
				await cfg.update(key, value, target);
				persistedViaConfig = true;
			}
		} catch {
			persistedViaConfig = false;
		}

		return { persistedViaConfig, persistedViaState };
	}

	function getWorkspaceRoots()           {
		const folders = vscode.workspace?.workspaceFolders ?? [];
		const roots           = [];
		for (const f of folders) {
			const fsPath = f?.uri?.fsPath || f?.uri?.path;
			if (fsPath && !roots.includes(fsPath)) {
				roots.push(fsPath);
			}
		}
		return roots;
	}

	async function getActiveDocument(targetUri         )                                                                       {
		if (targetUri) {
			const openDocs = vscode.workspace?.textDocuments ?? [];
			const found = openDocs.find(
				d => d.uri.toString() === targetUri || d.fileName === targetUri || d.uri.fsPath === targetUri
			);
			if (found) {
				const editor = vscode.window?.activeTextEditor?.document.uri.toString() === found.uri.toString()
					? vscode.window.activeTextEditor
					: undefined;
				return { document: found, editor };
			}
			try {
				const uri = targetUri.includes('://') ? vscode.Uri.parse(targetUri) : vscode.Uri.file(targetUri);
				const doc = await vscode.workspace.openTextDocument(uri);
				return { document: doc };
			} catch {
				return undefined;
			}
		}

		const activeEditor = vscode.window?.activeTextEditor;
		if (activeEditor?.document) {
			return { document: activeEditor.document, editor: activeEditor };
		}

		const firstCSharp = (vscode.workspace?.textDocuments ?? []).find(d => d.languageId === 'csharp');
		if (firstCSharp) {
			return { document: firstCSharp };
		}
		return undefined;
	}

	async function applyFullDocumentEdit(document              , newText        )                   {
		const currentText = document.getText();
		if (currentText === newText) {
			return true;
		}
		const lastLineIdx = Math.max(0, document.lineCount - 1);
		const lastLine = document.lineAt(lastLineIdx);
		const start = new vscode.Position(0, 0);
		const end = new vscode.Position(lastLineIdx, lastLine.text.length);
		const fullRange = new vscode.Range(start, end);

		const edit = new vscode.WorkspaceEdit();
		edit.replace(document.uri, fullRange, newText);
		return await vscode.workspace.applyEdit(edit);
	}

	async function openAndShowFile(filePath        , line         )                                                             {
		try {
			const uri = vscode.Uri.file(filePath);
			const doc = await vscode.workspace.openTextDocument(uri);
			let shown = false;
			try {
				const showOptions                          = {};
				if (typeof line === 'number' && line >= 1) {
					const zeroLine = Math.max(0, line - 1);
					const pos = new vscode.Position(zeroLine, 0);
					showOptions.selection = new vscode.Range(pos, pos);
				}
				await vscode.window.showTextDocument(doc, showOptions);
				shown = true;
			} catch {
				shown = false;
			}
			return { opened: true, shown, uri: uri.toString() };
		} catch {
			return { opened: false, shown: false };
		}
	}

	function createEventEmitter   ()                  {
		try {
			if (typeof vscode.EventEmitter === 'function') {
				const emitter = new vscode.EventEmitter   ();
				ownedDisposables.push(emitter);
				return emitter;
			}
		} catch {
			// Fall back to pure JS emitter.
		}
		const fallback = createSimpleEventEmitter   ();
		ownedDisposables.push(fallback);
		return fallback;
	}

	function createTreeItem(label        , collapsibleState = 0)           {
		try {
			if (typeof vscode.TreeItem === 'function') {
				return new vscode.TreeItem(label, collapsibleState);
			}
		} catch {
			// Fall back to plain object matching TreeItem shape.
		}
		return { label, collapsibleState };
	}

	function createThemeColor(id        )                         {
		try {
			if (typeof vscode.ThemeColor === 'function') {
				return new vscode.ThemeColor(id);
			}
		} catch {
			// Fallback.
		}
		return { id };
	}

	function createThemeIcon(id        , colorId         )            {
		const color = colorId ? createThemeColor(colorId) : undefined;
		try {
			if (typeof vscode.ThemeIcon === 'function') {
				return new vscode.ThemeIcon(id, color);
			}
		} catch {
			// Fallback.
		}
		return color ? { id, color } : { id };
	}

	function createCodeLens(range       , command          )           {
		try {
			if (typeof vscode.CodeLens === 'function') {
				return new vscode.CodeLens(range, command);
			}
		} catch {
			// Fallback.
		}
		return { range, command, isResolved: Boolean(command) };
	}

	function safeCreateStatusBarItem(alignment         , priority         )                            {
		try {
			if (typeof vscode.window?.createStatusBarItem === 'function') {
				const item = vscode.window.createStatusBarItem(alignment ?? (vscode.StatusBarAlignment?.Left ?? 1), priority);
				capabilities.statusBar = true;
				ownedDisposables.push(item);
				return item;
			}
		} catch {
			// Gracefully skip on hosts without MainThreadStatusBar.
		}
		return undefined;
	}

	function safeRegisterTreeView   (
		viewId        ,
		provider                     ,
		showCollapseAll = true
	)                                                                       {
		try {
			if (typeof vscode.window?.createTreeView === 'function') {
				const view = vscode.window.createTreeView(viewId, { treeDataProvider: provider, showCollapseAll });
				capabilities.treeViews = true;
				ownedDisposables.push(view);
				return { registered: true, view, disposable: view };
			}
		} catch {
			// Try registerTreeDataProvider fallback below.
		}
		try {
			if (typeof vscode.window?.registerTreeDataProvider === 'function') {
				const disp = vscode.window.registerTreeDataProvider(viewId, provider);
				capabilities.treeViews = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not support MainThreadTreeViews yet; provider still works via public API.
		}
		return { registered: false };
	}

	function safeRegisterCodeLensProvider(
		selector                                       ,
		provider                  
	)                                                   {
		try {
			if (typeof vscode.languages?.registerCodeLensProvider === 'function') {
				const disp = vscode.languages.registerCodeLensProvider(selector, provider);
				capabilities.codeLens = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not support MainThreadLanguageFeatures.$registerCodeLensSupport yet.
		}
		return { registered: false };
	}

	function safeRegisterDebugConfigurationProvider(
		debugType        ,
		provider                            
	)                                                   {
		try {
			if (typeof vscode.debug?.registerDebugConfigurationProvider === 'function') {
				const disp = vscode.debug.registerDebugConfigurationProvider(debugType, provider);
				capabilities.debugProvider = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not support debug provider registration yet.
		}
		return { registered: false };
	}

	async function safeStartDebugging(config                    )                   {
		try {
			if (typeof vscode.debug?.startDebugging === 'function') {
				const folder = vscode.workspace.workspaceFolders?.[0];
				return Boolean(await vscode.debug.startDebugging(folder, config));
			}
		} catch {
			// Host does not support MainThreadDebugService.$startDebugging.
		}
		return false;
	}

	function dispose()       {
		for (const d of ownedDisposables) {
			try {
				d.dispose();
			} catch {
				// Ignore cleanup errors.
			}
		}
		ownedDisposables.length = 0;
		try {
			outputChannel?.dispose();
		} catch {
			// Ignore.
		}
	}

	return {
		vscode,
		context,
		logs,
		capabilities,
		log,
		notify,
		getSettings,
		updateSetting,
		getWorkspaceRoots,
		getActiveDocument,
		applyFullDocumentEdit,
		openAndShowFile,
		createEventEmitter,
		createTreeItem,
		createThemeIcon,
		createThemeColor,
		createCodeLens,
		safeCreateStatusBarItem,
		safeRegisterTreeView,
		safeRegisterCodeLensProvider,
		safeRegisterDebugConfigurationProvider,
		safeStartDebugging,
		dispose,
	};
}

Object.defineProperty(exports, "CONFIG_SECTION", { enumerable: true, get: () => CONFIG_SECTION });
Object.defineProperty(exports, "createSimpleEventEmitter", { enumerable: true, get: () => createSimpleEventEmitter });
Object.defineProperty(exports, "createHostRuntime", { enumerable: true, get: () => createHostRuntime });

};

__awaModules["src/nuget/nugetClient.ts"] = function(module, exports, require) {
// Zero-dependency NuGet v3 HTTP client (built-in Node fetch + AbortController timeout),
// nuget.config source parser, SemVer comparator, and CPM-aware Directory.Packages.props / .csproj editor.

const { existsSync, readFileSync } = __awaRequire("node:fs");
const { join, resolve } = __awaRequire("node:path");

const DEFAULT_NUGET_SEARCH_URL = 'https://azuresearch-usnc.nuget.org/query';
const DEFAULT_NUGET_FLAT_CONTAINER_URL = 'https://api.nuget.org/v3-flatcontainer';

                                   
	             
	            
	                 
 

                                        
	           
	                
	                    
	                  
	                       
	                  
	                   
 

                                           
	           
	                   
	                            
	                                
 

                                     
	                   
	                          
	                   
	                     
	              
	                     
 

function escapeRegex(str        )         {
	return str.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

function parseNuGetConfig(xml        )                     {
	const clean = xml.replace(/<!--[\s\S]*?-->/g, '');
	const sources                     = [];
	const disabled = new Set        ();

	const disabledBlock = clean.match(/<disabledPackageSources>([\s\S]*?)<\/disabledPackageSources>/i);
	if (disabledBlock) {
		const addRe = /<add\b([^>]*?)\/?>/gi;
		let m                        ;
		while ((m = addRe.exec(disabledBlock[1])) !== null) {
			const keyM = m[1].match(/\bkey\s*=\s*"([^"]+)"/i);
			const valM = m[1].match(/\bvalue\s*=\s*"([^"]+)"/i);
			if (keyM && (!valM || valM[1].toLowerCase() === 'true')) {
				disabled.add(keyM[1].toLowerCase());
			}
		}
	}

	const pkgSourcesBlock = clean.match(/<packageSources>([\s\S]*?)<\/packageSources>/i);
	if (pkgSourcesBlock) {
		const tokenRe = /<(clear|add)\b([^>]*?)\/?>/gi;
		let m                        ;
		while ((m = tokenRe.exec(pkgSourcesBlock[1])) !== null) {
			if (m[1].toLowerCase() === 'clear') {
				sources.length = 0;
				continue;
			}
			const keyM = m[2].match(/\bkey\s*=\s*"([^"]+)"/i);
			const valM = m[2].match(/\bvalue\s*=\s*"([^"]+)"/i);
			if (keyM && valM) {
				sources.push({
					name: keyM[1].trim(),
					url: valM[1].trim(),
					enabled: !disabled.has(keyM[1].trim().toLowerCase()),
				});
			}
		}
	}

	return sources;
}

function discoverNuGetConfigSources(workspaceRoots          )                                                             {
	for (const root of workspaceRoots) {
		for (const name of ['nuget.config', 'NuGet.Config', 'NuGet.config']) {
			const candidate = join(resolve(root), name);
			if (existsSync(candidate)) {
				try {
					const parsed = parseNuGetConfig(readFileSync(candidate, 'utf8'));
					if (parsed.length > 0) {
						return { configPath: candidate, sources: parsed };
					}
				} catch {
					// Continue searching.
				}
			}
		}
	}
	return {
		configPath: null,
		sources: [{ name: 'nuget.org', url: 'https://api.nuget.org/v3/index.json', enabled: true }],
	};
}

function isPrereleaseVersion(version        )          {
	return version.includes('-');
}

function compareNuGetVersions(a        , b        )         {
	const [coreA, preA = ''] = a.trim().split('-', 2);
	const [coreB, preB = ''] = b.trim().split('-', 2);
	const numsA = coreA.split('.').map(n => Number.parseInt(n, 10) || 0);
	const numsB = coreB.split('.').map(n => Number.parseInt(n, 10) || 0);
	const len = Math.max(numsA.length, numsB.length);
	for (let i = 0; i < len; i++) {
		const va = numsA[i] ?? 0;
		const vb = numsB[i] ?? 0;
		if (va !== vb) return va - vb;
	}
	if (!preA && !preB) return 0;
	if (!preA) return 1; // Stable > prerelease
	if (!preB) return -1;
	return preA.localeCompare(preB, 'en', { numeric: true, sensitivity: 'base' });
}

function formatDownloadCount(downloads        )         {
	if (downloads >= 1_000_000_000) return `${(downloads / 1_000_000_000).toFixed(1)}B`;
	if (downloads >= 1_000_000) return `${(downloads / 1_000_000).toFixed(1)}M`;
	if (downloads >= 1_000) return `${(downloads / 1_000).toFixed(1)}K`;
	return String(downloads);
}

async function fetchJsonWithTimeout   (url        , timeoutMs = 8000, externalSignal              )             {
	const controller = new AbortController();
	const timer = setTimeout(() => controller.abort(new Error(`Request timed out after ${timeoutMs}ms`)), timeoutMs);
	const onExternalAbort = () => controller.abort(externalSignal?.reason);
	if (externalSignal) {
		if (externalSignal.aborted) {
			clearTimeout(timer);
			throw new Error('Request aborted');
		}
		externalSignal.addEventListener('abort', onExternalAbort, { once: true });
	}
	try {
		const response = await fetch(url, {
			method: 'GET',
			headers: { Accept: 'application/json', 'User-Agent': 'AwA.Code-CSharp/0.2.0' },
			signal: controller.signal,
		});
		if (!response.ok) {
			throw new Error(`HTTP ${response.status} ${response.statusText} from ${url}`);
		}
		return (await response.json())     ;
	} finally {
		clearTimeout(timer);
		if (externalSignal) {
			externalSignal.removeEventListener('abort', onExternalAbort);
		}
	}
}

async function searchNuGetPackages(
	query        ,
	options                     
)                                   {
	const base = (options?.searchUrl?.trim() || DEFAULT_NUGET_SEARCH_URL).replace(/\?+$/, '');
	const url = new URL(base);
	url.searchParams.set('q', query.trim());
	url.searchParams.set('take', String(options?.take ?? 20));
	url.searchParams.set('prerelease', options?.prerelease ? 'true' : 'false');
	url.searchParams.set('semVerLevel', '2.0.0');

	const payload = await fetchJsonWithTimeout  
		              
			            
			                 
			                     
			                            
			                        
			                   
			                                       
		   
	  (url.toString(), options?.timeoutMs ?? 8000, options?.signal);

	return (payload.data ?? [])
		.filter(item => typeof item.id === 'string' && item.id.length > 0)
		.map(item => ({
			id: item.id ,
			version: item.version ?? '',
			description: (item.description ?? '').replace(/\s+/g, ' ').trim(),
			authors: Array.isArray(item.authors)
				? item.authors
				: (typeof item.authors === 'string' ? [item.authors] : []),
			totalDownloads: typeof item.totalDownloads === 'number' ? item.totalDownloads : 0,
			verified: Boolean(item.verified),
			versions: (item.versions ?? []).map(v => v.version ?? '').filter(Boolean),
		}));
}

async function fetchNuGetPackageVersions(
	packageId        ,
	options                     
)                                    {
	const base = (options?.flatContainerUrl?.trim() || DEFAULT_NUGET_FLAT_CONTAINER_URL).replace(/\/+$/, '');
	const lowerId = encodeURIComponent(packageId.trim().toLowerCase());
	const url = `${base}/${lowerId}/index.json`;

	const payload = await fetchJsonWithTimeout                         (
		url,
		options?.timeoutMs ?? 8000,
		options?.signal
	);
	const versions = [...(payload.versions ?? [])].sort(compareNuGetVersions);
	const stable = versions.filter(v => !isPrereleaseVersion(v));
	const latestStable = stable.length > 0 ? stable[stable.length - 1] : null;
	const latestPrerelease = versions.length > 0 ? versions[versions.length - 1] : null;

	return {
		id: packageId.trim(),
		versions,
		latestStable,
		latestPrerelease,
	};
}

// --- CPM-Aware XML Editing Helpers ---

function upsertCpmPackageVersion(
	xml        ,
	packageId        ,
	version        
)                                                                               {
	const eol = xml.includes('\r\n') ? '\r\n' : '\n';
	const escapedId = escapeRegex(packageId);
	const existingRe = new RegExp(
		`(<PackageVersion\\b[^>]*?Include\\s*=\\s*"${escapedId}"[^>]*?Version\\s*=\\s*")([^"]*)("[^>]*?/?>)`,
		'i'
	);

	if (existingRe.test(xml)) {
		let action                          = 'unchanged';
		const next = xml.replace(existingRe, (full, pre, oldVer, post) => {
			if (oldVer === version) return full;
			action = 'updated';
			return `${pre}${version}${post}`;
		});
		return { changed: next !== xml, xml: next, action };
	}

	const newElem = `    <PackageVersion Include="${packageId}" Version="${version}" />`;
	// Insert before </ItemGroup> that contains PackageVersion, or before </Project>
	const itemGroupRe = /(<ItemGroup\b[^>]*>(?:[\s\S]*?<PackageVersion\b[\s\S]*?)?)([ \t]*<\/ItemGroup>)/i;
	if (itemGroupRe.test(xml)) {
		const next = xml.replace(itemGroupRe, `$1${newElem}${eol}$2`);
		return { changed: true, xml: next, action: 'added' };
	}

	const closeProjRe = /([ \t]*<\/Project>)/i;
	if (closeProjRe.test(xml)) {
		const block = `  <ItemGroup>${eol}${newElem}${eol}  </ItemGroup>${eol}`;
		const next = xml.replace(closeProjRe, `${block}$1`);
		return { changed: true, xml: next, action: 'added' };
	}

	return { changed: false, xml, action: 'unchanged' };
}

function upsertCsprojPackageReference(
	xml        ,
	packageId        ,
	version               
)                                                                               {
	const eol = xml.includes('\r\n') ? '\r\n' : '\n';
	const escapedId = escapeRegex(packageId);
	const existingTagRe = new RegExp(
		`<PackageReference\\b[^>]*?Include\\s*=\\s*"${escapedId}"[^>]*/?>`,
		'i'
	);

	if (existingTagRe.test(xml)) {
		let action                          = 'unchanged';
		const next = xml.replace(existingTagRe, tag => {
			if (version === null) {
				// CPM mode: strip inline Version attribute if present
				const stripped = tag.replace(/\s+Version\s*=\s*"[^"]*"/i, '');
				if (stripped !== tag) action = 'updated';
				return stripped;
			}
			if (/\bVersion\s*=\s*"[^"]*"/i.test(tag)) {
				const replaced = tag.replace(/(\bVersion\s*=\s*")([^"]*)(")/i, (full, p1, oldVer, p3) => {
					if (oldVer === version) return full;
					action = 'updated';
					return `${p1}${version}${p3}`;
				});
				return replaced;
			}
			action = 'updated';
			return tag.replace(/\s*\/?>$/, m => ` Version="${version}"${m}`);
		});
		return { changed: next !== xml, xml: next, action };
	}

	const newElem = version === null
		? `    <PackageReference Include="${packageId}" />`
		: `    <PackageReference Include="${packageId}" Version="${version}" />`;

	const pkgGroupRe = /(<ItemGroup\b[^>]*>(?:[\s\S]*?<PackageReference\b[\s\S]*?)?)([ \t]*<\/ItemGroup>)/i;
	if (pkgGroupRe.test(xml)) {
		const next = xml.replace(pkgGroupRe, `$1${newElem}${eol}$2`);
		return { changed: true, xml: next, action: 'added' };
	}

	const closeProjRe = /([ \t]*<\/Project>)/i;
	if (closeProjRe.test(xml)) {
		const block = `  <ItemGroup>${eol}${newElem}${eol}  </ItemGroup>${eol}`;
		const next = xml.replace(closeProjRe, `${block}$1`);
		return { changed: true, xml: next, action: 'added' };
	}

	return { changed: false, xml, action: 'unchanged' };
}

function removeCsprojPackageReference(xml        , packageId        )                                    {
	const escapedId = escapeRegex(packageId);
	const fullElemRe = new RegExp(
		`^[ \\t]*<PackageReference\\b[^>]*?Include\\s*=\\s*"${escapedId}"[^>]*?(?:/>|>[\\s\\S]*?</PackageReference>)[ \\t]*\\r?\\n?`,
		'gim'
	);
	const next = xml.replace(fullElemRe, '');
	return { changed: next !== xml, xml: next };
}

function removeCpmPackageVersion(xml        , packageId        )                                    {
	const escapedId = escapeRegex(packageId);
	const fullElemRe = new RegExp(
		`^[ \\t]*<PackageVersion\\b[^>]*?Include\\s*=\\s*"${escapedId}"[^>]*?(?:/>|>[\\s\\S]*?</PackageVersion>)[ \\t]*\\r?\\n?`,
		'gim'
	);
	const next = xml.replace(fullElemRe, '');
	return { changed: next !== xml, xml: next };
}

Object.defineProperty(exports, "DEFAULT_NUGET_SEARCH_URL", { enumerable: true, get: () => DEFAULT_NUGET_SEARCH_URL });
Object.defineProperty(exports, "DEFAULT_NUGET_FLAT_CONTAINER_URL", { enumerable: true, get: () => DEFAULT_NUGET_FLAT_CONTAINER_URL });
Object.defineProperty(exports, "parseNuGetConfig", { enumerable: true, get: () => parseNuGetConfig });
Object.defineProperty(exports, "discoverNuGetConfigSources", { enumerable: true, get: () => discoverNuGetConfigSources });
Object.defineProperty(exports, "isPrereleaseVersion", { enumerable: true, get: () => isPrereleaseVersion });
Object.defineProperty(exports, "compareNuGetVersions", { enumerable: true, get: () => compareNuGetVersions });
Object.defineProperty(exports, "formatDownloadCount", { enumerable: true, get: () => formatDownloadCount });
Object.defineProperty(exports, "searchNuGetPackages", { enumerable: true, get: () => searchNuGetPackages });
Object.defineProperty(exports, "fetchNuGetPackageVersions", { enumerable: true, get: () => fetchNuGetPackageVersions });
Object.defineProperty(exports, "upsertCpmPackageVersion", { enumerable: true, get: () => upsertCpmPackageVersion });
Object.defineProperty(exports, "upsertCsprojPackageReference", { enumerable: true, get: () => upsertCsprojPackageReference });
Object.defineProperty(exports, "removeCsprojPackageReference", { enumerable: true, get: () => removeCsprojPackageReference });
Object.defineProperty(exports, "removeCpmPackageVersion", { enumerable: true, get: () => removeCpmPackageVersion });

};

__awaModules["src/refactor/csharpRefactorEngine.ts"] = function(module, exports, require) {
// Pure, zero-dependency C# 1..15 refactoring & code generation text transformation engines:
// 1. Organize Usings (sort System.* first, deduplicate, remove provably unused)
// 2. Convert Namespace Style (block-scoped <-> file-scoped)
// 3. Generate Constructor (with optional ArgumentNullException.ThrowIfNull)
// 4. Generate XML Documentation Comment (<summary>, <typeparam>, <param>, <returns>)
// 5. Extract Interface (public members -> I<ClassName> + base list wiring)
// 6. Implement Interface (missing member stubs from workspace/local interfaces)
// 7. Add Missing Using (90+ .NET BCL types + workspace symbol map)
// 8. Toggle Async / Sync Method (void <-> async Task, T <-> async Task<T>)

const { buildLineStarts, detectEol, findEnclosingType, findMatchingBrace, maskCommentsAndStrings, offsetToLine, parseCSharpDocument } = __awaRequire("src/utils/csharpAstLite.ts");

// Comprehensive built-in .NET BCL type-to-namespace catalog (100+ core types)
const BCL_TYPE_TO_NAMESPACE                         = {
	// System
	Action: 'System',
	ArgumentException: 'System',
	ArgumentNullException: 'System',
	ArgumentOutOfRangeException: 'System',
	Array: 'System',
	BitConverter: 'System',
	Buffer: 'System',
	Console: 'System',
	Convert: 'System',
	DateOnly: 'System',
	DateTime: 'System',
	DateTimeOffset: 'System',
	Environment: 'System',
	EventArgs: 'System',
	EventHandler: 'System',
	Exception: 'System',
	Func: 'System',
	GC: 'System',
	Guid: 'System',
	IAsyncDisposable: 'System',
	IComparable: 'System',
	IDisposable: 'System',
	IEquatable: 'System',
	IFormatProvider: 'System',
	InvalidOperationException: 'System',
	Lazy: 'System',
	Math: 'System',
	Memory: 'System',
	NotImplementedException: 'System',
	NotSupportedException: 'System',
	OperatingSystem: 'System',
	Predicate: 'System',
	Random: 'System',
	ReadOnlyMemory: 'System',
	ReadOnlySpan: 'System',
	Span: 'System',
	StringComparer: 'System',
	StringComparison: 'System',
	TimeOnly: 'System',
	TimeProvider: 'System',
	TimeSpan: 'System',
	Uri: 'System',
	Version: 'System',

	// System.Collections.Generic
	Comparer: 'System.Collections.Generic',
	Dictionary: 'System.Collections.Generic',
	EqualityComparer: 'System.Collections.Generic',
	HashSet: 'System.Collections.Generic',
	IAsyncEnumerable: 'System.Collections.Generic',
	ICollection: 'System.Collections.Generic',
	IDictionary: 'System.Collections.Generic',
	IEnumerable: 'System.Collections.Generic',
	IEnumerator: 'System.Collections.Generic',
	IList: 'System.Collections.Generic',
	IReadOnlyCollection: 'System.Collections.Generic',
	IReadOnlyDictionary: 'System.Collections.Generic',
	IReadOnlyList: 'System.Collections.Generic',
	IReadOnlySet: 'System.Collections.Generic',
	KeyNotFoundException: 'System.Collections.Generic',
	KeyValuePair: 'System.Collections.Generic',
	LinkedList: 'System.Collections.Generic',
	List: 'System.Collections.Generic',
	PriorityQueue: 'System.Collections.Generic',
	Queue: 'System.Collections.Generic',
	SortedDictionary: 'System.Collections.Generic',
	SortedSet: 'System.Collections.Generic',
	Stack: 'System.Collections.Generic',

	// System.Collections.Concurrent
	BlockingCollection: 'System.Collections.Concurrent',
	ConcurrentBag: 'System.Collections.Concurrent',
	ConcurrentDictionary: 'System.Collections.Concurrent',
	ConcurrentQueue: 'System.Collections.Concurrent',
	ConcurrentStack: 'System.Collections.Concurrent',

	// System.Collections.Immutable
	ImmutableArray: 'System.Collections.Immutable',
	ImmutableDictionary: 'System.Collections.Immutable',
	ImmutableHashSet: 'System.Collections.Immutable',
	ImmutableList: 'System.Collections.Immutable',

	// System.Collections.Frozen
	FrozenDictionary: 'System.Collections.Frozen',
	FrozenSet: 'System.Collections.Frozen',

	// System.Linq
	Enumerable: 'System.Linq',
	IGrouping: 'System.Linq',
	ILookup: 'System.Linq',
	IOrderedEnumerable: 'System.Linq',
	IQueryable: 'System.Linq',

	// System.Text
	Encoding: 'System.Text',
	Rune: 'System.Text',
	StringBuilder: 'System.Text',

	// System.Text.Json
	JsonDocument: 'System.Text.Json',
	JsonElement: 'System.Text.Json',
	JsonException: 'System.Text.Json',
	JsonSerializer: 'System.Text.Json',
	JsonSerializerOptions: 'System.Text.Json',
	Utf8JsonReader: 'System.Text.Json',
	Utf8JsonWriter: 'System.Text.Json',

	// System.Text.Json.Serialization
	JsonConverter: 'System.Text.Json.Serialization',
	JsonIgnoreAttribute: 'System.Text.Json.Serialization',
	JsonIgnore: 'System.Text.Json.Serialization',
	JsonPropertyName: 'System.Text.Json.Serialization',
	JsonPropertyNameAttribute: 'System.Text.Json.Serialization',
	JsonSerializable: 'System.Text.Json.Serialization',
	JsonSerializerContext: 'System.Text.Json.Serialization',
	JsonSourceGenerationOptions: 'System.Text.Json.Serialization',

	// System.Text.RegularExpressions
	Capture: 'System.Text.RegularExpressions',
	GeneratedRegex: 'System.Text.RegularExpressions',
	Match: 'System.Text.RegularExpressions',
	Regex: 'System.Text.RegularExpressions',
	RegexOptions: 'System.Text.RegularExpressions',

	// System.Threading & System.Threading.Tasks
	CancellationToken: 'System.Threading',
	CancellationTokenSource: 'System.Threading',
	Interlocked: 'System.Threading',
	Lock: 'System.Threading',
	ManualResetEventSlim: 'System.Threading',
	PeriodicTimer: 'System.Threading',
	ReaderWriterLockSlim: 'System.Threading',
	SemaphoreSlim: 'System.Threading',
	Thread: 'System.Threading',
	Channel: 'System.Threading.Channels',
	ChannelReader: 'System.Threading.Channels',
	ChannelWriter: 'System.Threading.Channels',
	Parallel: 'System.Threading.Tasks',
	Task: 'System.Threading.Tasks',
	TaskCompletionSource: 'System.Threading.Tasks',
	ValueTask: 'System.Threading.Tasks',

	// System.IO
	BinaryReader: 'System.IO',
	BinaryWriter: 'System.IO',
	Directory: 'System.IO',
	DirectoryInfo: 'System.IO',
	File: 'System.IO',
	FileInfo: 'System.IO',
	FileMode: 'System.IO',
	FileStream: 'System.IO',
	IOException: 'System.IO',
	MemoryStream: 'System.IO',
	Path: 'System.IO',
	Stream: 'System.IO',
	StreamReader: 'System.IO',
	StreamWriter: 'System.IO',
	TextReader: 'System.IO',
	TextWriter: 'System.IO',

	// System.Net & System.Net.Http
	HttpClient: 'System.Net.Http',
	HttpContent: 'System.Net.Http',
	HttpMethod: 'System.Net.Http',
	HttpRequestException: 'System.Net.Http',
	HttpRequestMessage: 'System.Net.Http',
	HttpResponseMessage: 'System.Net.Http',
	StringContent: 'System.Net.Http',
	HttpStatusCode: 'System.Net',
	IPAddress: 'System.Net',
	IPEndPoint: 'System.Net',

	// System.Diagnostics
	Activity: 'System.Diagnostics',
	Debug: 'System.Diagnostics',
	Debugger: 'System.Diagnostics',
	Process: 'System.Diagnostics',
	ProcessStartInfo: 'System.Diagnostics',
	Stopwatch: 'System.Diagnostics',
	Trace: 'System.Diagnostics',
	NotNullWhen: 'System.Diagnostics.CodeAnalysis',
	MaybeNullWhen: 'System.Diagnostics.CodeAnalysis',
	DynamicallyAccessedMembers: 'System.Diagnostics.CodeAnalysis',

	// System.Globalization & Security & Xml & Reflection & Interop
	CultureInfo: 'System.Globalization',
	NumberStyles: 'System.Globalization',
	Assembly: 'System.Reflection',
	MethodInfo: 'System.Reflection',
	PropertyInfo: 'System.Reflection',
	RuntimeInformation: 'System.Runtime.InteropServices',
	Marshal: 'System.Runtime.InteropServices',
	HashAlgorithmName: 'System.Security.Cryptography',
	IncrementalHash: 'System.Security.Cryptography',
	RandomNumberGenerator: 'System.Security.Cryptography',
	SHA256: 'System.Security.Cryptography',
	XmlDocument: 'System.Xml',
	XmlReader: 'System.Xml',
	XAttribute: 'System.Xml.Linq',
	XDocument: 'System.Xml.Linq',
	XElement: 'System.Xml.Linq',
	XName: 'System.Xml.Linq',

	// Testing & DI & Logging & AwAUI
	Assert: 'Xunit',
	Fact: 'Xunit',
	InlineData: 'Xunit',
	Theory: 'Xunit',
	IServiceCollection: 'Microsoft.Extensions.DependencyInjection',
	IServiceProvider: 'Microsoft.Extensions.DependencyInjection',
	ILogger: 'Microsoft.Extensions.Logging',
	ILoggerFactory: 'Microsoft.Extensions.Logging',
	LogLevel: 'Microsoft.Extensions.Logging',
	LoggerMessage: 'Microsoft.Extensions.Logging',
	IConfiguration: 'Microsoft.Extensions.Configuration',
	ComponentBase: 'AwAUI.Components',
	Parameter: 'AwAUI.Components',
};

// Known identifiers & extension methods per BCL namespace for provably-unused detection
const KNOWN_NAMESPACE_MEMBERS                           = {
	'System.Linq': [
		'Where', 'Select', 'SelectMany', 'First', 'FirstOrDefault', 'Single', 'SingleOrDefault',
		'Last', 'LastOrDefault', 'Any', 'All', 'Count', 'LongCount', 'Sum', 'Min', 'Max', 'Average',
		'OrderBy', 'OrderByDescending', 'ThenBy', 'ThenByDescending', 'GroupBy', 'Distinct', 'DistinctBy',
		'ToList', 'ToArray', 'ToDictionary', 'ToHashSet', 'ToLookup', 'Skip', 'Take', 'TakeWhile', 'SkipWhile',
		'Concat', 'Union', 'Intersect', 'Except', 'Zip', 'Aggregate', 'OfType', 'Cast', 'Contains', 'SequenceEqual',
		'Enumerable', 'IQueryable', 'IGrouping', 'ILookup', 'IOrderedEnumerable',
	],
};

// Populate KNOWN_NAMESPACE_MEMBERS from BCL_TYPE_TO_NAMESPACE automatically
for (const [typeName, ns] of Object.entries(BCL_TYPE_TO_NAMESPACE)) {
	if (!KNOWN_NAMESPACE_MEMBERS[ns]) {
		KNOWN_NAMESPACE_MEMBERS[ns] = [];
	}
	if (!KNOWN_NAMESPACE_MEMBERS[ns].includes(typeName)) {
		KNOWN_NAMESPACE_MEMBERS[ns].push(typeName);
	}
}

const VALUE_TYPES = new Set([
	'bool', 'byte', 'sbyte', 'char', 'decimal', 'double', 'float',
	'int', 'uint', 'long', 'ulong', 'short', 'ushort', 'nint', 'nuint',
	'Guid', 'DateTime', 'DateTimeOffset', 'DateOnly', 'TimeOnly', 'TimeSpan',
	'CancellationToken', 'Index', 'Range',
]);

function isSystemNamespace(target        )          {
	return target === 'System' || target.startsWith('System.');
}

function compareUsings(a                      , b                      , sortSystemFirst         )         {
	// Group order: 0 = global normal, 1 = normal, 2 = static, 3 = alias
	const groupOf = (u                      )         => {
		const globalOffset = u.isGlobal ? 0 : 4;
		if (u.alias) return globalOffset + 3;
		if (u.isStatic) return globalOffset + 2;
		return globalOffset + 1;
	};
	const ga = groupOf(a);
	const gb = groupOf(b);
	if (ga !== gb) return ga - gb;

	if (!a.alias && !b.alias && sortSystemFirst) {
		const aSys = isSystemNamespace(a.target);
		const bSys = isSystemNamespace(b.target);
		if (aSys !== bSys) return aSys ? -1 : 1;
	}

	const keyA = a.alias ? `${a.alias}=${a.target}` : a.target;
	const keyB = b.alias ? `${b.alias}=${b.target}` : b.target;
	return keyA.localeCompare(keyB, 'en', { sensitivity: 'base' });
}

function formatUsingDirective(u                      )         {
	const parts           = [];
	if (u.isGlobal) parts.push('global');
	parts.push('using');
	if (u.isStatic) parts.push('static');
	if (u.alias) {
		parts.push(`${u.alias} = ${u.target};`);
	} else {
		parts.push(`${u.target};`);
	}
	return parts.join(' ');
}

function isUsingProvablyUnused(
	u                      ,
	codeIdentifiers             ,
	workspaceNamespaceTypes                           
)          {
	if (u.isGlobal || u.isStatic) {
		return false;
	}
	if (u.alias) {
		return !codeIdentifiers.has(u.alias);
	}
	const knownBcl = KNOWN_NAMESPACE_MEMBERS[u.target];
	if (knownBcl) {
		const lastSeg = u.target.split('.').pop() ?? '';
		if (lastSeg && codeIdentifiers.has(lastSeg)) return false;
		return !knownBcl.some(sym => codeIdentifiers.has(sym));
	}
	if (workspaceNamespaceTypes && workspaceNamespaceTypes.has(u.target)) {
		const typesInNs = workspaceNamespaceTypes.get(u.target) ;
		const lastSeg = u.target.split('.').pop() ?? '';
		if (lastSeg && codeIdentifiers.has(lastSeg)) return false;
		for (const t of typesInNs) {
			if (codeIdentifiers.has(t)) return false;
		}
		return true;
	}
	return false;
}

                                       
	                 
	             
	                  
	                     
	                        
 

function organizeUsingsText(
	source        ,
	options    
		                          
		                       
		                                                   
	 
)                       {
	const doc = parseCSharpDocument(source);
	if (doc.usings.length === 0) {
		return { changed: false, text: source, keptCount: 0, removedCount: 0, removedUsings: [] };
	}

	const sortSystemFirst = options?.sortSystemFirst ?? true;
	const removeUnused = options?.removeUnused ?? true;

	// Only reorganize contiguous top-level header usings (those appearing before the first type decl)
	const firstTypeOffset = doc.types.length > 0 ? doc.types[0].headerOffsetStart : source.length;
	const headerUsings = doc.usings.filter(u => u.offsetStart < firstTypeOffset);
	if (headerUsings.length === 0) {
		return { changed: false, text: source, keptCount: 0, removedCount: 0, removedUsings: [] };
	}

	const seenKeys = new Set        ();
	const kept                         = [];
	const removedUsings           = [];

	for (const u of headerUsings) {
		const dedupKey = `${u.isGlobal ? 'g:' : ''}${u.isStatic ? 's:' : ''}${u.alias ?? ''}=${u.target}`;
		if (seenKeys.has(dedupKey)) {
			removedUsings.push(u.raw);
			continue;
		}
		seenKeys.add(dedupKey);
		if (removeUnused && isUsingProvablyUnused(u, doc.codeIdentifiers, options?.workspaceNamespaceTypes)) {
			removedUsings.push(u.raw);
			continue;
		}
		kept.push(u);
	}

	kept.sort((a, b) => compareUsings(a, b, sortSystemFirst));

	const lines = source.split(/\r?\n/);
	const usingLineSet = new Set        ();
	let firstUsingLine = Infinity;
	for (const u of headerUsings) {
		for (let l = u.lineStart; l <= u.lineEnd; l++) {
			usingLineSet.add(l);
			if (l < firstUsingLine) firstUsingLine = l;
		}
	}

	const indent = (lines[firstUsingLine] ?? '').match(/^[ \t]*/)?.[0] ?? '';
	const formatted = kept.map(u => `${indent}${formatUsingDirective(u)}`);

	const resultLines           = [];
	let inserted = false;
	for (let i = 0; i < lines.length; i++) {
		if (usingLineSet.has(i)) {
			if (!inserted) {
				resultLines.push(...formatted);
				inserted = true;
			}
			continue;
		}
		// Avoid leaving extra leading blank lines if all usings were removed
		if (formatted.length === 0 && inserted && resultLines.length === firstUsingLine && lines[i].trim() === '') {
			continue;
		}
		resultLines.push(lines[i]);
	}

	const newText = resultLines.join(doc.eol);
	return {
		changed: newText !== source,
		text: newText,
		keptCount: kept.length,
		removedCount: removedUsings.length,
		removedUsings,
	};
}

                                         
	                 
	             
	                                                   
	                                                 
	                             
 

function convertNamespaceStyleText(source        )                         {
	const doc = parseCSharpDocument(source);
	const ns = doc.namespaceDecl;
	if (!ns) {
		return { changed: false, text: source, fromStyle: 'none', toStyle: 'none', namespaceName: null };
	}

	const lines = source.split(/\r?\n/);

	if (ns.kind === 'block-scoped' && ns.openBraceOffset !== null && ns.closeBraceLine !== null) {
		const openBraceLine = offsetToLine(buildLineStarts(source), ns.openBraceOffset);
		const nsIndent = (lines[ns.lineStart] ?? '').match(/^[ \t]*/)?.[0] ?? '';

		const before = lines.slice(0, ns.lineStart);
		const bodyRaw = lines.slice(openBraceLine + 1, ns.closeBraceLine);
		const after = lines.slice(ns.closeBraceLine + 1);

		const dedentedBody = bodyRaw.map(line => {
			if (line.trim().length === 0) return '';
			if (line.startsWith('    ')) return line.slice(4);
			if (line.startsWith('\t')) return line.slice(1);
			return line.replace(/^ {1,4}/, '');
		});

		// Trim leading blank lines directly after `{` and trailing blank lines directly before `}`
		while (dedentedBody.length > 0 && dedentedBody[0].trim() === '') dedentedBody.shift();
		while (dedentedBody.length > 0 && dedentedBody[dedentedBody.length - 1].trim() === '') dedentedBody.pop();

		const outLines = [
			...before,
			`${nsIndent}namespace ${ns.name};`,
			...(dedentedBody.length > 0 ? ['', ...dedentedBody] : []),
			...after,
		];
		const newText = outLines.join(doc.eol);
		return {
			changed: newText !== source,
			text: newText,
			fromStyle: 'block-scoped',
			toStyle: 'file-scoped',
			namespaceName: ns.name,
		};
	}

	if (ns.kind === 'file-scoped') {
		const nsIndent = (lines[ns.lineStart] ?? '').match(/^[ \t]*/)?.[0] ?? '';
		const before = lines.slice(0, ns.lineStart);
		const bodyRaw = lines.slice(ns.lineEnd + 1);

		// Preserve trailing empty line if source ends with newline
		const hasTrailingNewline = source.endsWith('\n');
		if (hasTrailingNewline && bodyRaw.length > 0 && bodyRaw[bodyRaw.length - 1] === '') {
			bodyRaw.pop();
		}
		while (bodyRaw.length > 0 && bodyRaw[0].trim() === '') bodyRaw.shift();
		while (bodyRaw.length > 0 && bodyRaw[bodyRaw.length - 1].trim() === '') bodyRaw.pop();

		const indentedBody = bodyRaw.map(line => (line.trim().length === 0 ? '' : `    ${line}`));
		const outLines = [
			...before,
			`${nsIndent}namespace ${ns.name}`,
			`${nsIndent}{`,
			...indentedBody,
			`${nsIndent}}`,
		];
		if (hasTrailingNewline) outLines.push('');

		const newText = outLines.join(doc.eol);
		return {
			changed: newText !== source,
			text: newText,
			fromStyle: 'file-scoped',
			toStyle: 'block-scoped',
			namespaceName: ns.name,
		};
	}

	return { changed: false, text: source, fromStyle: 'none', toStyle: 'none', namespaceName: null };
}

function toCamelParamName(memberName        )         {
	let cleaned = memberName.replace(/^(?:m_|s_|_)+/, '');
	if (!cleaned) cleaned = 'value';
	return cleaned[0].toLowerCase() + cleaned.slice(1);
}

function isNonNullableReferenceType(typeName        )          {
	const trimmed = typeName.trim();
	if (trimmed.endsWith('?')) return false;
	const base = trimmed.replace(/<.*>$/, '').replace(/\[\]$/, '').split('.').pop() ?? trimmed;
	if (trimmed.endsWith('[]')) return true;
	return !VALUE_TYPES.has(base);
}

                                            
	                 
	             
	                        
	                      
 

function generateConstructorText(
	source        ,
	options    
		                    
		                               
		                             
	 
)                            {
	const doc = parseCSharpDocument(source);
	const targetType = findEnclosingType(doc, options?.cursorLine ?? 0);
	if (!targetType || targetType.openBraceOffset === null || targetType.closeBraceOffset === null) {
		return { changed: false, text: source, typeName: null, memberNames: [] };
	}

	const eligible = targetType.members.filter(
		m => (m.kind === 'field' || m.kind === 'property') && !m.isStatic
	);
	const chosen = options?.selectedMemberNames
		? eligible.filter(m => options.selectedMemberNames .includes(m.name))
		: eligible;

	if (chosen.length === 0) {
		return { changed: false, text: source, typeName: targetType.name, memberNames: [] };
	}

	const memberIndent = `${targetType.indent}    `;
	const bodyIndent = `${memberIndent}    `;
	const emitNullChecks = options?.generateNullChecks ?? true;

	const paramDecls           = [];
	const nullChecks           = [];
	const assignments           = [];

	for (const mem of chosen) {
		const paramName = toCamelParamName(mem.name);
		paramDecls.push(`${mem.type} ${paramName}`);
		if (emitNullChecks && isNonNullableReferenceType(mem.type)) {
			nullChecks.push(`${bodyIndent}ArgumentNullException.ThrowIfNull(${paramName});`);
		}
		const lhs = mem.name === paramName ? `this.${mem.name}` : mem.name;
		assignments.push(`${bodyIndent}${lhs} = ${paramName};`);
	}

	const ctorLines = [
		`${memberIndent}public ${targetType.name}(${paramDecls.join(', ')})`,
		`${memberIndent}{`,
		...nullChecks,
		...assignments,
		`${memberIndent}}`,
	];

	const lines = source.split(/\r?\n/);
	const lineStarts = buildLineStarts(source);
	const openLine = offsetToLine(lineStarts, targetType.openBraceOffset);
	const lastFieldOrPropLine = chosen.reduce((max, m) => Math.max(max, m.lineEnd), openLine);
	const insertAt = Math.min(lines.length, lastFieldOrPropLine + 1);

	const outLines = [
		...lines.slice(0, insertAt),
		'',
		...ctorLines,
		...lines.slice(insertAt),
	];

	return {
		changed: true,
		text: outLines.join(doc.eol),
		typeName: targetType.name,
		memberNames: chosen.map(m => m.name),
	};
}

                                       
	                 
	             
	                          
	                          
 

function generateXmlDocText(source        , cursorLine = 0)                       {
	const doc = parseCSharpDocument(source);
	const lines = source.split(/\r?\n/);

	// Find closest type or member at or below cursorLine
	                  
		             
		             
		                  
		               
		                         
		                                                  
		                          
	  

	const candidates              = [];
	for (const t of doc.types) {
		candidates.push({
			kind: t.kind,
			name: t.name,
			lineStart: t.lineStart,
			indent: t.indent,
			typeParameters: t.typeParameters,
			parameters: [],
			returnType: null,
		});
		for (const mem of t.members) {
			candidates.push({
				kind: mem.kind,
				name: mem.name,
				lineStart: mem.lineStart,
				indent: mem.indent,
				typeParameters: mem.typeParameters,
				parameters: mem.parameters.map(p => ({ name: p.name, type: p.type })),
				returnType: mem.kind === 'method' ? mem.type : null,
			});
		}
	}

	candidates.sort((a, b) => a.lineStart - b.lineStart);
	const target = candidates.find(c => c.lineStart >= cursorLine)
		?? candidates.filter(c => c.lineStart <= cursorLine).pop();

	if (!target) {
		return { changed: false, text: source, targetKind: null, targetName: null };
	}

	// Walk upward past attribute lines `[Fact]` so XML doc goes above attributes
	let insertLine = target.lineStart;
	while (insertLine > 0 && /^\s*\[/.test(lines[insertLine - 1])) {
		insertLine--;
	}
	if (insertLine > 0 && /^\s*\/\/\//.test(lines[insertLine - 1])) {
		return { changed: false, text: source, targetKind: target.kind, targetName: target.name };
	}

	const summaryText = target.kind === 'constructor'
		? `Initializes a new instance of the <see cref="${target.name}"/> class.`
		: `Represents or performs <c>${target.name}</c>.`;

	const docLines           = [
		`${target.indent}/// <summary>`,
		`${target.indent}/// ${summaryText}`,
		`${target.indent}/// </summary>`,
	];

	for (const tp of target.typeParameters) {
		docLines.push(`${target.indent}/// <typeparam name="${tp}">Type parameter ${tp}.</typeparam>`);
	}
	for (const param of target.parameters) {
		docLines.push(`${target.indent}/// <param name="${param.name}">The ${param.name} parameter.</param>`);
	}
	if (target.returnType && target.returnType !== 'void') {
		const isVoidTask = target.returnType === 'Task' || target.returnType === 'ValueTask';
		docLines.push(
			`${target.indent}/// <returns>${isVoidTask ? 'A task representing the asynchronous operation.' : `The resulting <see cref="${target.returnType.replace(/<.*>/, '')}"/> value.`}</returns>`
		);
	}

	const outLines = [
		...lines.slice(0, insertLine),
		...docLines,
		...lines.slice(insertLine),
	];

	return {
		changed: true,
		text: outLines.join(doc.eol),
		targetKind: target.kind,
		targetName: target.name,
	};
}

                                         
	                 
	             
	                             
	                             
	                           
 

function extractInterfaceText(
	source        ,
	cursorLine = 0,
	options                             
)                         {
	const doc = parseCSharpDocument(source);
	const targetType = findEnclosingType(doc, cursorLine);
	if (!targetType || targetType.kind === 'interface' || targetType.kind === 'enum') {
		return { changed: false, text: source, interfaceName: null, interfaceCode: null, extractedMembers: [] };
	}

	const publicMembers = targetType.members.filter(
		m => m.isPublic && !m.isStatic && (m.kind === 'method' || m.kind === 'property' || m.kind === 'event')
	);
	if (publicMembers.length === 0) {
		return { changed: false, text: source, interfaceName: null, interfaceCode: null, extractedMembers: [] };
	}

	const genericSuffix = targetType.typeParameters.length > 0
		? `<${targetType.typeParameters.join(', ')}>`
		: '';
	const interfaceName = options?.interfaceName || `I${targetType.name}`;
	const fullInterfaceRef = `${interfaceName}${genericSuffix}`;
	const memberIndent = `${targetType.indent}    `;

	const interfaceLines = [
		`${targetType.indent}public interface ${fullInterfaceRef}`,
		`${targetType.indent}{`,
		...publicMembers.map(m => `${memberIndent}${m.signature}`),
		`${targetType.indent}}`,
	];
	const interfaceCode = interfaceLines.join(doc.eol);

	// Wire `: I<ClassName>` into the class header if not already present
	const alreadyImplements = targetType.baseTypes.some(
		b => b.replace(/<.*>$/, '').trim() === interfaceName
	);

	let updatedSource = source;
	if (!alreadyImplements) {
		const headerChunk = source.slice(targetType.headerOffsetStart, targetType.headerOffsetEnd);
		const braceIdx = headerChunk.lastIndexOf('{');
		if (braceIdx >= 0) {
			const beforeBrace = headerChunk.slice(0, braceIdx).replace(/\s+$/, '');
			const trailingWs = headerChunk.slice(beforeBrace.length, braceIdx);
			let patchedHeader        ;
			if (targetType.baseTypes.length > 0) {
				patchedHeader = `${beforeBrace}, ${fullInterfaceRef}${trailingWs}{`;
			} else {
				patchedHeader = `${beforeBrace} : ${fullInterfaceRef}${trailingWs}{`;
			}
			updatedSource = source.slice(0, targetType.headerOffsetStart)
				+ patchedHeader
				+ source.slice(targetType.headerOffsetEnd);
		}
	}

	// Insert interface declaration above the target type (above its attributes/xml docs)
	const lines = updatedSource.split(/\r?\n/);
	let insertLine = targetType.lineStart;
	while (insertLine > 0 && (/^\s*\[/.test(lines[insertLine - 1]) || /^\s*\/\/\//.test(lines[insertLine - 1]))) {
		insertLine--;
	}

	const outLines = [
		...lines.slice(0, insertLine),
		...interfaceLines,
		'',
		...lines.slice(insertLine),
	];

	return {
		changed: true,
		text: outLines.join(doc.eol),
		interfaceName,
		interfaceCode,
		extractedMembers: publicMembers.map(m => m.name),
	};
}

                                           
	                 
	             
	                                
	                       
 

function implementInterfaceText(
	source        ,
	cursorLine = 0,
	externalInterfaces                   
)                           {
	const doc = parseCSharpDocument(source);
	const targetType = findEnclosingType(doc, cursorLine);
	if (!targetType || targetType.kind === 'interface' || targetType.closeBraceOffset === null) {
		return { changed: false, text: source, implementedInterfaces: [], addedMembers: [] };
	}

	const interfaceCatalog = new Map                        ();
	for (const iface of externalInterfaces ?? []) {
		if (iface.kind === 'interface') {
			interfaceCatalog.set(iface.name, iface);
		}
	}
	for (const t of doc.types) {
		if (t.kind === 'interface') {
			interfaceCatalog.set(t.name, t);
		}
	}

	const existingMemberKeys = new Set        ();
	for (const m of targetType.members) {
		if (m.kind === 'method') {
			existingMemberKeys.add(`m:${m.name}/${m.parameters.length}`);
		} else {
			existingMemberKeys.add(`o:${m.name}`);
		}
	}

	const memberIndent = `${targetType.indent}    `;
	const bodyIndent = `${memberIndent}    `;
	const stubs           = [];
	const implementedInterfaces           = [];
	const addedMembers           = [];

	for (const rawBase of targetType.baseTypes) {
		const simpleBase = rawBase.replace(/<.*>$/, '').split('.').pop()?.trim() ?? '';
		const iface = interfaceCatalog.get(simpleBase);
		if (!iface) continue;
		implementedInterfaces.push(iface.name);

		for (const mem of iface.members) {
			if (mem.kind === 'method') {
				const key = `m:${mem.name}/${mem.parameters.length}`;
				if (existingMemberKeys.has(key)) continue;
				existingMemberKeys.add(key);
				const gen = mem.typeParameters.length > 0 ? `<${mem.typeParameters.join(', ')}>` : '';
				const params = mem.parameters.map(p => p.raw).join(', ');
				stubs.push(
					`${memberIndent}public ${mem.type} ${mem.name}${gen}(${params})`,
					`${memberIndent}{`,
					`${bodyIndent}throw new NotImplementedException();`,
					`${memberIndent}}`
				);
				addedMembers.push(mem.name);
			} else if (mem.kind === 'property') {
				const key = `o:${mem.name}`;
				if (existingMemberKeys.has(key)) continue;
				existingMemberKeys.add(key);
				const hasSet = /\bset\b/.test(mem.signature);
				const hasInit = /\binit\b/.test(mem.signature);
				if (hasSet) {
					stubs.push(
						`${memberIndent}public ${mem.type} ${mem.name}`,
						`${memberIndent}{`,
						`${bodyIndent}get => throw new NotImplementedException();`,
						`${bodyIndent}set => throw new NotImplementedException();`,
						`${memberIndent}}`
					);
				} else if (hasInit) {
					stubs.push(`${memberIndent}public ${mem.type} ${mem.name} { get; init; }`);
				} else {
					stubs.push(`${memberIndent}public ${mem.type} ${mem.name} => throw new NotImplementedException();`);
				}
				addedMembers.push(mem.name);
			} else if (mem.kind === 'event') {
				const key = `o:${mem.name}`;
				if (existingMemberKeys.has(key)) continue;
				existingMemberKeys.add(key);
				stubs.push(`${memberIndent}public event ${mem.type} ${mem.name};`);
				addedMembers.push(mem.name);
			}
		}
	}

	if (stubs.length === 0) {
		return { changed: false, text: source, implementedInterfaces, addedMembers: [] };
	}

	const lineStarts = buildLineStarts(source);
	const closeLine = offsetToLine(lineStarts, targetType.closeBraceOffset);
	const lines = source.split(/\r?\n/);
	const needsLeadingBlank = closeLine > 0 && lines[closeLine - 1].trim() !== '' && lines[closeLine - 1].trim() !== '{';

	const outLines = [
		...lines.slice(0, closeLine),
		...(needsLeadingBlank ? [''] : []),
		...stubs,
		...lines.slice(closeLine),
	];

	return {
		changed: true,
		text: outLines.join(doc.eol),
		implementedInterfaces,
		addedMembers,
	};
}

                                        
	                 
	             
	               
	                                 
	                     
	                         
 

function resolveNamespaceCandidatesForSymbol(
	symbol        ,
	workspaceSymbolToNamespaces                        
)           {
	const cleanSymbol = symbol.replace(/<.*>$/, '').trim();
	const out           = [];
	const addUnique = (ns        ) => {
		if (ns && !out.includes(ns)) out.push(ns);
	};

	const bclNs = BCL_TYPE_TO_NAMESPACE[cleanSymbol] ?? BCL_TYPE_TO_NAMESPACE[`${cleanSymbol}Attribute`];
	if (bclNs) addUnique(bclNs);

	if (workspaceSymbolToNamespaces) {
		const wsMatches = workspaceSymbolToNamespaces.get(cleanSymbol) ?? [];
		for (const ns of wsMatches) addUnique(ns);
	}
	return out;
}

function insertUsingDirective(
	source        ,
	namespaceToAdd        ,
	sortSystemFirst = true
)                                                               {
	const doc = parseCSharpDocument(source);
	if (doc.namespaceDecl?.name === namespaceToAdd) {
		return { changed: false, text: source, alreadyImported: true };
	}
	if (doc.usings.some(u => !u.alias && !u.isStatic && u.target === namespaceToAdd)) {
		return { changed: false, text: source, alreadyImported: true };
	}

	const lines = source.split(/\r?\n/);
	const newDirective = `using ${namespaceToAdd};`;

	if (doc.usings.length > 0) {
		const insertAfter = doc.usings[doc.usings.length - 1].lineEnd;
		const indent = (lines[doc.usings[0].lineStart] ?? '').match(/^[ \t]*/)?.[0] ?? '';
		const withInserted = [
			...lines.slice(0, insertAfter + 1),
			`${indent}${newDirective}`,
			...lines.slice(insertAfter + 1),
		].join(doc.eol);
		const organized = organizeUsingsText(withInserted, { sortSystemFirst, removeUnused: false });
		return { changed: true, text: organized.text, alreadyImported: false };
	}

	// No existing usings — insert after leading file header comments / #nullable directives
	let insertLine = 0;
	while (insertLine < lines.length) {
		const trimmed = lines[insertLine].trim();
		if (trimmed === '' || trimmed.startsWith('//') || trimmed.startsWith('#nullable') || trimmed.startsWith('#pragma')) {
			insertLine++;
			continue;
		}
		break;
	}

	const outLines = [
		...lines.slice(0, insertLine),
		newDirective,
		...(lines[insertLine]?.trim() ? [''] : []),
		...lines.slice(insertLine),
	];
	return { changed: true, text: outLines.join(doc.eol), alreadyImported: false };
}

function addMissingUsingText(
	source        ,
	symbol        ,
	options    
		                            
		                                                    
		                          
	 
)                        {
	const candidates = resolveNamespaceCandidatesForSymbol(symbol, options?.workspaceSymbolToNamespaces);
	const chosen = options?.preferredNamespace ?? candidates[0] ?? null;
	if (!chosen) {
		return {
			changed: false,
			text: source,
			symbol,
			resolvedNamespace: null,
			candidates: [],
			alreadyImported: false,
		};
	}

	const inserted = insertUsingDirective(source, chosen, options?.sortSystemFirst ?? true);
	return {
		changed: inserted.changed,
		text: inserted.text,
		symbol,
		resolvedNamespace: chosen,
		candidates,
		alreadyImported: inserted.alreadyImported,
	};
}

                                          
	                 
	             
	                          
	                                                      
	                         
 

function toggleAsyncMethodText(
	source        ,
	cursorLine = 0,
	options                                
)                          {
	const doc = parseCSharpDocument(source);
	const targetType = findEnclosingType(doc, cursorLine);
	if (!targetType) {
		return { changed: false, text: source, methodName: null, direction: 'none', addedTasksUsing: false };
	}

	const methods = targetType.members.filter(m => m.kind === 'method');
	const method = methods.find(m => cursorLine >= m.lineStart && cursorLine <= m.lineEnd)
		?? methods.find(m => m.lineStart >= cursorLine)
		?? methods[0];

	if (!method) {
		return { changed: false, text: source, methodName: null, direction: 'none', addedTasksUsing: false };
	}

	const masked = maskCommentsAndStrings(source);
	const headerSlice = source.slice(method.offsetStart, method.offsetEnd);
	const maskedSlice = masked.slice(method.offsetStart, method.offsetEnd);
	const openBraceRel = maskedSlice.indexOf('{');
	const arrowRel = maskedSlice.indexOf('=>');
	const sigEndRel = openBraceRel >= 0 && (arrowRel < 0 || openBraceRel < arrowRel)
		? openBraceRel
		: (arrowRel >= 0 ? arrowRel : headerSlice.length);

	const sig = headerSlice.slice(0, sigEndRel);
	const restOfMember = headerSlice.slice(sigEndRel);

	// Restrict return-type/async edits strictly to the prefix before the method name & parameter list
	const parenIdx = sig.indexOf('(');
	const beforeParams = parenIdx >= 0 ? sig.slice(0, parenIdx) : sig;
	const fromParams = parenIdx >= 0 ? sig.slice(parenIdx) : '';
	const nameIdx = beforeParams.lastIndexOf(method.name);
	const beforeName = nameIdx >= 0 ? beforeParams.slice(0, nameIdx) : beforeParams;
	const nameAndAfter = (nameIdx >= 0 ? beforeParams.slice(nameIdx) : '') + fromParams;

	let newBeforeName = beforeName;
	let direction                                       = 'none';
	let addedTasksUsing = false;

	if (method.isAsync || /^(?:Task|ValueTask)(?:<.+>)?$/.test(method.type)) {
		// Async -> Sync
		direction = 'async-to-sync';
		newBeforeName = newBeforeName.replace(/\basync\s+/, '');
		const genericTaskMatch = method.type.match(/^(?:Task|ValueTask)<(.+)>$/);
		const retIdx = newBeforeName.lastIndexOf(method.type);
		if (retIdx >= 0) {
			const unwrapped = genericTaskMatch ? genericTaskMatch[1].trim() : 'void';
			newBeforeName = newBeforeName.slice(0, retIdx) + unwrapped + newBeforeName.slice(retIdx + method.type.length);
		}
	} else {
		// Sync -> Async
		direction = 'sync-to-async';
		const wrappedReturn = method.type === 'void' ? 'Task' : `Task<${method.type}>`;
		const retIdx = newBeforeName.lastIndexOf(method.type);
		if (retIdx >= 0) {
			newBeforeName = newBeforeName.slice(0, retIdx) + `async ${wrappedReturn}` + newBeforeName.slice(retIdx + method.type.length);
		}
	}

	const newSig = newBeforeName + nameAndAfter;
	if (newSig === sig) {
		return { changed: false, text: source, methodName: method.name, direction: 'none', addedTasksUsing: false };
	}

	let updated = source.slice(0, method.offsetStart) + newSig + restOfMember + source.slice(method.offsetEnd);
	if (direction === 'sync-to-async') {
		const ins = insertUsingDirective(updated, 'System.Threading.Tasks', options?.sortSystemFirst ?? true);
		if (ins.changed) {
			updated = ins.text;
			addedTasksUsing = true;
		}
	}

	return {
		changed: updated !== source,
		text: updated,
		methodName: method.name,
		direction,
		addedTasksUsing,
	};
}

Object.defineProperty(exports, "BCL_TYPE_TO_NAMESPACE", { enumerable: true, get: () => BCL_TYPE_TO_NAMESPACE });
Object.defineProperty(exports, "organizeUsingsText", { enumerable: true, get: () => organizeUsingsText });
Object.defineProperty(exports, "convertNamespaceStyleText", { enumerable: true, get: () => convertNamespaceStyleText });
Object.defineProperty(exports, "generateConstructorText", { enumerable: true, get: () => generateConstructorText });
Object.defineProperty(exports, "generateXmlDocText", { enumerable: true, get: () => generateXmlDocText });
Object.defineProperty(exports, "extractInterfaceText", { enumerable: true, get: () => extractInterfaceText });
Object.defineProperty(exports, "implementInterfaceText", { enumerable: true, get: () => implementInterfaceText });
Object.defineProperty(exports, "resolveNamespaceCandidatesForSymbol", { enumerable: true, get: () => resolveNamespaceCandidatesForSymbol });
Object.defineProperty(exports, "insertUsingDirective", { enumerable: true, get: () => insertUsingDirective });
Object.defineProperty(exports, "addMissingUsingText", { enumerable: true, get: () => addMissingUsingText });
Object.defineProperty(exports, "toggleAsyncMethodText", { enumerable: true, get: () => toggleAsyncMethodText });

};

__awaModules["src/server/serverDetector.ts"] = function(module, exports, require) {
// Zero-config C# & .NET tooling detector (dotnet SDKs/runtimes, Roslyn Language Server, csharp-ls, netcoredbg).
// Strictly read-only inspection: never modifies ~/.vscode or global tool installations.

const { execFileSync } = __awaRequire("node:child_process");
const { existsSync, readdirSync, statSync } = __awaRequire("node:fs");
const { homedir } = __awaRequire("node:os");
const { delimiter, join, resolve } = __awaRequire("node:path");
                                                               
                                                                            

                                
	                
	             
 

                                    
	             
	                
	             
 

                                   
	                   
	                    
	                                                                                                                            
	                        
	                
 

                                      
	                          
	             
	                            
		                      
		                              
		                         
	  
	                         
	                           
	                             
	                                                            
	                                                      
 

                                     
	                                               
	                             
	            
		                
		                      
		                              
		                     
		                         
		                             
		                    
		                                   
		                        
	  
	                          
	                       
 

function isExecutableFile(filePath        )          {
	try {
		return existsSync(filePath) && statSync(filePath).isFile();
	} catch {
		return false;
	}
}

function searchPath(executableNames          )                {
	const rawPath = process.env.PATH ?? '';
	const dirs = rawPath.split(delimiter).filter(Boolean);
	for (const dir of dirs) {
		for (const name of executableNames) {
			const candidate = join(dir, name);
			if (isExecutableFile(candidate)) {
				return candidate;
			}
		}
	}
	return null;
}

function safeExec(command        , args          , timeoutMs = 8000)                                                  {
	try {
		const stdout = execFileSync(command, args, {
			encoding: 'utf8',
			timeout: timeoutMs,
			stdio: ['ignore', 'pipe', 'pipe'],
		});
		return { ok: true, stdout, stderr: '' };
	} catch (err) {
		const e = err                                        ;
		return {
			ok: false,
			stdout: typeof e.stdout === 'string' ? e.stdout : '',
			stderr: typeof e.stderr === 'string' ? e.stderr : '',
		};
	}
}

function compareSemverLike(a        , b        )         {
	const pa = a.split(/[-.+]/).map(s => (/^\d+$/.test(s) ? Number(s) : s));
	const pb = b.split(/[-.+]/).map(s => (/^\d+$/.test(s) ? Number(s) : s));
	const len = Math.max(pa.length, pb.length);
	for (let i = 0; i < len; i++) {
		const va = pa[i] ?? 0;
		const vb = pb[i] ?? 0;
		if (va === vb) continue;
		if (typeof va === 'number' && typeof vb === 'number') return va - vb;
		return String(va).localeCompare(String(vb));
	}
	return 0;
}

function parseDotnetListSdks(output        )                  {
	const sdks                  = [];
	for (const rawLine of output.split(/\r?\n/)) {
		const line = rawLine.trim();
		const m = line.match(/^([^\s]+)\s+\[(.+)\]$/);
		if (m) {
			sdks.push({ version: m[1], path: m[2] });
		}
	}
	return sdks;
}

function parseDotnetListRuntimes(output        )                      {
	const runtimes                      = [];
	for (const rawLine of output.split(/\r?\n/)) {
		const line = rawLine.trim();
		const m = line.match(/^([^\s]+)\s+([^\s]+)\s+\[(.+)\]$/);
		if (m) {
			runtimes.push({ name: m[1], version: m[2], path: m[3] });
		}
	}
	return runtimes;
}

function detectDotnetExecutable(configuredPath         )                                                              {
	if (configuredPath && configuredPath.trim()) {
		const resolved = resolve(configuredPath.trim());
		if (isExecutableFile(resolved)) {
			return { path: resolved, source: 'config' };
		}
	}
	const exeNames = process.platform === 'win32' ? ['dotnet.exe', 'dotnet'] : ['dotnet'];
	const fromPath = searchPath(exeNames);
	if (fromPath) {
		return { path: fromPath, source: 'path' };
	}

	const home = homedir();
	const standardCandidates = process.platform === 'win32'
		? [
			join(process.env.ProgramFiles ?? 'C:\\Program Files', 'dotnet', 'dotnet.exe'),
			join(home, '.dotnet', 'dotnet.exe'),
		]
		: [
			join(home, '.local', 'bin', 'dotnet'),
			join(home, '.dotnet', 'dotnet'),
			'/usr/local/share/dotnet/dotnet',
			'/opt/homebrew/bin/dotnet',
			'/usr/bin/dotnet',
		];

	for (const candidate of standardCandidates) {
		if (isExecutableFile(candidate)) {
			return { path: candidate, source: 'standard-location' };
		}
	}

	return { path: null, source: 'not-found' };
}

function detectRoslynLanguageServer(configuredServerPath         )                   {
	const exeName = process.platform === 'win32'
		? 'Microsoft.CodeAnalysis.LanguageServer.exe'
		: 'Microsoft.CodeAnalysis.LanguageServer';

	if (configuredServerPath && configuredServerPath.trim()) {
		const resolved = resolve(configuredServerPath.trim());
		if (isExecutableFile(resolved) && resolved.toLowerCase().includes('language')) {
			return {
				available: true,
				path: resolved,
				source: 'config',
				args: ['--stdio'],
			};
		}
	}

	const fromPath = searchPath([exeName, 'Microsoft.CodeAnalysis.LanguageServer']);
	if (fromPath) {
		return { available: true, path: fromPath, source: 'path', args: ['--stdio'] };
	}

	const home = homedir();
	const dotnetToolsCandidate = join(home, '.dotnet', 'tools', exeName);
	if (isExecutableFile(dotnetToolsCandidate)) {
		return { available: true, path: dotnetToolsCandidate, source: 'dotnet-tools', args: ['--stdio'] };
	}

	// Read-only discovery of bundled Microsoft Roslyn Language Server from existing IDE extension dirs
	const extParents = [
		join(home, '.vscode', 'extensions'),
		join(home, '.vscode-insiders', 'extensions'),
		join(home, '.cursor', 'extensions'),
		join(home, '.windsurf', 'extensions'),
	];

	const discovered                                           = [];
	for (const parent of extParents) {
		if (!existsSync(parent)) continue;
		let dirs          ;
		try {
			dirs = readdirSync(parent);
		} catch {
			continue;
		}
		for (const entry of dirs) {
			const m = entry.match(/^ms-dotnettools\.csharp-([0-9]+(?:\.[0-9]+)*)/i);
			if (!m) continue;
			const version = m[1];
			const extRoot = join(parent, entry);
			const candidates = [
				join(extRoot, '.roslyn', exeName),
				join(extRoot, '.roslyn', 'Microsoft.CodeAnalysis.LanguageServer.dll'),
				join(extRoot, 'content', 'LanguageServer', 'osx-arm64', exeName),
				join(extRoot, 'content', 'LanguageServer', 'osx-x64', exeName),
				join(extRoot, 'content', 'LanguageServer', 'linux-x64', exeName),
				join(extRoot, 'content', 'LanguageServer', 'win-x64', exeName),
				join(extRoot, 'content', 'LanguageServer', 'neutral', 'Microsoft.CodeAnalysis.LanguageServer.dll'),
			];
			for (const c of candidates) {
				if (isExecutableFile(c)) {
					discovered.push({ version, path: c });
					break;
				}
			}
		}
	}

	if (discovered.length > 0) {
		discovered.sort((a, b) => compareSemverLike(b.version, a.version));
		const best = discovered[0];
		return {
			available: true,
			path: best.path,
			source: 'vscode-bundle-readonly',
			version: best.version,
			args: ['--stdio'],
		};
	}

	return { available: false, path: null, source: 'not-found', args: ['--stdio'] };
}

function detectCSharpLs()                   {
	const exeName = process.platform === 'win32' ? 'csharp-ls.exe' : 'csharp-ls';
	const fromPath = searchPath([exeName, 'csharp-ls']);
	if (fromPath) {
		return { available: true, path: fromPath, source: 'path', args: [] };
	}
	const home = homedir();
	const toolCandidate = join(home, '.dotnet', 'tools', exeName);
	if (isExecutableFile(toolCandidate)) {
		return { available: true, path: toolCandidate, source: 'dotnet-tools', args: [] };
	}
	return { available: false, path: null, source: 'not-found', args: [] };
}

function parseNetCoreDbgVersion(output        )                {
	for (const rawLine of output.split(/\r?\n/)) {
		const line = rawLine.trim();
		if (!line) continue;
		const m = line.match(/NET Core debugger\s+(.+)$/i);
		if (m) return m[1].trim();
		const semverMatch = line.match(/\b(\d+\.\d+\.\d+(?:[-+.\w]*)?(?:\s*\([^)]+\))?)/);
		if (semverMatch) return semverMatch[1].trim();
		return line;
	}
	return null;
}

function queryNetCoreDbgVersion(executablePath        )                {
	const res = safeExec(executablePath, ['--version'], 5000);
	const combined = `${res.stdout}\n${res.stderr}`.trim();
	return combined ? parseNetCoreDbgVersion(combined) : null;
}

function detectNetCoreDbg(configuredPath         )                   {
	const exeName = process.platform === 'win32' ? 'netcoredbg.exe' : 'netcoredbg';
	if (configuredPath && configuredPath.trim()) {
		const resolved = resolve(configuredPath.trim());
		if (isExecutableFile(resolved)) {
			return {
				available: true,
				path: resolved,
				source: 'config',
				version: queryNetCoreDbgVersion(resolved),
			};
		}
	}

	const home = homedir();
	const awacodeManagedCandidate = join(home, '.awacode', 'tools', 'netcoredbg', exeName);
	if (isExecutableFile(awacodeManagedCandidate)) {
		return {
			available: true,
			path: awacodeManagedCandidate,
			source: 'awacode-tools',
			version: queryNetCoreDbgVersion(awacodeManagedCandidate),
		};
	}

	const fromPath = searchPath([exeName, 'netcoredbg']);
	if (fromPath) {
		return {
			available: true,
			path: fromPath,
			source: 'path',
			version: queryNetCoreDbgVersion(fromPath),
		};
	}

	const candidates = [
		join(home, '.local', 'bin', exeName),
		join(home, '.dotnet', 'tools', exeName),
		'/opt/homebrew/bin/netcoredbg',
		'/usr/local/bin/netcoredbg',
		'/usr/bin/netcoredbg',
	];
	for (const c of candidates) {
		if (isExecutableFile(c)) {
			return {
				available: true,
				path: c,
				source: 'standard-location',
				version: queryNetCoreDbgVersion(c),
			};
		}
	}
	return { available: false, path: null, source: 'not-found', version: null };
}

function detectCSharpTooling(settings                             )                      {
	const dotnetFound = detectDotnetExecutable(settings?.dotnetPath);
	let sdks                  = [];
	let runtimes                      = [];
	let dotnetVersion                = null;

	if (dotnetFound.path) {
		const sdkRes = safeExec(dotnetFound.path, ['--list-sdks']);
		if (sdkRes.ok) {
			sdks = parseDotnetListSdks(sdkRes.stdout);
		}
		const rtRes = safeExec(dotnetFound.path, ['--list-runtimes']);
		if (rtRes.ok) {
			runtimes = parseDotnetListRuntimes(rtRes.stdout);
		}
		const verRes = safeExec(dotnetFound.path, ['--version']);
		if (verRes.ok) {
			dotnetVersion = verRes.stdout.trim() || null;
		}
	}

	const sortedSdks = [...sdks].sort((a, b) => compareSemverLike(b.version, a.version));
	const latestSdk = sortedSdks[0]?.version ?? dotnetVersion;

	const roslyn = detectRoslynLanguageServer(settings?.serverPath);
	const csharpLs = detectCSharpLs();
	const netcoredbg = detectNetCoreDbg(settings?.netcoredbgPath);

	const configuredBackend = settings?.serverBackend ?? 'auto';
	let selectedBackend                                         = 'none';
	if (configuredBackend === 'custom' && settings?.serverPath && isExecutableFile(resolve(settings.serverPath))) {
		selectedBackend = 'custom';
	} else if (configuredBackend === 'roslyn' && roslyn.available) {
		selectedBackend = 'roslyn';
	} else if (configuredBackend === 'csharp-ls' && csharpLs.available) {
		selectedBackend = 'csharp-ls';
	} else if (configuredBackend === 'auto') {
		if (roslyn.available) selectedBackend = 'roslyn';
		else if (csharpLs.available) selectedBackend = 'csharp-ls';
	}

	return {
		platform: process.platform,
		arch: process.arch,
		dotnet: {
			available: Boolean(dotnetFound.path),
			path: dotnetFound.path,
			source: dotnetFound.source,
			version: dotnetVersion,
			sdks,
			runtimes,
			latestSdk,
		},
		roslyn,
		csharpLs,
		netcoredbg,
		selectedBackend,
		configuredBackend,
	};
}

function buildDoctorReport(
	tooling                     ,
	workspaceSnapshot                               
)                     {
	const recommendations           = [];
	if (!tooling.dotnet.available) {
		recommendations.push('Install .NET SDK (8/10/11) and configure awacode.csharp.dotnetPath if outside PATH.');
	} else if (tooling.dotnet.sdks.length === 0) {
		recommendations.push('dotnet host found, but no .NET SDKs were reported by `dotnet --list-sdks`.');
	}

	if (tooling.selectedBackend === 'none') {
		recommendations.push('Install csharp-ls (`dotnet tool install -g csharp-ls`) or configure Microsoft.CodeAnalysis.LanguageServer in awacode.csharp.server.path.');
	}

	if (!tooling.netcoredbg.available) {
		recommendations.push('Optional: install netcoredbg and set awacode.csharp.netcoredbgPath to enable CoreCLR debugging.');
	}

	const projects = workspaceSnapshot?.projects ?? [];
	const testProjectCount = projects.filter(p => p.isTestProject).length;
	const cpmEnabled = (workspaceSnapshot?.directoryPackagesProps ?? []).some(d => d.managePackageVersionsCentrally);

	if (workspaceSnapshot && workspaceSnapshot.workspaceRoots.length > 0 && projects.length === 0) {
		recommendations.push('No .slnx, .sln, or .csproj files detected in workspace. Run "New .NET Project..." to scaffold one.');
	}

	let health                               = 'healthy';
	if (!tooling.dotnet.available || tooling.dotnet.sdks.length === 0) {
		health = 'missing-sdk';
	} else if (tooling.selectedBackend === 'none') {
		health = 'degraded';
	}

	const summaryLines           = [
		`AwA C# Doctor — Status: ${health.toUpperCase()} (${tooling.platform}/${tooling.arch})`,
		`  .NET CLI     : ${tooling.dotnet.available ? `${tooling.dotnet.path} (Latest SDK: ${tooling.dotnet.latestSdk ?? 'unknown'}, ${tooling.dotnet.sdks.length} SDKs, ${tooling.dotnet.runtimes.length} runtimes)` : 'NOT FOUND'}`,
		`  Roslyn LS    : ${tooling.roslyn.available ? `${tooling.roslyn.path} [${tooling.roslyn.source}]` : 'not detected'}`,
		`  csharp-ls    : ${tooling.csharpLs.available ? `${tooling.csharpLs.path} [${tooling.csharpLs.source}]` : 'not detected'}`,
		`  Active LSP   : ${tooling.selectedBackend} (configured: ${tooling.configuredBackend})`,
		`  netcoredbg   : ${tooling.netcoredbg.available ? `${tooling.netcoredbg.path}${tooling.netcoredbg.version ? ` (v${tooling.netcoredbg.version})` : ''} [${tooling.netcoredbg.source}]` : 'not detected (optional)'}`,
		`  Workspace    : ${workspaceSnapshot?.activeSolution ? workspaceSnapshot.activeSolution.filePath : 'none'} (${projects.length} projects, ${testProjectCount} test projects, CPM: ${cpmEnabled ? 'on' : 'off'})`,
	];

	if (recommendations.length > 0) {
		summaryLines.push('  Recommendations:');
		for (const rec of recommendations) {
			summaryLines.push(`    - ${rec}`);
		}
	}

	return {
		health,
		tooling,
		workspace: {
			roots: workspaceSnapshot?.workspaceRoots ?? [],
			solutionCount: workspaceSnapshot?.solutions.length ?? 0,
			activeSolution: workspaceSnapshot?.activeSolution?.filePath ?? null,
			projectCount: projects.length,
			testProjectCount,
			globalJsonSdk: workspaceSnapshot?.globalJson?.sdkVersion ?? null,
			cpmEnabled,
			configuration: workspaceSnapshot?.selectedConfiguration ?? 'Debug',
			targetFramework: workspaceSnapshot?.selectedTargetFramework ?? '',
		},
		recommendations,
		summaryLines,
	};
}

Object.defineProperty(exports, "parseDotnetListSdks", { enumerable: true, get: () => parseDotnetListSdks });
Object.defineProperty(exports, "parseDotnetListRuntimes", { enumerable: true, get: () => parseDotnetListRuntimes });
Object.defineProperty(exports, "parseNetCoreDbgVersion", { enumerable: true, get: () => parseNetCoreDbgVersion });
Object.defineProperty(exports, "detectCSharpTooling", { enumerable: true, get: () => detectCSharpTooling });
Object.defineProperty(exports, "buildDoctorReport", { enumerable: true, get: () => buildDoctorReport });

};

__awaModules["src/solution/assetsGraphParser.ts"] = function(module, exports, require) {
// Deep MSBuild obj/project.assets.json dependency graph & analyzer parser.
// Extracts per-TFM Frameworks, Direct & Transitive NuGet Package dependency trees,
// Project References, Roslyn Analyzers, and restore health status.

const { existsSync, readFileSync, statSync } = __awaRequire("node:fs");
const { basename, dirname, join, resolve } = __awaRequire("node:path");

                                          
	             
	                             
 

                                        
	           
	                
	                  
	                              
	                                      
	                      
 

                                        
	             
	                
	                  
	                              
	                        
 

                                        
	                  
	                       
	                     
	                     
	                        
 

                                             
	                        
	                                      
	                                        
	                                                                                                
	                                           
	                                   
 

                                                                               

                                     
	                        
	                       
	                                   
	                       
	                             
	                                
	                         
	                  
	                                                    
	                           
 

                                
	              
	                                      
	                   
 

                                 
	              
	              
	                        
	                 
 

                             
	                 
	                                                               
	                                                  
	                                                       
	                                         
	           
		           
			                                  
			                          
		  
		                             
			                                                                 
			                                                                     
		   
	  
 

function splitPackageKey(key        )                                  {
	const slash = key.indexOf('/');
	if (slash < 0) return { id: key, version: '' };
	return { id: key.slice(0, slash), version: key.slice(slash + 1) };
}

function parseDirectDependencyIds(groupEntries                      )                             {
	const direct = new Map                       ();
	for (const raw of groupEntries ?? []) {
		const trimmed = raw.trim();
		if (!trimmed) continue;
		const m = trimmed.match(/^([^\s>=<]+)(?:\s+(.+))?$/);
		if (m) {
			direct.set(m[1].toLowerCase(), m[2]?.trim() ?? null);
		}
	}
	return direct;
}

function extractAnalyzersForLibrary(
	id        ,
	version        ,
	lib                                   ,
	packageFolders          
)                          {
	if (!lib || !Array.isArray(lib.files)) return [];
	const results                          = [];
	const pkgRel = lib.path ?? `${id.toLowerCase()}/${version.toLowerCase()}`;

	for (const rawFile of lib.files) {
		const normalized = rawFile.replace(/\\/g, '/');
		const lower = normalized.toLowerCase();
		if (!lower.endsWith('.dll')) continue;
		const isCSharpOrCommonAnalyzer =
			lower.startsWith('analyzers/dotnet/cs/')
			|| /^analyzers\/dotnet\/[^/]+\.dll$/.test(lower)
			|| /^analyzers\/[^/]+\.dll$/.test(lower);
		if (!isCSharpOrCommonAnalyzer) continue;

		let fullPath                = null;
		for (const folder of packageFolders) {
			const candidate = join(folder, pkgRel, normalized);
			if (existsSync(candidate)) {
				fullPath = candidate;
				break;
			}
		}

		results.push({
			packageId: id,
			packageVersion: version,
			assemblyName: basename(normalized, '.dll'),
			relativePath: normalized,
			fullPath,
		});
	}

	return results;
}

function parseProjectAssetsJson(
	rawJson        ,
	projectFilePath        ,
	assetsFilePath         ,
	restoreStatus                      = 'restored',
	restoreMessage = 'Restored'
)                     {
	const projDir = dirname(resolve(projectFilePath));
	const resolvedAssets = assetsFilePath ?? join(projDir, 'obj', 'project.assets.json');

	let parsed                   ;
	try {
		parsed = JSON.parse(rawJson)                     ;
	} catch (err) {
		return {
			projectFilePath,
			assetsFilePath: resolvedAssets,
			restoreStatus: 'corrupt',
			restoreMessage: `Malformed project.assets.json: ${String(err)}`,
			formatVersion: null,
			sdkAnalysisLevel: null,
			packageFolders: [],
			sources: [],
			targets: {},
			targetFrameworks: [],
		};
	}

	const packageFolders = Object.keys(parsed.packageFolders ?? {});
	const sources = Object.keys(parsed.project?.restore?.sources ?? {});
	const libraries = parsed.libraries ?? {};
	const rawTargets = parsed.targets ?? {};
	const rawFrameworks = parsed.project?.frameworks ?? {};
	const depGroups = parsed.projectFileDependencyGroups ?? {};

	const targets                                             = Object.create(null);

	for (const [tfmKey, targetEntries] of Object.entries(rawTargets)) {
		// Strip RID suffix (e.g. "net11.0/osx-arm64") when looking up frameworkReferences/depGroups
		const baseTfm = tfmKey.split('/')[0];
		const directMap = parseDirectDependencyIds(depGroups[tfmKey] ?? depGroups[baseTfm]);
		const fwCfg = rawFrameworks[tfmKey] ?? rawFrameworks[baseTfm];

		// Also include explicit project.frameworks[tfm].dependencies as direct
		if (fwCfg?.dependencies) {
			for (const [depId, depMeta] of Object.entries(fwCfg.dependencies)) {
				if (!directMap.has(depId.toLowerCase())) {
					directMap.set(depId.toLowerCase(), depMeta?.version ?? null);
				}
			}
		}

		const frameworks                            = Object.entries(fwCfg?.frameworkReferences ?? {})
			.map(([name, meta]) => ({
				name,
				privateAssets: typeof meta?.privateAssets === 'string' ? meta.privateAssets : null,
			}))
			.sort((a, b) => a.name.localeCompare(b.name));

		// Index all packages & projects in this target by lowercase ID
		const packageByLowerId = new Map                                                                                   ();
		const projectReferences                          = [];
		const allAnalyzers                          = [];

		for (const [entryKey, entryVal] of Object.entries(targetEntries ?? {})) {
			const { id, version } = splitPackageKey(entryKey);
			const lower = id.toLowerCase();
			if (entryVal?.type === 'project') {
				const lib = libraries[entryKey];
				const msbuildProject = lib?.msbuildProject ?? null;
				const fullPath = msbuildProject ? resolve(projDir, msbuildProject.replace(/\\/g, '/')) : null;
				projectReferences.push({
					name: id,
					version,
					isDirect: directMap.has(lower),
					msbuildProject,
					fullPath,
				});
			} else {
				packageByLowerId.set(lower, { key: entryKey, id, version, entry: entryVal ?? {} });
				const analyzers = extractAnalyzersForLibrary(id, version, libraries[entryKey], packageFolders);
				allAnalyzers.push(...analyzers);
			}
		}

		const analyzerCountByPkg = new Map                ();
		for (const a of allAnalyzers) {
			const key = a.packageId.toLowerCase();
			analyzerCountByPkg.set(key, (analyzerCountByPkg.get(key) ?? 0) + 1);
		}

		// Build cycle-safe recursive transitive dependency tree for any package ID
		function buildPackageTree(lowerId        , requestedRange               , isDirect         , ancestors             , maxDepth = 6)                               {
			const rec = packageByLowerId.get(lowerId);
			if (!rec) return null;
			const children                          = [];
			if (maxDepth > 0 && !ancestors.has(lowerId)) {
				const nextAncestors = new Set(ancestors);
				nextAncestors.add(lowerId);
				const deps = rec.entry.dependencies ?? {};
				for (const [depId, depVerRange] of Object.entries(deps).sort(([a], [b]) => a.localeCompare(b))) {
					const child = buildPackageTree(depId.toLowerCase(), depVerRange, false, nextAncestors, maxDepth - 1);
					if (child) children.push(child);
				}
			}
			return {
				id: rec.id,
				version: rec.version,
				isDirect,
				requestedRange,
				dependencies: children,
				analyzerCount: analyzerCountByPkg.get(lowerId) ?? 0,
			};
		}

		const directPackages                          = [];
		for (const [lowerId, rec] of [...packageByLowerId.entries()].sort(([, a], [, b]) => a.id.localeCompare(b.id))) {
			if (directMap.has(lowerId)) {
				const tree = buildPackageTree(lowerId, directMap.get(lowerId) ?? null, true, new Set());
				if (tree) directPackages.push(tree);
			}
		}

		// Fallback if projectFileDependencyGroups was omitted in synthetic assets.json
		if (directPackages.length === 0 && packageByLowerId.size > 0) {
			const referencedAsChild = new Set        ();
			for (const rec of packageByLowerId.values()) {
				for (const depId of Object.keys(rec.entry.dependencies ?? {})) {
					referencedAsChild.add(depId.toLowerCase());
				}
			}
			for (const [lowerId, rec] of [...packageByLowerId.entries()].sort(([, a], [, b]) => a.id.localeCompare(b.id))) {
				if (!referencedAsChild.has(lowerId)) {
					const tree = buildPackageTree(lowerId, null, true, new Set());
					if (tree) directPackages.push(tree);
				}
			}
		}

		const allPackages = [...packageByLowerId.values()]
			.map(rec => ({
				id: rec.id,
				version: rec.version,
				isDirect: directMap.has(rec.id.toLowerCase()),
				dependencyIds: Object.keys(rec.entry.dependencies ?? {}).sort(),
			}))
			.sort((a, b) => a.id.localeCompare(b.id));

		projectReferences.sort((a, b) => Number(b.isDirect) - Number(a.isDirect) || a.name.localeCompare(b.name));
		allAnalyzers.sort((a, b) => a.packageId.localeCompare(b.packageId) || a.assemblyName.localeCompare(b.assemblyName));

		targets[tfmKey] = {
			targetFramework: tfmKey,
			frameworks,
			directPackages,
			allPackages,
			projectReferences,
			analyzers: allAnalyzers,
		};
	}

	return {
		projectFilePath,
		assetsFilePath: resolvedAssets,
		restoreStatus,
		restoreMessage,
		formatVersion: typeof parsed.version === 'number' ? parsed.version : null,
		sdkAnalysisLevel: parsed.project?.restore?.SdkAnalysisLevel ?? null,
		packageFolders,
		sources,
		targets,
		targetFrameworks: Object.keys(targets),
	};
}

function loadProjectAssetsGraph(
	projectFilePath        ,
	directoryPackagesPropsPath                
)                     {
	const absProj = resolve(projectFilePath);
	const assetsPath = join(dirname(absProj), 'obj', 'project.assets.json');

	if (!existsSync(assetsPath)) {
		return {
			projectFilePath: absProj,
			assetsFilePath: assetsPath,
			restoreStatus: 'missing',
			restoreMessage: 'obj/project.assets.json not found. Run `dotnet restore` to populate dependencies.',
			formatVersion: null,
			sdkAnalysisLevel: null,
			packageFolders: [],
			sources: [],
			targets: {},
			targetFrameworks: [],
		};
	}

	let restoreStatus                      = 'restored';
	let restoreMessage = 'Restored (up to date)';
	try {
		const assetsMtime = statSync(assetsPath).mtimeMs;
		if (existsSync(absProj) && statSync(absProj).mtimeMs > assetsMtime + 1000) {
			restoreStatus = 'stale';
			restoreMessage = 'Project file modified after last restore. Run `dotnet restore`.';
		} else if (
			directoryPackagesPropsPath
			&& existsSync(directoryPackagesPropsPath)
			&& statSync(directoryPackagesPropsPath).mtimeMs > assetsMtime + 1000
		) {
			restoreStatus = 'stale';
			restoreMessage = 'Directory.Packages.props modified after last restore. Run `dotnet restore`.';
		}
	} catch {
		// Best-effort staleness check.
	}

	try {
		const raw = readFileSync(assetsPath, 'utf8');
		return parseProjectAssetsJson(raw, absProj, assetsPath, restoreStatus, restoreMessage);
	} catch (err) {
		return {
			projectFilePath: absProj,
			assetsFilePath: assetsPath,
			restoreStatus: 'corrupt',
			restoreMessage: `Unable to read project.assets.json: ${String(err)}`,
			formatVersion: null,
			sdkAnalysisLevel: null,
			packageFolders: [],
			sources: [],
			targets: {},
			targetFrameworks: [],
		};
	}
}

Object.defineProperty(exports, "parseProjectAssetsJson", { enumerable: true, get: () => parseProjectAssetsJson });
Object.defineProperty(exports, "loadProjectAssetsGraph", { enumerable: true, get: () => loadProjectAssetsGraph });

};

__awaModules["src/solution/launchSettingsParser.ts"] = function(module, exports, require) {
// JSONC-tolerant parser for .NET Properties/launchSettings.json + workspaceState profile selection.

const { existsSync, readFileSync } = __awaRequire("node:fs");
const { dirname, join, resolve } = __awaRequire("node:path");
                                                      

const STATE_LAUNCH_PROFILES = 'awacode.csharp.launchProfiles';

                                    
	             
	                    
	                              
	                          
	                       
	                         
	                               
	                                             
	                           
	                                
	                              
 

                                       
	                 
	                
	                              
	                                  
	                     
 

// Strips // line comments, /* */ block comments, and trailing commas while preserving string literals intact.
function stripJsonCommentsAndTrailingCommas(jsonc        )         {
	let out = '';
	let i = 0;
	const len = jsonc.length;
	let inString = false;

	while (i < len) {
		const c = jsonc[i];
		if (inString) {
			out += c;
			if (c === '\\' && i + 1 < len) {
				out += jsonc[i + 1];
				i += 2;
				continue;
			}
			if (c === '"') inString = false;
			i++;
			continue;
		}
		if (c === '"') {
			inString = true;
			out += c;
			i++;
			continue;
		}
		if (c === '/' && jsonc[i + 1] === '/') {
			i += 2;
			while (i < len && jsonc[i] !== '\n') i++;
			continue;
		}
		if (c === '/' && jsonc[i + 1] === '*') {
			i += 2;
			while (i < len && !(jsonc[i] === '*' && jsonc[i + 1] === '/')) i++;
			i = Math.min(len, i + 2);
			continue;
		}
		out += c;
		i++;
	}

	// Remove trailing commas before `}` or `]` outside strings
	let cleaned = '';
	inString = false;
	for (let k = 0; k < out.length; k++) {
		const c = out[k];
		if (inString) {
			cleaned += c;
			if (c === '\\' && k + 1 < out.length) {
				cleaned += out[k + 1];
				k++;
				continue;
			}
			if (c === '"') inString = false;
			continue;
		}
		if (c === '"') {
			inString = true;
			cleaned += c;
			continue;
		}
		if (c === ',') {
			let j = k + 1;
			while (j < out.length && /\s/.test(out[j])) j++;
			if (out[j] === '}' || out[j] === ']') {
				continue;
			}
		}
		cleaned += c;
	}

	return cleaned;
}

function parseLaunchSettingsJson(rawJsonc        , filePath        )                       {
	try {
		const cleaned = stripJsonCommentsAndTrailingCommas(rawJsonc);
		const parsed = JSON.parse(cleaned)     
			                                                   
		 ;
		const profilesObj = parsed?.profiles && typeof parsed.profiles === 'object' ? parsed.profiles : {};
		const profiles                      = [];

		for (const [name, rawProfile] of Object.entries(profilesObj)) {
			if (!rawProfile || typeof rawProfile !== 'object') continue;
			const applicationUrl = typeof rawProfile.applicationUrl === 'string' && rawProfile.applicationUrl.trim()
				? rawProfile.applicationUrl.trim()
				: null;
			const applicationUrls = applicationUrl
				? applicationUrl.split(';').map(u => u.trim()).filter(Boolean)
				: [];

			const envVars                         = Object.create(null);
			if (rawProfile.environmentVariables && typeof rawProfile.environmentVariables === 'object') {
				for (const [k, v] of Object.entries(rawProfile.environmentVariables                           )) {
					if (v !== undefined && v !== null) {
						envVars[k] = String(v);
					}
				}
			}

			profiles.push({
				name,
				commandName: typeof rawProfile.commandName === 'string' ? rawProfile.commandName : 'Project',
				applicationUrl,
				applicationUrls,
				launchBrowser: Boolean(rawProfile.launchBrowser),
				launchUrl: typeof rawProfile.launchUrl === 'string' ? rawProfile.launchUrl : null,
				commandLineArgs: typeof rawProfile.commandLineArgs === 'string' ? rawProfile.commandLineArgs : null,
				environmentVariables: envVars,
				dotnetRunMessages: Boolean(rawProfile.dotnetRunMessages),
				workingDirectory: typeof rawProfile.workingDirectory === 'string' ? rawProfile.workingDirectory : null,
				executablePath: typeof rawProfile.executablePath === 'string' ? rawProfile.executablePath : null,
			});
		}

		// Prefer first `Project` profile as default
		const defaultProfile = profiles.find(p => p.commandName === 'Project') ?? profiles[0] ?? null;

		return {
			filePath,
			exists: true,
			profiles,
			defaultProfileName: defaultProfile?.name ?? null,
			error: null,
		};
	} catch (err) {
		return {
			filePath,
			exists: true,
			profiles: [],
			defaultProfileName: null,
			error: `Failed to parse launchSettings.json: ${String(err)}`,
		};
	}
}

function loadProjectLaunchSettings(projectFilePath        )                       {
	const filePath = join(dirname(resolve(projectFilePath)), 'Properties', 'launchSettings.json');
	if (!existsSync(filePath)) {
		return {
			filePath,
			exists: false,
			profiles: [],
			defaultProfileName: null,
			error: null,
		};
	}
	try {
		return parseLaunchSettingsJson(readFileSync(filePath, 'utf8'), filePath);
	} catch (err) {
		return {
			filePath,
			exists: true,
			profiles: [],
			defaultProfileName: null,
			error: String(err),
		};
	}
}

function getSavedLaunchProfile(workspaceState                     , projectFilePath        )                {
	const map = workspaceState?.get                        (STATE_LAUNCH_PROFILES);
	if (!map || typeof map !== 'object') return null;
	return map[resolve(projectFilePath)] ?? null;
}

async function saveLaunchProfile(
	workspaceState                     ,
	projectFilePath        ,
	profileName        
)                {
	if (!workspaceState) return;
	const existing = workspaceState.get                        (STATE_LAUNCH_PROFILES) ?? {};
	const next = { ...existing, [resolve(projectFilePath)]: profileName };
	await workspaceState.update(STATE_LAUNCH_PROFILES, next);
}

// Splits a commandLineArgs string into argv tokens respecting quotes.
function splitCommandLineArgs(rawArgs                           )           {
	if (!rawArgs || !rawArgs.trim()) return [];
	const tokens           = [];
	let current = '';
	let quote                    = null;
	for (let i = 0; i < rawArgs.length; i++) {
		const c = rawArgs[i];
		if (quote) {
			if (c === '\\' && quote === '"' && i + 1 < rawArgs.length) {
				current += rawArgs[++i];
				continue;
			}
			if (c === quote) {
				quote = null;
				continue;
			}
			current += c;
			continue;
		}
		if (c === '"' || c === '\'') {
			quote = c;
			continue;
		}
		if (/\s/.test(c)) {
			if (current.length > 0) {
				tokens.push(current);
				current = '';
			}
			continue;
		}
		current += c;
	}
	if (current.length > 0) tokens.push(current);
	return tokens;
}

Object.defineProperty(exports, "STATE_LAUNCH_PROFILES", { enumerable: true, get: () => STATE_LAUNCH_PROFILES });
Object.defineProperty(exports, "stripJsonCommentsAndTrailingCommas", { enumerable: true, get: () => stripJsonCommentsAndTrailingCommas });
Object.defineProperty(exports, "parseLaunchSettingsJson", { enumerable: true, get: () => parseLaunchSettingsJson });
Object.defineProperty(exports, "loadProjectLaunchSettings", { enumerable: true, get: () => loadProjectLaunchSettings });
Object.defineProperty(exports, "getSavedLaunchProfile", { enumerable: true, get: () => getSavedLaunchProfile });
Object.defineProperty(exports, "saveLaunchProfile", { enumerable: true, get: () => saveLaunchProfile });
Object.defineProperty(exports, "splitCommandLineArgs", { enumerable: true, get: () => splitCommandLineArgs });

};

__awaModules["src/solution/solutionParser.ts"] = function(module, exports, require) {
// Pure, zero-dependency parsers for .slnx, .sln, .csproj/.fsproj/.vbproj,
// Directory.Build.props, Directory.Packages.props (Central Package Management), and global.json.

const { basename, dirname, extname, posix, resolve } = __awaRequire("node:path");

                                       
	             
	                     
	                 
	                          
	              
	                  
 

                                      
	             
	             
	              
 

                                 
	                       
	                 
	             
	                               
	                                 
	                         
 

                                       
	           
	                       
	                               
	                               
	                                                                        
	                             
 

                                       
	                     
	                 
	             
 

                                
	                 
	             
	                                                 
	                   
	                           
	                      
	                     
	                   
	                           
	                        
	                              
	                       
	                      
	                                          
	                                          
	                                       
	                                          
 

                                          
	                 
	                                   
 

                                             
	                 
	                                        
	                                        
	                                                                       
 

                                 
	                 
	                          
	                           
	                                
 

const SOLUTION_FOLDER_TYPE_GUID = '2150E333-8FDC-42A3-9474-1A3956D46DE8';

function stripXmlComments(xml        )         {
	return xml.replace(/<!--[\s\S]*?-->/g, '');
}

function parseXmlAttributes(attrText        )                         {
	const attrs                         = Object.create(null);
	const re = /([A-Za-z_][\w.:-]*)\s*=\s*(?:"([^"]*)"|'([^']*)')/g;
	let m                        ;
	while ((m = re.exec(attrText)) !== null) {
		attrs[m[1]] = (m[2] ?? m[3] ?? '').trim();
	}
	return attrs;
}

function normalizeRelPath(raw        )         {
	return raw.replace(/\\/g, '/').replace(/^\.\//, '').trim();
}

function projectLanguageFromPath(filePath        )                                         {
	const ext = extname(filePath).toLowerCase();
	if (ext === '.csproj') return 'csharp';
	if (ext === '.fsproj') return 'fsharp';
	if (ext === '.vbproj') return 'vb';
	return 'unknown';
}

function extractXmlTagValues(xml        , tagName        )           {
	const values           = [];
	const re = new RegExp(`<${tagName}\\b[^>]*>([\\s\\S]*?)</${tagName}>`, 'gi');
	let m                        ;
	while ((m = re.exec(xml)) !== null) {
		const trimmed = m[1].trim();
		if (trimmed.length > 0) {
			values.push(trimmed);
		}
	}
	return values;
}

function extractFirstXmlTagValue(xml        , tagName        )                {
	const vals = extractXmlTagValues(xml, tagName);
	return vals.length > 0 ? vals[vals.length - 1] : null;
}

function parseSlnx(xmlContent        , slnxPath        )                 {
	const clean = stripXmlComments(xmlContent);
	const slnDir = dirname(slnxPath);
	const folders                        = [];
	const projects                         = [];
	const configurations = new Set        (['Debug', 'Release']);

	const folderStack           = [];
	const tokenRe = /<(\/?)(Folder|Project|BuildType|Platform)\b([^>]*?)(\/?)>/gi;
	let m                        ;

	while ((m = tokenRe.exec(clean)) !== null) {
		const isClose = m[1] === '/';
		const tag = m[2].toLowerCase();
		const attrs = parseXmlAttributes(m[3]);
		const isSelfClosing = m[4] === '/';

		if (tag === 'folder') {
			if (isClose) {
				folderStack.pop();
				continue;
			}
			const rawName = attrs.Name ?? attrs.name ?? '';
			const cleanName = rawName.replace(/^\/+|\/+$/g, '');
			const fullFolderPath = rawName.startsWith('/')
				? `/${cleanName}/`
				: (folderStack.length > 0
					? posix.join(folderStack[folderStack.length - 1], cleanName) + '/'
					: `/${cleanName}/`);
			if (cleanName) {
				folders.push({ name: cleanName, path: fullFolderPath });
			}
			if (!isSelfClosing) {
				folderStack.push(fullFolderPath);
			}
		} else if (tag === 'project' && !isClose) {
			const relRaw = attrs.Path ?? attrs.path;
			if (!relRaw) continue;
			const relativePath = normalizeRelPath(relRaw);
			const fullPath = resolve(slnDir, relativePath);
			const name = basename(relativePath, extname(relativePath));
			projects.push({
				name,
				relativePath,
				fullPath,
				folderPath: folderStack.length > 0 ? folderStack[folderStack.length - 1] : null,
			});
		} else if (tag === 'buildtype' && !isClose) {
			const cfgName = attrs.Name ?? attrs.name;
			if (cfgName) configurations.add(cfgName);
		}
	}

	return {
		format: 'slnx',
		filePath: slnxPath,
		name: basename(slnxPath, extname(slnxPath)),
		folders,
		projects,
		configurations: [...configurations],
	};
}

function parseSln(content        , slnPath        )                 {
	const slnDir = dirname(slnPath);
	const rawFolders = new Map                                        ();
	const rawProjects         
		                 
		             
		                     
		             
	   = [];
	const nestedParents = new Map                ();
	const configurations = new Set        ();

	const projectLineRe = /^Project\("\{([0-9A-Fa-f-]+)\}"\)\s*=\s*"([^"]+)",\s*"([^"]+)",\s*"\{([0-9A-Fa-f-]+)\}"/gm;
	let m                        ;
	while ((m = projectLineRe.exec(content)) !== null) {
		const typeGuid = m[1].toUpperCase();
		const name = m[2];
		const relPath = normalizeRelPath(m[3]);
		const guid = m[4].toUpperCase();

		if (typeGuid === SOLUTION_FOLDER_TYPE_GUID) {
			rawFolders.set(guid, { name, guid });
		} else {
			rawProjects.push({ typeGuid, name, relativePath: relPath, guid });
		}
	}

	const nestedSection = content.match(
		/GlobalSection\(NestedProjects\)\s*=\s*preSolution([\s\S]*?)EndGlobalSection/i
	);
	if (nestedSection) {
		const pairRe = /\{([0-9A-Fa-f-]+)\}\s*=\s*\{([0-9A-Fa-f-]+)\}/g;
		while ((m = pairRe.exec(nestedSection[1])) !== null) {
			nestedParents.set(m[1].toUpperCase(), m[2].toUpperCase());
		}
	}

	const configSection = content.match(
		/GlobalSection\(SolutionConfigurationPlatforms\)\s*=\s*preSolution([\s\S]*?)EndGlobalSection/i
	);
	if (configSection) {
		const cfgRe = /^\s*([^|\r\n=]+)\|[^=\r\n]+=/gm;
		while ((m = cfgRe.exec(configSection[1])) !== null) {
			const cfg = m[1].trim();
			if (cfg) configurations.add(cfg);
		}
	}
	if (configurations.size === 0) {
		configurations.add('Debug');
		configurations.add('Release');
	}

	function buildFolderPath(guid        )                {
		const chain           = [];
		const visited = new Set        ();
		let cur                     = guid;
		while (cur && !visited.has(cur)) {
			visited.add(cur);
			const f = rawFolders.get(cur);
			if (!f) break;
			chain.unshift(f.name);
			cur = nestedParents.get(cur);
		}
		return chain.length > 0 ? `/${chain.join('/')}/` : null;
	}

	const folders                        = [];
	for (const [guid, f] of rawFolders.entries()) {
		folders.push({
			name: f.name,
			path: buildFolderPath(guid) ?? `/${f.name}/`,
			guid,
		});
	}

	const projects                         = rawProjects.map(p => {
		const parentGuid = nestedParents.get(p.guid);
		return {
			name: p.name,
			relativePath: p.relativePath,
			fullPath: resolve(slnDir, p.relativePath),
			folderPath: parentGuid ? buildFolderPath(parentGuid) : null,
			guid: p.guid,
			typeGuid: p.typeGuid,
		};
	});

	return {
		format: 'sln',
		filePath: slnPath,
		name: basename(slnPath, extname(slnPath)),
		folders,
		projects,
		configurations: [...configurations],
	};
}

function parseDirectoryBuildProps(xmlContent        , filePath        )                          {
	const clean = stripXmlComments(xmlContent);
	const properties                         = Object.create(null);
	const propKeys = [
		'TargetFramework',
		'TargetFrameworks',
		'LangVersion',
		'Nullable',
		'ImplicitUsings',
		'RootNamespace',
		'Authors',
		'Company',
		'TreatWarningsAsErrors',
		'ManagePackageVersionsCentrally',
	];
	for (const key of propKeys) {
		const val = extractFirstXmlTagValue(clean, key);
		if (val !== null) {
			properties[key] = val;
		}
	}
	return { filePath, properties };
}

function parseDirectoryPackagesProps(xmlContent        , filePath        )                             {
	const clean = stripXmlComments(xmlContent);
	const manageRaw = extractFirstXmlTagValue(clean, 'ManagePackageVersionsCentrally');
	const managePackageVersionsCentrally = manageRaw === null
		? true
		: manageRaw.toLowerCase() !== 'false';

	const packageVersions                         = Object.create(null);
	const globalPackageReferences                                                = [];

	const pvRe = /<PackageVersion\b([^>]*?)(?:\/>|>([\s\S]*?)<\/PackageVersion>)/gi;
	let m                        ;
	while ((m = pvRe.exec(clean)) !== null) {
		const attrs = parseXmlAttributes(m[1]);
		const id = attrs.Include ?? attrs.Update;
		const ver = attrs.Version ?? (m[2] ? extractFirstXmlTagValue(m[2], 'Version') : null);
		if (id && ver) {
			packageVersions[id] = ver;
		}
	}

	const gprRe = /<GlobalPackageReference\b([^>]*?)(?:\/>|>([\s\S]*?)<\/GlobalPackageReference>)/gi;
	while ((m = gprRe.exec(clean)) !== null) {
		const attrs = parseXmlAttributes(m[1]);
		const id = attrs.Include;
		const ver = attrs.Version ?? (m[2] ? extractFirstXmlTagValue(m[2], 'Version') : null);
		if (id) {
			globalPackageReferences.push({ id, version: ver });
		}
	}

	return {
		filePath,
		managePackageVersionsCentrally,
		packageVersions,
		globalPackageReferences,
	};
}

function parseGlobalJson(jsonContent        , filePath        )                 {
	try {
		const parsed = JSON.parse(jsonContent)     
			                                                                            
		 ;
		return {
			filePath,
			sdkVersion: typeof parsed.sdk?.version === 'string' ? parsed.sdk.version : null,
			rollForward: typeof parsed.sdk?.rollForward === 'string' ? parsed.sdk.rollForward : null,
			allowPrerelease: typeof parsed.sdk?.allowPrerelease === 'boolean' ? parsed.sdk.allowPrerelease : null,
		};
	} catch {
		return {
			filePath,
			sdkVersion: null,
			rollForward: null,
			allowPrerelease: null,
		};
	}
}

function parseCsproj(
	xmlContent        ,
	projectFilePath        ,
	inheritedBuildProps                                 ,
	cpmProps                                    
)                {
	const clean = stripXmlComments(xmlContent);
	const projDir = dirname(projectFilePath);
	const fileBaseName = basename(projectFilePath, extname(projectFilePath));

	const projectTagMatch = clean.match(/<Project\b([^>]*)>/i);
	let sdk                = projectTagMatch ? (parseXmlAttributes(projectTagMatch[1]).Sdk ?? null) : null;
	if (!sdk) {
		const sdkElem = clean.match(/<Sdk\b([^>]*)\/?>/i);
		if (sdkElem) {
			sdk = parseXmlAttributes(sdkElem[1]).Name ?? null;
		}
	}

	const buildDefaults = inheritedBuildProps?.properties ?? {};
	const tfmsRaw = extractFirstXmlTagValue(clean, 'TargetFrameworks')
		?? extractFirstXmlTagValue(clean, 'TargetFramework')
		?? buildDefaults.TargetFrameworks
		?? buildDefaults.TargetFramework
		?? '';

	const targetFrameworks = tfmsRaw
		.split(';')
		.map(s => s.trim())
		.filter(s => s.length > 0 && !s.startsWith('$('));

	const assemblyName = extractFirstXmlTagValue(clean, 'AssemblyName') ?? fileBaseName;
	const rootNamespace = extractFirstXmlTagValue(clean, 'RootNamespace')
		?? buildDefaults.RootNamespace
		?? assemblyName;
	const outputType = extractFirstXmlTagValue(clean, 'OutputType')
		?? (sdk && sdk.toLowerCase().includes('web') ? 'Exe' : 'Library');
	const langVersion = extractFirstXmlTagValue(clean, 'LangVersion') ?? buildDefaults.LangVersion ?? null;
	const nullable = extractFirstXmlTagValue(clean, 'Nullable') ?? buildDefaults.Nullable ?? null;
	const implicitUsings = extractFirstXmlTagValue(clean, 'ImplicitUsings') ?? buildDefaults.ImplicitUsings ?? null;
	const isTestRaw = extractFirstXmlTagValue(clean, 'IsTestProject');

	// Lookup helper for case-insensitive CPM package resolution
	const cpmMap = new Map                ();
	if (cpmProps?.managePackageVersionsCentrally) {
		for (const [k, v] of Object.entries(cpmProps.packageVersions)) {
			cpmMap.set(k.toLowerCase(), v);
		}
	}

	const packageReferences                         = [];
	const seenPkgIds = new Set        ();
	const pkgRe = /<PackageReference\b([^>]*?)(?:\/>|>([\s\S]*?)<\/PackageReference>)/gi;
	let m                        ;
	while ((m = pkgRe.exec(clean)) !== null) {
		const attrs = parseXmlAttributes(m[1]);
		const body = m[2] ?? '';
		const id = attrs.Include ?? attrs.Update;
		if (!id) continue;
		const inlineVer = attrs.Version ?? (body ? extractFirstXmlTagValue(body, 'Version') : null);
		const verOverride = attrs.VersionOverride ?? (body ? extractFirstXmlTagValue(body, 'VersionOverride') : null);
		const privateAssets = attrs.PrivateAssets ?? (body ? extractFirstXmlTagValue(body, 'PrivateAssets') : null);

		let resolvedVersion                = null;
		let versionSource                                        = 'unspecified';
		if (verOverride) {
			resolvedVersion = verOverride;
			versionSource = 'override';
		} else if (inlineVer) {
			resolvedVersion = inlineVer;
			versionSource = 'inline';
		} else if (cpmMap.has(id.toLowerCase())) {
			resolvedVersion = cpmMap.get(id.toLowerCase()) ;
			versionSource = 'cpm';
		}

		seenPkgIds.add(id.toLowerCase());
		packageReferences.push({
			id,
			version: inlineVer,
			versionOverride: verOverride,
			resolvedVersion,
			versionSource,
			privateAssets,
		});
	}

	// Include global package references from Directory.Packages.props
	if (cpmProps?.globalPackageReferences) {
		for (const gpr of cpmProps.globalPackageReferences) {
			if (!seenPkgIds.has(gpr.id.toLowerCase())) {
				packageReferences.push({
					id: gpr.id,
					version: gpr.version,
					versionOverride: null,
					resolvedVersion: gpr.version,
					versionSource: 'global',
					privateAssets: 'All',
				});
			}
		}
	}

	const projectReferences                         = [];
	const projRefRe = /<ProjectReference\b([^>]*?)(?:\/>|>([\s\S]*?)<\/ProjectReference>)/gi;
	while ((m = projRefRe.exec(clean)) !== null) {
		const attrs = parseXmlAttributes(m[1]);
		const inc = attrs.Include;
		if (!inc) continue;
		const rel = normalizeRelPath(inc);
		const fullPath = resolve(projDir, rel);
		projectReferences.push({
			relativePath: rel,
			fullPath,
			name: basename(rel, extname(rel)),
		});
	}

	const hasTestPackage = packageReferences.some(p => {
		const lower = p.id.toLowerCase();
		return lower === 'xunit'
			|| lower === 'xunit.v3'
			|| lower === 'xunit.core'
			|| lower === 'nunit'
			|| lower === 'mstest.testframework'
			|| lower === 'microsoft.net.test.sdk';
	});
	const isTestProject = isTestRaw !== null
		? isTestRaw.toLowerCase() === 'true'
		: (hasTestPackage || /tests?$/i.test(fileBaseName));

	const isExecutable = /^(exe|winexe)$/i.test(outputType)
		|| Boolean(sdk && sdk.toLowerCase().includes('web'));

	return {
		filePath: projectFilePath,
		name: fileBaseName,
		language: projectLanguageFromPath(projectFilePath),
		sdk,
		targetFrameworks,
		rootNamespace,
		assemblyName,
		outputType,
		langVersion,
		nullable,
		implicitUsings,
		isTestProject,
		isExecutable,
		packageReferences,
		projectReferences,
		directoryBuildPropsPath: inheritedBuildProps?.filePath ?? null,
		directoryPackagesPropsPath: cpmProps?.filePath ?? null,
	};
}

Object.defineProperty(exports, "parseSlnx", { enumerable: true, get: () => parseSlnx });
Object.defineProperty(exports, "parseSln", { enumerable: true, get: () => parseSln });
Object.defineProperty(exports, "parseDirectoryBuildProps", { enumerable: true, get: () => parseDirectoryBuildProps });
Object.defineProperty(exports, "parseDirectoryPackagesProps", { enumerable: true, get: () => parseDirectoryPackagesProps });
Object.defineProperty(exports, "parseGlobalJson", { enumerable: true, get: () => parseGlobalJson });
Object.defineProperty(exports, "parseCsproj", { enumerable: true, get: () => parseCsproj });

};

__awaModules["src/solution/workspaceModel.ts"] = function(module, exports, require) {
// Workspace solution/project discovery, Central Package Management resolution,
// project dependency graph, owning project resolution, and workspaceState persistence.

const { existsSync, readdirSync, readFileSync, statSync } = __awaRequire("node:fs");
const { dirname, extname, join, relative, resolve } = __awaRequire("node:path");
                                                      
const { parseCsproj, parseDirectoryBuildProps, parseDirectoryPackagesProps, parseGlobalJson, parseSln, parseSlnx } = __awaRequire("src/solution/solutionParser.ts");

const IGNORED_DIRS = new Set([
	'bin',
	'obj',
	'node_modules',
	'.git',
	'.vs',
	'.vscode',
	'.idea',
	'artifacts',
	'packages',
	'dist',
	'out',
	'TestResults',
]);

const STATE_ACTIVE_SOLUTION = 'awacode.csharp.activeSolution';
const STATE_ACTIVE_CONFIGURATION = 'awacode.csharp.activeConfiguration';
const STATE_ACTIVE_TFM = 'awacode.csharp.activeTargetFramework';

                                         
	                         
	                            
	                                      
	                          
	                                          
	                                  
	                                               
	                                                     
	                                           
	                                
 

function walkFiles(rootDir        , maxDepth = 6)           {
	const results           = [];
	function visit(dir        , depth        )       {
		if (depth > maxDepth) return;
		let entries          ;
		try {
			entries = readdirSync(dir).sort();
		} catch {
			return;
		}
		for (const name of entries) {
			if (IGNORED_DIRS.has(name) || name.startsWith('.')) {
				continue;
			}
			const full = join(dir, name);
			let st;
			try {
				st = statSync(full);
			} catch {
				continue;
			}
			if (st.isDirectory()) {
				visit(full, depth + 1);
			} else if (st.isFile()) {
				results.push(full);
			}
		}
	}
	if (existsSync(rootDir)) {
		visit(rootDir, 0);
	}
	return results;
}

function findNearestUpwardFile(
	startDir        ,
	fileName        ,
	boundaryRoot         
)                {
	let current = resolve(startDir);
	const boundary = boundaryRoot ? resolve(boundaryRoot) : null;
	for (let step = 0; step < 32; step++) {
		const candidate = join(current, fileName);
		if (existsSync(candidate)) {
			return candidate;
		}
		if (boundary && current === boundary) {
			break;
		}
		const parent = dirname(current);
		if (parent === current) {
			break;
		}
		current = parent;
	}
	return null;
}

function isUnderDir(filePath        , dirPath        )          {
	const rel = relative(resolve(dirPath), resolve(filePath));
	return rel === '' || (!rel.startsWith('..') && !rel.startsWith('/'));
}

class CSharpWorkspaceModel {
	        snapshot                                = null;

	       scan(
		workspaceRoots          ,
		options    
			                         
			                                
			                                           
			                                
		 
	)                         {
		const normalizedRoots = workspaceRoots.map(r => resolve(r)).filter(r => existsSync(r));
		const solutionPaths = new Set        ();
		const standaloneProjectPaths = new Set        ();
		const buildPropsCache = new Map                                 ();
		const packagesPropsCache = new Map                                    ();
		let globalJson                        = null;

		for (const root of normalizedRoots) {
			const files = walkFiles(root, 6);
			for (const file of files) {
				const ext = extname(file).toLowerCase();
				const lowerBase = file.slice(file.lastIndexOf('/') + 1).toLowerCase();
				if (ext === '.slnx' || ext === '.sln') {
					solutionPaths.add(file);
				} else if (ext === '.csproj' || ext === '.fsproj' || ext === '.vbproj') {
					standaloneProjectPaths.add(file);
				} else if (lowerBase === 'directory.build.props') {
					try {
						buildPropsCache.set(file, parseDirectoryBuildProps(readFileSync(file, 'utf8'), file));
					} catch {
						// Ignore unreadable props file.
					}
				} else if (lowerBase === 'directory.packages.props') {
					try {
						packagesPropsCache.set(file, parseDirectoryPackagesProps(readFileSync(file, 'utf8'), file));
					} catch {
						// Ignore unreadable packages props.
					}
				} else if (lowerBase === 'global.json' && !globalJson) {
					try {
						globalJson = parseGlobalJson(readFileSync(file, 'utf8'), file);
					} catch {
						// Ignore malformed global.json.
					}
				}
			}
		}

		// Parse all discovered solutions (.slnx preferred over .sln when sorting)
		const solutions                   = [];
		const sortedSolutionPaths = [...solutionPaths].sort((a, b) => {
			const aSlnx = a.toLowerCase().endsWith('.slnx') ? 0 : 1;
			const bSlnx = b.toLowerCase().endsWith('.slnx') ? 0 : 1;
			if (aSlnx !== bSlnx) return aSlnx - bSlnx;
			return a.localeCompare(b);
		});

		for (const slnPath of sortedSolutionPaths) {
			try {
				const raw = readFileSync(slnPath, 'utf8');
				const parsed = slnPath.toLowerCase().endsWith('.slnx')
					? parseSlnx(raw, slnPath)
					: parseSln(raw, slnPath);
				solutions.push(parsed);
			} catch {
				// Skip unreadable solution file.
			}
		}

		// Determine active solution from workspaceState -> defaultSolutionSetting -> first discovered
		const savedSln = options?.workspaceState?.get        (STATE_ACTIVE_SOLUTION);
		let activeSolution                        = null;
		const preferredPath = savedSln || options?.defaultSolutionSetting || '';
		if (preferredPath) {
			const resolvedPref = normalizedRoots.length > 0 && !preferredPath.startsWith('/')
				? resolve(normalizedRoots[0], preferredPath)
				: resolve(preferredPath);
			activeSolution = solutions.find(s => resolve(s.filePath) === resolvedPref) ?? null;
		}
		if (!activeSolution && solutions.length > 0) {
			activeSolution = solutions[0];
		}

		// Collect all unique projects from active/all solutions + standalone discovery
		const allProjectPaths = new Set        (standaloneProjectPaths);
		for (const sln of solutions) {
			for (const p of sln.projects) {
				if (existsSync(p.fullPath)) {
					allProjectPaths.add(p.fullPath);
				}
			}
		}

		const projects                  = [];
		for (const projPath of [...allProjectPaths].sort()) {
			const owningRoot = normalizedRoots.find(r => isUnderDir(projPath, r));
			const projDir = dirname(projPath);

			const nearestBuildPropsPath = findNearestUpwardFile(projDir, 'Directory.Build.props', owningRoot);
			let buildProps                                 = null;
			if (nearestBuildPropsPath) {
				buildProps = buildPropsCache.get(nearestBuildPropsPath) ?? null;
				if (!buildProps) {
					try {
						buildProps = parseDirectoryBuildProps(readFileSync(nearestBuildPropsPath, 'utf8'), nearestBuildPropsPath);
						buildPropsCache.set(nearestBuildPropsPath, buildProps);
					} catch {
						buildProps = null;
					}
				}
			}

			const nearestPkgPropsPath = findNearestUpwardFile(projDir, 'Directory.Packages.props', owningRoot);
			let pkgProps                                    = null;
			if (nearestPkgPropsPath) {
				pkgProps = packagesPropsCache.get(nearestPkgPropsPath) ?? null;
				if (!pkgProps) {
					try {
						pkgProps = parseDirectoryPackagesProps(readFileSync(nearestPkgPropsPath, 'utf8'), nearestPkgPropsPath);
						packagesPropsCache.set(nearestPkgPropsPath, pkgProps);
					} catch {
						pkgProps = null;
					}
				}
			}

			try {
				const raw = readFileSync(projPath, 'utf8');
				projects.push(parseCsproj(raw, projPath, buildProps, pkgProps));
			} catch {
				// Skip unreadable project.
			}
		}

		// Build project dependency graph (project name -> referenced project names)
		const dependencyGraph                           = Object.create(null);
		for (const proj of projects) {
			dependencyGraph[proj.name] = proj.projectReferences.map(r => r.name);
		}

		const savedConfig = options?.workspaceState?.get        (STATE_ACTIVE_CONFIGURATION);
		const selectedConfiguration                      =
			savedConfig === 'Release' || (!savedConfig && options?.defaultConfiguration === 'Release')
				? 'Release'
				: 'Debug';
		const selectedTargetFramework =
			options?.workspaceState?.get        (STATE_ACTIVE_TFM)
			?? options?.defaultTargetFramework
			?? '';

		this.snapshot = {
			workspaceRoots: normalizedRoots,
			solutions,
			activeSolution,
			projects,
			dependencyGraph,
			globalJson,
			directoryBuildProps: [...buildPropsCache.values()],
			directoryPackagesProps: [...packagesPropsCache.values()],
			selectedConfiguration,
			selectedTargetFramework,
		};

		return this.snapshot;
	}

	       getSnapshot()                                {
		return this.snapshot;
	}

	       findOwningProject(filePath        , snapshot                                )                       {
		const snap = snapshot ?? this.snapshot;
		if (!snap) return null;
		const absFile = resolve(filePath);
		let best                       = null;
		let bestDirLen = -1;
		for (const proj of snap.projects) {
			const projDir = dirname(resolve(proj.filePath));
			if (isUnderDir(absFile, projDir) && projDir.length > bestDirLen) {
				best = proj;
				bestDirLen = projDir.length;
			}
		}
		return best;
	}

	       findAllCSharpFiles(workspaceRoots          , maxFiles = 500)           {
		const files           = [];
		for (const root of workspaceRoots) {
			for (const f of walkFiles(resolve(root), 8)) {
				if (f.toLowerCase().endsWith('.cs')) {
					files.push(f);
					if (files.length >= maxFiles) return files;
				}
			}
		}
		return files;
	}
}

Object.defineProperty(exports, "STATE_ACTIVE_SOLUTION", { enumerable: true, get: () => STATE_ACTIVE_SOLUTION });
Object.defineProperty(exports, "STATE_ACTIVE_CONFIGURATION", { enumerable: true, get: () => STATE_ACTIVE_CONFIGURATION });
Object.defineProperty(exports, "STATE_ACTIVE_TFM", { enumerable: true, get: () => STATE_ACTIVE_TFM });
Object.defineProperty(exports, "CSharpWorkspaceModel", { enumerable: true, get: () => CSharpWorkspaceModel });

};

__awaModules["src/testing/testCodeLensProvider.ts"] = function(module, exports, require) {
// Test CodeLens Provider: emits clickable "▶ 运行测试" and "🐞 调试测试" CodeLenses
// above every discovered xUnit, NUnit, and MSTest test class & test method.

                                                         
                                                                                              
                                                                          
const { discoverTestsInSource } = __awaRequire("src/testing/testDiscovery.ts");
                                                         

class CSharpTestCodeLensProvider                             {
	                 runtime             ;
	                 workspaceModel                      ;
	                 testManager                   ;
	                 emitter;
	                onDidChangeCodeLenses             ;

	constructor(runtime             , workspaceModel                      , testManager                   ) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.testManager = testManager;
		this.emitter = runtime.createEventEmitter      ();
		this.onDidChangeCodeLenses = this.emitter.event;

		testManager.onDidChangeTests(() => {
			this.emitter.fire(undefined);
		});
	}

	       provideCodeLenses(document              )             {
		if (document.languageId !== 'csharp') return [];
		if (!this.runtime.getSettings().enableTestCodeLens) return [];

		const owning = this.workspaceModel.findOwningProject(document.fileName);
		const discovered = discoverTestsInSource(
			document.getText(),
			document.fileName,
			owning?.name ?? 'Workspace',
			owning?.filePath ?? ''
		);
		if (discovered.length === 0) return [];

		const { Position, Range } = this.runtime.vscode;
		const lenses             = [];

		// Group by class to emit class-level Run/Debug All Tests CodeLenses
		const seenClasses = new Set        ();
		for (const t of discovered) {
			const classKey = `${t.namespace}.${t.className}@${t.classLine}`;
			if (!seenClasses.has(classKey)) {
				seenClasses.add(classKey);
				const clsLineZero = Math.max(0, t.classLine - 1);
				const clsRange = new Range(new Position(clsLineZero, 0), new Position(clsLineZero, 0));
				const classFqn = t.namespace && t.namespace !== '(global)'
					? `${t.namespace}.${t.className}`
					: t.className;

				lenses.push(
					this.runtime.createCodeLens(clsRange, {
						title: '▶ 运行测试',
						tooltip: `Run all tests in ${t.className}`,
						command: 'awacode.csharp.test.runAtCursor',
						arguments: [{ fqn: classFqn, projectPath: t.projectPath, filePath: t.filePath }],
					})
				);
				lenses.push(
					this.runtime.createCodeLens(clsRange, {
						title: '🐞 调试测试',
						tooltip: `Debug all tests in ${t.className}`,
						command: 'awacode.csharp.test.debugAtCursor',
						arguments: [{ fqn: classFqn, projectPath: t.projectPath, filePath: t.filePath }],
					})
				);
			}

			// Method-level Run & Debug CodeLenses (reflecting live outcome badge when available)
			const lineZero = Math.max(0, t.line - 1);
			const range = new Range(new Position(lineZero, 0), new Position(lineZero, 0));
			const state = this.testManager.getTestState(t.fqn);
			let runTitle = '▶ 运行测试';
			if (state?.outcome === 'passed') {
				runTitle = `✓ 运行测试 (${state.durationMs}ms)`;
			} else if (state?.outcome === 'failed') {
				runTitle = `✗ 运行测试 (${state.durationMs}ms)`;
			} else if (state?.outcome === 'running') {
				runTitle = '⟳ 运行中...';
			}

			lenses.push(
				this.runtime.createCodeLens(range, {
					title: runTitle,
					tooltip: `Run ${t.fqn}`,
					command: 'awacode.csharp.test.runAtCursor',
					arguments: [{ fqn: t.fqn, projectPath: t.projectPath, filePath: t.filePath }],
				})
			);
			lenses.push(
				this.runtime.createCodeLens(range, {
					title: '🐞 调试测试',
					tooltip: `Debug ${t.fqn}`,
					command: 'awacode.csharp.test.debugAtCursor',
					arguments: [{ fqn: t.fqn, projectPath: t.projectPath, filePath: t.filePath }],
				})
			);
		}

		return lenses;
	}
}

function registerTestCodeLens(
	runtime             ,
	workspaceModel                      ,
	testManager                   
)                                                                {
	const provider = new CSharpTestCodeLensProvider(runtime, workspaceModel, testManager);
	const reg = runtime.safeRegisterCodeLensProvider({ language: 'csharp' }, provider);
	return { provider, registered: reg.registered };
}

Object.defineProperty(exports, "CSharpTestCodeLensProvider", { enumerable: true, get: () => CSharpTestCodeLensProvider });
Object.defineProperty(exports, "registerTestCodeLens", { enumerable: true, get: () => registerTestCodeLens });

};

__awaModules["src/testing/testDiscovery.ts"] = function(module, exports, require) {
// Multi-framework C# Test Discovery (xUnit v2/v3, NUnit, MSTest) via fast AST/attribute scan
// plus optional authoritative `dotnet test --no-build --list-tests` reconciliation.

const { existsSync, readdirSync, readFileSync, statSync } = __awaRequire("node:fs");
const { dirname, join, resolve } = __awaRequire("node:path");
                                                                                                  
const { maskCommentsAndStrings, parseCSharpDocument } = __awaRequire("src/utils/csharpAstLite.ts");

                                                             

                                     
	           
	            
	                    
	                    
	                 
	                                                          
	                                                              
	                  
	                  
	                   
	                             
	                         
	                      
	                     
 

const IGNORED_DIRS = new Set(['bin', 'obj', '.git', '.vs', 'node_modules', 'TestResults']);

const XUNIT_ATTRS = new Set(['Fact', 'FactAttribute', 'Theory', 'TheoryAttribute', 'StaFact', 'WpfFact']);
const XUNIT_DATA_ATTRS = new Set(['InlineData', 'InlineDataAttribute', 'MemberData', 'MemberDataAttribute', 'ClassData', 'ClassDataAttribute']);
const NUNIT_ATTRS = new Set(['Test', 'TestAttribute', 'TestCase', 'TestCaseAttribute', 'TestCaseSource', 'TestCaseSourceAttribute', 'Theory']);
const NUNIT_DATA_ATTRS = new Set(['TestCase', 'TestCaseAttribute', 'TestCaseSource', 'TestCaseSourceAttribute']);
const MSTEST_ATTRS = new Set(['TestMethod', 'TestMethodAttribute', 'DataTestMethod', 'DataTestMethodAttribute']);
const MSTEST_DATA_ATTRS = new Set(['DataRow', 'DataRowAttribute', 'DynamicData', 'DynamicDataAttribute']);

function extractAttributeNamesFromBlock(lines          , methodLineZero        )           {
	const attrs           = [];
	let lineIdx = methodLineZero - 1;
	let collecting = true;
	let bracketBalance = 0;

	while (lineIdx >= 0 && collecting) {
		const trimmed = lines[lineIdx].trim();
		if (trimmed === '' || trimmed.startsWith('///') || trimmed.startsWith('//')) {
			if (attrs.length > 0 && bracketBalance === 0 && trimmed === '') {
				break;
			}
			lineIdx--;
			continue;
		}
		if (trimmed.startsWith('#')) {
			lineIdx--;
			continue;
		}

		// Track multiline attributes walking upward
		for (let i = trimmed.length - 1; i >= 0; i--) {
			if (trimmed[i] === ']') bracketBalance++;
			else if (trimmed[i] === '[') bracketBalance--;
		}

		if (trimmed.startsWith('[') || trimmed.endsWith(']') || bracketBalance > 0) {
			// Extract attribute tokens inside [...]
			const attrRe = /(?:\[|,)\s*(?:[a-z]+\s*:\s*)?([A-Za-z_][\w.]*)/g;
			let m                        ;
			while ((m = attrRe.exec(trimmed)) !== null) {
				attrs.push(m[1]);
			}
			lineIdx--;
			continue;
		}
		collecting = false;
	}

	return attrs;
}

function classifyTestAttributes(
	rawAttrs          ,
	sourceUsings             
)                                                                                           {
	if (rawAttrs.length === 0) return null;
	const simpleNames = rawAttrs.map(a => a.split('.').pop() ?? a);

	const hasXunitUsing = sourceUsings.has('Xunit');
	const hasNunitUsing = sourceUsings.has('NUnit.Framework');
	const hasMsTestUsing = sourceUsings.has('Microsoft.VisualStudio.TestTools.UnitTesting');

	// Check explicit qualified prefixes first
	for (const a of rawAttrs) {
		if (a.startsWith('Xunit.')) {
			const simple = a.split('.').pop() ;
			if (XUNIT_ATTRS.has(simple)) {
				const isParam = simple.startsWith('Theory') || simpleNames.some(n => XUNIT_DATA_ATTRS.has(n));
				const dataCount = simpleNames.filter(n => n === 'InlineData' || n === 'InlineDataAttribute').length;
				return { framework: 'xunit', isParameterized: isParam, dataCaseCount: dataCount };
			}
		}
		if (a.startsWith('NUnit.Framework.')) {
			const simple = a.split('.').pop() ;
			if (NUNIT_ATTRS.has(simple)) {
				const isParam = simpleNames.some(n => NUNIT_DATA_ATTRS.has(n));
				const dataCount = simpleNames.filter(n => n === 'TestCase' || n === 'TestCaseAttribute').length;
				return { framework: 'nunit', isParameterized: isParam, dataCaseCount: dataCount };
			}
		}
		if (a.startsWith('Microsoft.VisualStudio.TestTools.UnitTesting.')) {
			const simple = a.split('.').pop() ;
			if (MSTEST_ATTRS.has(simple)) {
				const isParam = simple.startsWith('DataTestMethod') || simpleNames.some(n => MSTEST_DATA_ATTRS.has(n));
				const dataCount = simpleNames.filter(n => n === 'DataRow' || n === 'DataRowAttribute').length;
				return { framework: 'mstest', isParameterized: isParam, dataCaseCount: dataCount };
			}
		}
	}

	// MSTest unambiguous attributes
	if (simpleNames.some(n => MSTEST_ATTRS.has(n))) {
		const isParam = simpleNames.includes('DataTestMethod') || simpleNames.includes('DataTestMethodAttribute') || simpleNames.some(n => MSTEST_DATA_ATTRS.has(n));
		const dataCount = simpleNames.filter(n => n === 'DataRow' || n === 'DataRowAttribute').length;
		return { framework: 'mstest', isParameterized: isParam, dataCaseCount: dataCount };
	}

	// NUnit unambiguous attributes ([Test], [TestCase], [TestCaseSource])
	if (simpleNames.some(n => n === 'Test' || n === 'TestAttribute' || NUNIT_DATA_ATTRS.has(n))) {
		const isParam = simpleNames.some(n => NUNIT_DATA_ATTRS.has(n));
		const dataCount = simpleNames.filter(n => n === 'TestCase' || n === 'TestCaseAttribute').length;
		return { framework: 'nunit', isParameterized: isParam, dataCaseCount: dataCount };
	}

	// xUnit ([Fact], [Theory], [InlineData], [MemberData], [ClassData])
	if (simpleNames.some(n => XUNIT_ATTRS.has(n))) {
		// Disambiguate [Theory] between NUnit and xUnit
		if (!simpleNames.some(n => n === 'Fact' || n === 'FactAttribute') && hasNunitUsing && !hasXunitUsing && !hasMsTestUsing) {
			return { framework: 'nunit', isParameterized: true, dataCaseCount: 0 };
		}
		const isParam = simpleNames.some(n => n === 'Theory' || n === 'TheoryAttribute' || XUNIT_DATA_ATTRS.has(n));
		const dataCount = simpleNames.filter(n => n === 'InlineData' || n === 'InlineDataAttribute').length;
		return { framework: 'xunit', isParameterized: isParam, dataCaseCount: dataCount };
	}

	return null;
}

function discoverTestsInSource(
	source        ,
	filePath        ,
	projectName = 'Workspace',
	projectPath = ''
)                       {
	const parsed = parseCSharpDocument(source);
	const masked = maskCommentsAndStrings(source);
	const maskedLines = masked.split(/\r?\n/);
	const usingTargets = new Set(parsed.usings.map(u => u.target));
	const ns = parsed.namespaceDecl?.name ?? '';
	const results                       = [];

	for (const typeDecl of parsed.types) {
		if (typeDecl.kind === 'interface' || typeDecl.kind === 'enum') continue;
		for (const member of typeDecl.members) {
			if (member.kind !== 'method') continue;
			const rawAttrs = extractAttributeNamesFromBlock(maskedLines, member.lineStart);
			const classified = classifyTestAttributes(rawAttrs, usingTargets);
			if (!classified) continue;

			const fqn = ns
				? `${ns}.${typeDecl.name}.${member.name}`
				: `${typeDecl.name}.${member.name}`;

			results.push({
				id: `${projectPath || projectName}::${fqn}`,
				fqn,
				projectName,
				projectPath,
				filePath: resolve(filePath),
				line: member.lineStart + 1,
				classLine: typeDecl.lineStart + 1,
				namespace: ns || '(global)',
				className: typeDecl.name,
				methodName: member.name,
				framework: classified.framework,
				isParameterized: classified.isParameterized,
				dataCaseCount: classified.dataCaseCount,
				attributes: rawAttrs,
			});
		}
	}

	return results;
}

function collectCsFilesInDir(dir        , maxDepth = 7)           {
	const out           = [];
	function walk(current        , depth        )       {
		if (depth > maxDepth || !existsSync(current)) return;
		let entries          ;
		try {
			entries = readdirSync(current).sort();
		} catch {
			return;
		}
		for (const name of entries) {
			if (IGNORED_DIRS.has(name) || name.startsWith('.')) continue;
			const full = join(current, name);
			let st;
			try {
				st = statSync(full);
			} catch {
				continue;
			}
			if (st.isDirectory()) {
				walk(full, depth + 1);
			} else if (st.isFile() && name.toLowerCase().endsWith('.cs')) {
				out.push(full);
			}
		}
	}
	walk(dir, 0);
	return out;
}

function discoverTestsInWorkspace(
	_workspaceModel                      ,
	snapshot                        
)                       {
	const allTests                       = [];
	const testProjects = snapshot.projects.filter(p => p.isTestProject);
	const projectsToScan = testProjects.length > 0 ? testProjects : snapshot.projects;

	for (const proj of projectsToScan) {
		const projDir = dirname(proj.filePath);
		const csFiles = collectCsFilesInDir(projDir);
		for (const csFile of csFiles) {
			try {
				const content = readFileSync(csFile, 'utf8');
				// Fast pre-check before full AST parse
				if (!/\[(Fact|Theory|Test|TestCase|TestMethod|DataTestMethod|Xunit\.|NUnit\.|Microsoft\.VisualStudio\.TestTools)/.test(content)) {
					continue;
				}
				const found = discoverTestsInSource(content, csFile, proj.name, proj.filePath);
				allTests.push(...found);
			} catch {
				// Ignore unreadable files.
			}
		}
	}

	allTests.sort((a, b) => a.projectName.localeCompare(b.projectName) || a.fqn.localeCompare(b.fqn));
	return allTests;
}

function parseDotnetListTestsOutput(output        )           {
	const lines = output.split(/\r?\n/);
	const tests           = [];
	let inSection = false;

	for (const rawLine of lines) {
		if (/The following Tests are available:/i.test(rawLine)) {
			inSection = true;
			continue;
		}
		if (!inSection) continue;
		if (rawLine.trim() === '') {
			continue;
		}
		if (/^\s{2,}\S/.test(rawLine)) {
			const trimmed = rawLine.trim();
			if (trimmed && !trimmed.startsWith('Test run')) {
				tests.push(trimmed);
			}
		} else {
			inSection = false;
		}
	}

	return tests;
}

function reconcileWithDotnetListTests(
	discovered                      ,
	listedFqns          
)   
	                     
	                          
	                            
  {
	const baseFqnSet = new Set(discovered.map(t => t.fqn));
	let matchedCount = 0;
	const extraFromDotnet           = [];

	for (const listed of listedFqns) {
		const withoutArgs = listed.replace(/\(.*\)$/, '').trim();
		if (baseFqnSet.has(withoutArgs) || baseFqnSet.has(listed)) {
			matchedCount++;
		} else {
			extraFromDotnet.push(listed);
		}
	}

	return { matchedCount, extraFromDotnet, tests: discovered };
}

Object.defineProperty(exports, "discoverTestsInSource", { enumerable: true, get: () => discoverTestsInSource });
Object.defineProperty(exports, "discoverTestsInWorkspace", { enumerable: true, get: () => discoverTestsInWorkspace });
Object.defineProperty(exports, "parseDotnetListTestsOutput", { enumerable: true, get: () => parseDotnetListTestsOutput });
Object.defineProperty(exports, "reconcileWithDotnetListTests", { enumerable: true, get: () => reconcileWithDotnetListTests });

};

__awaModules["src/testing/testRunner.ts"] = function(module, exports, require) {
// Real .NET TRX Test Runner & live in-memory TestRunState manager + all 7 Test Explorer commands.

const { execFile } = __awaRequire("node:child_process");
const { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync } = __awaRequire("node:fs");
const { tmpdir } = __awaRequire("node:os");
const { dirname, join, resolve } = __awaRequire("node:path");
const { promisify } = __awaRequire("node:util");
                                                         
                                                    
const { detectCSharpTooling } = __awaRequire("src/server/serverDetector.ts");
                                                                          
const { discoverTestsInSource, discoverTestsInWorkspace, parseDotnetListTestsOutput, reconcileWithDotnetListTests } = __awaRequire("src/testing/testDiscovery.ts");
const { parseTrxXml } = __awaRequire("src/testing/trxParser.ts");

const execFileAsync = promisify(execFile);

                                   
	            
	                          
	                   
	                            
	                                
	                  
 

                                     
	            
	                 
	                   
	                         
	                               
	               
	               
 

class CSharpTestManager {
	                 runtime             ;
	                 workspaceModel                      ;
	                 emitter;
	        discoveredTests                       = [];
	                 runStates = new Map                          ();
	                onDidChangeTests             ;

	constructor(runtime             , workspaceModel                      ) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.emitter = runtime.createEventEmitter      ();
		this.onDidChangeTests = this.emitter.event;
	}

	       getDiscoveredTests()                       {
		return [...this.discoveredTests];
	}

	       getTestState(fqn        )                               {
		return this.runStates.get(fqn);
	}

	       getAllStates()                                   {
		const out                                   = Object.create(null);
		for (const [k, v] of this.runStates.entries()) {
			out[k] = v;
		}
		return out;
	}

	       setTestState(state                  )       {
		this.runStates.set(state.fqn, state);
		this.emitter.fire(undefined);
	}

	       discoverWorkspaceTests(explicitRoots           )                       {
		const settings = this.runtime.getSettings();
		const roots = explicitRoots ?? this.runtime.getWorkspaceRoots();
		const snap = this.workspaceModel.scan(roots, {
			workspaceState: this.runtime.context.workspaceState,
			defaultSolutionSetting: settings.defaultSolution,
			defaultConfiguration: settings.buildConfiguration,
			defaultTargetFramework: settings.targetFramework,
		});
		this.discoveredTests = discoverTestsInWorkspace(this.workspaceModel, snap);
		this.emitter.fire(undefined);
		return this.getDiscoveredTests();
	}

	       async reconcileWithDotnetList(projectOrSlnPath        )           
		            
		                    
		                     
		                          
	   {
		const settings = this.runtime.getSettings();
		const tooling = detectCSharpTooling(settings);
		if (!tooling.dotnet.path) {
			return { ok: false, listedCount: 0, matchedCount: 0, extraFromDotnet: [] };
		}
		try {
			const { stdout } = await execFileAsync(
				tooling.dotnet.path,
				['test', projectOrSlnPath, '--no-build', '--list-tests', '--nologo'],
				{ cwd: dirname(projectOrSlnPath), timeout: 60_000, maxBuffer: 8 * 1024 * 1024 }
			);
			const listed = parseDotnetListTestsOutput(stdout);
			const rec = reconcileWithDotnetListTests(this.discoveredTests, listed);
			return {
				ok: true,
				listedCount: listed.length,
				matchedCount: rec.matchedCount,
				extraFromDotnet: rec.extraFromDotnet,
			};
		} catch {
			return { ok: false, listedCount: 0, matchedCount: 0, extraFromDotnet: [] };
		}
	}

	       async runTestsWithTrx(options   
		                   
		                          
		                                    
		                   
		                  
	 )                              {
		const settings = this.runtime.getSettings();
		const tooling = detectCSharpTooling(settings);
		if (!tooling.dotnet.path) {
			return {
				ok: false,
				exitCode: 1,
				targetPath: options.targetPath,
				filterFqn: options.filterFqn ?? null,
				report: null,
				stdout: '',
				stderr: 'dotnet CLI not found.',
			};
		}

		// Mark matching tests as running
		const now = Date.now();
		for (const t of this.discoveredTests) {
			if (!options.filterFqn || t.fqn.includes(options.filterFqn)) {
				this.runStates.set(t.fqn, {
					fqn: t.fqn,
					outcome: 'running',
					durationMs: 0,
					errorMessage: null,
					stackFrames: [],
					lastRunAt: now,
				});
			}
		}
		this.emitter.fire(undefined);

		const tempTrxDir = mkdtempSync(join(tmpdir(), 'awa-csharp-trx-'));
		const trxFileName = 'results.trx';
		const args = [
			'test',
			options.targetPath,
			'-c',
			options.configuration ?? settings.buildConfiguration,
			'--nologo',
			'--results-directory',
			tempTrxDir,
			'--logger',
			`trx;LogFileName=${trxFileName}`,
		];
		if (options.framework) args.push('-f', options.framework);
		if (options.noBuild) args.push('--no-build');
		if (options.filterFqn) args.push('--filter', `FullyQualifiedName~${options.filterFqn}`);

		let stdout = '';
		let stderr = '';
		let exitCode = 0;

		try {
			const res = await execFileAsync(tooling.dotnet.path, args, {
				cwd: dirname(options.targetPath),
				timeout: 180_000,
				maxBuffer: 16 * 1024 * 1024,
			});
			stdout = res.stdout;
			stderr = res.stderr;
		} catch (err) {
			const e = err                                                                                  ;
			exitCode = typeof e.code === 'number' ? e.code : 1;
			stdout = typeof e.stdout === 'string' ? e.stdout : '';
			stderr = typeof e.stderr === 'string' ? e.stderr : (e.message ?? String(err));
		}

		let report                         = null;
		try {
			const candidateTrx = join(tempTrxDir, trxFileName);
			let trxPath                = existsSync(candidateTrx) ? candidateTrx : null;
			if (!trxPath && existsSync(tempTrxDir)) {
				const files = readdirSync(tempTrxDir).filter(f => f.toLowerCase().endsWith('.trx'));
				if (files.length > 0) trxPath = join(tempTrxDir, files[0]);
			}
			if (trxPath) {
				const xml = readFileSync(trxPath, 'utf8');
				report = parseTrxXml(xml);
				this.ingestTrxReport(report);
			}
		} finally {
			try {
				rmSync(tempTrxDir, { recursive: true, force: true });
			} catch {
				// Best-effort temp cleanup.
			}
		}

		return {
			ok: exitCode === 0,
			exitCode,
			targetPath: options.targetPath,
			filterFqn: options.filterFqn ?? null,
			report,
			stdout,
			stderr,
		};
	}

	       ingestTrxReport(report                 )       {
		const now = Date.now();
		for (const item of report.results) {
			const baseFqn = item.fqn.replace(/\(.*\)$/, '');
			const existing = this.runStates.get(baseFqn);
			// For parameterized theories with multiple cases, any failure overrides pass
			const outcome                   = existing && existing.lastRunAt === now && existing.outcome === 'failed'
				? 'failed'
				: item.outcome;
			this.runStates.set(baseFqn, {
				fqn: baseFqn,
				outcome,
				durationMs: (existing && existing.lastRunAt === now ? existing.durationMs : 0) + item.durationMs,
				errorMessage: item.errorMessage ?? existing?.errorMessage ?? null,
				stackFrames: item.stackFrames.length > 0 ? item.stackFrames : (existing?.stackFrames ?? []),
				lastRunAt: now,
			});
		}
		this.emitter.fire(undefined);
	}

	       findTestAtCursor(source        , filePath        , cursorLineZero        )                            {
		const owning = this.workspaceModel.findOwningProject(filePath);
		const testsInFile = discoverTestsInSource(source, filePath, owning?.name ?? 'Workspace', owning?.filePath ?? '');
		if (testsInFile.length === 0) return null;
		const oneBased = cursorLineZero + 1;
		// Prefer test whose declaration is closest at or above cursor
		const aboveOrAt = testsInFile.filter(t => t.line <= oneBased);
		if (aboveOrAt.length > 0) {
			return aboveOrAt[aboveOrAt.length - 1];
		}
		return testsInFile[0];
	}
}

function registerTestCommands(
	runtime             ,
	workspaceModel                      ,
	testManager                   ,
	debugBuilder                                                                          
)       {
	const { vscode, context } = runtime;

	function resolveTargetFromArg(rawArg          )                                                                           {
		if (!rawArg || typeof rawArg !== 'object') return {};
		const obj = rawArg                           ;
		return {
			projectPath: typeof obj.projectPath === 'string' ? obj.projectPath : undefined,
			fqn: typeof obj.fqn === 'string' ? obj.fqn : undefined,
			filePath: typeof obj.filePath === 'string' ? obj.filePath : undefined,
			line: typeof obj.line === 'number' ? obj.line : undefined,
		};
	}

	// 1. Discover tests
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.discover', async (rawArg          ) => {
			const args = (rawArg && typeof rawArg === 'object' ? rawArg : undefined)                                                               ;
			const tests = testManager.discoverWorkspaceTests(args?.workspaceRoot ? [resolve(args.workspaceRoot)] : undefined);
			let reconciled = null;
			if (args?.listTests) {
				const snap = workspaceModel.getSnapshot();
				const target = snap?.activeSolution?.filePath ?? snap?.projects.find(p => p.isTestProject)?.filePath;
				if (target) {
					reconciled = await testManager.reconcileWithDotnetList(target);
				}
			}
			runtime.log(`Discovered ${tests.length} C# test method(s).`);
			return { ok: true, count: tests.length, tests, reconciled };
		})
	);

	// 2. Run all tests
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.runAll', async (rawArg          ) => {
			const args = (rawArg && typeof rawArg === 'object' ? rawArg : undefined)                                                            ;
			const tests = testManager.discoverWorkspaceTests(args?.workspaceRoot ? [resolve(args.workspaceRoot)] : undefined);
			const snap = workspaceModel.getSnapshot();
			const target = snap?.activeSolution?.filePath ?? snap?.projects.find(p => p.isTestProject)?.filePath;
			if (!target) {
				await runtime.notify('warning', 'No C# solution or test project found.');
				return { ok: false, reason: 'no-test-target', discoveredCount: tests.length };
			}
			if (args?.dryRun) {
				return { ok: true, dryRun: true, targetPath: target, discoveredCount: tests.length };
			}
			const res = await testManager.runTestsWithTrx({ targetPath: target });
			await runtime.notify(
				res.ok ? 'info' : 'error',
				res.report
					? `C# Tests: ${res.report.passed} passed, ${res.report.failed} failed, ${res.report.skipped} skipped.`
					: `C# Tests finished with exit code ${res.exitCode}.`
			);
			return res;
		})
	);

	// 3. Run project / node tests
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.runProject', async (rawArg          ) => {
			const arg = resolveTargetFromArg(rawArg);
			const snap = workspaceModel.getSnapshot() ?? workspaceModel.scan(runtime.getWorkspaceRoots());
			let projectPath = arg.projectPath;
			if (!projectPath) {
				const testProjs = snap.projects.filter(p => p.isTestProject);
				const list = testProjs.length > 0 ? testProjs : snap.projects;
				if (list.length === 0) return { ok: false, reason: 'no-test-projects' };
				if (list.length === 1) {
					projectPath = list[0].filePath;
				} else {
					const picked = await vscode.window.showQuickPick(
						list.map(p => ({ label: p.name, detail: p.filePath, filePath: p.filePath })),
						{ title: 'Run Project Tests (运行项目测试)', placeHolder: 'Select test project' }
					);
					if (!picked) return { ok: false, cancelled: true };
					projectPath = picked.filePath;
				}
			}
			return await testManager.runTestsWithTrx({ targetPath: projectPath, filterFqn: arg.fqn ?? null });
		})
	);

	// 4. Run test at cursor (or specified FQN from CodeLens / Test Explorer)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.runAtCursor', async (rawArg          ) => {
			const arg = resolveTargetFromArg(rawArg);
			const dryRun = Boolean((rawArg                                    )?.dryRun);
			let targetFqn = arg.fqn;
			let projectPath = arg.projectPath;

			if (!targetFqn) {
				const active = await runtime.getActiveDocument(arg.filePath);
				if (!active) {
					await runtime.notify('warning', 'Open a C# test file to run test at cursor.');
					return { ok: false, reason: 'no-active-document' };
				}
				const line = active.editor?.selection?.active?.line ?? 0;
				const found = testManager.findTestAtCursor(active.document.getText(), active.document.fileName, line);
				if (!found) {
					await runtime.notify('warning', 'No xUnit/NUnit/MSTest test method found in current file.');
					return { ok: false, reason: 'no-test-at-cursor' };
				}
				targetFqn = found.fqn;
				projectPath = projectPath || found.projectPath;
			}

			const snap = workspaceModel.getSnapshot() ?? workspaceModel.scan(runtime.getWorkspaceRoots());
			const resolvedTarget = projectPath || snap.activeSolution?.filePath || snap.projects.find(p => p.isTestProject)?.filePath;
			if (!resolvedTarget) {
				return { ok: false, reason: 'no-test-target', fqn: targetFqn };
			}
			if (dryRun) {
				return { ok: true, dryRun: true, targetPath: resolvedTarget, filterFqn: targetFqn };
			}
			return await testManager.runTestsWithTrx({ targetPath: resolvedTarget, filterFqn: targetFqn });
		})
	);

	// 5. Run failed tests
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.runFailed', async (rawArg          ) => {
			const dryRun = Boolean((rawArg                                    )?.dryRun);
			const states = testManager.getAllStates();
			const failedFqns = Object.values(states).filter(s => s.outcome === 'failed').map(s => s.fqn);
			if (failedFqns.length === 0) {
				await runtime.notify('info', 'No failed tests recorded to re-run.');
				return { ok: true, failedCount: 0, ran: false };
			}
			const snap = workspaceModel.getSnapshot() ?? workspaceModel.scan(runtime.getWorkspaceRoots());
			const target = snap.activeSolution?.filePath ?? snap.projects.find(p => p.isTestProject)?.filePath;
			if (!target) {
				return { ok: false, reason: 'no-test-target', failedFqns };
			}
			if (dryRun) {
				return { ok: true, dryRun: true, failedCount: failedFqns.length, failedFqns, targetPath: target };
			}
			const results                       = [];
			for (const fqn of failedFqns) {
				results.push(await testManager.runTestsWithTrx({ targetPath: target, filterFqn: fqn }));
			}
			return { ok: results.every(r => r.ok), failedCount: failedFqns.length, results };
		})
	);

	// 6. Debug test at cursor (or from CodeLens / Test Explorer)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.debugAtCursor', async (rawArg          ) => {
			const arg = resolveTargetFromArg(rawArg);
			let targetFqn = arg.fqn;
			let projectPath = arg.projectPath;

			if (!targetFqn) {
				const active = await runtime.getActiveDocument(arg.filePath);
				if (active) {
					const line = active.editor?.selection?.active?.line ?? 0;
					const found = testManager.findTestAtCursor(active.document.getText(), active.document.fileName, line);
					if (found) {
						targetFqn = found.fqn;
						projectPath = projectPath || found.projectPath;
					}
				}
			}

			if (!targetFqn) {
				await runtime.notify('warning', 'No test method found at cursor to debug.');
				return { ok: false, reason: 'no-test-at-cursor' };
			}

			const snap = workspaceModel.getSnapshot() ?? workspaceModel.scan(runtime.getWorkspaceRoots());
			const resolvedProject = projectPath || snap.projects.find(p => p.isTestProject)?.filePath || '';
			const debugConfig = debugBuilder
				? debugBuilder(resolvedProject, targetFqn)
				: {
					name: `Debug Test: ${targetFqn.split('.').pop()}`,
					type: 'awa-coreclr',
					request: 'launch',
					program: 'dotnet',
					args: ['test', resolvedProject, '--filter', `FullyQualifiedName~${targetFqn}`],
					cwd: resolvedProject ? dirname(resolvedProject) : (runtime.getWorkspaceRoots()[0] ?? process.cwd()),
				};

			const started = await runtime.safeStartDebugging(debugConfig                                                   );
			runtime.log(`Debug test '${targetFqn}': started=${started}`);
			return { ok: true, started, fqn: targetFqn, debugConfig };
		})
	);

	// 7. Go to test source location
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.goToTest', async (rawArg          ) => {
			const arg = resolveTargetFromArg(rawArg);
			if (!arg.filePath) return { ok: false, reason: 'no-file-path' };
			const opened = await runtime.openAndShowFile(arg.filePath, arg.line ?? 1);
			return { ok: opened.opened, filePath: arg.filePath, line: arg.line ?? 1, ...opened };
		})
	);

	// 8. Jump directly to failed test stack-trace file:line via vscode.open
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.test.openStackFrame', async (rawArg          ) => {
			const obj = (rawArg && typeof rawArg === 'object' ? rawArg : undefined)     
				                  
				              
				             
				                                                
			             ;

			let filePath = obj?.stackFrame?.filePath ?? obj?.filePath;
			let line = obj?.stackFrame?.line ?? obj?.line;

			// If invoked on a failed TestTreeNode (method) or with an FQN, pick its top stack frame
			if ((!filePath || !line) && obj?.fqn) {
				const st = testManager.getTestState(obj.fqn);
				const topFrame = st?.stackFrames[0];
				if (topFrame) {
					filePath = topFrame.filePath;
					line = topFrame.line;
				}
			}

			// If invoked from command palette without args, pick from all failed test stack frames
			if (!filePath) {
				const failedWithFrames = Object.values(testManager.getAllStates())
					.filter(s => s.outcome === 'failed' && s.stackFrames.length > 0);
				if (failedWithFrames.length === 0) {
					await runtime.notify('info', 'No failed test stack frames available.');
					return { ok: false, reason: 'no-stack-frames' };
				}
				const flatFrames = failedWithFrames.flatMap(s =>
					s.stackFrames.map(f => ({
						label: `${f.method}`,
						description: `${f.filePath}:${f.line}`,
						detail: s.errorMessage ?? s.fqn,
						frame: f,
					}))
				);
				if (flatFrames.length === 1) {
					filePath = flatFrames[0].frame.filePath;
					line = flatFrames[0].frame.line;
				} else {
					const picked = await vscode.window.showQuickPick(flatFrames, {
						title: 'Jump to Failed Test Stack Frame (跳转到失败堆栈帧)',
						placeHolder: 'Select stack frame to open',
						matchOnDescription: true,
					});
					if (!picked) return { ok: false, cancelled: true };
					filePath = picked.frame.filePath;
					line = picked.frame.line;
				}
			}

			const targetLine = Math.max(1, line ?? 1);
			const zeroLine = targetLine - 1;
			const uri = vscode.Uri.file(filePath);
			const pos = new vscode.Position(zeroLine, 0);
			const selection = new vscode.Range(pos, pos);

			let openedVia = 'vscode.open';
			let ok = false;
			try {
				await vscode.commands.executeCommand('vscode.open', uri, { selection });
				ok = true;
			} catch {
				const fallback = await runtime.openAndShowFile(filePath, targetLine);
				openedVia = 'openTextDocument';
				ok = fallback.opened;
			}

			runtime.log(`Open stack frame: ${filePath}:${targetLine} via ${openedVia} (ok=${ok})`);
			return { ok, filePath, line: targetLine, uri: uri.toString(), openedVia };
		})
	);
}

Object.defineProperty(exports, "CSharpTestManager", { enumerable: true, get: () => CSharpTestManager });
Object.defineProperty(exports, "registerTestCommands", { enumerable: true, get: () => registerTestCommands });

};

__awaModules["src/testing/trxParser.ts"] = function(module, exports, require) {
// Visual Studio TRX XML test result parser + .NET stack trace file:line frame extractor.

                                                                                      

                                   
	               
	                 
	             
	            
 

                                    
	               
	                 
	            
	                          
	                   
	                            
	                          
	                                
	                      
 

                                  
	                
	              
	                 
	               
	               
	                
	                             
 

function decodeXmlEntities(str        )         {
	return str
		.replace(/&#x([0-9a-fA-F]+);/g, (_, hex) => String.fromCodePoint(parseInt(hex, 16)))
		.replace(/&#(\d+);/g, (_, dec) => String.fromCodePoint(parseInt(dec, 10)))
		.replace(/&quot;/g, '"')
		.replace(/&apos;/g, '\'')
		.replace(/&lt;/g, '<')
		.replace(/&gt;/g, '>')
		.replace(/&amp;/g, '&');
}

function parseXmlAttrs(raw        )                         {
	const attrs                         = Object.create(null);
	const re = /([A-Za-z_][\w.:-]*)\s*=\s*(?:"([^"]*)"|'([^']*)')/g;
	let m                        ;
	while ((m = re.exec(raw)) !== null) {
		attrs[m[1]] = decodeXmlEntities(m[2] ?? m[3] ?? '');
	}
	return attrs;
}

// Converts TRX duration format "HH:MM:SS.fffffff" to milliseconds.
function parseTrxDurationMs(duration                    )         {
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
function parseStackTraceFrames(stackTrace                           )                     {
	if (!stackTrace) return [];
	const frames                     = [];
	const frameRe = /^\s*at\s+(.+?)\s+in\s+((?:[A-Za-z]:\\|\/)[^:\r\n]+?):line\s+(\d+)\s*$/gm;
	let m                        ;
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

function normalizeOutcome(raw                    )                   {
	const lower = (raw ?? '').toLowerCase();
	if (lower === 'passed') return 'passed';
	if (lower === 'failed' || lower === 'error' || lower === 'timeout' || lower === 'aborted') return 'failed';
	if (lower === 'notexecuted' || lower === 'skipped' || lower === 'inconclusive' || lower === 'notrunnable') return 'skipped';
	return 'notRun';
}

function extractTagInner(xml        , tagName        )                {
	const m = xml.match(new RegExp(`<${tagName}\\b[^>]*>([\\s\\S]*?)</${tagName}>`, 'i'));
	return m ? decodeXmlEntities(m[1]).trim() : null;
}

function parseTrxXml(xml        )                  {
	// 1. Index TestDefinitions (<UnitTest id="..."> -> <TestMethod className="..." name="..." />)
	const fqnByTestId = new Map                ();
	const unitTestRe = /<UnitTest\b([^>]*)>([\s\S]*?)<\/UnitTest>/gi;
	let m                        ;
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
	const results                      = [];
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

Object.defineProperty(exports, "parseTrxDurationMs", { enumerable: true, get: () => parseTrxDurationMs });
Object.defineProperty(exports, "parseStackTraceFrames", { enumerable: true, get: () => parseStackTraceFrames });
Object.defineProperty(exports, "parseTrxXml", { enumerable: true, get: () => parseTrxXml });

};

__awaModules["src/utils/csharpAstLite.ts"] = function(module, exports, require) {
// Zero-dependency C# 1..15 lexer & AST-lite structural parser.
// Accurately skips // comments, /// XML doc comments, /* */ comments, normal strings,
// verbatim @"..." strings, interpolated $"..." / $@"..." strings, and C# 11+ raw string literals """...""".

                                       
	            
	                  
	                
	                    
	                  
	                  
	                  
	                     
	               
 

                                      
	                                     
	             
	                  
	                
	                          
	                        
	                               
	                                
	                              
 

                                      
	            
	                    
	             
	             
	                            
 

                                   
	                                                                             
	             
	             
	                    
	                  
	                  
	                 
	                         
	                                  
	                  
	                  
	                
	                    
	                  
	               
 

                                 
	                                                                                                        
	             
	                    
	                         
	                    
	                  
	                
	                          
	                        
	                               
	                                
	               
	                            
 

                                       
	               
	                   
	                               
	                                          
	                        
	                             
 

const CSHARP_MODIFIERS = new Set([
	'public', 'private', 'protected', 'internal', 'static', 'readonly', 'const',
	'volatile', 'extern', 'virtual', 'override', 'abstract', 'sealed', 'partial',
	'async', 'unsafe', 'safe', 'file', 'required', 'scoped', 'closed', 'new', 'ref',
]);

const NON_MEMBER_KEYWORDS = new Set([
	'if', 'else', 'for', 'foreach', 'while', 'do', 'switch', 'case', 'default',
	'return', 'yield', 'throw', 'try', 'catch', 'finally', 'using', 'lock',
	'checked', 'unchecked', 'fixed', 'namespace', 'class', 'struct', 'interface',
	'enum', 'record', 'union', 'get', 'set', 'init', 'add', 'remove',
]);

function detectEol(source        )                {
	return source.includes('\r\n') ? '\r\n' : '\n';
}

function buildLineStarts(source        )           {
	const starts = [0];
	for (let i = 0; i < source.length; i++) {
		if (source[i] === '\n') {
			starts.push(i + 1);
		}
	}
	return starts;
}

function offsetToLine(lineStarts          , offset        )         {
	let lo = 0;
	let hi = lineStarts.length - 1;
	while (lo <= hi) {
		const mid = (lo + hi) >>> 1;
		if (lineStarts[mid] <= offset) {
			lo = mid + 1;
		} else {
			hi = mid - 1;
		}
	}
	return Math.max(0, hi);
}

function lineIndentAt(source        , lineStarts          , line        )         {
	const start = lineStarts[line] ?? 0;
	let end = start;
	while (end < source.length && (source[end] === ' ' || source[end] === '\t')) {
		end++;
	}
	return source.slice(start, end);
}

function isIdentStart(ch        )          {
	return (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch === '_';
}

function isIdentPart(ch        )          {
	return isIdentStart(ch) || (ch >= '0' && ch <= '9');
}

// Produces a same-length masked string where comments and string/char literal contents
// are replaced with spaces (preserving '\n' so line numbers & offsets match 1:1).
// For interpolated strings, code inside `{ ... }` expressions is preserved!
function maskCommentsAndStrings(source        )         {
	const chars = source.split('');
	const len = source.length;
	let i = 0;

	function blankRange(start        , end        )       {
		for (let k = start; k < end; k++) {
			if (chars[k] !== '\n' && chars[k] !== '\r') {
				chars[k] = ' ';
			}
		}
	}

	function scanInterpolated(startIdx        , isVerbatim         )         {
		let cur = startIdx;
		while (cur < len) {
			const c = source[cur];
			if (isVerbatim) {
				if (c === '"' && source[cur + 1] === '"') {
					blankRange(cur, cur + 2);
					cur += 2;
					continue;
				}
				if (c === '"') {
					blankRange(cur, cur + 1);
					return cur + 1;
				}
			} else {
				if (c === '\\') {
					blankRange(cur, Math.min(len, cur + 2));
					cur += 2;
					continue;
				}
				if (c === '"') {
					blankRange(cur, cur + 1);
					return cur + 1;
				}
			}
			if (c === '{' && source[cur + 1] === '{') {
				blankRange(cur, cur + 2);
				cur += 2;
				continue;
			}
			if (c === '}' && source[cur + 1] === '}') {
				blankRange(cur, cur + 2);
				cur += 2;
				continue;
			}
			if (c === '{') {
				blankRange(cur, cur + 1);
				cur++;
				let depth = 1;
				while (cur < len && depth > 0) {
					const ic = source[cur];
					if (ic === '"') {
						// nested normal string inside interpolation
						const endStr = scanSimpleString(cur);
						cur = endStr;
						continue;
					}
					if (ic === '\'') {
						const endCh = scanCharLiteral(cur);
						cur = endCh;
						continue;
					}
					if (ic === '{') depth++;
					else if (ic === '}') {
						depth--;
						if (depth === 0) {
							blankRange(cur, cur + 1);
							cur++;
							break;
						}
					}
					cur++;
				}
				continue;
			}
			blankRange(cur, cur + 1);
			cur++;
		}
		return cur;
	}

	function scanSimpleString(startQuote        )         {
		blankRange(startQuote, startQuote + 1);
		let cur = startQuote + 1;
		while (cur < len) {
			const c = source[cur];
			if (c === '\\') {
				blankRange(cur, Math.min(len, cur + 2));
				cur += 2;
				continue;
			}
			blankRange(cur, cur + 1);
			cur++;
			if (c === '"') break;
		}
		return cur;
	}

	function scanCharLiteral(startQuote        )         {
		blankRange(startQuote, startQuote + 1);
		let cur = startQuote + 1;
		while (cur < len) {
			const c = source[cur];
			if (c === '\\') {
				blankRange(cur, Math.min(len, cur + 2));
				cur += 2;
				continue;
			}
			blankRange(cur, cur + 1);
			cur++;
			if (c === '\'') break;
		}
		return cur;
	}

	while (i < len) {
		const c = source[i];
		const next = source[i + 1];

		// Line comment (// or ///)
		if (c === '/' && next === '/') {
			const start = i;
			i += 2;
			while (i < len && source[i] !== '\n') i++;
			blankRange(start, i);
			continue;
		}

		// Block comment (/* ... */)
		if (c === '/' && next === '*') {
			const start = i;
			i += 2;
			while (i < len && !(source[i] === '*' && source[i + 1] === '/')) i++;
			i = Math.min(len, i + 2);
			blankRange(start, i);
			continue;
		}

		// Raw interpolated string: $+ followed by """+
		if (c === '$') {
			let dollarCount = 0;
			while (source[i + dollarCount] === '$') dollarCount++;
			let quoteStart = i + dollarCount;
			let quoteCount = 0;
			while (source[quoteStart + quoteCount] === '"') quoteCount++;
			if (quoteCount >= 3) {
				const openEnd = quoteStart + quoteCount;
				blankRange(i, openEnd);
				const closingQuotes = '"'.repeat(quoteCount);
				const openBraceSeq = '{'.repeat(dollarCount);
				const closeBraceSeq = '}'.repeat(dollarCount);
				let cur = openEnd;
				while (cur < len) {
					if (source.startsWith(closingQuotes, cur)) {
						blankRange(cur, cur + quoteCount);
						cur += quoteCount;
						break;
					}
					if (source.startsWith(openBraceSeq, cur)) {
						blankRange(cur, cur + dollarCount);
						cur += dollarCount;
						while (cur < len && !source.startsWith(closeBraceSeq, cur)) {
							cur++;
						}
						if (source.startsWith(closeBraceSeq, cur)) {
							blankRange(cur, cur + dollarCount);
							cur += dollarCount;
						}
						continue;
					}
					blankRange(cur, cur + 1);
					cur++;
				}
				i = cur;
				continue;
			}
			// $@"..."
			if (dollarCount === 1 && source[i + 1] === '@' && source[i + 2] === '"') {
				blankRange(i, i + 3);
				i = scanInterpolated(i + 3, true);
				continue;
			}
			// $"..."
			if (dollarCount === 1 && source[i + 1] === '"') {
				blankRange(i, i + 2);
				i = scanInterpolated(i + 2, false);
				continue;
			}
		}

		// @$"..."
		if (c === '@' && next === '$' && source[i + 2] === '"') {
			blankRange(i, i + 3);
			i = scanInterpolated(i + 3, true);
			continue;
		}

		// Verbatim string @"..."
		if (c === '@' && next === '"') {
			blankRange(i, i + 2);
			i += 2;
			while (i < len) {
				if (source[i] === '"' && source[i + 1] === '"') {
					blankRange(i, i + 2);
					i += 2;
					continue;
				}
				const ch = source[i];
				blankRange(i, i + 1);
				i++;
				if (ch === '"') break;
			}
			continue;
		}

		// Raw non-interpolated string """..."""
		if (c === '"' && next === '"' && source[i + 2] === '"') {
			let quoteCount = 3;
			while (source[i + quoteCount] === '"') quoteCount++;
			const closing = '"'.repeat(quoteCount);
			const start = i;
			i += quoteCount;
			const closeIdx = source.indexOf(closing, i);
			i = closeIdx >= 0 ? closeIdx + quoteCount : len;
			blankRange(start, i);
			continue;
		}

		// Normal string "..."
		if (c === '"') {
			i = scanSimpleString(i);
			continue;
		}

		// Char literal '...'
		if (c === '\'') {
			i = scanCharLiteral(i);
			continue;
		}

		i++;
	}

	return chars.join('');
}

function findMatchingBrace(masked        , openBraceOffset        )         {
	let depth = 0;
	for (let i = openBraceOffset; i < masked.length; i++) {
		const c = masked[i];
		if (c === '{') depth++;
		else if (c === '}') {
			depth--;
			if (depth === 0) return i;
		}
	}
	return -1;
}

function splitTopLevelCommas(text        )           {
	const parts           = [];
	let cur = '';
	let angle = 0;
	let paren = 0;
	let bracket = 0;
	let brace = 0;
	for (let i = 0; i < text.length; i++) {
		const c = text[i];
		if (c === '<') angle++;
		else if (c === '>') angle = Math.max(0, angle - 1);
		else if (c === '(') paren++;
		else if (c === ')') paren = Math.max(0, paren - 1);
		else if (c === '[') bracket++;
		else if (c === ']') bracket = Math.max(0, bracket - 1);
		else if (c === '{') brace++;
		else if (c === '}') brace = Math.max(0, brace - 1);
		else if (c === ',' && angle === 0 && paren === 0 && bracket === 0 && brace === 0) {
			if (cur.trim()) parts.push(cur.trim());
			cur = '';
			continue;
		}
		cur += c;
	}
	if (cur.trim()) parts.push(cur.trim());
	return parts;
}

function parseParameters(rawParams        )                        {
	if (!rawParams.trim()) return [];
	const parts = splitTopLevelCommas(rawParams);
	const params                        = [];

	for (const part of parts) {
		// Remove leading attributes [NotNull] etc.
		const cleaned = part.replace(/^\s*(?:\[[^\]]*\]\s*)+/, '').trim();
		if (!cleaned) continue;

		let defaultValue                = null;
		let beforeEq = cleaned;
		// Find top-level '='
		let angle = 0;
		let paren = 0;
		for (let i = 0; i < cleaned.length; i++) {
			const c = cleaned[i];
			if (c === '<') angle++;
			else if (c === '>') angle = Math.max(0, angle - 1);
			else if (c === '(') paren++;
			else if (c === ')') paren = Math.max(0, paren - 1);
			else if (c === '=' && cleaned[i + 1] !== '>' && angle === 0 && paren === 0) {
				beforeEq = cleaned.slice(0, i).trim();
				defaultValue = cleaned.slice(i + 1).trim();
				break;
			}
		}

		const modifiers           = [];
		let rest = beforeEq;
		const modRe = /^(this|params|ref\s+readonly|ref|out|in|scoped)\s+/;
		let mm                        ;
		while ((mm = modRe.exec(rest)) !== null) {
			modifiers.push(mm[1].replace(/\s+/g, ' '));
			rest = rest.slice(mm[0].length).trim();
		}

		const lastSpace = rest.lastIndexOf(' ');
		if (lastSpace <= 0) {
			continue;
		}
		const type = rest.slice(0, lastSpace).trim();
		const name = rest.slice(lastSpace + 1).trim();
		params.push({ raw: part, modifiers, type, name, defaultValue });
	}
	return params;
}

function parseGenericParams(rawGeneric                    )           {
	if (!rawGeneric) return [];
	return splitTopLevelCommas(rawGeneric)
		.map(p => p.replace(/^(?:in|out)\s+/, '').trim())
		.filter(Boolean);
}

function parseTypeMembers(
	source        ,
	masked        ,
	lineStarts          ,
	typeName        ,
	bodyStart        ,
	bodyEnd        
)                     {
	const members                     = [];
	let i = bodyStart + 1;
	let depth = 0;

	while (i < bodyEnd) {
		// Skip whitespace
		while (i < bodyEnd && /\s/.test(masked[i])) i++;
		if (i >= bodyEnd) break;

		// Skip preprocessor directives lines
		if (masked[i] === '#') {
			while (i < bodyEnd && masked[i] !== '\n') i++;
			continue;
		}

		// Skip attributes at depth 0: [...]
		if (depth === 0 && masked[i] === '[') {
			let b = 1;
			i++;
			while (i < bodyEnd && b > 0) {
				if (masked[i] === '[') b++;
				else if (masked[i] === ']') b--;
				i++;
			}
			continue;
		}

		const stmtStart = i;
		let parenDepth = 0;
		let angleDepth = 0;
		let seenOpenBrace = -1;
		let stmtEnd = -1;

		while (i < bodyEnd) {
			const c = masked[i];
			if (c === '(') parenDepth++;
			else if (c === ')') parenDepth = Math.max(0, parenDepth - 1);
			else if (c === '<') angleDepth++;
			else if (c === '>') angleDepth = Math.max(0, angleDepth - 1);
			else if (c === '{' && parenDepth === 0) {
				seenOpenBrace = i;
				const close = findMatchingBrace(masked, i);
				if (close < 0 || close > bodyEnd) {
					i = bodyEnd;
					stmtEnd = bodyEnd;
					break;
				}
				i = close + 1;
				// Property initializer after `{ get; set; } = ...;`
				let afterWs = i;
				while (afterWs < bodyEnd && /\s/.test(masked[afterWs])) afterWs++;
				if (masked[afterWs] === '=') {
					while (afterWs < bodyEnd && masked[afterWs] !== ';') afterWs++;
					i = Math.min(bodyEnd, afterWs + 1);
				}
				stmtEnd = i;
				break;
			} else if (c === ';' && parenDepth === 0) {
				i++;
				stmtEnd = i;
				break;
			}
			i++;
		}

		if (stmtEnd <= stmtStart) continue;
		const headerSliceEnd = seenOpenBrace >= 0 ? seenOpenBrace : stmtEnd - 1;
		const headerRaw = source.slice(stmtStart, headerSliceEnd).trim();
		const headerMasked = masked.slice(stmtStart, headerSliceEnd).trim();
		if (!headerMasked) continue;

		// Skip nested type declarations in member listing
		if (/\b(class|struct|interface|enum|record|union|delegate)\b/.test(headerMasked)) {
			continue;
		}

		const lineStart = offsetToLine(lineStarts, stmtStart);
		const lineEnd = offsetToLine(lineStarts, Math.max(stmtStart, stmtEnd - 1));
		const indent = lineIndentAt(source, lineStarts, lineStart);

		// Clean leading comments/attributes from headerRaw for signature parsing
		const cleanHeader = headerRaw
			.replace(/^\s*(?:\/\/\/?[^\n]*\n\s*|\/\*[\s\S]*?\*\/\s*)+/g, '')
			.replace(/^\s*(?:\[[^\]]*\]\s*)+/g, '')
			.replace(/\s+/g, ' ')
			.trim();
		if (!cleanHeader) continue;

		// Extract leading modifiers
		const tokens = cleanHeader.split(/\s+/);
		const modifiers           = [];
		let idx = 0;
		while (idx < tokens.length && CSHARP_MODIFIERS.has(tokens[idx])) {
			modifiers.push(tokens[idx]);
			idx++;
		}
		const rest = tokens.slice(idx).join(' ');
		if (!rest) continue;

		const isPublic = modifiers.includes('public');
		const isStatic = modifiers.includes('static');
		const isAsync = modifiers.includes('async');

		// Event: event Handler Name;
		const eventMatch = rest.match(/^event\s+(.+?)\s+([A-Za-z_@][\w]*)$/);
		if (eventMatch) {
			members.push({
				kind: 'event',
				name: eventMatch[2],
				type: eventMatch[1].trim(),
				modifiers,
				isPublic,
				isStatic,
				isAsync: false,
				typeParameters: [],
				parameters: [],
				signature: `event ${eventMatch[1].trim()} ${eventMatch[2]};`,
				lineStart,
				lineEnd,
				offsetStart: stmtStart,
				offsetEnd: stmtEnd,
				indent,
			});
			continue;
		}

		// Constructor: TypeName(...)
		const ctorMatch = rest.match(new RegExp(`^${typeName}\\s*\\(([\\s\\S]*?)\\)(?:\\s*:\\s*(?:base|this)[\\s\\S]*)?$`));
		if (ctorMatch && !modifiers.includes('static')) {
			const params = parseParameters(ctorMatch[1]);
			members.push({
				kind: 'constructor',
				name: typeName,
				type: typeName,
				modifiers,
				isPublic,
				isStatic: false,
				isAsync: false,
				typeParameters: [],
				parameters: params,
				signature: `${typeName}(${ctorMatch[1].trim()})`,
				lineStart,
				lineEnd,
				offsetStart: stmtStart,
				offsetEnd: stmtEnd,
				indent,
			});
			continue;
		}

		// Method: ReturnType Name<T>(params) [where ...] [=> ...]
		const exprSplit = rest.split('=>');
		const beforeArrow = exprSplit[0].trim();
		const methodMatch = beforeArrow.match(/^(.+?)\s+([A-Za-z_@][\w]*)(?:<([^>]+)>)?\s*\(([\s\S]*?)\)(?:\s+where\b[\s\S]*)?$/);
		if (methodMatch && !NON_MEMBER_KEYWORDS.has(methodMatch[2]) && !beforeArrow.includes('=')) {
			const retType = methodMatch[1].trim();
			const methodName = methodMatch[2];
			const typeParams = parseGenericParams(methodMatch[3]);
			const params = parseParameters(methodMatch[4]);
			const genericSuffix = typeParams.length > 0 ? `<${typeParams.join(', ')}>` : '';
			const paramText = methodMatch[4].trim();
			members.push({
				kind: 'method',
				name: methodName,
				type: retType,
				modifiers,
				isPublic,
				isStatic,
				isAsync,
				typeParameters: typeParams,
				parameters: params,
				signature: `${retType} ${methodName}${genericSuffix}(${paramText});`,
				lineStart,
				lineEnd,
				offsetStart: stmtStart,
				offsetEnd: stmtEnd,
				indent,
			});
			continue;
		}

		// Property (block `{ get; set; }` or expression-bodied `Type Prop => expr;`)
		const isExprProp = exprSplit.length > 1 && !beforeArrow.includes('(');
		if (seenOpenBrace >= 0 || isExprProp) {
			const propMatch = beforeArrow.match(/^(.+?)\s+([A-Za-z_@][\w]*)$/);
			if (propMatch && !NON_MEMBER_KEYWORDS.has(propMatch[2])) {
				const propType = propMatch[1].trim();
				const propName = propMatch[2];
				let accessors = '{ get; }';
				if (seenOpenBrace >= 0) {
					const bodyText = masked.slice(seenOpenBrace, stmtEnd);
					const hasGet = /\bget\b/.test(bodyText);
					const hasSet = /\bset\b/.test(bodyText) && !/\bprivate\s+set\b/.test(bodyText);
					const hasInit = /\binit\b/.test(bodyText);
					if (hasGet && hasSet) accessors = '{ get; set; }';
					else if (hasGet && hasInit) accessors = '{ get; init; }';
					else if (hasGet) accessors = '{ get; }';
					else if (hasSet) accessors = '{ set; }';
				}
				members.push({
					kind: 'property',
					name: propName,
					type: propType,
					modifiers,
					isPublic,
					isStatic,
					isAsync: false,
					typeParameters: [],
					parameters: [],
					signature: `${propType} ${propName} ${accessors}`,
					lineStart,
					lineEnd,
					offsetStart: stmtStart,
					offsetEnd: stmtEnd,
					indent,
				});
				continue;
			}
		}

		// Field or constant: [modifiers] Type name [= init];
		const fieldBeforeEq = beforeArrow.split('=')[0].trim();
		const fieldMatch = fieldBeforeEq.match(/^(.+?)\s+([A-Za-z_@][\w]*)$/);
		if (fieldMatch && !NON_MEMBER_KEYWORDS.has(fieldMatch[2]) && !fieldBeforeEq.includes('(')) {
			const isConst = modifiers.includes('const');
			members.push({
				kind: isConst ? 'constant' : 'field',
				name: fieldMatch[2],
				type: fieldMatch[1].trim(),
				modifiers,
				isPublic,
				isStatic: isStatic || isConst,
				isAsync: false,
				typeParameters: [],
				parameters: [],
				signature: `${fieldMatch[1].trim()} ${fieldMatch[2]};`,
				lineStart,
				lineEnd,
				offsetStart: stmtStart,
				offsetEnd: stmtEnd,
				indent,
			});
		}
	}

	return members;
}

function parseCSharpDocument(source        )                       {
	const eol = detectEol(source);
	const lineStarts = buildLineStarts(source);
	const masked = maskCommentsAndStrings(source);

	// 1. Parse top-level using directives (excluding `using var ...` and `using (...)`)
	const usings                         = [];
	const usingRe = /(^|\n)[ \t]*(?:(global)[ \t]+)?using[ \t]+(?:(static)[ \t]+)?(?:([A-Za-z_@][\w]*)[ \t]*=[ \t]*)?([A-Za-z_@][\w.<>, ?[\]]*)[ \t]*;/g;
	let m                        ;
	while ((m = usingRe.exec(masked)) !== null) {
		const matchStart = m.index + (m[1] ? m[1].length : 0);
		const matchEnd = m.index + m[0].length;
		const isGlobal = Boolean(m[2]);
		const isStatic = Boolean(m[3]);
		const alias = m[4] ?? null;
		const target = m[5].trim();
		// Exclude `using var x = ...;` or `using Foo x = ...;` (local using declaration inside method)
		if (target === 'var' || /\s+[A-Za-z_@][\w]*\s*=/.test(m[0]) && !alias) {
			continue;
		}
		// Ensure this using is not deeply nested inside a method body (brace depth <= 1 for block namespace)
		let braceDepth = 0;
		for (let k = 0; k < matchStart; k++) {
			if (masked[k] === '{') braceDepth++;
			else if (masked[k] === '}') braceDepth--;
		}
		if (braceDepth > 1) continue;

		usings.push({
			raw: source.slice(matchStart, matchEnd).trim(),
			lineStart: offsetToLine(lineStarts, matchStart),
			lineEnd: offsetToLine(lineStarts, matchEnd),
			offsetStart: matchStart,
			offsetEnd: matchEnd,
			isGlobal,
			isStatic,
			alias,
			target,
		});
	}

	// 2. Parse namespace declaration (file-scoped or block-scoped)
	let namespaceDecl                             = null;
	const nsRe = /(^|\n)[ \t]*namespace[ \t]+([A-Za-z_@][\w.]*)\s*(;|\{)/g;
	const nsMatch = nsRe.exec(masked);
	if (nsMatch) {
		const headerOffsetStart = nsMatch.index + (nsMatch[1] ? nsMatch[1].length : 0);
		const headerOffsetEnd = nsMatch.index + nsMatch[0].length;
		const nsName = nsMatch[2];
		const delimiter = nsMatch[3];
		if (delimiter === ';') {
			namespaceDecl = {
				kind: 'file-scoped',
				name: nsName,
				lineStart: offsetToLine(lineStarts, headerOffsetStart),
				lineEnd: offsetToLine(lineStarts, headerOffsetEnd),
				headerOffsetStart,
				headerOffsetEnd,
				openBraceOffset: null,
				closeBraceOffset: null,
				closeBraceLine: null,
			};
		} else {
			const openBraceOffset = headerOffsetEnd - 1;
			const closeBraceOffset = findMatchingBrace(masked, openBraceOffset);
			namespaceDecl = {
				kind: 'block-scoped',
				name: nsName,
				lineStart: offsetToLine(lineStarts, headerOffsetStart),
				lineEnd: closeBraceOffset >= 0 ? offsetToLine(lineStarts, closeBraceOffset) : offsetToLine(lineStarts, headerOffsetEnd),
				headerOffsetStart,
				headerOffsetEnd,
				openBraceOffset,
				closeBraceOffset: closeBraceOffset >= 0 ? closeBraceOffset : null,
				closeBraceLine: closeBraceOffset >= 0 ? offsetToLine(lineStarts, closeBraceOffset) : null,
			};
		}
	}

	// 3. Parse type declarations
	const types                   = [];
	const typeRe = /(^|\n)([ \t]*)((?:(?:public|private|protected|internal|static|abstract|sealed|partial|readonly|ref|file|closed|unsafe|new)\s+)*)(record\s+struct|record\s+class|class|struct|interface|enum|record|union)\s+([A-Za-z_@][\w]*)(?:<([^>]+)>)?(?:\s*\([^)]*\))?(?:\s*:\s*([^{;]+?))?\s*(\{|;)/g;
	while ((m = typeRe.exec(masked)) !== null) {
		const leadingOffset = m.index + (m[1] ? m[1].length : 0);
		const indent = m[2] ?? '';
		const modStr = (m[3] ?? '').trim();
		const modifiers = modStr ? modStr.split(/\s+/) : [];
		const kind = m[4].replace(/\s+/g, ' ')                          ;
		const name = m[5];
		const typeParameters = parseGenericParams(m[6]);
		const baseListRaw = m[7] ? m[7].replace(/\bwhere\b[\s\S]*$/, '').trim() : '';
		const baseTypes = baseListRaw
			? splitTopLevelCommas(baseListRaw).map(b => b.replace(/\([^)]*\)$/, '').trim()).filter(Boolean)
			: [];
		const delim = m[8];
		const headerOffsetEnd = m.index + m[0].length;
		const lineStart = offsetToLine(lineStarts, leadingOffset);

		if (delim === '{') {
			const openBraceOffset = headerOffsetEnd - 1;
			const closeBraceOffset = findMatchingBrace(masked, openBraceOffset);
			const endOffset = closeBraceOffset >= 0 ? closeBraceOffset : headerOffsetEnd;
			const members = closeBraceOffset >= 0
				? parseTypeMembers(source, masked, lineStarts, name, openBraceOffset, closeBraceOffset)
				: [];
			types.push({
				kind,
				name,
				modifiers,
				typeParameters,
				baseTypes,
				lineStart,
				lineEnd: offsetToLine(lineStarts, endOffset),
				headerOffsetStart: leadingOffset,
				headerOffsetEnd,
				openBraceOffset,
				closeBraceOffset: closeBraceOffset >= 0 ? closeBraceOffset : null,
				indent,
				members,
			});
		} else {
			types.push({
				kind,
				name,
				modifiers,
				typeParameters,
				baseTypes,
				lineStart,
				lineEnd: offsetToLine(lineStarts, headerOffsetEnd),
				headerOffsetStart: leadingOffset,
				headerOffsetEnd,
				openBraceOffset: null,
				closeBraceOffset: null,
				indent,
				members: [],
			});
		}
	}

	// 4. Collect code identifiers outside `using` directives (for unused-using analysis)
	const codeIdentifiers = new Set        ();
	const maskedChars = masked.split('');
	for (const u of usings) {
		for (let k = u.offsetStart; k < u.offsetEnd; k++) {
			if (maskedChars[k] !== '\n') maskedChars[k] = ' ';
		}
	}
	const codeOnly = maskedChars.join('');
	const idRe = /\b[A-Za-z_][A-Za-z0-9_]*\b/g;
	while ((m = idRe.exec(codeOnly)) !== null) {
		codeIdentifiers.add(m[0]);
	}

	return {
		source,
		eol,
		usings,
		namespaceDecl,
		types,
		codeIdentifiers,
	};
}

function extractIdentifierAtPosition(source        , line        , character        )                {
	const lines = source.split(/\r?\n/);
	const text = lines[line] ?? '';
	if (!text) return null;
	let pos = Math.min(Math.max(0, character), text.length);
	if (pos > 0 && (pos === text.length || !isIdentPart(text[pos])) && isIdentPart(text[pos - 1])) {
		pos--;
	}
	if (pos >= text.length || !isIdentPart(text[pos])) {
		return null;
	}
	let start = pos;
	while (start > 0 && isIdentPart(text[start - 1])) start--;
	let end = pos + 1;
	while (end < text.length && isIdentPart(text[end])) end++;
	const word = text.slice(start, end);
	return isIdentStart(word[0] ?? '') ? word : null;
}

function findEnclosingType(doc                      , line        )                        {
	let best                        = null;
	for (const t of doc.types) {
		if (line >= t.lineStart && line <= t.lineEnd) {
			if (!best || (t.lineEnd - t.lineStart) < (best.lineEnd - best.lineStart)) {
				best = t;
			}
		}
	}
	return best ?? doc.types[0] ?? null;
}

Object.defineProperty(exports, "detectEol", { enumerable: true, get: () => detectEol });
Object.defineProperty(exports, "buildLineStarts", { enumerable: true, get: () => buildLineStarts });
Object.defineProperty(exports, "offsetToLine", { enumerable: true, get: () => offsetToLine });
Object.defineProperty(exports, "lineIndentAt", { enumerable: true, get: () => lineIndentAt });
Object.defineProperty(exports, "maskCommentsAndStrings", { enumerable: true, get: () => maskCommentsAndStrings });
Object.defineProperty(exports, "findMatchingBrace", { enumerable: true, get: () => findMatchingBrace });
Object.defineProperty(exports, "parseParameters", { enumerable: true, get: () => parseParameters });
Object.defineProperty(exports, "parseCSharpDocument", { enumerable: true, get: () => parseCSharpDocument });
Object.defineProperty(exports, "extractIdentifierAtPosition", { enumerable: true, get: () => extractIdentifierAtPosition });
Object.defineProperty(exports, "findEnclosingType", { enumerable: true, get: () => findEnclosingType });

};

__awaModules["src/utils/namespaceResolver.ts"] = function(module, exports, require) {
// Accurate C# namespace & identifier calculation from owning .csproj <RootNamespace> + relative folder path.

const { dirname, relative, resolve } = __awaRequire("node:path");
                                                                   

const CSHARP_RESERVED_KEYWORDS = new Set([
	'abstract', 'as', 'base', 'bool', 'break', 'byte', 'case', 'catch', 'char',
	'checked', 'class', 'const', 'continue', 'decimal', 'default', 'delegate',
	'do', 'double', 'else', 'enum', 'event', 'explicit', 'extern', 'false',
	'finally', 'fixed', 'float', 'for', 'foreach', 'goto', 'if', 'implicit',
	'in', 'int', 'interface', 'internal', 'is', 'lock', 'long', 'namespace',
	'new', 'null', 'object', 'operator', 'out', 'override', 'params', 'private',
	'protected', 'public', 'readonly', 'ref', 'return', 'sbyte', 'sealed',
	'short', 'sizeof', 'stackalloc', 'static', 'string', 'struct', 'switch',
	'this', 'throw', 'true', 'try', 'typeof', 'uint', 'ulong', 'unchecked',
	'unsafe', 'ushort', 'using', 'virtual', 'void', 'volatile', 'while',
]);

function sanitizeNamespaceSegment(rawSegment        )         {
	const trimmed = rawSegment.trim();
	if (!trimmed) return '';
	// Split on dots inside a single directory segment (e.g., "AwA.Core") and sanitize each sub-part
	const subParts = trimmed.split('.').map(part => {
		let cleaned = part.replace(/[^A-Za-z0-9_]/g, '_');
		cleaned = cleaned.replace(/^_+/, m => (m.length > 1 ? '_' : m));
		if (!cleaned) return '';
		if (/^[0-9]/.test(cleaned)) {
			cleaned = `_${cleaned}`;
		}
		if (CSHARP_RESERVED_KEYWORDS.has(cleaned)) {
			cleaned = `@${cleaned}`;
		}
		return cleaned;
	}).filter(Boolean);

	return subParts.join('.');
}

function isValidCSharpIdentifier(name        )          {
	if (!name || typeof name !== 'string') return false;
	const trimmed = name.trim();
	if (!/^[A-Za-z_][A-Za-z0-9_]*$/.test(trimmed)) return false;
	return !CSHARP_RESERVED_KEYWORDS.has(trimmed);
}

function validateCSharpItemName(input        )                     {
	const trimmed = (input ?? '').trim();
	if (!trimmed) {
		return 'Type name cannot be empty / 请输入有效的 C# 类型名称。';
	}
	const base = trimmed.endsWith('.cs') ? trimmed.slice(0, -3) : trimmed;
	if (!/^[A-Za-z_][A-Za-z0-9_]*$/.test(base)) {
		return 'Must be a valid C# identifier (letters, digits, underscore; cannot start with a digit).';
	}
	if (CSHARP_RESERVED_KEYWORDS.has(base)) {
		return `'${base}' is a C# reserved keyword.`;
	}
	return undefined;
}

function resolveCSharpNamespace(
	targetFileOrDirPath        ,
	owningProject                       ,
	fallbackRootNamespace = 'MyApp'
)         {
	const absTarget = resolve(targetFileOrDirPath);
	const targetDir = absTarget.toLowerCase().endsWith('.cs') ? dirname(absTarget) : absTarget;

	if (!owningProject) {
		return sanitizeNamespaceSegment(fallbackRootNamespace) || 'MyApp';
	}

	const projDir = dirname(resolve(owningProject.filePath));
	const rootNs = sanitizeNamespaceSegment(owningProject.rootNamespace || owningProject.assemblyName || owningProject.name)
		|| fallbackRootNamespace;

	const rel = relative(projDir, targetDir).replace(/\\/g, '/');
	if (!rel || rel === '.' || rel.startsWith('..')) {
		return rootNs;
	}

	const extraSegments = rel
		.split('/')
		.map(seg => sanitizeNamespaceSegment(seg))
		.filter(Boolean);

	return extraSegments.length > 0 ? `${rootNs}.${extraSegments.join('.')}` : rootNs;
}

Object.defineProperty(exports, "sanitizeNamespaceSegment", { enumerable: true, get: () => sanitizeNamespaceSegment });
Object.defineProperty(exports, "isValidCSharpIdentifier", { enumerable: true, get: () => isValidCSharpIdentifier });
Object.defineProperty(exports, "validateCSharpItemName", { enumerable: true, get: () => validateCSharpItemName });
Object.defineProperty(exports, "resolveCSharpNamespace", { enumerable: true, get: () => resolveCSharpNamespace });

};

__awaModules["src/views/solutionExplorerProvider.ts"] = function(module, exports, require) {
// Full C# Dev Kit Solution Explorer TreeDataProvider ("C# 项目详细信息"):
// Solution -> Nested Solution Folders -> Projects ->
//   [依赖项 (框架 / 包 + 递归传递依赖 / 项目 / 分析器), 属性 (launchSettings.json), 源文件目录与文件].

const { execFile } = __awaRequire("node:child_process");
const { existsSync, readdirSync, statSync } = __awaRequire("node:fs");
const { basename, dirname, extname, join, resolve } = __awaRequire("node:path");
const { promisify } = __awaRequire("node:util");
                                                         
                                                                                
const { detectCSharpTooling } = __awaRequire("src/server/serverDetector.ts");

const execFileAsync = promisify(execFile);
const { loadProjectAssetsGraph } = __awaRequire("src/solution/assetsGraphParser.ts");
const { getSavedLaunchProfile, loadProjectLaunchSettings } = __awaRequire("src/solution/launchSettingsParser.ts");
                                                                                   
                                                                                                  

const STATE_STARTUP_PROJECT = 'awacode.csharp.startupProject';

const IGNORED_FS_ENTRIES = new Set([
	'bin',
	'obj',
	'.git',
	'.vs',
	'.idea',
	'node_modules',
	'TestResults',
	'.DS_Store',
	'Thumbs.db',
]);

                                  
	            
	                  
	           
	                    
	            
	                   
	                 
	                 
	               
	                    
	                  
	                  
	                        
	                
	                  
	                     
	             
	        
	         

                                   
	           
	                           
	              
	                     
	                 
	                                               
	                     
	               
	                  
	                     
	                      
	                    
	             
	                                    
	                                 
	                                         
	                                    
	                                  
	                        
	                          
 

function normalizeFolderPath(raw                           )         {
	if (!raw) return '/';
	const clean = raw.replace(/\\/g, '/').replace(/^\/+|\/+$/g, '');
	return clean ? `/${clean}/` : '/';
}

function parentFolderPath(folderPath        )         {
	const trimmed = folderPath.replace(/^\/+|\/+$/g, '');
	if (!trimmed) return '/';
	const idx = trimmed.lastIndexOf('/');
	return idx < 0 ? '/' : `/${trimmed.slice(0, idx)}/`;
}

function collectAllFolderPaths(solution                )              {
	const set = new Set        ();
	const addWithAncestors = (fp                           ) => {
		let cur = normalizeFolderPath(fp);
		while (cur !== '/') {
			set.add(cur);
			cur = parentFolderPath(cur);
		}
	};
	for (const f of solution.folders) addWithAncestors(f.path);
	for (const p of solution.projects) addWithAncestors(p.folderPath);
	return set;
}

function iconForFile(filePath        )         {
	const ext = extname(filePath).toLowerCase();
	if (ext === '.cs' || ext === '.csx') return 'symbol-class';
	if (ext === '.razor' || ext === '.cshtml' || ext === '.awaui') return 'code';
	if (ext === '.csproj' || ext === '.fsproj' || ext === '.props' || ext === '.targets') return 'file-code';
	if (ext === '.json') return 'json';
	if (ext === '.md') return 'markdown';
	return 'file';
}

class SolutionExplorerProvider                                               {
	                 runtime             ;
	                 workspaceModel                      ;
	                 emitter;
	                 assetsCache = new Map                            ();
	        snapshot                                = null;
	                onDidChangeTreeData                                                   ;

	constructor(runtime             , workspaceModel                      ) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.emitter = runtime.createEventEmitter                                            ();
		this.onDidChangeTreeData = this.emitter.event;
	}

	       refresh(explicitRoots           )                         {
		this.assetsCache.clear();
		const settings = this.runtime.getSettings();
		const roots = explicitRoots ?? this.runtime.getWorkspaceRoots();
		this.snapshot = this.workspaceModel.scan(roots, {
			workspaceState: this.runtime.context.workspaceState,
			defaultSolutionSetting: settings.defaultSolution,
			defaultConfiguration: settings.buildConfiguration,
			defaultTargetFramework: settings.targetFramework,
		});
		this.emitter.fire(undefined);
		return this.snapshot;
	}

	       getStartupProjectPath()                {
		const saved = this.runtime.context.workspaceState?.get        (STATE_STARTUP_PROJECT);
		if (saved) return resolve(saved);
		const cfg = this.runtime.getSettings().startupProject;
		if (cfg) return resolve(cfg);
		const snap = this.ensureSnapshot();
		const firstExe = snap.projects.find(p => p.isExecutable && !p.isTestProject);
		return firstExe ? resolve(firstExe.filePath) : null;
	}

	        ensureSnapshot()                         {
		if (!this.snapshot) {
			return this.refresh();
		}
		return this.snapshot;
	}

	        getAssetsGraph(project               )                     {
		const key = resolve(project.filePath);
		let cached = this.assetsCache.get(key);
		if (!cached) {
			cached = loadProjectAssetsGraph(project.filePath, project.directoryPackagesPropsPath);
			this.assetsCache.set(key, cached);
		}
		return cached;
	}

	       getTreeItem(element                  )           {
		const stateMap = this.runtime.vscode.TreeItemCollapsibleState ?? { None: 0, Collapsed: 1, Expanded: 2 };
		const collapsibleState = element.collapsible === 'expanded'
			? stateMap.Expanded
			: (element.collapsible === 'collapsed' ? stateMap.Collapsed : stateMap.None);

		const item = this.runtime.createTreeItem(element.label, collapsibleState);
		item.id = element.id;
		item.description = element.description;
		item.tooltip = element.tooltip ?? element.label;
		item.contextValue = element.contextValue;
		item.iconPath = this.runtime.createThemeIcon(element.iconId);

		if (element.filePath) {
			item.resourceUri = this.runtime.vscode.Uri.file(element.filePath);
			if (element.kind === 'file' || element.kind === 'projectRefItem') {
				item.command = {
					title: 'Open File',
					command: 'awacode.csharp.solutionExplorer.openFile',
					arguments: [element.filePath],
				};
			}
		}

		if (element.kind === 'launchProfileItem' && element.projectPath && element.launchProfile) {
			item.command = {
				title: 'Select Launch Profile',
				command: 'awacode.csharp.selectLaunchProfile',
				arguments: [{ projectPath: element.projectPath, profileName: element.launchProfile.name }],
			};
		}

		return item;
	}

	       getChildren(element                   )                     {
		const snap = this.ensureSnapshot();

		if (!element) {
			if (snap.activeSolution) {
				const slnFile = basename(snap.activeSolution.filePath);
				return [
					{
						id: `sln:${snap.activeSolution.filePath}`,
						kind: 'solution',
						label: `解决方案 '${snap.activeSolution.name}'`,
						description: `${slnFile} • 项目: ${snap.activeSolution.projects.length}`,
						tooltip: snap.activeSolution.filePath,
						collapsible: 'expanded',
						contextValue: 'csharpSolution',
						iconId: 'folder-library',
						filePath: snap.activeSolution.filePath,
						solutionPath: snap.activeSolution.filePath,
						solution: snap.activeSolution,
					},
				];
			}

			if (snap.projects.length === 0) {
				return [
					{
						id: 'empty:no-projects',
						kind: 'info',
						label: '未检测到 C# 解决方案或项目',
						description: '可运行 "New .NET Project..." 创建',
						collapsible: 'none',
						contextValue: 'csharpInfo',
						iconId: 'info',
					},
				];
			}

			return snap.projects.map(p => this.createProjectNode(p));
		}

		switch (element.kind) {
			case 'solution':
				return this.getSolutionFolderChildren(element.solution , '/');
			case 'solutionFolder':
				return this.getSolutionFolderChildren(element.solution , element.folderPath ?? '/');
			case 'project':
				return this.getProjectChildren(element.project );
			case 'dependenciesRoot':
				return this.getDependenciesRootChildren(element.project , element.assetsGraph );
			case 'tfmGroup':
				return this.getTargetDependenciesCategories(element.project , element.assetsGraph , element.targetGraph );
			case 'frameworksGroup':
				return this.getFrameworkChildren(element);
			case 'packagesGroup':
				return this.getPackagesGroupChildren(element);
			case 'packageItem':
				return this.getTransitivePackageChildren(element);
			case 'projectRefsGroup':
				return this.getProjectRefChildren(element);
			case 'analyzersGroup':
				return this.getAnalyzersGroupChildren(element);
			case 'analyzerPackageGroup':
				return this.getAnalyzerPackageChildren(element);
			case 'propertiesRoot':
				return this.getPropertiesChildren(element.project );
			case 'directory':
				return this.getDirectoryChildren(element.filePath , element.projectPath );
			default:
				return [];
		}
	}

	        getSolutionFolderChildren(solution                , parentPath        )                     {
		const snap = this.ensureSnapshot();
		const normalizedParent = normalizeFolderPath(parentPath);
		const allFolders = collectAllFolderPaths(solution);
		const nodes                     = [];

		// Direct child solution folders
		const childFolders = [...allFolders]
			.filter(fp => parentFolderPath(fp) === normalizedParent)
			.sort((a, b) => a.localeCompare(b));

		for (const fp of childFolders) {
			const cleanName = fp.replace(/^\/+|\/+$/g, '').split('/').pop() ?? fp;
			nodes.push({
				id: `slnfolder:${solution.filePath}:${fp}`,
				kind: 'solutionFolder',
				label: cleanName,
				tooltip: `Solution Folder ${fp}`,
				collapsible: 'expanded',
				contextValue: 'csharpSolutionFolder',
				iconId: 'folder',
				solutionPath: solution.filePath,
				folderPath: fp,
				solution,
			});
		}

		// Projects directly inside this solution folder
		const projectByPath = new Map                       ();
		for (const p of snap.projects) {
			projectByPath.set(resolve(p.filePath), p);
		}

		const matchingEntries = solution.projects
			.filter(pe => normalizeFolderPath(pe.folderPath) === normalizedParent)
			.sort((a, b) => a.name.localeCompare(b.name));

		for (const entry of matchingEntries) {
			const parsed = projectByPath.get(resolve(entry.fullPath));
			if (parsed) {
				nodes.push(this.createProjectNode(parsed));
			} else {
				nodes.push({
					id: `missingproj:${entry.fullPath}`,
					kind: 'info',
					label: entry.name,
					description: '(missing .csproj)',
					tooltip: entry.fullPath,
					collapsible: 'none',
					contextValue: 'csharpMissingProject',
					iconId: 'warning',
					filePath: entry.fullPath,
				});
			}
		}

		return nodes;
	}

	        createProjectNode(project               )                   {
		const startupPath = this.getStartupProjectPath();
		const isStartup = startupPath !== null && resolve(project.filePath) === startupPath;
		const tfmLabel = project.targetFrameworks.join('; ') || 'unknown';
		const badges           = [tfmLabel];
		if (isStartup) badges.push('★ 启动项');
		if (project.isTestProject) badges.push('Test');

		return {
			id: `proj:${project.filePath}`,
			kind: 'project',
			label: project.name,
			description: badges.join(' • '),
			tooltip: `${project.filePath}\nSDK: ${project.sdk ?? 'legacy'}\nOutput: ${project.outputType}`,
			collapsible: 'collapsed',
			contextValue: 'awaCSharpProject',
			iconId: project.isTestProject ? 'beaker' : (isStartup ? 'play-circle' : 'project'),
			filePath: project.filePath,
			projectPath: project.filePath,
			project,
		};
	}

	        getProjectChildren(project               )                     {
		const nodes                     = [];
		const assets = this.getAssetsGraph(project);
		const restoreBadge = assets.restoreStatus === 'restored'
			? undefined
			: `(${assets.restoreStatus})`;

		nodes.push({
			id: `deps:${project.filePath}`,
			kind: 'dependenciesRoot',
			label: '依赖项 (Dependencies)',
			description: restoreBadge,
			tooltip: assets.restoreMessage,
			collapsible: 'collapsed',
			contextValue: 'csharpDependenciesRoot',
			iconId: 'library',
			projectPath: project.filePath,
			project,
			assetsGraph: assets,
		});

		const launchSettings = loadProjectLaunchSettings(project.filePath);
		if (launchSettings.exists && launchSettings.profiles.length > 0) {
			nodes.push({
				id: `props:${project.filePath}`,
				kind: 'propertiesRoot',
				label: '属性 (Properties)',
				description: `${launchSettings.profiles.length} launch profile(s)`,
				tooltip: launchSettings.filePath,
				collapsible: 'collapsed',
				contextValue: 'csharpPropertiesRoot',
				iconId: 'settings-gear',
				filePath: launchSettings.filePath,
				projectPath: project.filePath,
				project,
			});
		}

		const projDir = dirname(project.filePath);
		nodes.push(...this.getDirectoryChildren(projDir, project.filePath));
		return nodes;
	}

	        getDependenciesRootChildren(project               , assets                    )                     {
		const tfms = assets.targetFrameworks;
		if (tfms.length > 1) {
			return tfms.map(tfm => ({
				id: `tfm:${project.filePath}:${tfm}`,
				kind: 'tfmGroup',
				label: tfm,
				description: `${assets.targets[tfm].directPackages.length} pkgs • ${assets.targets[tfm].projectReferences.length} refs`,
				collapsible: 'collapsed',
				contextValue: 'csharpTfmGroup',
				iconId: 'layers',
				projectPath: project.filePath,
				tfm,
				project,
				assetsGraph: assets,
				targetGraph: assets.targets[tfm],
			}));
		}

		if (tfms.length === 1) {
			return this.getTargetDependenciesCategories(project, assets, assets.targets[tfms[0]]);
		}

		// Fallback when obj/project.assets.json is not yet restored: synthesize categories from .csproj directly
		const fallbackTarget                             = {
			targetFramework: project.targetFrameworks[0] ?? 'unrestored',
			frameworks: [],
			directPackages: project.packageReferences.map(p => ({
				id: p.id,
				version: p.resolvedVersion ?? '(unrestored)',
				isDirect: true,
				requestedRange: p.version,
				dependencies: [],
				analyzerCount: 0,
			})),
			allPackages: project.packageReferences.map(p => ({
				id: p.id,
				version: p.resolvedVersion ?? '(unrestored)',
				isDirect: true,
				dependencyIds: [],
			})),
			projectReferences: project.projectReferences.map(r => ({
				name: r.name,
				version: '1.0.0',
				isDirect: true,
				msbuildProject: r.relativePath,
				fullPath: r.fullPath,
			})),
			analyzers: [],
		};

		return this.getTargetDependenciesCategories(project, assets, fallbackTarget);
	}

	        getTargetDependenciesCategories(
		project               ,
		assets                    ,
		target                            
	)                     {
		const tfm = target.targetFramework;
		const baseId = `depcat:${project.filePath}:${tfm}`;
		return [
			{
				id: `${baseId}:frameworks`,
				kind: 'frameworksGroup',
				label: '框架 (Frameworks)',
				description: `${target.frameworks.length}`,
				collapsible: target.frameworks.length > 0 ? 'collapsed' : 'none',
				contextValue: 'csharpFrameworksGroup',
				iconId: 'circuit-board',
				projectPath: project.filePath,
				tfm,
				project,
				assetsGraph: assets,
				targetGraph: target,
			},
			{
				id: `${baseId}:packages`,
				kind: 'packagesGroup',
				label: '包 (Packages)',
				description: `${target.directPackages.length} direct / ${target.allPackages.length} total`,
				collapsible: target.directPackages.length > 0 ? 'collapsed' : 'none',
				contextValue: 'csharpPackagesGroup',
				iconId: 'package',
				projectPath: project.filePath,
				tfm,
				project,
				assetsGraph: assets,
				targetGraph: target,
			},
			{
				id: `${baseId}:projects`,
				kind: 'projectRefsGroup',
				label: '项目 (Projects)',
				description: `${target.projectReferences.length}`,
				collapsible: target.projectReferences.length > 0 ? 'collapsed' : 'none',
				contextValue: 'csharpProjectRefsGroup',
				iconId: 'references',
				projectPath: project.filePath,
				tfm,
				project,
				assetsGraph: assets,
				targetGraph: target,
			},
			{
				id: `${baseId}:analyzers`,
				kind: 'analyzersGroup',
				label: '分析器 (Analyzers)',
				description: `${target.analyzers.length}`,
				collapsible: target.analyzers.length > 0 ? 'collapsed' : 'none',
				contextValue: 'csharpAnalyzersGroup',
				iconId: 'shield',
				projectPath: project.filePath,
				tfm,
				project,
				assetsGraph: assets,
				targetGraph: target,
			},
		];
	}

	        getFrameworkChildren(element                  )                     {
		const target = element.targetGraph;
		if (!target) return [];
		return target.frameworks.map(fw => ({
			id: `fw:${element.id}:${fw.name}`,
			kind: 'frameworkItem',
			label: fw.name,
			description: fw.privateAssets ? `privateAssets=${fw.privateAssets}` : target.targetFramework,
			collapsible: 'none',
			contextValue: 'csharpFrameworkItem',
			iconId: 'symbol-namespace',
			projectPath: element.projectPath,
		}));
	}

	        getPackagesGroupChildren(element                  )                     {
		const target = element.targetGraph;
		if (!target) return [];
		return target.directPackages.map(pkg => this.createPackageTreeNode(element.id, element.projectPath , pkg));
	}

	        createPackageTreeNode(parentId        , projectPath        , pkg                       )                   {
		const extras           = [pkg.version];
		if (pkg.dependencies.length > 0) extras.push(`${pkg.dependencies.length} deps`);
		if (pkg.analyzerCount > 0) extras.push(`${pkg.analyzerCount} analyzers`);

		return {
			id: `pkg:${parentId}:${pkg.id}@${pkg.version}`,
			kind: 'packageItem',
			label: pkg.id,
			description: extras.join(' • '),
			tooltip: `${pkg.id} ${pkg.version}${pkg.isDirect ? ' (Direct)' : ' (Transitive)'}`,
			collapsible: pkg.dependencies.length > 0 ? 'collapsed' : 'none',
			contextValue: pkg.isDirect ? 'csharpDirectPackage' : 'csharpTransitivePackage',
			iconId: 'package',
			projectPath,
			packageNode: pkg,
		};
	}

	        getTransitivePackageChildren(element                  )                     {
		const pkg = element.packageNode;
		if (!pkg) return [];
		return pkg.dependencies.map(child => this.createPackageTreeNode(element.id, element.projectPath , child));
	}

	        getProjectRefChildren(element                  )                     {
		const target = element.targetGraph;
		if (!target) return [];
		return target.projectReferences.map(ref => ({
			id: `projref:${element.id}:${ref.name}`,
			kind: 'projectRefItem',
			label: ref.name,
			description: ref.isDirect ? 'Direct' : 'Transitive',
			tooltip: ref.fullPath ?? ref.msbuildProject ?? ref.name,
			collapsible: 'none',
			contextValue: 'csharpProjectRefItem',
			iconId: 'project',
			filePath: ref.fullPath ?? undefined,
			projectPath: element.projectPath,
		}));
	}

	        getAnalyzersGroupChildren(element                  )                     {
		const target = element.targetGraph;
		if (!target) return [];
		const byPkg = new Map                                 ();
		for (const a of target.analyzers) {
			const key = `${a.packageId}/${a.packageVersion}`;
			let list = byPkg.get(key);
			if (!list) {
				list = [];
				byPkg.set(key, list);
			}
			list.push(a);
		}
		return [...byPkg.entries()].map(([pkgKey, list]) => ({
			id: `anpkg:${element.id}:${pkgKey}`,
			kind: 'analyzerPackageGroup',
			label: pkgKey,
			description: `${list.length} DLL(s)`,
			collapsible: 'collapsed',
			contextValue: 'csharpAnalyzerPackageGroup',
			iconId: 'shield',
			projectPath: element.projectPath,
			analyzers: list,
		}));
	}

	        getAnalyzerPackageChildren(element                  )                     {
		return (element.analyzers ?? []).map(a => ({
			id: `an:${element.id}:${a.assemblyName}`,
			kind: 'analyzerItem',
			label: a.assemblyName,
			description: a.relativePath,
			tooltip: a.fullPath ?? a.relativePath,
			collapsible: 'none',
			contextValue: 'csharpAnalyzerItem',
			iconId: 'symbol-interface',
			projectPath: element.projectPath,
		}));
	}

	        getPropertiesChildren(project               )                     {
		const ls = loadProjectLaunchSettings(project.filePath);
		const activeName = getSavedLaunchProfile(this.runtime.context.workspaceState, project.filePath)
			?? ls.defaultProfileName;
		return ls.profiles.map(prof => {
			const isActive = prof.name === activeName;
			const descParts = [prof.commandName];
			if (prof.applicationUrl) descParts.push(prof.applicationUrl);
			if (isActive) descParts.push('★ Active');
			return {
				id: `launchprof:${project.filePath}:${prof.name}`,
				kind: 'launchProfileItem',
				label: prof.name,
				description: descParts.join(' • '),
				tooltip: `Launch Profile '${prof.name}' (${prof.commandName})`,
				collapsible: 'none',
				contextValue: 'csharpLaunchProfile',
				iconId: isActive ? 'debug-alt' : 'run',
				projectPath: project.filePath,
				launchProfile: prof,
			};
		});
	}

	        getDirectoryChildren(dirPath        , projectPath        )                     {
		if (!existsSync(dirPath)) return [];
		let names          ;
		try {
			names = readdirSync(dirPath);
		} catch {
			return [];
		}

		const dirs                     = [];
		const files                     = [];

		for (const name of names) {
			if (IGNORED_FS_ENTRIES.has(name) || name.startsWith('.')) continue;
			const full = join(dirPath, name);
			let st;
			try {
				st = statSync(full);
			} catch {
				continue;
			}
			if (st.isDirectory()) {
				dirs.push({
					id: `dir:${full}`,
					kind: 'directory',
					label: name,
					tooltip: full,
					collapsible: 'collapsed',
					contextValue: 'csharpDirectory',
					iconId: 'folder',
					filePath: full,
					projectPath,
				});
			} else if (st.isFile()) {
				// Hide project's own .csproj from root file listing? Keep it visible for quick access!
				files.push({
					id: `file:${full}`,
					kind: 'file',
					label: name,
					tooltip: full,
					collapsible: 'none',
					contextValue: name.endsWith('.csproj') ? 'csharpProjectFile' : 'csharpSourceFile',
					iconId: iconForFile(full),
					filePath: full,
					projectPath,
				});
			}
		}

		dirs.sort((a, b) => a.label.localeCompare(b.label));
		files.sort((a, b) => a.label.localeCompare(b.label));
		return [...dirs, ...files];
	}
}

function registerSolutionExplorerView(
	runtime             ,
	workspaceModel                      
)                                                              {
	const provider = new SolutionExplorerProvider(runtime, workspaceModel);
	const reg = runtime.safeRegisterTreeView('awacode.csharp.solutionExplorer', provider, true);
	const { vscode, context } = runtime;

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.refresh', () => {
			const snap = provider.refresh();
			return { ok: true, projectCount: snap.projects.length, activeSolution: snap.activeSolution?.filePath ?? null };
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.openFile', async (arg          ) => {
			const filePath = typeof arg === 'string'
				? arg
				: ((arg                                )?.filePath ?? (arg                                )?.projectPath);
			if (!filePath) return { ok: false, reason: 'no-file-path' };
			const res = await runtime.openAndShowFile(filePath);
			return { ok: res.opened, filePath, ...res };
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.openProjectFile', async (node          ) => {
			const projPath = typeof node === 'string'
				? node
				: ((node                                )?.projectPath ?? (node                                )?.filePath);
			if (!projPath) return { ok: false, reason: 'no-project-path' };
			const res = await runtime.openAndShowFile(projPath);
			return { ok: res.opened, projectPath: projPath, ...res };
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.buildProject', async (node          ) => {
			const projPath = typeof node === 'string'
				? node
				: (node                                )?.projectPath;
			return await vscode.commands.executeCommand('awacode.csharp.dotnetBuild', projPath ? { target: projPath } : undefined);
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.rebuildProject', async (node          ) => {
			const projPath = typeof node === 'string'
				? node
				: (node                                )?.projectPath;
			await vscode.commands.executeCommand('awacode.csharp.dotnetClean', projPath ? { target: projPath } : undefined);
			return await vscode.commands.executeCommand('awacode.csharp.dotnetBuild', projPath ? { target: projPath } : undefined);
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.cleanProject', async (node          ) => {
			const projPath = typeof node === 'string'
				? node
				: (node                                )?.projectPath;
			return await vscode.commands.executeCommand('awacode.csharp.dotnetClean', projPath ? { target: projPath } : undefined);
		})
	);

	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.solutionExplorer.runProject', async (node          ) => {
			const argObj = (node && typeof node === 'object' ? node : undefined)     
				                     
				                  
				                 
			             ;
			const projPath = typeof node === 'string'
				? resolve(node)
				: (argObj?.projectPath ? resolve(argObj.projectPath) : provider.getStartupProjectPath());

			if (!projPath) {
				await runtime.notify('warning', 'No project selected or detected to run.');
				return { ok: false, reason: 'no-project' };
			}

			const settings = runtime.getSettings();
			const tooling = detectCSharpTooling(settings);
			const savedProfile = getSavedLaunchProfile(context.workspaceState, projPath);
			const cliArgs = ['run', '--project', projPath, '-c', settings.buildConfiguration];
			if (savedProfile) {
				cliArgs.push('--launch-profile', savedProfile);
			}

			if (argObj?.dryRun) {
				return {
					ok: true,
					dryRun: true,
					command: tooling.dotnet.path ?? 'dotnet',
					args: cliArgs,
					projectPath: projPath,
					launchProfile: savedProfile,
				};
			}

			if (!tooling.dotnet.path) {
				await runtime.notify('error', 'dotnet CLI not found.');
				return { ok: false, reason: 'dotnet-not-found' };
			}

			runtime.log(`Running: dotnet ${cliArgs.join(' ')}`);
			try {
				const { stdout, stderr } = await execFileAsync(tooling.dotnet.path, cliArgs, {
					cwd: dirname(projPath),
					timeout: 120_000,
					maxBuffer: 10 * 1024 * 1024,
				});
				await runtime.notify('info', `dotnet run completed for ${basename(projPath)}.`);
				return { ok: true, exitCode: 0, projectPath: projPath, args: cliArgs, stdout, stderr };
			} catch (err) {
				const e = err                                                                                  ;
				await runtime.notify('error', `dotnet run failed for ${basename(projPath)}.`);
				return {
					ok: false,
					exitCode: typeof e.code === 'number' ? e.code : 1,
					projectPath: projPath,
					args: cliArgs,
					stdout: e.stdout ?? '',
					stderr: e.stderr ?? (e.message ?? String(err)),
				};
			}
		})
	);

	return { provider, registered: reg.registered };
}

Object.defineProperty(exports, "STATE_STARTUP_PROJECT", { enumerable: true, get: () => STATE_STARTUP_PROJECT });
Object.defineProperty(exports, "SolutionExplorerProvider", { enumerable: true, get: () => SolutionExplorerProvider });
Object.defineProperty(exports, "registerSolutionExplorerView", { enumerable: true, get: () => registerSolutionExplorerView });

};

__awaModules["src/views/statusBarManager.ts"] = function(module, exports, require) {
// Live Status Bar Three-Piece Suite (matching C# Dev Kit UX 1:1):
// 1. "Debug Any CPU" (buildConfiguration + optional TFM) -> awacode.csharp.selectConfiguration
// 2. "解决方案: <fileName> (项目: <count>)" -> awacode.csharp.selectSolution
// 3. "C# Doctor" (or "C# Doctor ⊗ <errors> ⚠ <warnings>") -> awacode.csharp.doctor

const { basename } = __awaRequire("node:path");
                                                         
                                                            
                                                                      
                                                                            

                                         
	                      
	                          
	                     
	                   
	                   
	                     
	                                                       
 

class CSharpStatusBarManager {
	                 runtime             ;
	                 configItem                           ;
	                 solutionItem                           ;
	                 doctorItem                           ;

	        configurationText = 'Debug Any CPU';
	        solutionText = '解决方案: 无 (项目: 0)';
	        doctorText = 'C# Doctor';
	        errorCount = 0;
	        warningCount = 0;
	        doctorHealth                                           = 'unknown';

	constructor(runtime             ) {
		this.runtime = runtime;
		const left = runtime.vscode.StatusBarAlignment?.Left ?? 1;

		this.configItem = runtime.safeCreateStatusBarItem(left, 102);
		if (this.configItem) {
			this.configItem.command = 'awacode.csharp.selectConfiguration';
			this.configItem.tooltip = '切换 .NET 构建配置与目标框架 (Select Build Configuration / TFM)';
		}

		this.solutionItem = runtime.safeCreateStatusBarItem(left, 101);
		if (this.solutionItem) {
			this.solutionItem.command = 'awacode.csharp.selectSolution';
			this.solutionItem.tooltip = '切换活动解决方案 (Select Active Solution)';
		}

		this.doctorItem = runtime.safeCreateStatusBarItem(left, 100);
		if (this.doctorItem) {
			this.doctorItem.command = 'awacode.csharp.doctor';
			this.doctorItem.tooltip = '运行 C# & .NET 环境诊断 (Run C# Doctor)';
		}

		this.renderAll();
	}

	       updateFromWorkspace(snapshot                               )       {
		const cfg = snapshot?.selectedConfiguration ?? this.runtime.getSettings().buildConfiguration;
		const tfm = snapshot?.selectedTargetFramework ?? this.runtime.getSettings().targetFramework;
		this.configurationText = tfm ? `${cfg} Any CPU (${tfm})` : `${cfg} Any CPU`;

		if (snapshot?.activeSolution) {
			const fileName = basename(snapshot.activeSolution.filePath);
			const projCount = snapshot.activeSolution.projects.length;
			this.solutionText = `解决方案: ${fileName} (项目: ${projCount})`;
		} else {
			const projCount = snapshot?.projects.length ?? 0;
			this.solutionText = `解决方案: 无 (项目: ${projCount})`;
		}

		this.renderAll();
	}

	       updateDiagnostics(errorCount        , warningCount        )       {
		this.errorCount = Math.max(0, errorCount);
		this.warningCount = Math.max(0, warningCount);
		this.rebuildDoctorText();
		this.renderAll();
	}

	       updateFromDoctor(report                    )       {
		this.doctorHealth = report.health;
		if (report.health === 'missing-sdk' && this.errorCount === 0) {
			this.errorCount = 1;
		} else if (report.health === 'degraded' && this.warningCount === 0) {
			this.warningCount = Math.max(1, report.recommendations.length);
		} else if (report.health === 'healthy' && report.recommendations.length === 0) {
			this.errorCount = 0;
			this.warningCount = 0;
		}
		this.rebuildDoctorText();
		this.renderAll();
	}

	        rebuildDoctorText()       {
		if (this.errorCount > 0 || this.warningCount > 0) {
			this.doctorText = `C# Doctor ⊗ ${this.errorCount} ⚠ ${this.warningCount}`;
		} else if (this.doctorHealth === 'healthy') {
			this.doctorText = 'C# Doctor ✓';
		} else {
			this.doctorText = 'C# Doctor';
		}
	}

	        renderAll()       {
		try {
			if (this.configItem) {
				this.configItem.text = this.configurationText;
				this.configItem.show();
			}
			if (this.solutionItem) {
				this.solutionItem.text = this.solutionText;
				this.solutionItem.show();
			}
			if (this.doctorItem) {
				this.doctorItem.text = this.doctorText;
				if (this.errorCount > 0) {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.errorBackground');
				} else if (this.warningCount > 0 || this.doctorHealth === 'degraded') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.warningBackground');
				} else {
					this.doctorItem.backgroundColor = undefined;
				}
				this.doctorItem.show();
			}
		} catch {
			// Guard optional status bar transport errors cleanly.
		}
	}

	       getSnapshot()                         {
		const attachedCount = [this.configItem, this.solutionItem, this.doctorItem].filter(Boolean).length;
		return {
			attachedCount,
			configurationText: this.configurationText,
			solutionText: this.solutionText,
			doctorText: this.doctorText,
			errorCount: this.errorCount,
			warningCount: this.warningCount,
			doctorHealth: this.doctorHealth,
		};
	}

	       dispose()       {
		for (const item of [this.configItem, this.solutionItem, this.doctorItem]) {
			try {
				item?.dispose();
			} catch {
				// Ignore.
			}
		}
	}
}

Object.defineProperty(exports, "CSharpStatusBarManager", { enumerable: true, get: () => CSharpStatusBarManager });

};

__awaModules["src/views/testExplorerProvider.ts"] = function(module, exports, require) {
// Test Explorer TreeDataProvider ("C# 测试资源管理器"):
// Test Project -> Namespace -> Test Class -> Test Method (-> Stack Frames on failure)
// with live TRX outcome icons, failure messages, and aggregated durations per class/namespace/project.

const { basename } = __awaRequire("node:path");
                                                         
                                                                                
                                                                      
                                                                  
                                                                                  

                                                                                                    

                               
	           
	                       
	              
	                     
	                 
	                                               
	                     
	               
	                     
	                     
	                   
	                   
	             
	                  
	              
	                              
	                              
 

function aggregateOutcomes(tests                      , testManager                   )   
	               
	               
	                
	                
	               
	                   
	                                 
  {
	let passed = 0;
	let failed = 0;
	let skipped = 0;
	let running = 0;
	let notRun = 0;
	let durationMs = 0;

	for (const t of tests) {
		const st = testManager.getTestState(t.fqn);
		if (!st || st.outcome === 'notRun') notRun++;
		else if (st.outcome === 'running') running++;
		else if (st.outcome === 'failed') failed++;
		else if (st.outcome === 'passed') passed++;
		else skipped++;
		durationMs += st?.durationMs ?? 0;
	}

	let summaryOutcome                   = 'notRun';
	if (running > 0) summaryOutcome = 'running';
	else if (failed > 0) summaryOutcome = 'failed';
	else if (passed > 0 && notRun === 0) summaryOutcome = 'passed';
	else if (skipped > 0 && passed === 0) summaryOutcome = 'skipped';

	return { passed, failed, skipped, running, notRun, durationMs, summaryOutcome };
}

function iconForOutcome(outcome                  )         {
	switch (outcome) {
		case 'passed': return 'pass';
		case 'failed': return 'error';
		case 'skipped': return 'circle-slash';
		case 'running': return 'loading~spin';
		default: return 'beaker';
	}
}

function formatSummaryBadge(agg                                      , total        )         {
	const parts           = [];
	if (agg.running > 0) parts.push(`⟳${agg.running}`);
	if (agg.passed > 0) parts.push(`✓${agg.passed}`);
	if (agg.failed > 0) parts.push(`✗${agg.failed}`);
	if (agg.skipped > 0) parts.push(`⊘${agg.skipped}`);
	if (parts.length === 0) return `${total} test(s)`;
	const dur = agg.durationMs > 0 ? ` • ${agg.durationMs}ms` : '';
	return `${parts.join(' ')} / ${total}${dur}`;
}

class TestExplorerProvider                                           {
	                 runtime             ;
	                 testManager                   ;
	                 emitter;
	                onDidChangeTreeData                                               ;

	constructor(runtime             , testManager                   ) {
		this.runtime = runtime;
		this.testManager = testManager;
		this.emitter = runtime.createEventEmitter                                        ();
		this.onDidChangeTreeData = this.emitter.event;

		testManager.onDidChangeTests(() => {
			this.emitter.fire(undefined);
		});
	}

	       refresh()       {
		this.testManager.discoverWorkspaceTests();
		this.emitter.fire(undefined);
	}

	       getTreeItem(element              )           {
		const stateMap = this.runtime.vscode.TreeItemCollapsibleState ?? { None: 0, Collapsed: 1, Expanded: 2 };
		const collapsibleState = element.collapsible === 'expanded'
			? stateMap.Expanded
			: (element.collapsible === 'collapsed' ? stateMap.Collapsed : stateMap.None);

		const item = this.runtime.createTreeItem(element.label, collapsibleState);
		item.id = element.id;
		item.description = element.description;
		item.tooltip = element.tooltip ?? element.label;
		item.contextValue = element.contextValue;
		item.iconPath = this.runtime.createThemeIcon(element.iconId);

		if (element.filePath && element.kind === 'stackFrame') {
			item.command = {
				title: 'Open Stack Frame',
				command: 'awacode.csharp.test.openStackFrame',
				arguments: [{ filePath: element.filePath, line: element.line ?? 1, fqn: element.fqn }],
			};
		} else if (element.filePath && (element.kind === 'method' || element.kind === 'class')) {
			item.command = {
				title: 'Go to Test',
				command: 'awacode.csharp.test.goToTest',
				arguments: [{ filePath: element.filePath, line: element.line ?? 1 }],
			};
		}

		return item;
	}

	       getChildren(element               )                 {
		const allTests = this.testManager.getDiscoveredTests();

		if (!element) {
			if (allTests.length === 0) {
				return [
					{
						id: 'tests:empty',
						kind: 'info',
						label: '未发现 C# 测试 (xUnit / NUnit / MSTest)',
						description: '点击刷新扫描测试项目',
						collapsible: 'none',
						contextValue: 'csharpTestInfo',
						iconId: 'info',
					},
				];
			}

			const byProject = new Map                              ();
			for (const t of allTests) {
				const key = `${t.projectName}||${t.projectPath}`;
				let list = byProject.get(key);
				if (!list) {
					list = [];
					byProject.set(key, list);
				}
				list.push(t);
			}

			return [...byProject.entries()].map(([key, tests]) => {
				const first = tests[0];
				const agg = aggregateOutcomes(tests, this.testManager);
				return {
					id: `testproj:${key}`,
					kind: 'project',
					label: first.projectName,
					description: formatSummaryBadge(agg, tests.length),
					tooltip: first.projectPath || first.projectName,
					collapsible: 'expanded',
					contextValue: 'csharpTestProjectNode',
					iconId: iconForOutcome(agg.summaryOutcome),
					projectName: first.projectName,
					projectPath: first.projectPath,
				};
			});
		}

		if (element.kind === 'project') {
			const projTests = allTests.filter(t => t.projectName === element.projectName && t.projectPath === element.projectPath);
			const byNs = new Map                              ();
			for (const t of projTests) {
				let list = byNs.get(t.namespace);
				if (!list) {
					list = [];
					byNs.set(t.namespace, list);
				}
				list.push(t);
			}
			return [...byNs.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([ns, tests]) => {
				const agg = aggregateOutcomes(tests, this.testManager);
				return {
					id: `testns:${element.projectName}:${ns}`,
					kind: 'namespace',
					label: ns,
					description: formatSummaryBadge(agg, tests.length),
					collapsible: 'expanded',
					contextValue: 'csharpTestNamespaceNode',
					iconId: agg.summaryOutcome === 'notRun' ? 'symbol-namespace' : iconForOutcome(agg.summaryOutcome),
					projectName: element.projectName,
					projectPath: element.projectPath,
					namespace: ns,
					fqn: ns === '(global)' ? undefined : ns,
				};
			});
		}

		if (element.kind === 'namespace') {
			const nsTests = allTests.filter(
				t => t.projectName === element.projectName && t.namespace === element.namespace
			);
			const byClass = new Map                              ();
			for (const t of nsTests) {
				let list = byClass.get(t.className);
				if (!list) {
					list = [];
					byClass.set(t.className, list);
				}
				list.push(t);
			}
			return [...byClass.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([cls, tests]) => {
				const first = tests[0];
				const agg = aggregateOutcomes(tests, this.testManager);
				const classFqn = element.namespace && element.namespace !== '(global)'
					? `${element.namespace}.${cls}`
					: cls;
				return {
					id: `testcls:${element.projectName}:${classFqn}`,
					kind: 'class',
					label: cls,
					description: formatSummaryBadge(agg, tests.length),
					tooltip: `${first.filePath}:${first.classLine}`,
					collapsible: 'expanded',
					contextValue: 'csharpTestClassNode',
					iconId: agg.summaryOutcome === 'notRun' ? 'symbol-class' : iconForOutcome(agg.summaryOutcome),
					projectName: element.projectName,
					projectPath: element.projectPath,
					namespace: element.namespace,
					className: cls,
					fqn: classFqn,
					filePath: first.filePath,
					line: first.classLine,
				};
			});
		}

		if (element.kind === 'class') {
			const clsTests = allTests.filter(
				t => t.projectName === element.projectName
					&& t.namespace === element.namespace
					&& t.className === element.className
			);
			return clsTests.sort((a, b) => a.line - b.line).map(t => {
				const st = this.testManager.getTestState(t.fqn);
				const outcome = st?.outcome ?? 'notRun';
				const descParts           = [t.framework];
				if (t.isParameterized) descParts.push(t.dataCaseCount > 0 ? `${t.dataCaseCount} cases` : 'theory');
				if (st && st.durationMs > 0) descParts.push(`${st.durationMs}ms`);
				if (st?.errorMessage) descParts.push(`— ${st.errorMessage.slice(0, 60)}`);

				const tooltipLines = [
					`${t.fqn} (${t.framework})`,
					`${t.filePath}:${t.line}`,
					`Outcome: ${outcome}`,
				];
				if (st?.errorMessage) tooltipLines.push(`Error: ${st.errorMessage}`);
				if (st?.stackFrames && st.stackFrames.length > 0) {
					tooltipLines.push(`At: ${st.stackFrames[0].filePath}:${st.stackFrames[0].line}`);
				}

				const hasStackFrames = outcome === 'failed' && Boolean(st?.stackFrames && st.stackFrames.length > 0);
				return {
					id: `testmethod:${t.id}`,
					kind: 'method',
					label: t.methodName,
					description: descParts.join(' • '),
					tooltip: tooltipLines.join('\n'),
					collapsible: hasStackFrames ? 'collapsed' : 'none',
					contextValue: hasStackFrames ? 'csharpTestFailedMethodNode' : 'csharpTestMethodNode',
					iconId: outcome === 'notRun' ? 'circle-outline' : iconForOutcome(outcome),
					projectName: t.projectName,
					projectPath: t.projectPath,
					namespace: t.namespace,
					className: t.className,
					fqn: t.fqn,
					filePath: t.filePath,
					line: t.line,
					testCase: t,
				};
			});
		}

		if (element.kind === 'method' && element.fqn) {
			const st = this.testManager.getTestState(element.fqn);
			const frames = st?.stackFrames ?? [];
			return frames.map((frame, idx) => ({
				id: `stackframe:${element.fqn}:${idx}`,
				kind: 'stackFrame',
				label: `at ${frame.method}`,
				description: `${basename(frame.filePath.replace(/\\/g, '/'))}:${frame.line}`,
				tooltip: `${frame.filePath}:${frame.line}\n${frame.raw}`,
				collapsible: 'none',
				contextValue: 'csharpTestStackFrameNode',
				iconId: 'debug-stackframe',
				fqn: element.fqn,
				filePath: frame.filePath,
				line: frame.line,
				stackFrame: frame,
			}));
		}

		return [];
	}
}

function registerTestExplorerView(
	runtime             ,
	testManager                   
)                                                          {
	const provider = new TestExplorerProvider(runtime, testManager);
	const reg = runtime.safeRegisterTreeView('awacode.csharp.testExplorer', provider, true);
	return { provider, registered: reg.registered };
}

Object.defineProperty(exports, "TestExplorerProvider", { enumerable: true, get: () => TestExplorerProvider });
Object.defineProperty(exports, "registerTestExplorerView", { enumerable: true, get: () => registerTestExplorerView });

};

const __awaEntry = __awaRequire("src/extension.ts");
module.exports = __awaEntry;
