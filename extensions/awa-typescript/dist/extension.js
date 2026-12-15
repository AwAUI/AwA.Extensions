'use strict';
// Built deterministically by AwA.Extensions tools/build-extensions.mjs
// Extension: awacode.typescript@0.1.0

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

__awaModules["src/commands/tsCommands.ts"] = function(module, exports, require) {
// Command registrations for all 15 awacode.typescript.* commands.

const { spawnSync } = __awaRequire("node:child_process");
const { existsSync, writeFileSync } = __awaRequire("node:fs");
const { join, resolve } = __awaRequire("node:path");
                                                                                
                                                            
const { buildTsConfigTemplate, convertToArrowFunctionText, organizeImportsText, toggleAsyncAwaitText } = __awaRequire("src/refactor/tsRefactorEngine.ts");
const { buildTypeScriptDoctorReport, detectTypeScriptTooling } = __awaRequire("src/server/tsToolingDetector.ts");
const { buildTestRunCommand, detectTestRunner, discoverTestsInTsSource, discoverTestsInTsWorkspace, findTestAtLine } = __awaRequire("src/testing/tsTestDiscovery.ts");
                                                                                                                
                                                                               
const { buildScriptCommandArgs } = __awaRequire("src/workspace/packageWorkspace.ts");

                                    
	            
	                
	                 
	               
	               
	            
 

function runSubprocessSync(executable        , args          , cwd        , timeoutMs = 60_000)                    {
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

function registerTypeScriptCommands(
	runtime             ,
	workspaceModel                  ,
	npmScriptsProvider                        ,
	statusBar                            
)       {
	const register = (id        , cb                                 ) => {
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
	register('awacode.typescript.doctor', async ()                                  => {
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
	register('awacode.typescript.runNpmScript', async (arg          ) => {
		const snap = ensureSnapshot();
		const pm = snap.packageManager.packageManager;

		let targetPkg                               ;
		let scriptName                    ;

		if (arg && typeof arg === 'object') {
			const maybeNode = arg                                                                                           ;
			if (maybeNode.scriptName && maybeNode.pkg) {
				targetPkg = maybeNode.pkg;
				scriptName = maybeNode.scriptName;
			} else if (typeof maybeNode.scriptName === 'string') {
				scriptName = maybeNode.scriptName;
				targetPkg = snap.packages[0];
			}
		} else if (typeof arg === 'string' && arg.trim()) {
			scriptName = arg.trim();
			targetPkg = snap.packages.find(p => Object.prototype.hasOwnProperty.call(p.scripts, scriptName )) ?? snap.packages[0];
		}

		if (!scriptName) {
			const picks                                                                        = [];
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
	register('awacode.typescript.typecheck', async (arg          ) => {
		const settings = runtime.getSettings();
		const snap = ensureSnapshot();
		const tooling = detectTypeScriptTooling(settings, snap.roots);

		let targetDir = snap.roots[0] ?? process.cwd();
		let tsconfigFile                    ;
		if (arg && typeof arg === 'object' && 'pkg' in arg) {
			const pkg = (arg                  ).pkg;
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
	register('awacode.typescript.organizeImports', async (targetUri          ) => {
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
	register('awacode.typescript.convertToArrowFunction', async (targetUri          , explicitLine          ) => {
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
	register('awacode.typescript.toggleAsyncAwait', async (targetUri          , explicitLine          ) => {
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
	register('awacode.typescript.scaffoldTsConfig', async (presetArg          , targetDirArg          ) => {
		const snap = ensureSnapshot();
		const targetDir = typeof targetDirArg === 'string' && targetDirArg.trim()
			? resolve(targetDirArg.trim())
			: (snap.roots[0] ?? process.cwd());

		let preset                            ;
		if (presetArg === 'node-esm' || presetArg === 'react-app' || presetArg === 'library' || presetArg === 'strict-ts5') {
			preset = presetArg;
		} else {
			const picked = await runtime.vscode.window.showQuickPick                                            (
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
	register('awacode.typescript.runTestAtCursor', async (targetUri          , explicitLine          ) => {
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
	register('awacode.typescript.selectPackageManager', async (explicitPm          ) => {
		let chosen                                   ;
		if (
			explicitPm === 'auto' ||
			explicitPm === 'npm' ||
			explicitPm === 'pnpm' ||
			explicitPm === 'yarn' ||
			explicitPm === 'bun'
		) {
			chosen = explicitPm;
		} else {
			const picked = await runtime.vscode.window.showQuickPick                                                  (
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
	register('awacode.typescript.inspectDependencies', async (arg          ) => {
		const snap = ensureSnapshot();
		const targetPkg = (arg && typeof arg === 'object' && 'pkg' in arg)
			? (arg                  ).pkg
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
	register('awacode.typescript.openTsConfig', async (arg          ) => {
		const snap = ensureSnapshot();
		let targetPath                = null;
		if (arg && typeof arg === 'object' && 'pkg' in arg) {
			targetPath = (arg                  ).pkg.tsconfigPath;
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

Object.defineProperty(exports, "registerTypeScriptCommands", { enumerable: true, get: () => registerTypeScriptCommands });

};

__awaModules["src/extension.ts"] = function(module, exports, require) {
// AwA TypeScript & JavaScript (`awacode.typescript`) v0.1.0 entry point.
// 100% open-source MIT, zero external runtime dependencies.
// Compatible with both AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code.

const vscodeModule = __awaRequire("vscode");
const { registerTypeScriptCommands } = __awaRequire("src/commands/tsCommands.ts");
const { CONFIG_SECTION, createHostRuntime } = __awaRequire("src/host/vscodeSafe.ts");
                                                                         
const { buildTsConfigTemplate, convertToArrowFunctionText, organizeImportsText, toggleAsyncAwaitText } = __awaRequire("src/refactor/tsRefactorEngine.ts");
const { buildTypeScriptDoctorReport, detectTypeScriptTooling } = __awaRequire("src/server/tsToolingDetector.ts");
const { buildTestRunCommand, detectTestRunner, discoverTestsInTsSource, discoverTestsInTsWorkspace, findTestAtLine } = __awaRequire("src/testing/tsTestDiscovery.ts");
const { registerNpmScriptsView } = __awaRequire("src/views/npmScriptsTreeProvider.ts");
const { TypeScriptStatusBarManager } = __awaRequire("src/views/statusBarManager.ts");
const { buildScriptCommandArgs, detectPackageManagerForRoot, detectWorkspaceTypeScriptVersion, parsePackageJsonContent, parseTsConfigContent, stripJsonCommentsAndTrailingCommas, TsWorkspaceModel } = __awaRequire("src/workspace/packageWorkspace.ts");

let activeRuntime                     = null;

const REGISTERED_COMMANDS = [
	'awacode.typescript.doctor',
	'awacode.typescript.refreshScripts',
	'awacode.typescript.runNpmScript',
	'awacode.typescript.typecheck',
	'awacode.typescript.organizeImports',
	'awacode.typescript.convertToArrowFunction',
	'awacode.typescript.toggleAsyncAwait',
	'awacode.typescript.scaffoldTsConfig',
	'awacode.typescript.discoverTests',
	'awacode.typescript.runAllTests',
	'awacode.typescript.runTestAtCursor',
	'awacode.typescript.selectPackageManager',
	'awacode.typescript.inspectDependencies',
	'awacode.typescript.openTsConfig',
	'awacode.typescript.showOutput',
]         ;

function activate(context                  ) {
	const vscode = vscodeModule                        ;
	const runtime = createHostRuntime(vscode, context);
	activeRuntime = runtime;

	const workspaceModel = new TsWorkspaceModel();
	const statusBar = new TypeScriptStatusBarManager(runtime);
	context.subscriptions.push({ dispose: () => statusBar.dispose() });

	const npmScripts = registerNpmScriptsView(runtime, workspaceModel);
	registerTypeScriptCommands(runtime, workspaceModel, npmScripts.provider, statusBar);

	try {
		if (typeof vscode.workspace?.onDidChangeConfiguration === 'function') {
			context.subscriptions.push(
				vscode.workspace.onDidChangeConfiguration(evt => {
					if (evt.affectsConfiguration(CONFIG_SECTION)) {
						const snap = npmScripts.provider.refresh();
						statusBar.updateFromWorkspace(snap);
					}
				})
			);
		}
	} catch {
		// Guard optional configuration listener transport differences.
	}

	const initialSnap = npmScripts.provider.refresh();
	statusBar.updateFromWorkspace(initialSnap);

	runtime.log(
		`Activated awacode.typescript v0.1.0 (${REGISTERED_COMMANDS.length} commands, ${initialSnap.packages.length} packages, pm=${initialSnap.packageManager.packageManager}, capabilities=${JSON.stringify(runtime.capabilities)}).`
	);

	context.subscriptions.push({
		dispose: () => runtime.dispose(),
	});

	return {
		id: 'awacode.typescript',
		version: '0.1.0',
		commands: [...REGISTERED_COMMANDS],
		capabilities: { ...runtime.capabilities },
		workspaceModel,
		npmScriptsProvider: npmScripts.provider,
		statusBar,
		getSettings: () => runtime.getSettings(),
		getLogs: () => [...runtime.logs],
		parsers: {
			stripJsonCommentsAndTrailingCommas,
			parsePackageJsonContent,
			parseTsConfigContent,
			detectPackageManagerForRoot,
			detectWorkspaceTypeScriptVersion,
			buildScriptCommandArgs,
		},
		refactor: {
			organizeImportsText,
			convertToArrowFunctionText,
			toggleAsyncAwaitText,
			buildTsConfigTemplate,
		},
		testing: {
			detectTestRunner,
			discoverTestsInTsSource,
			discoverTestsInTsWorkspace,
			findTestAtLine,
			buildTestRunCommand,
		},
		tooling: {
			detectTypeScriptTooling: () => detectTypeScriptTooling(runtime.getSettings(), runtime.getWorkspaceRoots()),
			runDoctor: () => {
				const settings = runtime.getSettings();
				const snap = npmScripts.provider.refresh();
				const report = buildTypeScriptDoctorReport(detectTypeScriptTooling(settings, snap.roots), snap);
				statusBar.updateFromWorkspace(snap);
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
// Dual-host compatibility wrapper ensuring awacode.typescript runs cleanly in BOTH
// AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code without ever throwing
// "Unsupported MainThread RPC" errors for optional UI/TreeView/StatusBar/OutputChannel APIs.

             
	           
	             
	                 
	              
	              
	             
	           
	           
	          
	                 
	         
	         
	          
                          

const CONFIG_SECTION = 'awacode.typescript';

const TS_LANGUAGE_IDS = new Set([
	'typescript',
	'typescriptreact',
	'javascript',
	'javascriptreact',
]);

                                                                             
                                                                    

                                              
	             
	                                      
	                   
	                                            
	             
		                                            
		                        
		                       
		                                 
		                                  
	  
	                                                 
	                           
	                                                                                     
	                              
	                               
 

                                   
	                       
	                   
	                   
 

                              
	                           
	                                   
	                        
	                                        
	                           
	                      
	                                                                            
	                                           
	                                                                                                                                                 
	                              
	                                                                                                            
	                                                                                 
	                                                                                                             
	                                         
	                                                                   
	                                                         
	                                                     
	                                                                                          
	                                                                                                                                                                        
	                
 

const MAX_LOG_ENTRIES = 600;
const STATE_CONFIG_PREFIX = 'awacode.typescript.override.';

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
					// Keep notifying remaining listeners.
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
	};

	let outputChannel                           ;
	try {
		if (typeof vscode.window?.createOutputChannel === 'function') {
			outputChannel = vscode.window.createOutputChannel('AwA TypeScript & JavaScript');
			capabilities.outputChannel = true;
		}
	} catch {
		outputChannel = undefined;
	}

	function log(message        )       {
		const line = `[AwA TypeScript] ${message}`;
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

	function showOutput()          {
		if (!outputChannel) {
			return false;
		}
		try {
			outputChannel.show(true);
			return true;
		} catch {
			return false;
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
			// Minimal hosts may not implement MainThreadMessageService; log buffer retains output.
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

	function getSettings()                              {
		const rawPm = readConfigOrState        ('packageManager', 'auto', 'workspace');
		const packageManager                        = (
			rawPm === 'npm' || rawPm === 'pnpm' || rawPm === 'yarn' || rawPm === 'bun'
		) ? rawPm : 'auto';

		const rawTrace = readConfigOrState        ('server.trace', 'off', 'workspace');
		const serverTrace = (rawTrace === 'messages' || rawTrace === 'verbose') ? rawTrace : 'off';

		const rawParamNames = readConfigOrState        ('inlayHints.parameterNames.enabled', 'literals', 'workspace');
		const parameterNames = (rawParamNames === 'none' || rawParamNames === 'all') ? rawParamNames : 'literals';

		const rawSemicolons = readConfigOrState        ('format.semicolons', 'insert', 'workspace');
		const formatSemicolons = (rawSemicolons === 'ignore' || rawSemicolons === 'remove') ? rawSemicolons : 'insert';

		const rawImportSpec = readConfigOrState        ('preferences.importModuleSpecifier', 'shortest', 'workspace');
		const importModuleSpecifier = (
			rawImportSpec === 'relative' || rawImportSpec === 'non-relative' || rawImportSpec === 'project-relative'
		) ? rawImportSpec : 'shortest';

		const rawRunner = readConfigOrState        ('testRunner', 'auto', 'workspace');
		const testRunner                    = (
			rawRunner === 'vitest' || rawRunner === 'jest' || rawRunner === 'node'
		) ? rawRunner : 'auto';

		return {
			tsdk: readConfigOrState        ('tsdk', '', 'workspace'),
			packageManager,
			serverPath: readConfigOrState        ('server.path', '', 'global'),
			serverTrace,
			inlayHints: {
				parameterNames,
				parameterTypes: Boolean(readConfigOrState         ('inlayHints.parameterTypes.enabled', true, 'workspace')),
				variableTypes: Boolean(readConfigOrState         ('inlayHints.variableTypes.enabled', true, 'workspace')),
				functionLikeReturnTypes: Boolean(readConfigOrState         ('inlayHints.functionLikeReturnTypes.enabled', true, 'workspace')),
				propertyDeclarationTypes: Boolean(readConfigOrState         ('inlayHints.propertyDeclarationTypes.enabled', false, 'workspace')),
			},
			formatSemicolons,
			formatSingleQuote: Boolean(readConfigOrState         ('format.singleQuote', true, 'workspace')),
			importModuleSpecifier,
			testRunner,
			organizeImportsOnSave: Boolean(readConfigOrState         ('organizeImportsOnSave', false, 'workspace')),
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

		const firstTs = (vscode.workspace?.textDocuments ?? []).find(d => TS_LANGUAGE_IDS.has(d.languageId));
		if (firstTs) {
			return { document: firstTs };
		}
		return undefined;
	}

	async function applyFullDocumentEdit(document              , newText        )                   {
		if (document.getText() === newText) {
			return true;
		}
		const lastLineIdx = Math.max(0, document.lineCount - 1);
		const lastLine = document.lineAt(lastLineIdx);
		const fullRange = new vscode.Range(new vscode.Position(0, 0), new vscode.Position(lastLineIdx, lastLine.text.length));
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
			// Fall back to plain object.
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

	function safeCreateStatusBarItem(alignment         , priority         )                            {
		try {
			if (typeof vscode.window?.createStatusBarItem === 'function') {
				const item = vscode.window.createStatusBarItem(alignment ?? (vscode.StatusBarAlignment?.Left ?? 1), priority);
				capabilities.statusBar = true;
				ownedDisposables.push(item);
				return item;
			}
		} catch {
			// Gracefully skip on minimal hosts.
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
			// Try registerTreeDataProvider fallback.
		}
		try {
			if (typeof vscode.window?.registerTreeDataProvider === 'function') {
				const disp = vscode.window.registerTreeDataProvider(viewId, provider);
				capabilities.treeViews = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not implement MainThreadTreeViews; provider remains callable via public API.
		}
		return { registered: false };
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
		showOutput,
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
		safeCreateStatusBarItem,
		safeRegisterTreeView,
		dispose,
	};
}

Object.defineProperty(exports, "CONFIG_SECTION", { enumerable: true, get: () => CONFIG_SECTION });
Object.defineProperty(exports, "TS_LANGUAGE_IDS", { enumerable: true, get: () => TS_LANGUAGE_IDS });
Object.defineProperty(exports, "createSimpleEventEmitter", { enumerable: true, get: () => createSimpleEventEmitter });
Object.defineProperty(exports, "createHostRuntime", { enumerable: true, get: () => createHostRuntime });

};

__awaModules["src/refactor/tsRefactorEngine.ts"] = function(module, exports, require) {
// Pure TypeScript / JavaScript AST-lite refactoring engine (zero external dependencies):
// - organizeImportsText: deduplicates, merges, and groups ESM imports (side-effect, node:*, external, aliased, relative)
// - convertToArrowFunctionText: converts function declarations at cursor to arrow functions
// - toggleAsyncAwaitText: toggles async keyword & Promise<T> return type annotation
// - buildTsConfigTemplate: generates clean modern tsconfig.json presets

                                         
	                      
	                                            
 

                                
	                 
	              
	                
 

                            
	                                 
	                        
	                    
	                             
	                               
	                                        
	                      
 

function classifyImportGroup(specifier        , isSideEffect         )         {
	if (isSideEffect) return 0;
	if (specifier.startsWith('node:')) return 1;
	if (specifier.startsWith('./') || specifier.startsWith('../') || specifier === '.' || specifier === '..') return 4;
	if (specifier.startsWith('@/') || specifier.startsWith('~/') || specifier.startsWith('#')) return 3;
	return 2;
}

function parseNamedList(inner        )                         {
	const cleaned = inner
		.replace(/\/\/[^\n]*/g, '')
		.replace(/\/\*[\s\S]*?\*\//g, '');
	const items                         = [];
	for (const rawPart of cleaned.split(',')) {
		const part = rawPart.trim();
		if (!part) continue;
		const typeMatch = part.match(/^type\s+(.+)$/);
		const isType = Boolean(typeMatch);
		const body = typeMatch ? typeMatch[1].trim() : part;
		const aliasMatch = body.match(/^([A-Za-z_$][\w$]*)\s+as\s+([A-Za-z_$][\w$]*)$/);
		if (aliasMatch) {
			items.push({ imported: aliasMatch[1], local: aliasMatch[2], isType });
		} else {
			items.push({ imported: body, local: body, isType });
		}
	}
	return items;
}

function parseSingleImportStatement(stmtText        , originalIndex        )                          {
	const trimmed = stmtText.trim().replace(/;$/, '').trim();
	if (!trimmed.startsWith('import')) return null;

	// Side-effect import: import 'mod'
	const sideEffect = trimmed.match(/^import\s+['"]([^'"]+)['"]$/);
	if (sideEffect) {
		return {
			kind: 'side-effect',
			moduleSpecifier: sideEffect[1],
			isTypeOnly: false,
			defaultImport: null,
			namespaceImport: null,
			namedSpecifiers: [],
			originalIndex,
		};
	}

	const fromMatch = trimmed.match(/^import\s+(type\s+)?([\s\S]+?)\s+from\s+['"]([^'"]+)['"]$/);
	if (!fromMatch) return null;

	const isTypeOnly = Boolean(fromMatch[1]);
	const clause = fromMatch[2].trim();
	const moduleSpecifier = fromMatch[3];

	let defaultImport                = null;
	let namespaceImport                = null;
	let namedSpecifiers                         = [];

	if (clause.startsWith('*')) {
		const ns = clause.match(/^\*\s+as\s+([A-Za-z_$][\w$]*)$/);
		if (!ns) return null;
		namespaceImport = ns[1];
	} else if (clause.startsWith('{')) {
		const closeIdx = clause.lastIndexOf('}');
		if (closeIdx < 0) return null;
		namedSpecifiers = parseNamedList(clause.slice(1, closeIdx));
	} else {
		const commaIdx = clause.indexOf(',');
		if (commaIdx < 0) {
			defaultImport = clause.trim();
		} else {
			defaultImport = clause.slice(0, commaIdx).trim();
			const rest = clause.slice(commaIdx + 1).trim();
			if (rest.startsWith('*')) {
				const ns = rest.match(/^\*\s+as\s+([A-Za-z_$][\w$]*)$/);
				if (ns) namespaceImport = ns[1];
			} else if (rest.startsWith('{')) {
				const closeIdx = rest.lastIndexOf('}');
				if (closeIdx >= 0) {
					namedSpecifiers = parseNamedList(rest.slice(1, closeIdx));
				}
			}
		}
	}

	return {
		kind: 'standard',
		moduleSpecifier,
		isTypeOnly,
		defaultImport,
		namespaceImport,
		namedSpecifiers,
		originalIndex,
	};
}

function formatImportStatement(stmt                  , quote        , semi        )         {
	const mod = `${quote}${stmt.moduleSpecifier}${quote}`;
	if (stmt.kind === 'side-effect') {
		return `import ${mod}${semi}`;
	}

	const typePrefix = stmt.isTypeOnly ? 'type ' : '';
	const parts           = [];
	if (stmt.defaultImport) {
		parts.push(stmt.defaultImport);
	}
	if (stmt.namespaceImport) {
		parts.push(`* as ${stmt.namespaceImport}`);
	}
	if (stmt.namedSpecifiers.length > 0) {
		const sorted = [...stmt.namedSpecifiers].sort((a, b) => {
			if (a.isType !== b.isType) return a.isType ? 1 : -1;
			return a.imported.localeCompare(b.imported) || a.local.localeCompare(b.local);
		});
		const formatted = sorted.map(sp => {
			const prefix = (!stmt.isTypeOnly && sp.isType) ? 'type ' : '';
			return sp.imported === sp.local ? `${prefix}${sp.imported}` : `${prefix}${sp.imported} as ${sp.local}`;
		});
		parts.push(`{ ${formatted.join(', ')} }`);
	}

	return `import ${typePrefix}${parts.join(', ')} from ${mod}${semi}`;
}

function organizeImportsText(source        , options                         )         {
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const quote = options?.singleQuote === false ? '"' : "'";
	const semi = options?.semicolons === 'remove' ? '' : ';';

	// Preserve leading shebang, comments, triple-slash directives, and directive prologues ('use strict', 'use client')
	let idx = 0;
	const headerLines           = [];
	while (idx < lines.length) {
		const trimmed = lines[idx].trim();
		if (
			trimmed === '' ||
			trimmed.startsWith('#!') ||
			trimmed.startsWith('//') ||
			/^['"]use (?:strict|client|server)['"];?$/.test(trimmed)
		) {
			headerLines.push(lines[idx]);
			idx++;
			continue;
		}
		if (trimmed.startsWith('/*')) {
			while (idx < lines.length) {
				headerLines.push(lines[idx]);
				const closed = lines[idx].includes('*/');
				idx++;
				if (closed) break;
			}
			continue;
		}
		break;
	}

	// Collect contiguous top-level import block (allowing blank lines between imports)
	const parsedImports                     = [];
	let scanIdx = idx;
	let lastImportEnd = idx;
	let orderCounter = 0;

	while (scanIdx < lines.length) {
		const trimmed = lines[scanIdx].trim();
		if (trimmed === '') {
			scanIdx++;
			continue;
		}
		if (!/^import(?:\s|['"{*])/.test(trimmed) || trimmed.startsWith('import(') || trimmed.startsWith('import.')) {
			break;
		}

		// Accumulate multi-line import statement until from '...' or side-effect '...'
		const chunk           = [lines[scanIdx]];
		let endIdx = scanIdx;
		while (endIdx < lines.length) {
			const joined = chunk.join('\n').trim();
			if (/^import\s+['"][^'"]+['"]\s*;?$/.test(joined) || /\bfrom\s+['"][^'"]+['"]\s*;?$/.test(joined)) {
				break;
			}
			endIdx++;
			if (endIdx < lines.length) {
				chunk.push(lines[endIdx]);
			}
		}

		const parsed = parseSingleImportStatement(chunk.join('\n'), orderCounter++);
		if (!parsed) {
			break;
		}
		parsedImports.push(parsed);
		scanIdx = endIdx + 1;
		lastImportEnd = scanIdx;
	}

	if (parsedImports.length === 0) {
		return normalized;
	}

	// Deduplicate & merge imports sharing moduleSpecifier + kind + isTypeOnly (when namespace doesn't conflict)
	const sideEffects                     = [];
	const seenSideEffects = new Set        ();
	const mergedStandard = new Map                          ();
	const extraStandard                     = [];

	for (const imp of parsedImports) {
		if (imp.kind === 'side-effect') {
			if (!seenSideEffects.has(imp.moduleSpecifier)) {
				seenSideEffects.add(imp.moduleSpecifier);
				sideEffects.push(imp);
			}
			continue;
		}

		if (imp.namespaceImport) {
			const nsKey = `ns|${imp.isTypeOnly ? 'type' : 'val'}|${imp.moduleSpecifier}|${imp.namespaceImport}|${imp.defaultImport ?? ''}`;
			if (!mergedStandard.has(nsKey)) {
				mergedStandard.set(nsKey, { ...imp, namedSpecifiers: [...imp.namedSpecifiers] });
			}
			continue;
		}

		const key = `std|${imp.isTypeOnly ? 'type' : 'val'}|${imp.moduleSpecifier}`;
		const existing = mergedStandard.get(key);
		if (!existing) {
			mergedStandard.set(key, {
				...imp,
				namedSpecifiers: [...imp.namedSpecifiers],
			});
		} else {
			if (imp.defaultImport && !existing.defaultImport) {
				existing.defaultImport = imp.defaultImport;
			} else if (imp.defaultImport && existing.defaultImport && imp.defaultImport !== existing.defaultImport) {
				extraStandard.push(imp);
				continue;
			}
			for (const sp of imp.namedSpecifiers) {
				const dup = existing.namedSpecifiers.find(
					e => e.imported === sp.imported && e.local === sp.local
				);
				if (!dup) {
					existing.namedSpecifiers.push(sp);
				} else if (!sp.isType && dup.isType) {
					// Value import supersedes type-only import of same binding
					dup.isType = false;
				}
			}
		}
	}

	const allStandard = [...mergedStandard.values(), ...extraStandard];
	allStandard.sort((a, b) => {
		const ga = classifyImportGroup(a.moduleSpecifier, false);
		const gb = classifyImportGroup(b.moduleSpecifier, false);
		if (ga !== gb) return ga - gb;
		const modCmp = a.moduleSpecifier.localeCompare(b.moduleSpecifier);
		if (modCmp !== 0) return modCmp;
		if (a.isTypeOnly !== b.isTypeOnly) return a.isTypeOnly ? 1 : -1;
		return a.originalIndex - b.originalIndex;
	});

	const groupedBlocks           = [];
	if (sideEffects.length > 0) {
		groupedBlocks.push(sideEffects.map(s => formatImportStatement(s, quote, semi)).join('\n'));
	}

	let currentGroup = -1;
	let currentLines           = [];
	for (const imp of allStandard) {
		const g = classifyImportGroup(imp.moduleSpecifier, false);
		if (g !== currentGroup) {
			if (currentLines.length > 0) {
				groupedBlocks.push(currentLines.join('\n'));
			}
			currentGroup = g;
			currentLines = [];
		}
		currentLines.push(formatImportStatement(imp, quote, semi));
	}
	if (currentLines.length > 0) {
		groupedBlocks.push(currentLines.join('\n'));
	}

	// Trim trailing blank lines from headerLines
	while (headerLines.length > 0 && headerLines[headerLines.length - 1].trim() === '') {
		headerLines.pop();
	}

	// Skip leading blank lines of remainder
	let restStart = lastImportEnd;
	while (restStart < lines.length && lines[restStart].trim() === '') {
		restStart++;
	}
	const restLines = lines.slice(restStart);

	const outSections           = [];
	if (headerLines.length > 0) {
		outSections.push(headerLines.join('\n'));
	}
	outSections.push(groupedBlocks.join('\n\n'));
	if (restLines.length > 0) {
		outSections.push(restLines.join('\n'));
	}

	const result = outSections.join('\n\n');
	return normalized.endsWith('\n') && !result.endsWith('\n') ? `${result}\n` : result;
}

// Find closing matching brace index starting at an opening '{' offset.
function findMatchingBrace(source        , openBraceIdx        )         {
	let depth = 0;
	let i = openBraceIdx;
	const len = source.length;
	let inSingle = false;
	let inDouble = false;
	let inTemplate = false;

	while (i < len) {
		const ch = source[i];
		if (inSingle) {
			if (ch === '\\') { i += 2; continue; }
			if (ch === "'") inSingle = false;
			i++;
			continue;
		}
		if (inDouble) {
			if (ch === '\\') { i += 2; continue; }
			if (ch === '"') inDouble = false;
			i++;
			continue;
		}
		if (inTemplate) {
			if (ch === '\\') { i += 2; continue; }
			if (ch === '`') inTemplate = false;
			i++;
			continue;
		}
		if (ch === '/' && source[i + 1] === '/') {
			i += 2;
			while (i < len && source[i] !== '\n') i++;
			continue;
		}
		if (ch === '/' && source[i + 1] === '*') {
			i += 2;
			while (i < len && !(source[i] === '*' && source[i + 1] === '/')) i++;
			i = Math.min(len, i + 2);
			continue;
		}
		if (ch === "'") { inSingle = true; i++; continue; }
		if (ch === '"') { inDouble = true; i++; continue; }
		if (ch === '`') { inTemplate = true; i++; continue; }
		if (ch === '{') depth++;
		else if (ch === '}') {
			depth--;
			if (depth === 0) return i;
		}
		i++;
	}
	return -1;
}

// Convert a `function` declaration at or near `cursorLine` (0-based) into a `const name = (...) => { ... };` arrow function.
function convertToArrowFunctionText(source        , cursorLine = 0)                                                            {
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const clampedLine = Math.max(0, Math.min(cursorLine, Math.max(0, lines.length - 1)));

	// Search at cursorLine, then upward up to 10 lines, then downward up to 5 lines
	const fnRegex = /^(\s*)(export\s+(?:default\s+)?)?(async\s+)?function\s+([A-Za-z_$][\w$]*)\s*(<[^>]+>)?\s*\(([^)]*)\)(\s*:\s*[^\{]+?)?\s*\{/;
	let targetLine = -1;
	let match                          = null;

	const candidateOrder           = [clampedLine];
	for (let d = 1; d <= 10; d++) {
		if (clampedLine - d >= 0) candidateOrder.push(clampedLine - d);
	}
	for (let d = 1; d <= 5; d++) {
		if (clampedLine + d < lines.length) candidateOrder.push(clampedLine + d);
	}

	for (const lineIdx of candidateOrder) {
		const m = lines[lineIdx].match(fnRegex);
		if (m) {
			targetLine = lineIdx;
			match = m;
			break;
		}
	}

	if (targetLine < 0 || !match) {
		return { text: normalized, changed: false };
	}

	const indent = match[1] ?? '';
	const exportPrefix = match[2] ?? '';
	const asyncPrefix = match[3] ?? '';
	const fnName = match[4];
	const generics = match[5] ?? '';
	const params = match[6] ?? '';
	const returnType = (match[7] ?? '').trimEnd();

	const isDefaultExport = /\bdefault\b/.test(exportPrefix);
	const effectiveExport = isDefaultExport ? '' : exportPrefix;

	const replacementHeader = `${indent}${effectiveExport}const ${fnName} = ${asyncPrefix}${generics}(${params})${returnType} => {`;

	// Locate opening brace offset in full string so we can append `;` after the matching closing `}`
	let lineStartOffset = 0;
	for (let i = 0; i < targetLine; i++) {
		lineStartOffset += lines[i].length + 1;
	}
	const openBraceInLine = lines[targetLine].indexOf('{', match[0].length - 1);
	const openBraceGlobal = lineStartOffset + openBraceInLine;
	const closeBraceGlobal = findMatchingBrace(normalized, openBraceGlobal);

	const beforeHeader = normalized.slice(0, lineStartOffset);
	const afterHeader = normalized.slice(lineStartOffset + match[0].length);
	let updated = beforeHeader + replacementHeader + afterHeader;

	if (closeBraceGlobal >= 0) {
		const delta = replacementHeader.length - match[0].length;
		const adjustedClose = closeBraceGlobal + delta;
		const afterClose = updated.slice(adjustedClose + 1);
		if (!afterClose.startsWith(';')) {
			const suffix = isDefaultExport ? `;\n${indent}export default ${fnName};` : ';';
			updated = updated.slice(0, adjustedClose + 1) + suffix + afterClose;
		} else if (isDefaultExport) {
			updated = updated.slice(0, adjustedClose + 2) + `\n${indent}export default ${fnName};` + updated.slice(adjustedClose + 2);
		}
	}

	return { text: updated, changed: true, functionName: fnName };
}

function wrapReturnTypeInPromise(retType        )         {
	const trimmed = retType.trim();
	if (!trimmed) return '';
	if (/^Promise\s*</.test(trimmed)) return trimmed;
	return `Promise<${trimmed}>`;
}

function unwrapReturnTypeFromPromise(retType        )         {
	const trimmed = retType.trim();
	const m = trimmed.match(/^Promise\s*<\s*([\s\S]+?)\s*>$/);
	return m ? m[1].trim() : trimmed;
}

// Toggle `async` on a function declaration, arrow function, or class method at/near `cursorLine` (0-based),
// automatically wrapping or unwrapping `Promise<T>` return types.
function toggleAsyncAwaitText(source        , cursorLine = 0)                                                        {
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const clampedLine = Math.max(0, Math.min(cursorLine, Math.max(0, lines.length - 1)));

	const candidateOrder           = [clampedLine];
	for (let d = 1; d <= 8; d++) {
		if (clampedLine - d >= 0) candidateOrder.push(clampedLine - d);
	}

	// 1. Standard function declaration
	const fnDeclRe = /^(\s*(?:export\s+(?:default\s+)?)?)(async\s+)?(function\s+[A-Za-z_$][\w$]*\s*(?:<[^>]+>)?\s*\([^)]*\))(\s*:\s*([^\{]+?))?(\s*\{.*)$/;
	// 2. Arrow function assignment: const foo = async (...) : Ret =>
	const arrowRe = /^(\s*(?:export\s+)?(?:const|let|var)\s+[A-Za-z_$][\w$]*\s*=\s*)(async\s+)?((?:<[^>]+>)?\s*\([^)]*\))(\s*:\s*([^=]+?))?(\s*=>.*)$/;
	// 3. Class method: public async fetch(id: string): Promise<User> {
	const methodRe = /^(\s*(?:(?:public|private|protected|static|override)\s+)*)(async\s+)?([A-Za-z_$][\w$]*\s*(?:<[^>]+>)?\s*\([^)]*\))(\s*:\s*([^\{]+?))?(\s*\{.*)$/;

	const controlKeywords = new Set(['if', 'for', 'while', 'switch', 'catch', 'with']);

	for (const lineIdx of candidateOrder) {
		const line = lines[lineIdx];

		const mFn = line.match(fnDeclRe);
		if (mFn) {
			const wasAsync = Boolean(mFn[2]);
			const nextAsync = wasAsync ? '' : 'async ';
			const rawRet = mFn[5]?.trim();
			const nextRet = rawRet
				? `: ${wasAsync ? unwrapReturnTypeFromPromise(rawRet) : wrapReturnTypeInPromise(rawRet)}`
				: '';
			lines[lineIdx] = `${mFn[1]}${nextAsync}${mFn[3]}${nextRet}${mFn[6]}`;
			return { text: lines.join('\n'), changed: true, isAsync: !wasAsync };
		}

		const mArrow = line.match(arrowRe);
		if (mArrow) {
			const wasAsync = Boolean(mArrow[2]);
			const nextAsync = wasAsync ? '' : 'async ';
			const rawRet = mArrow[5]?.trim();
			const nextRet = rawRet
				? `: ${wasAsync ? unwrapReturnTypeFromPromise(rawRet) : wrapReturnTypeInPromise(rawRet)}`
				: '';
			lines[lineIdx] = `${mArrow[1]}${nextAsync}${mArrow[3]}${nextRet}${mArrow[6]}`;
			return { text: lines.join('\n'), changed: true, isAsync: !wasAsync };
		}

		const mMethod = line.match(methodRe);
		if (mMethod) {
			const nameToken = mMethod[3].split(/[(<\s]/)[0];
			if (!controlKeywords.has(nameToken) && nameToken !== 'constructor') {
				const wasAsync = Boolean(mMethod[2]);
				const nextAsync = wasAsync ? '' : 'async ';
				const rawRet = mMethod[5]?.trim();
				const nextRet = rawRet
					? `: ${wasAsync ? unwrapReturnTypeFromPromise(rawRet) : wrapReturnTypeInPromise(rawRet)}`
					: '';
				lines[lineIdx] = `${mMethod[1]}${nextAsync}${mMethod[3]}${nextRet}${mMethod[6]}`;
				return { text: lines.join('\n'), changed: true, isAsync: !wasAsync };
			}
		}
	}

	return { text: normalized, changed: false };
}

                                                                                 

function buildTsConfigTemplate(preset                 = 'node-esm')         {
	const templates                                                  = {
		'node-esm': {
			compilerOptions: {
				target: 'ES2024',
				module: 'NodeNext',
				moduleResolution: 'NodeNext',
				lib: ['ES2024'],
				strict: true,
				esModuleInterop: true,
				skipLibCheck: true,
				forceConsistentCasingInFileNames: true,
				resolveJsonModule: true,
				isolatedModules: true,
				noUncheckedIndexedAccess: true,
				outDir: './dist',
				rootDir: './src',
			},
			include: ['src/**/*.ts'],
			exclude: ['node_modules', 'dist'],
		},
		'react-app': {
			compilerOptions: {
				target: 'ES2022',
				module: 'ESNext',
				moduleResolution: 'Bundler',
				lib: ['ES2022', 'DOM', 'DOM.Iterable'],
				jsx: 'react-jsx',
				strict: true,
				noEmit: true,
				isolatedModules: true,
				skipLibCheck: true,
				resolveJsonModule: true,
				allowImportingTsExtensions: true,
			},
			include: ['src'],
			exclude: ['node_modules', 'dist'],
		},
		library: {
			compilerOptions: {
				target: 'ES2022',
				module: 'NodeNext',
				moduleResolution: 'NodeNext',
				declaration: true,
				declarationMap: true,
				sourceMap: true,
				strict: true,
				verbatimModuleSyntax: true,
				isolatedModules: true,
				skipLibCheck: true,
				outDir: './dist',
				rootDir: './src',
			},
			include: ['src/**/*.ts'],
			exclude: ['node_modules', 'dist', '**/*.test.ts'],
		},
		'strict-ts5': {
			compilerOptions: {
				target: 'ESNext',
				module: 'NodeNext',
				moduleResolution: 'NodeNext',
				strict: true,
				erasableSyntaxOnly: true,
				verbatimModuleSyntax: true,
				noUncheckedIndexedAccess: true,
				exactOptionalPropertyTypes: true,
				noImplicitOverride: true,
				noEmit: true,
				skipLibCheck: true,
			},
			include: ['src/**/*.ts', 'test/**/*.ts'],
			exclude: ['node_modules', 'dist'],
		},
	};

	return JSON.stringify(templates[preset], null, 2) + '\n';
}

Object.defineProperty(exports, "organizeImportsText", { enumerable: true, get: () => organizeImportsText });
Object.defineProperty(exports, "convertToArrowFunctionText", { enumerable: true, get: () => convertToArrowFunctionText });
Object.defineProperty(exports, "toggleAsyncAwaitText", { enumerable: true, get: () => toggleAsyncAwaitText });
Object.defineProperty(exports, "buildTsConfigTemplate", { enumerable: true, get: () => buildTsConfigTemplate });

};

__awaModules["src/server/tsToolingDetector.ts"] = function(module, exports, require) {
// Read-only TypeScript & Node.js tooling detector (node, npm/pnpm/yarn/bun, tsc, typescript-language-server).
// Never modifies global tools or user configuration.

const { execFileSync } = __awaRequire("node:child_process");
const { existsSync, statSync } = __awaRequire("node:fs");
const { homedir } = __awaRequire("node:os");
const { delimiter, join, resolve } = __awaRequire("node:path");
                                                                         
                                                                            

                                 
	                   
	                    
	                       
	                                                                                     
 

                                          
	                          
	             
	                     
	                    
	                     
	                     
	                    
	                    
	                               
 

                                         
	                                                   
	                                 
	            
		                
		                     
		                      
		                    
		                       
		                             
		                                 
	  
	                          
	                       
 

function isFile(filePath        )          {
	try {
		return existsSync(filePath) && statSync(filePath).isFile();
	} catch {
		return false;
	}
}

function searchPath(executableNames          )                {
	const rawPath = process.env.PATH ?? '';
	for (const dir of rawPath.split(delimiter).filter(Boolean)) {
		for (const name of executableNames) {
			const candidate = join(dir, name);
			if (isFile(candidate)) {
				return candidate;
			}
		}
	}
	return null;
}

function safeVersionExec(executable        , args          , timeoutMs = 4000)                {
	try {
		const out = execFileSync(executable, args, {
			encoding: 'utf8',
			timeout: timeoutMs,
			stdio: ['ignore', 'pipe', 'pipe'],
		}).trim();
		const firstLine = out.split(/\r?\n/)[0]?.trim() ?? '';
		return firstLine || null;
	} catch {
		return null;
	}
}

function exeNames(base        )           {
	return process.platform === 'win32' ? [`${base}.cmd`, `${base}.exe`, base] : [base];
}

function detectBinary(
	baseName        ,
	versionArgs          ,
	options    
		                        
		                          
		                        
	 
)                 {
	if (options?.configuredPath && options.configuredPath.trim()) {
		const abs = resolve(options.configuredPath.trim());
		if (isFile(abs)) {
			return {
				available: true,
				path: abs,
				version: safeVersionExec(abs, versionArgs),
				source: 'config',
			};
		}
	}

	const names = exeNames(baseName);
	if (options?.workspaceRoots) {
		for (const root of options.workspaceRoots) {
			for (const name of names) {
				const localBin = join(resolve(root), 'node_modules', '.bin', name);
				if (isFile(localBin)) {
					return {
						available: true,
						path: localBin,
						version: safeVersionExec(localBin, versionArgs),
						source: 'workspace-node-modules',
					};
				}
			}
		}
	}

	const fromPath = searchPath(names);
	if (fromPath) {
		return {
			available: true,
			path: fromPath,
			version: safeVersionExec(fromPath, versionArgs),
			source: 'path',
		};
	}

	if (options?.checkAwaTools) {
		const home = homedir();
		for (const name of names) {
			const candidate = join(home, '.awacode', 'tools', baseName, name);
			if (isFile(candidate)) {
				return {
					available: true,
					path: candidate,
					version: safeVersionExec(candidate, versionArgs),
					source: 'awacode-tools',
				};
			}
		}
	}

	return {
		available: false,
		path: null,
		version: null,
		source: 'not-found',
	};
}

function detectTypeScriptTooling(
	settings                                       ,
	workspaceRoots           = []
)                          {
	let tsdkTscPath                    ;
	if (settings?.tsdk && settings.tsdk.trim()) {
		const candidate = resolve(settings.tsdk.trim(), '..', 'bin', 'tsc');
		if (isFile(candidate)) {
			tsdkTscPath = candidate;
		}
	}

	return {
		platform: process.platform,
		arch: process.arch,
		node: detectBinary('node', ['-v']),
		npm: detectBinary('npm', ['-v']),
		pnpm: detectBinary('pnpm', ['-v']),
		yarn: detectBinary('yarn', ['-v']),
		bun: detectBinary('bun', ['-v']),
		tsc: detectBinary('tsc', ['-v'], {
			configuredPath: tsdkTscPath,
			workspaceRoots,
		}),
		languageServer: detectBinary('typescript-language-server', ['--version'], {
			configuredPath: settings?.serverPath,
			workspaceRoots,
			checkAwaTools: true,
		}),
	};
}

function buildTypeScriptDoctorReport(
	tooling                         ,
	workspace                            
)                         {
	const recommendations           = [];

	if (!tooling.node.available) {
		recommendations.push('Install Node.js LTS (https://nodejs.org) so TypeScript tooling and scripts can run.');
	}
	if (!tooling.tsc.available) {
		recommendations.push('Install TypeScript locally (`npm i -D typescript`) or globally (`npm i -g typescript`) to enable `tsc --noEmit`.');
	}
	if (!tooling.languageServer.available) {
		recommendations.push('Install `typescript-language-server` (`npm i -g typescript-language-server typescript`) for full LSP IntelliSense.');
	}

	const pm = workspace?.packageManager.packageManager ?? 'npm';
	const pmTool = tooling[pm];
	if (pmTool && !pmTool.available) {
		recommendations.push(`Detected package manager '${pm}' is not on PATH; install '${pm}' or switch awacode.typescript.packageManager.`);
	}

	const health                                   = !tooling.node.available
		? 'missing-runtime'
		: (!tooling.languageServer.available || !tooling.tsc.available)
			? 'degraded'
			: 'healthy';

	const scriptCount = (workspace?.packages ?? []).reduce((sum, p) => sum + Object.keys(p.scripts).length, 0);

	const summaryLines           = [
		`AwA TypeScript Doctor — status: ${health.toUpperCase()} (${tooling.platform}/${tooling.arch})`,
		`  node: ${tooling.node.available ? `${tooling.node.version ?? 'ok'} (${tooling.node.path})` : 'not found'}`,
		`  npm: ${tooling.npm.available ? `${tooling.npm.version ?? 'ok'} (${tooling.npm.path})` : 'not found'}`,
		`  pnpm: ${tooling.pnpm.available ? `${tooling.pnpm.version ?? 'ok'} (${tooling.pnpm.path})` : 'not found'}`,
		`  yarn: ${tooling.yarn.available ? `${tooling.yarn.version ?? 'ok'} (${tooling.yarn.path})` : 'not found'}`,
		`  bun: ${tooling.bun.available ? `${tooling.bun.version ?? 'ok'} (${tooling.bun.path})` : 'not found'}`,
		`  tsc: ${tooling.tsc.available ? `${tooling.tsc.version ?? 'ok'} (${tooling.tsc.path})` : 'not found'}`,
		`  typescript-language-server: ${tooling.languageServer.available ? `${tooling.languageServer.version ?? 'ok'} (${tooling.languageServer.path})` : 'not found'}`,
		`  workspace: ${(workspace?.packages.length ?? 0)} package(s), ${(workspace?.tsconfigs.length ?? 0)} tsconfig(s), ${scriptCount} script(s), pm=${pm} (${workspace?.packageManager.source ?? 'default'})`,
	];

	if (recommendations.length > 0) {
		summaryLines.push('Recommendations:');
		for (const rec of recommendations) {
			summaryLines.push(`  - ${rec}`);
		}
	}

	return {
		health,
		tooling,
		workspace: {
			roots: workspace?.roots ?? [],
			packageCount: workspace?.packages.length ?? 0,
			tsconfigCount: workspace?.tsconfigs.length ?? 0,
			scriptCount,
			packageManager: pm,
			packageManagerSource: workspace?.packageManager.source ?? 'default',
			typescriptVersion: workspace?.typescriptVersion ?? tooling.tsc.version,
		},
		recommendations,
		summaryLines,
	};
}

Object.defineProperty(exports, "detectTypeScriptTooling", { enumerable: true, get: () => detectTypeScriptTooling });
Object.defineProperty(exports, "buildTypeScriptDoctorReport", { enumerable: true, get: () => buildTypeScriptDoctorReport });

};

__awaModules["src/testing/tsTestDiscovery.ts"] = function(module, exports, require) {
// Vitest / Jest / Node test runner detector and pure-JS test discovery parser
// supporting nested describe/suite + it/test (with .only/.skip/.todo/.each/.concurrent) and exact line numbers.

const { existsSync, readdirSync, readFileSync, statSync } = __awaRequire("node:fs");
const { join, relative, resolve } = __awaRequire("node:path");
                                                               
                                                                            

                                                            

                                   
	           
	             
	                 
	                    
	                    
	                                                                    
	                 
	                     
	                                    
 

                                       
	                 
	                     
	                           
	                                                             
	                          
 

                                        
	                           
	                              
	                   
 

const TEST_FILE_RE = /\.(?:test|spec)\.(?:[cm]?[jt]s|[jt]sx)$/i;
const SKIP_DIRS = new Set([
	'node_modules',
	'.git',
	'dist',
	'build',
	'out',
	'.next',
	'coverage',
	'artifacts',
]);

function detectTestRunner(
	workspace                            ,
	setting                    = 'auto'
)                     {
	if (setting !== 'auto') {
		return setting;
	}

	const roots = workspace?.roots ?? [];
	for (const root of roots) {
		for (const cfg of ['vitest.config.ts', 'vitest.config.mts', 'vitest.config.js', 'vitest.config.mjs']) {
			if (existsSync(join(root, cfg))) return 'vitest';
		}
		for (const cfg of ['jest.config.ts', 'jest.config.js', 'jest.config.cjs', 'jest.config.mjs', 'jest.config.json']) {
			if (existsSync(join(root, cfg))) return 'jest';
		}
	}

	for (const pkg of workspace?.packages ?? []) {
		if (pkg.devDependencies.vitest || pkg.dependencies.vitest || /\bvitest\b/.test(pkg.scripts.test ?? '')) {
			return 'vitest';
		}
		if (pkg.devDependencies.jest || pkg.dependencies.jest || /\bjest\b/.test(pkg.scripts.test ?? '')) {
			return 'jest';
		}
	}

	return 'node';
}

function discoverTestsInTsSource(
	source        ,
	filePath        ,
	workspaceRoot         ,
	runner                     = 'vitest'
)                       {
	const absPath = resolve(filePath);
	const relPath = workspaceRoot ? relative(resolve(workspaceRoot), absPath).replace(/\\/g, '/') : absPath;
	const lines = source.replace(/\r\n/g, '\n').split('\n');

	const suites                                                       = [];
	const tests                     = [];

	// Track active describe/suite stack by brace depth
	const suiteStack                                              = [];
	let braceDepth = 0;

	const describeRe = /^\s*(?:describe|suite)(?:\.(only|skip|concurrent|todo|each))?\s*(?:\([^)]*\))?\s*\(\s*(['"`])((?:\\.|(?!\2).)*)\2/;
	const testRe = /^\s*(it|test)(?:\.(only|skip|concurrent|todo|each))?\s*(?:\([^)]*\))?\s*\(\s*(['"`])((?:\\.|(?!\3).)*)\3/;

	for (let i = 0; i < lines.length; i++) {
		const rawLine = lines[i];
		const stripped = rawLine.replace(/\/\/.*$/, '');
		const lineNum = i + 1;

		// Pop suites whose closing brace returned depth to or below enterDepth
		const leadingCloses = (stripped.match(/^\s*\}+/)?.[0].match(/\}/g) ?? []).length;
		const effectiveDepthBefore = Math.max(0, braceDepth - leadingCloses);
		while (suiteStack.length > 0 && suiteStack[suiteStack.length - 1].enterDepth >= effectiveDepthBefore && leadingCloses > 0) {
			suiteStack.pop();
		}

		const mDesc = stripped.match(describeRe);
		if (mDesc) {
			const suiteName = mDesc[3];
			suites.push({ name: suiteName, line: lineNum, depth: suiteStack.length });
			suiteStack.push({ name: suiteName, enterDepth: braceDepth });
		} else {
			const mTest = stripped.match(testRe);
			if (mTest) {
				const kind = mTest[1] === 'it' ? 'it' : 'test';
				const modRaw = mTest[2];
				const modifier                               = (
					modRaw === 'only' || modRaw === 'skip' || modRaw === 'todo' || modRaw === 'each' || modRaw === 'concurrent'
				) ? modRaw : 'none';
				const testName = mTest[4];
				const suitePath = suiteStack.map(s => s.name);
				const fullName = suitePath.length > 0 ? `${suitePath.join(' > ')} > ${testName}` : testName;
				tests.push({
					id: `${relPath}::${lineNum}::${fullName}`,
					name: testName,
					fullName,
					suitePath,
					kind,
					modifier,
					filePath: absPath,
					relativePath: relPath,
					line: lineNum,
				});
			}
		}

		// Update brace depth outside simple string literals
		const noStrings = stripped
			.replace(/'(?:\\.|[^'\\])*'/g, "''")
			.replace(/"(?:\\.|[^"\\])*"/g, '""')
			.replace(/`(?:\\.|[^`\\])*`/g, '``');
		for (const ch of noStrings) {
			if (ch === '{') braceDepth++;
			else if (ch === '}') {
				braceDepth = Math.max(0, braceDepth - 1);
				while (suiteStack.length > 0 && suiteStack[suiteStack.length - 1].enterDepth >= braceDepth) {
					suiteStack.pop();
				}
			}
		}
	}

	return {
		filePath: absPath,
		relativePath: relPath,
		runner,
		suites,
		tests,
	};
}

function collectTestFiles(dir        , depth        , maxDepth        , out          )       {
	if (depth > maxDepth) return;
	let names          ;
	try {
		names = readdirSync(dir).sort();
	} catch {
		return;
	}
	for (const name of names) {
		if (SKIP_DIRS.has(name) || name.startsWith('.')) continue;
		const full = join(dir, name);
		try {
			const st = statSync(full);
			if (st.isDirectory()) {
				collectTestFiles(full, depth + 1, maxDepth, out);
			} else if (st.isFile() && TEST_FILE_RE.test(name)) {
				out.push(full);
			}
		} catch {
			// Skip unreadable path.
		}
	}
}

function discoverTestsInTsWorkspace(
	roots          ,
	runner                     = 'vitest',
	maxDepth = 5
)                        {
	const files                         = [];
	let totalTests = 0;

	for (const root of roots) {
		const absRoot = resolve(root);
		if (!existsSync(absRoot)) continue;
		const foundFiles           = [];
		collectTestFiles(absRoot, 0, maxDepth, foundFiles);
		for (const f of foundFiles) {
			try {
				const content = readFileSync(f, 'utf8');
				const parsed = discoverTestsInTsSource(content, f, absRoot, runner);
				if (parsed.tests.length > 0 || parsed.suites.length > 0) {
					files.push(parsed);
					totalTests += parsed.tests.length;
				}
			} catch {
				// Skip unreadable file.
			}
		}
	}

	return { runner, files, totalTests };
}

function findTestAtLine(testFile                      , oneBasedLine        )                          {
	let best                          = null;
	for (const t of testFile.tests) {
		if (t.line <= oneBasedLine) {
			best = t;
		} else {
			break;
		}
	}
	return best ?? testFile.tests[0] ?? null;
}

function buildTestRunCommand(
	runner                    ,
	options                                                                   
)                                         {
	const root = options?.workspaceRoot ? resolve(options.workspaceRoot) : null;
	const localBin = (name        )                => {
		if (!root) return null;
		const bin = join(root, 'node_modules', '.bin', process.platform === 'win32' ? `${name}.cmd` : name);
		return existsSync(bin) ? bin : null;
	};

	if (runner === 'vitest') {
		const bin = localBin('vitest');
		const baseArgs = ['run'];
		if (options?.filePath) baseArgs.push(options.filePath);
		if (options?.testName) baseArgs.push('-t', options.testName);
		return bin
			? { executable: bin, args: baseArgs }
			: { executable: 'npx', args: ['vitest', ...baseArgs] };
	}

	if (runner === 'jest') {
		const bin = localBin('jest');
		const baseArgs           = [];
		if (options?.filePath) baseArgs.push(options.filePath);
		if (options?.testName) baseArgs.push('-t', options.testName);
		return bin
			? { executable: bin, args: baseArgs }
			: { executable: 'npx', args: ['jest', ...baseArgs] };
	}

	const nodeArgs = ['--test'];
	if (options?.testName) {
		nodeArgs.push(`--test-name-pattern=${options.testName}`);
	}
	if (options?.filePath) {
		nodeArgs.push(options.filePath);
	}
	return { executable: process.execPath || 'node', args: nodeArgs };
}

Object.defineProperty(exports, "detectTestRunner", { enumerable: true, get: () => detectTestRunner });
Object.defineProperty(exports, "discoverTestsInTsSource", { enumerable: true, get: () => discoverTestsInTsSource });
Object.defineProperty(exports, "discoverTestsInTsWorkspace", { enumerable: true, get: () => discoverTestsInTsWorkspace });
Object.defineProperty(exports, "findTestAtLine", { enumerable: true, get: () => findTestAtLine });
Object.defineProperty(exports, "buildTestRunCommand", { enumerable: true, get: () => buildTestRunCommand });

};

__awaModules["src/views/npmScriptsTreeProvider.ts"] = function(module, exports, require) {
// Explorer TreeView (`awacode.typescript.npmScripts`, "NPM 脚本") displaying detected workspace
// packages and runnable NPM scripts with ThemeIcons and click-to-run commands.

                                                         
                                                                                                                    
             
	                       
	                  
	                 
	                    
                                          

                                 
	                
	           
	                       
	                                       
 

                                
	               
	           
	                       
	                   
	                      
	                                       
 

                               
	              
	           
	                
 

                                                                        

class NpmScriptsTreeProvider                                          {
	                 runtime             ;
	                 workspaceModel                  ;
	                 emitter                                                     ;
	                onDidChangeTreeData                                              ;

	constructor(runtime             , workspaceModel                  ) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.emitter = runtime.createEventEmitter                                       ();
		this.onDidChangeTreeData = this.emitter.event;
	}

	       refresh()                      {
		const settings = this.runtime.getSettings();
		const snap = this.workspaceModel.scan(this.runtime.getWorkspaceRoots(), {
			packageManagerSetting: settings.packageManager,
			tsdk: settings.tsdk,
		});
		this.emitter.fire(undefined);
		return snap;
	}

	       getTreeItem(element             )           {
		const collapsible = this.runtime.vscode.TreeItemCollapsibleState ?? { None: 0, Collapsed: 1, Expanded: 2 };

		if (element.kind === 'empty') {
			const item = this.runtime.createTreeItem(element.message, collapsible.None);
			item.id = element.id;
			item.contextValue = 'awaNpmEmpty';
			item.iconPath = this.runtime.createThemeIcon('info');
			return item;
		}

		if (element.kind === 'package') {
			const scriptCount = Object.keys(element.pkg.scripts).length;
			const state = scriptCount > 0 ? collapsible.Expanded : collapsible.None;
			const label = element.pkg.relativeDir === '.'
				? element.pkg.name
				: `${element.pkg.name} (${element.pkg.relativeDir})`;
			const item = this.runtime.createTreeItem(label, state);
			item.id = element.id;
			item.description = `v${element.pkg.version} · ${element.packageManager} · ${scriptCount} scripts`;
			item.tooltip = `${element.pkg.filePath}\nPackage Manager: ${element.packageManager}\nScripts: ${scriptCount}\nDependencies: ${element.pkg.allDependencies.length}`;
			item.contextValue = 'awaNpmPackage';
			item.iconPath = this.runtime.createThemeIcon('package');
			return item;
		}

		const item = this.runtime.createTreeItem(element.scriptName, collapsible.None);
		item.id = element.id;
		item.description = element.scriptCommand;
		item.tooltip = `Run: ${element.packageManager} run ${element.scriptName}\nCommand: ${element.scriptCommand}\nDir: ${element.pkg.dirPath}`;
		item.contextValue = 'awaNpmScript';
		item.iconPath = this.runtime.createThemeIcon(pickScriptIcon(element.scriptName));
		item.command = {
			command: 'awacode.typescript.runNpmScript',
			title: `Run ${element.scriptName}`,
			arguments: [element],
		};
		return item;
	}

	       getChildren(element              )                {
		const snap = this.workspaceModel.getSnapshot() ?? this.refresh();
		const pm = snap.packageManager.packageManager;

		if (!element) {
			if (snap.packages.length === 0) {
				return [
					{
						kind: 'empty',
						id: 'awa-npm-empty',
						message: '未检测到 package.json (No package.json found)',
					},
				];
			}
			return snap.packages.map(pkg => ({
				kind: 'package',
				id: `pkg:${pkg.filePath}`,
				pkg,
				packageManager: pm,
			}));
		}

		if (element.kind === 'package') {
			const entries = Object.entries(element.pkg.scripts).sort(([a], [b]) => a.localeCompare(b));
			if (entries.length === 0) {
				return [
					{
						kind: 'empty',
						id: `empty:${element.pkg.filePath}`,
						message: '无脚本 (No scripts defined)',
					},
				];
			}
			return entries.map(([scriptName, scriptCommand]) => ({
				kind: 'script',
				id: `script:${element.pkg.filePath}:${scriptName}`,
				pkg: element.pkg,
				scriptName,
				scriptCommand,
				packageManager: element.packageManager,
			}));
		}

		return [];
	}
}

function pickScriptIcon(scriptName        )         {
	const lower = scriptName.toLowerCase();
	if (lower.includes('test') || lower.includes('spec')) return 'beaker';
	if (lower.includes('build') || lower.includes('compile') || lower.includes('pack')) return 'tools';
	if (lower.includes('lint') || lower.includes('check') || lower.includes('type')) return 'checklist';
	if (lower.includes('dev') || lower.includes('start') || lower.includes('serve') || lower.includes('watch')) return 'debug-start';
	if (lower.includes('clean')) return 'trash';
	return 'play';
}

function registerNpmScriptsView(
	runtime             ,
	workspaceModel                  
)                                                                                                                   {
	const provider = new NpmScriptsTreeProvider(runtime, workspaceModel);
	const reg = runtime.safeRegisterTreeView('awacode.typescript.npmScripts', provider, true);
	return { provider, ...reg };
}

Object.defineProperty(exports, "NpmScriptsTreeProvider", { enumerable: true, get: () => NpmScriptsTreeProvider });
Object.defineProperty(exports, "registerNpmScriptsView", { enumerable: true, get: () => registerNpmScriptsView });

};

__awaModules["src/views/statusBarManager.ts"] = function(module, exports, require) {
// Live Status Bar Manager for AwA TypeScript & JavaScript:
// - Runtime/PM badge: "TS <version> (<pm>)" -> awacode.typescript.selectPackageManager
// - Doctor badge: "TS Doctor ✓" / "TS Doctor ⚠" -> awacode.typescript.doctor

                                                         
                                                            
                                                                             
                                                                            

                                      
	                      
	                    
	                   
	                                 
	                       
	                                                           
 

class TypeScriptStatusBarManager {
	                 runtime             ;
	                 runtimeItem                           ;
	                 doctorItem                           ;

	        typescriptVersion                = null;
	        packageManager = 'npm';
	        runtimeText = 'TS · npm';
	        doctorText = 'TS Doctor';
	        doctorHealth                                               = 'unknown';

	constructor(runtime             ) {
		this.runtime = runtime;
		const left = runtime.vscode.StatusBarAlignment?.Left ?? 1;

		this.runtimeItem = runtime.safeCreateStatusBarItem(left, 98);
		if (this.runtimeItem) {
			this.runtimeItem.command = 'awacode.typescript.selectPackageManager';
			this.runtimeItem.tooltip = 'TypeScript 版本与包管理器 — 点击切换 (Select Package Manager)';
		}

		this.doctorItem = runtime.safeCreateStatusBarItem(left, 97);
		if (this.doctorItem) {
			this.doctorItem.command = 'awacode.typescript.doctor';
			this.doctorItem.tooltip = '运行 TypeScript & Node 环境诊断 (Run TypeScript Doctor)';
		}

		this.renderAll();
	}

	       updateFromWorkspace(snapshot                            )       {
		this.typescriptVersion = snapshot?.typescriptVersion ?? null;
		this.packageManager = snapshot?.packageManager.packageManager ?? 'npm';
		this.runtimeText = this.typescriptVersion
			? `TS ${this.typescriptVersion} (${this.packageManager})`
			: `TS (${this.packageManager})`;
		this.renderAll();
	}

	       updateFromDoctor(report                        )       {
		this.doctorHealth = report.health;
		if (report.workspace.typescriptVersion && !this.typescriptVersion) {
			this.typescriptVersion = report.workspace.typescriptVersion;
			this.runtimeText = `TS ${this.typescriptVersion} (${this.packageManager})`;
		}
		if (report.health === 'healthy') {
			this.doctorText = 'TS Doctor ✓';
		} else if (report.health === 'degraded') {
			this.doctorText = `TS Doctor ⚠ ${report.recommendations.length}`;
		} else {
			this.doctorText = 'TS Doctor ⊗';
		}
		this.renderAll();
	}

	        renderAll()       {
		try {
			if (this.runtimeItem) {
				this.runtimeItem.text = this.runtimeText;
				this.runtimeItem.show();
			}
			if (this.doctorItem) {
				this.doctorItem.text = this.doctorText;
				if (this.doctorHealth === 'missing-runtime') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.errorBackground');
				} else if (this.doctorHealth === 'degraded') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.warningBackground');
				} else {
					this.doctorItem.backgroundColor = undefined;
				}
				this.doctorItem.show();
			}
		} catch {
			// Ignore optional status bar transport failures.
		}
	}

	       getSnapshot()                      {
		const attachedCount = [this.runtimeItem, this.doctorItem].filter(Boolean).length;
		return {
			attachedCount,
			runtimeText: this.runtimeText,
			doctorText: this.doctorText,
			typescriptVersion: this.typescriptVersion,
			packageManager: this.packageManager,
			doctorHealth: this.doctorHealth,
		};
	}

	       dispose()       {
		for (const item of [this.runtimeItem, this.doctorItem]) {
			try {
				item?.dispose();
			} catch {
				// Ignore.
			}
		}
	}
}

Object.defineProperty(exports, "TypeScriptStatusBarManager", { enumerable: true, get: () => TypeScriptStatusBarManager });

};

__awaModules["src/workspace/packageWorkspace.ts"] = function(module, exports, require) {
// Workspace parser for package.json, tsconfig.json / jsconfig.json, lockfile package manager detection,
// and TypeScript version discovery (zero external runtime dependencies).

const { existsSync, readdirSync, readFileSync, statSync } = __awaRequire("node:fs");
const { basename, dirname, join, relative, resolve } = __awaRequire("node:path");
                                                                   

                                                                     

                                        
	             
	                
	                                                                                          
 

                                    
	                 
	                
	                    
	             
	                
	                 
	                                                  
	                                   
	                                
	                                     
	                                        
	                                         
	                                             
	                                         
	                     
	                                
	                            
	                            
 

                                 
	                 
	                
	                                  
	                  
		                
		                
		                          
		                 
		             
		                
		                 
		                 
		                                 
		               
		                       
	  
	                  
	                  
	                     
 

                                    
	                                       
	                                                                    
	                            
 

                                      
	                
	                              
	                            
	                                  
	                                 
	                                                                          
 

const SKIP_DIRS = new Set([
	'node_modules',
	'.git',
	'.hg',
	'.svn',
	'dist',
	'build',
	'out',
	'.next',
	'.nuxt',
	'.turbo',
	'.cache',
	'coverage',
	'__pycache__',
	'.venv',
	'artifacts',
]);

// Strip single-line comments, block comments, and trailing commas for JSONC (tsconfig.json / jsconfig.json).
function stripJsonCommentsAndTrailingCommas(raw        )         {
	let out = '';
	let i = 0;
	const len = raw.length;
	let inString = false;
	while (i < len) {
		const ch = raw[i];
		if (inString) {
			out += ch;
			if (ch === '\\' && i + 1 < len) {
				out += raw[i + 1];
				i += 2;
				continue;
			}
			if (ch === '"') {
				inString = false;
			}
			i++;
			continue;
		}
		if (ch === '"') {
			inString = true;
			out += ch;
			i++;
			continue;
		}
		if (ch === '/' && raw[i + 1] === '/') {
			i += 2;
			while (i < len && raw[i] !== '\n') i++;
			continue;
		}
		if (ch === '/' && raw[i + 1] === '*') {
			i += 2;
			while (i < len && !(raw[i] === '*' && raw[i + 1] === '/')) i++;
			i = Math.min(len, i + 2);
			continue;
		}
		out += ch;
		i++;
	}

	// Remove trailing commas before } or ] outside strings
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
			let look = k + 1;
			while (look < out.length && /\s/.test(out[look])) look++;
			if (out[look] === '}' || out[look] === ']') {
				continue;
			}
		}
		cleaned += c;
	}
	return cleaned;
}

function toStringRecord(obj         )                         {
	if (!obj || typeof obj !== 'object' || Array.isArray(obj)) {
		return {};
	}
	const result                         = {};
	for (const [k, v] of Object.entries(obj                           )) {
		if (typeof v === 'string') {
			result[k] = v;
		}
	}
	return result;
}

function parsePackageJsonContent(raw        , filePath        , workspaceRoot         )                    {
	const parsed = JSON.parse(raw)                           ;
	const absPath = resolve(filePath);
	const dirPath = dirname(absPath);
	const relDir = workspaceRoot ? (relative(resolve(workspaceRoot), dirPath).replace(/\\/g, '/') || '.') : basename(dirPath);

	const dependencies = toStringRecord(parsed.dependencies);
	const devDependencies = toStringRecord(parsed.devDependencies);
	const peerDependencies = toStringRecord(parsed.peerDependencies);
	const optionalDependencies = toStringRecord(parsed.optionalDependencies);

	const allDependencies                          = [];
	const pushSection = (rec                        , section                                  ) => {
		for (const name of Object.keys(rec).sort()) {
			allDependencies.push({ name, version: rec[name], section });
		}
	};
	pushSection(dependencies, 'dependencies');
	pushSection(devDependencies, 'devDependencies');
	pushSection(peerDependencies, 'peerDependencies');
	pushSection(optionalDependencies, 'optionalDependencies');

	let workspaces           = [];
	if (Array.isArray(parsed.workspaces)) {
		workspaces = parsed.workspaces.filter((w)              => typeof w === 'string');
	} else if (parsed.workspaces && typeof parsed.workspaces === 'object') {
		const pkgs = (parsed.workspaces                          ).packages;
		if (Array.isArray(pkgs)) {
			workspaces = pkgs.filter((w)              => typeof w === 'string');
		}
	}

	const tsconfigCandidate = join(dirPath, 'tsconfig.json');
	const jsconfigCandidate = join(dirPath, 'jsconfig.json');

	return {
		filePath: absPath,
		dirPath,
		relativeDir: relDir,
		name: typeof parsed.name === 'string' && parsed.name.trim() ? parsed.name.trim() : basename(dirPath),
		version: typeof parsed.version === 'string' ? parsed.version : '0.0.0',
		private: Boolean(parsed.private),
		moduleType: parsed.type === 'module' ? 'module' : (parsed.type === 'commonjs' ? 'commonjs' : 'unspecified'),
		packageManagerField: typeof parsed.packageManager === 'string' ? parsed.packageManager : null,
		scripts: toStringRecord(parsed.scripts),
		dependencies,
		devDependencies,
		peerDependencies,
		optionalDependencies,
		allDependencies,
		workspaces,
		engines: toStringRecord(parsed.engines),
		tsconfigPath: existsSync(tsconfigCandidate) ? tsconfigCandidate : null,
		jsconfigPath: existsSync(jsconfigCandidate) ? jsconfigCandidate : null,
	};
}

function parseTsConfigContent(raw        , filePath        )                 {
	const cleaned = stripJsonCommentsAndTrailingCommas(raw);
	const parsed = JSON.parse(cleaned)                           ;
	const absPath = resolve(filePath);
	const compilerOptions = (parsed.compilerOptions && typeof parsed.compilerOptions === 'object' && !Array.isArray(parsed.compilerOptions))
		? (parsed.compilerOptions                                     )
		: {};

	let ext                           = null;
	if (typeof parsed.extends === 'string') {
		ext = parsed.extends;
	} else if (Array.isArray(parsed.extends)) {
		ext = parsed.extends.filter((x)              => typeof x === 'string');
	}

	const include = Array.isArray(parsed.include)
		? parsed.include.filter((x)              => typeof x === 'string')
		: [];
	const exclude = Array.isArray(parsed.exclude)
		? parsed.exclude.filter((x)              => typeof x === 'string')
		: [];
	const references = Array.isArray(parsed.references)
		? parsed.references
			.map(r => (r && typeof r === 'object' && typeof (r                      ).path === 'string' ? (r                    ).path : null))
			.filter((x)              => x !== null)
		: [];

	return {
		filePath: absPath,
		dirPath: dirname(absPath),
		extends: ext,
		compilerOptions,
		include,
		exclude,
		references,
	};
}

function detectPackageManagerForRoot(
	rootDir        ,
	configured                        = 'auto',
	rootPackage                           
)                    {
	if (configured !== 'auto') {
		return {
			packageManager: configured,
			source: 'setting',
			lockfilePath: null,
		};
	}

	const resolvedRoot = resolve(rootDir);
	const lockfileChecks                                                      = [
		{ file: 'pnpm-lock.yaml', pm: 'pnpm' },
		{ file: 'yarn.lock', pm: 'yarn' },
		{ file: 'bun.lockb', pm: 'bun' },
		{ file: 'bun.lock', pm: 'bun' },
		{ file: 'package-lock.json', pm: 'npm' },
		{ file: 'npm-shrinkwrap.json', pm: 'npm' },
	];

	for (const check of lockfileChecks) {
		const candidate = join(resolvedRoot, check.file);
		if (existsSync(candidate)) {
			return {
				packageManager: check.pm,
				source: 'lockfile',
				lockfilePath: candidate,
			};
		}
	}

	if (rootPackage?.packageManagerField) {
		const lower = rootPackage.packageManagerField.toLowerCase();
		if (lower.startsWith('pnpm')) return { packageManager: 'pnpm', source: 'packageManager-field', lockfilePath: null };
		if (lower.startsWith('yarn')) return { packageManager: 'yarn', source: 'packageManager-field', lockfilePath: null };
		if (lower.startsWith('bun')) return { packageManager: 'bun', source: 'packageManager-field', lockfilePath: null };
		if (lower.startsWith('npm')) return { packageManager: 'npm', source: 'packageManager-field', lockfilePath: null };
	}

	return {
		packageManager: 'npm',
		source: 'default',
		lockfilePath: null,
	};
}

function buildScriptCommandArgs(pm                        , scriptName        , extraArgs           = [])                                         {
	if (pm === 'yarn') {
		return { executable: 'yarn', args: ['run', scriptName, ...extraArgs] };
	}
	if (pm === 'pnpm') {
		return { executable: 'pnpm', args: ['run', scriptName, ...extraArgs] };
	}
	if (pm === 'bun') {
		return { executable: 'bun', args: ['run', scriptName, ...extraArgs] };
	}
	const tail = extraArgs.length > 0 ? ['--', ...extraArgs] : [];
	return { executable: 'npm', args: ['run', scriptName, ...tail] };
}

function walkForManifests(
	root        ,
	dir        ,
	depth        ,
	maxDepth        ,
	pkgFiles          ,
	tsConfigFiles          
)       {
	if (depth > maxDepth) return;
	let entries          ;
	try {
		entries = readdirSync(dir).sort();
	} catch {
		return;
	}

	for (const name of entries) {
		if (name === 'package.json') {
			pkgFiles.push(join(dir, name));
			continue;
		}
		if (name === 'tsconfig.json') {
			tsConfigFiles.push(join(dir, name));
			continue;
		}
		if (SKIP_DIRS.has(name) || name.startsWith('.')) {
			continue;
		}
		const full = join(dir, name);
		try {
			if (statSync(full).isDirectory()) {
				walkForManifests(root, full, depth + 1, maxDepth, pkgFiles, tsConfigFiles);
			}
		} catch {
			// Skip unreadable entries.
		}
	}
}

function detectWorkspaceTypeScriptVersion(
	roots          ,
	packages                     ,
	tsdkSetting         
)                                                                              {
	if (tsdkSetting && tsdkSetting.trim()) {
		const tsdkPkg = resolve(tsdkSetting.trim(), '..', 'package.json');
		if (existsSync(tsdkPkg)) {
			try {
				const parsed = JSON.parse(readFileSync(tsdkPkg, 'utf8'))                        ;
				if (parsed.version) {
					return { version: parsed.version, source: 'tsdk' };
				}
			} catch {
				// Ignore malformed file.
			}
		}
	}

	for (const root of roots) {
		const localTsPkg = join(resolve(root), 'node_modules', 'typescript', 'package.json');
		if (existsSync(localTsPkg)) {
			try {
				const parsed = JSON.parse(readFileSync(localTsPkg, 'utf8'))                        ;
				if (parsed.version) {
					return { version: parsed.version, source: 'local-node-modules' };
				}
			} catch {
				// Ignore.
			}
		}
	}

	for (const pkg of packages) {
		const spec = pkg.devDependencies.typescript ?? pkg.dependencies.typescript;
		if (spec) {
			return { version: spec.replace(/^[^\d]*/, '') || spec, source: 'package-json' };
		}
	}

	return { version: null, source: 'none' };
}

class TsWorkspaceModel {
	        snapshot                             = null;

	       getSnapshot()                             {
		return this.snapshot;
	}

	       scan(
		roots          ,
		options                                                                                      
	)                      {
		const normalizedRoots = roots.map(r => resolve(r)).filter(r => existsSync(r));
		const maxDepth = options?.maxDepth ?? 3;
		const packages                      = [];
		const tsconfigs                   = [];

		for (const root of normalizedRoots) {
			const pkgFiles           = [];
			const tsFiles           = [];
			walkForManifests(root, root, 0, maxDepth, pkgFiles, tsFiles);

			for (const pkgPath of pkgFiles) {
				try {
					packages.push(parsePackageJsonContent(readFileSync(pkgPath, 'utf8'), pkgPath, root));
				} catch {
					// Skip invalid package.json cleanly.
				}
			}

			for (const tsPath of tsFiles) {
				try {
					tsconfigs.push(parseTsConfigContent(readFileSync(tsPath, 'utf8'), tsPath));
				} catch {
					// Skip malformed tsconfig.json cleanly.
				}
			}
		}

		// Ensure root package comes first, then lexicographical by relativeDir
		packages.sort((a, b) => {
			if (a.relativeDir === '.' && b.relativeDir !== '.') return -1;
			if (b.relativeDir === '.' && a.relativeDir !== '.') return 1;
			return a.relativeDir.localeCompare(b.relativeDir);
		});

		const primaryRoot = normalizedRoots[0];
		const rootPkg = packages.find(p => p.relativeDir === '.') ?? packages[0] ?? null;
		const packageManager = primaryRoot
			? detectPackageManagerForRoot(primaryRoot, options?.packageManagerSetting ?? 'auto', rootPkg)
			: {
				packageManager: (options?.packageManagerSetting && options.packageManagerSetting !== 'auto'
					? options.packageManagerSetting
					: 'npm')                          ,
				source: (options?.packageManagerSetting && options.packageManagerSetting !== 'auto' ? 'setting' : 'default')                               ,
				lockfilePath: null,
			};

		const tsVer = detectWorkspaceTypeScriptVersion(normalizedRoots, packages, options?.tsdk);

		this.snapshot = {
			roots: normalizedRoots,
			packages,
			tsconfigs,
			packageManager,
			typescriptVersion: tsVer.version,
			typescriptSource: tsVer.source,
		};
		return this.snapshot;
	}
}

Object.defineProperty(exports, "stripJsonCommentsAndTrailingCommas", { enumerable: true, get: () => stripJsonCommentsAndTrailingCommas });
Object.defineProperty(exports, "parsePackageJsonContent", { enumerable: true, get: () => parsePackageJsonContent });
Object.defineProperty(exports, "parseTsConfigContent", { enumerable: true, get: () => parseTsConfigContent });
Object.defineProperty(exports, "detectPackageManagerForRoot", { enumerable: true, get: () => detectPackageManagerForRoot });
Object.defineProperty(exports, "buildScriptCommandArgs", { enumerable: true, get: () => buildScriptCommandArgs });
Object.defineProperty(exports, "detectWorkspaceTypeScriptVersion", { enumerable: true, get: () => detectWorkspaceTypeScriptVersion });
Object.defineProperty(exports, "TsWorkspaceModel", { enumerable: true, get: () => TsWorkspaceModel });

};

const __awaEntry = __awaRequire("src/extension.ts");
module.exports = __awaEntry;
