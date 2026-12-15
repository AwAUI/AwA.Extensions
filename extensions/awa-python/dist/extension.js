'use strict';
// Built deterministically by AwA.Extensions tools/build-extensions.mjs
// Extension: awacode.python@0.1.0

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

__awaModules["src/commands/pythonCommands.ts"] = function(module, exports, require) {
// Command registrations for all 15 awacode.python.* commands.

const { execFileSync } = __awaRequire("node:child_process");
const { existsSync, writeFileSync } = __awaRequire("node:fs");
const { basename, join, resolve } = __awaRequire("node:path");
                                                                         
const { STATE_ACTIVE_INTERPRETER } = __awaRequire("src/env/pythonEnvironmentDetector.ts");
                                                         
                                                            
const { addTypeAnnotationsStubText, buildPyprojectTomlTemplate, organizePythonImportsText } = __awaRequire("src/refactor/pythonRefactorEngine.ts");
const { buildPythonDoctorReport, detectPythonTooling } = __awaRequire("src/server/pythonToolingDetector.ts");
const { discoverPythonTestsInSource, findPythonTestAtLine } = __awaRequire("src/testing/pythonTestDiscovery.ts");
                                                                                                            
                                                                                                                              
                                                                           

function registerPythonCommands(
	runtime             ,
	workspaceModel                      ,
	environmentsProvider                                ,
	testManager                   ,
	testExplorerProvider                            ,
	statusBar                        ,
	debugManager                    
)       {
	const register = (id        , cb                                 ) => {
		runtime.context.subscriptions.push(runtime.vscode.commands.registerCommand(id, cb));
	};

	const refreshAll = () => {
		const snap = environmentsProvider.refresh();
		statusBar.updateFromWorkspace(snap);
		return snap;
	};

	// 1. doctor
	register('awacode.python.doctor', async ()                              => {
		const settings = runtime.getSettings();
		const snap = refreshAll();
		const tooling = detectPythonTooling(settings, snap);
		const report = buildPythonDoctorReport(tooling, snap);
		statusBar.updateFromDoctor(report);
		for (const line of report.summaryLines) {
			runtime.log(line);
		}
		await runtime.notify(
			report.health === 'missing-python' ? 'error' : (report.health === 'degraded' ? 'warning' : 'info'),
			`Python Doctor: ${report.health} (python=${tooling.python.version ?? 'missing'}, venv=${tooling.activeVenv.name ?? 'none'}, deps=${report.workspace.dependencyCount})`
		);
		return report;
	});

	// 2. selectInterpreter
	register('awacode.python.selectInterpreter', async (arg          ) => {
		const snap = refreshAll();
		let selectedPath                    ;

		if (typeof arg === 'string' && arg.trim()) {
			selectedPath = resolve(arg.trim());
		} else if (arg && typeof arg === 'object' && 'interpreter' in arg) {
			selectedPath = (arg                   ).interpreter.path;
		} else {
			const picks                                          = snap.interpreters.map(interp => ({
				label: interp.displayLabel,
				description: interp.kind,
				detail: interp.path,
				picked: interp.path === snap.activeInterpreter?.path,
				path: interp.path,
			}));
			if (picks.length === 0) {
				await runtime.notify('warning', 'No Python interpreters found. Install Python 3.12+ or create a .venv.');
				return { ok: false, reason: 'no-interpreters' };
			}
			const chosen = await runtime.vscode.window.showQuickPick(picks, {
				title: 'Select Python Interpreter',
				placeHolder: 'Choose Python interpreter / virtual environment for this workspace',
			});
			selectedPath = chosen?.path;
		}

		if (!selectedPath) {
			return { ok: false, cancelled: true };
		}

		await runtime.context.workspaceState.update(STATE_ACTIVE_INTERPRETER, selectedPath);
		const nextSnap = refreshAll();
		await runtime.notify('info', `Active Python interpreter: ${nextSnap.activeInterpreter?.displayLabel ?? selectedPath}`);
		return {
			ok: true,
			interpreterPath: selectedPath,
			activeInterpreter: nextSnap.activeInterpreter,
		};
	});

	// 3. refreshEnvironments
	register('awacode.python.refreshEnvironments', () => {
		const snap = refreshAll();
		runtime.log(`Refreshed Python environments: ${snap.interpreters.length} interpreter(s), ${snap.dependencies.length} dependency(ies)`);
		return snap;
	});

	// 4. discoverTests
	register('awacode.python.discoverTests', async () => {
		const discovery = testManager.discoverWorkspaceTests();
		runtime.log(`Discovered ${discovery.totalTests} Python test(s) in ${discovery.files.length} file(s).`);
		await runtime.notify('info', `Discovered ${discovery.totalTests} Python test(s) across ${discovery.files.length} file(s).`);
		return discovery;
	});

	// 5. runAllTests
	register('awacode.python.runAllTests', async () => {
		testManager.discoverWorkspaceTests();
		const summary = testManager.runTests();
		runtime.log(`Ran all Python tests (${summary.framework}): passed=${summary.passed}, failed=${summary.failed}, skipped=${summary.skipped}`);
		await runtime.notify(
			summary.ok ? 'info' : 'error',
			summary.ok
				? `Python tests passed (${summary.passed} passed, ${summary.skipped} skipped).`
				: `Python tests failed (passed=${summary.passed}, failed=${summary.failed}, exit=${summary.exitCode}).`
		);
		return summary;
	});

	// 6. runTestAtCursor
	register('awacode.python.runTestAtCursor', async (arg          , explicitLine          ) => {
		let targetNodeId                    ;
		let targetTest                              = null;

		if (arg && typeof arg === 'object' && 'kind' in arg) {
			const node = arg                                        ;
			if (node.kind === 'test') {
				targetNodeId = node.test.nodeId;
				targetTest = node.test;
			} else if (node.kind === 'class') {
				targetNodeId = `${node.cls.relativePath}::${node.cls.name}`;
			}
		} else {
			const active = await runtime.getActiveDocument(typeof arg === 'string' ? arg : undefined);
			if (!active) {
				await runtime.notify('warning', 'No active Python test file.');
				return { ok: false, reason: 'no-document' };
			}
			const oneBasedLine = (typeof explicitLine === 'number' ? explicitLine : (active.editor?.selection?.active?.line ?? 0)) + 1;
			const parsed = discoverPythonTestsInSource(active.document.getText(), active.document.fileName, runtime.getWorkspaceRoots()[0]);
			targetTest = findPythonTestAtLine(parsed, oneBasedLine);
			if (!targetTest) {
				await runtime.notify('warning', `No test function found in ${active.document.fileName}.`);
				return { ok: false, reason: 'no-test-found' };
			}
			targetNodeId = targetTest.nodeId;
		}

		const summary = testManager.runTests({
			nodeIds: targetNodeId ? [targetNodeId] : undefined,
			framework: targetTest?.framework,
		});
		return { ...summary, nodeId: targetNodeId, test: targetTest };
	});

	// 7. runFailedTests
	register('awacode.python.runFailedTests', async () => {
		const failedIds = testManager.getFailedNodeIds();
		if (failedIds.length === 0) {
			await runtime.notify('info', 'No failed Python tests recorded to re-run.');
			return { ok: true, skipped: true, failedIds: [] };
		}
		const summary = testManager.runTests({ nodeIds: failedIds });
		await runtime.notify(
			summary.ok ? 'info' : 'error',
			summary.ok ? `All ${failedIds.length} previously failed test(s) passed.` : `Re-run still has ${summary.failed} failure(s).`
		);
		return { ...summary, retriedIds: failedIds };
	});

	// 8. debugCurrentFile
	register('awacode.python.debugCurrentFile', async (targetUri          ) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'No active Python file to debug.');
			return { ok: false, started: false, reason: 'no-document' };
		}
		const config = debugManager.buildFileLaunchConfiguration(active.document.fileName);
		const started = await runtime.safeStartDebugging(config);
		runtime.log(`Debug current file '${active.document.fileName}' with awa-debugpy (started=${started})`);
		if (!started) {
			await runtime.notify('info', `Prepared awa-debugpy launch config for ${basename(active.document.fileName)} (python=${config.python}).`);
		}
		return { ok: true, started, config };
	});

	// 9. organizeImports
	register('awacode.python.organizeImports', async (targetUri          ) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'No active Python document to organize imports.');
			return { ok: false, changed: false };
		}
		const snap = workspaceModel.getSnapshot();
		const localPackages           = [];
		if (snap?.pyproject?.projectName) {
			localPackages.push(snap.pyproject.projectName.replace(/-/g, '_'));
		}
		const original = active.document.getText();
		const organized = organizePythonImportsText(original, { localPackages });
		if (organized === original) {
			return { ok: true, changed: false };
		}
		const applied = await runtime.applyFullDocumentEdit(active.document, organized);
		runtime.log(`Organized Python imports in ${active.document.fileName} (applied=${applied})`);
		return { ok: applied, changed: applied };
	});

	// 10. addTypeAnnotationsStub
	register('awacode.python.addTypeAnnotationsStub', async (targetUri          , explicitLine          ) => {
		const active = await runtime.getActiveDocument(typeof targetUri === 'string' ? targetUri : undefined);
		if (!active) {
			await runtime.notify('warning', 'No active Python document.');
			return { ok: false, changed: false };
		}
		const line = typeof explicitLine === 'number'
			? explicitLine
			: (active.editor?.selection?.active?.line ?? 0);
		const res = addTypeAnnotationsStubText(active.document.getText(), line);
		if (!res.changed) {
			await runtime.notify('info', 'No unannotated Python function found near cursor.');
			return { ok: false, changed: false };
		}
		const applied = await runtime.applyFullDocumentEdit(active.document, res.text);
		runtime.log(`Added type annotation stubs to '${res.functionName}' (applied=${applied})`);
		return { ok: applied, changed: applied, functionName: res.functionName, usedAny: res.usedAny };
	});

	// 11. createVirtualEnv
	register('awacode.python.createVirtualEnv', async (venvNameArg          , targetRootArg          ) => {
		const snap = refreshAll();
		const root = typeof targetRootArg === 'string' && targetRootArg.trim()
			? resolve(targetRootArg.trim())
			: (snap.roots[0] ?? process.cwd());

		let venvName = typeof venvNameArg === 'string' && venvNameArg.trim() ? venvNameArg.trim() : undefined;
		if (!venvName) {
			venvName = await runtime.vscode.window.showInputBox({
				title: 'Create Python Virtual Environment',
				prompt: 'Directory name for the virtual environment',
				value: '.venv',
				validateInput: val => (!val || /[\\/\s]/.test(val) ? 'Provide a valid single folder name such as .venv' : undefined),
			});
		}
		if (!venvName) {
			return { ok: false, cancelled: true };
		}

		const venvPath = join(root, venvName);
		const pythonExe = debugManager.getActivePythonPath();
		try {
			execFileSync(pythonExe, ['-m', 'venv', venvPath], {
				cwd: root,
				encoding: 'utf8',
				timeout: 60_000,
				stdio: ['ignore', 'pipe', 'pipe'],
			});
		} catch (err) {
			const msg = err instanceof Error ? err.message : String(err);
			await runtime.notify('error', `Failed to create virtual environment at ${venvPath}: ${msg}`);
			return { ok: false, venvPath, error: msg };
		}

		const nextSnap = refreshAll();
		const createdInterp = nextSnap.interpreters.find(i => i.envDir && resolve(i.envDir) === resolve(venvPath));
		if (createdInterp) {
			await runtime.context.workspaceState.update(STATE_ACTIVE_INTERPRETER, createdInterp.path);
			refreshAll();
		}
		await runtime.notify('info', `Created virtual environment at ${venvPath}.`);
		return { ok: true, venvPath, interpreter: createdInterp ?? null };
	});

	// 12. inspectDependencies
	register('awacode.python.inspectDependencies', async () => {
		const snap = refreshAll();
		const byGroup                         = {};
		for (const dep of snap.dependencies) {
			byGroup[dep.group] = (byGroup[dep.group] ?? 0) + 1;
		}
		runtime.log(`Python dependencies: ${snap.dependencies.length} total (${JSON.stringify(byGroup)})`);
		await runtime.notify(
			'info',
			`Found ${snap.dependencies.length} Python dependency(ies) across ${Object.keys(byGroup).length} group(s).`
		);
		return {
			ok: true,
			projectName: snap.pyproject?.projectName ?? null,
			requiresPython: snap.pyproject?.requiresPython ?? null,
			total: snap.dependencies.length,
			byGroup,
			dependencies: snap.dependencies,
		};
	});

	// 13. generatePyprojectToml
	register('awacode.python.generatePyprojectToml', async (nameArg          , targetDirArg          ) => {
		const snap = refreshAll();
		const targetDir = typeof targetDirArg === 'string' && targetDirArg.trim()
			? resolve(targetDirArg.trim())
			: (snap.roots[0] ?? process.cwd());

		let projectName = typeof nameArg === 'string' && nameArg.trim() ? nameArg.trim() : undefined;
		if (!projectName) {
			projectName = await runtime.vscode.window.showInputBox({
				title: 'Generate pyproject.toml',
				prompt: 'Python project name (PEP 621)',
				value: basename(targetDir),
			});
		}
		if (!projectName) {
			return { ok: false, cancelled: true };
		}

		const outPath = join(targetDir, 'pyproject.toml');
		const content = buildPyprojectTomlTemplate({ name: projectName });
		writeFileSync(outPath, content, 'utf8');
		refreshAll();
		await runtime.openAndShowFile(outPath);
		await runtime.notify('info', `Generated pyproject.toml at ${outPath}`);
		return { ok: true, filePath: outPath, projectName };
	});

	// 14. showOutput
	register('awacode.python.showOutput', () => {
		const shown = runtime.showOutput();
		return { ok: true, shown, logCount: runtime.logs.length };
	});

	// 15. goToTest
	register('awacode.python.goToTest', async (arg          ) => {
		let filePath                    ;
		let line                    ;
		if (arg && typeof arg === 'object') {
			const obj = arg                                                                                                               ;
			if (obj.test) {
				filePath = obj.test.filePath;
				line = obj.test.line;
			} else if (obj.cls) {
				filePath = obj.cls.filePath;
				line = obj.cls.line;
			} else if (obj.filePath) {
				filePath = obj.filePath;
				line = obj.line;
			}
		}
		if (!filePath || !existsSync(filePath)) {
			return { ok: false, opened: false };
		}
		const res = await runtime.openAndShowFile(filePath, line);
		testExplorerProvider.refresh();
		return { ok: res.opened, filePath, line, ...res };
	});
}

Object.defineProperty(exports, "registerPythonCommands", { enumerable: true, get: () => registerPythonCommands });

};

__awaModules["src/debug/pythonDebugManager.ts"] = function(module, exports, require) {
// Zero-Config `awa-debugpy` DebugConfigurationProvider for Python files, modules, pytest, and remote attach.

const { basename, dirname, resolve } = __awaRequire("node:path");
                                                                                
                                                         
             
	                   
	                           
	           
	                
                                

                                                                       
	                    
	             
	                             
	                
	                 
	                
	                
	             
	                             
	                     
	                      
	                 
	                         
	                                         
 

class PythonDebugManager                                       {
	                 runtime             ;
	                 workspaceModel                      ;

	constructor(runtime             , workspaceModel                      ) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
	}

	       getActivePythonPath()         {
		const settings = this.runtime.getSettings();
		const snap = this.workspaceModel.getSnapshot() ?? this.workspaceModel.scan(this.runtime.getWorkspaceRoots(), {
			workspaceState: this.runtime.context.workspaceState,
			defaultInterpreterPath: settings.defaultInterpreterPath,
		});
		return snap.activeInterpreter?.path ?? settings.defaultInterpreterPath ?? 'python3';
	}

	       buildFileLaunchConfiguration(filePath        , extraArgs           = [])                            {
		const absFile = resolve(filePath);
		const pythonPath = this.getActivePythonPath();
		const root = this.runtime.getWorkspaceRoots()[0] ?? dirname(absFile);
		const snap = this.workspaceModel.getSnapshot();
		const env                         = {};
		if (snap?.activeInterpreter?.isVirtualEnv && snap.activeInterpreter.envDir) {
			env.VIRTUAL_ENV = snap.activeInterpreter.envDir;
		}
		return {
			name: `Python: Debug ${basename(absFile)} (debugpy)`,
			type: 'awa-debugpy',
			request: 'launch',
			python: pythonPath,
			program: absFile,
			args: extraArgs,
			cwd: root,
			env,
			console: 'integratedTerminal',
			justMyCode: true,
			stopOnEntry: false,
			redirectOutput: true,
		};
	}

	       buildPytestDebugConfiguration(nodeId         )                            {
		const pythonPath = this.getActivePythonPath();
		const root = this.runtime.getWorkspaceRoots()[0] ?? process.cwd();
		return {
			name: nodeId ? `Python: Debug Pytest (${nodeId})` : 'Python: Debug Pytest Suite (debugpy)',
			type: 'awa-debugpy',
			request: 'launch',
			python: pythonPath,
			module: 'pytest',
			args: nodeId ? ['-s', nodeId] : ['-q'],
			cwd: root,
			console: 'integratedTerminal',
			justMyCode: true,
		};
	}

	       provideDebugConfigurations(_folder                             )                       {
		const pythonPath = this.getActivePythonPath();
		return [
			{
				name: 'Python: Current File (debugpy)',
				type: 'awa-debugpy',
				request: 'launch',
				python: pythonPath,
				program: '${file}',
				console: 'integratedTerminal',
				justMyCode: true,
			},
			this.buildPytestDebugConfiguration(),
			{
				name: 'Python: Remote Attach (debugpy)',
				type: 'awa-debugpy',
				request: 'attach',
				connect: { host: '127.0.0.1', port: 5678 },
				justMyCode: true,
			},
		];
	}

	       resolveDebugConfiguration(
		folder                             ,
		debugConfiguration                    
	)                            {
		const pythonPath = this.getActivePythonPath();
		const workspaceRoot = folder?.uri?.fsPath ?? this.runtime.getWorkspaceRoots()[0] ?? process.cwd();
		const activeFile = this.runtime.vscode.window?.activeTextEditor?.document?.fileName;

		const request = debugConfiguration.request === 'attach' ? 'attach' : 'launch';
		const resolved                            = {
			...debugConfiguration,
			type: 'awa-debugpy',
			name: typeof debugConfiguration.name === 'string' && debugConfiguration.name.trim()
				? debugConfiguration.name
				: (request === 'attach' ? 'Python: Attach (debugpy)' : 'Python: Launch (debugpy)'),
			request,
			justMyCode: debugConfiguration.justMyCode !== false,
		};

		if (request === 'launch') {
			if (!resolved.python) resolved.python = pythonPath;
			if (!resolved.cwd) resolved.cwd = workspaceRoot;
			if (!resolved.console) resolved.console = 'integratedTerminal';
			if (!resolved.module && (!resolved.program || resolved.program === '${file}') && activeFile) {
				resolved.program = activeFile;
			}
		} else {
			if (!resolved.connect && !resolved.processId) {
				resolved.connect = { host: '127.0.0.1', port: 5678 };
			}
		}

		return resolved;
	}
}

function registerPythonDebugProvider(
	runtime             ,
	workspaceModel                      
)                                                                                {
	const manager = new PythonDebugManager(runtime, workspaceModel);
	const reg = runtime.safeRegisterDebugConfigurationProvider('awa-debugpy', manager);
	return { manager, ...reg };
}

Object.defineProperty(exports, "PythonDebugManager", { enumerable: true, get: () => PythonDebugManager });
Object.defineProperty(exports, "registerPythonDebugProvider", { enumerable: true, get: () => registerPythonDebugProvider });

};

__awaModules["src/env/pythonEnvironmentDetector.ts"] = function(module, exports, require) {
// Python Virtual Environment & Interpreter Detector + pyproject.toml / requirements.txt parser
// (zero external dependencies, read-only scanning, workspaceState active interpreter persistence).

const { execFileSync } = __awaRequire("node:child_process");
const { existsSync, readdirSync, readFileSync, statSync } = __awaRequire("node:fs");
const { homedir } = __awaRequire("node:os");
const { basename, delimiter, join, resolve } = __awaRequire("node:path");
                                                      

const STATE_ACTIVE_INTERPRETER = 'awacode.python.activeInterpreterPath';

                                                                                        

                                        
	           
	             
	                
	                      
	                    
	                       
	                     
	                      
 

                                       
	             
	                  
	                 
	              
	                   
 

                                      
	                 
	                           
	                       
	                              
	                                     
	                                                             
	                        
	                          
	                                       
 

                                          
	                
	                                      
	                                                
	                                      
	                           
	                                     
	                          
	                      
 

function isFile(filePath        )          {
	try {
		return existsSync(filePath) && statSync(filePath).isFile();
	} catch {
		return false;
	}
}

function isDir(dirPath        )          {
	try {
		return existsSync(dirPath) && statSync(dirPath).isDirectory();
	} catch {
		return false;
	}
}

function parseRequirementSpec(rawLine        , group        , sourceFile        )                              {
	const noComment = rawLine.replace(/\s+#.*$/, '').trim();
	if (!noComment || noComment.startsWith('#')) return null;
	if (noComment.startsWith('-r ') || noComment.startsWith('--requirement') || noComment.startsWith('-c ') || noComment.startsWith('--')) {
		return null;
	}
	const cleaned = noComment.replace(/^-e\s+/, '').trim();
	// Split optional environment marker `; python_version >= "3.11"`
	const [pkgPart] = cleaned.split(';');
	const trimmedPkg = pkgPart.trim();
	if (!trimmedPkg) return null;

	// Match PEP 508: name[extra1,extra2] specifier
	const m = trimmedPkg.match(/^([A-Za-z0-9_.-]+)(?:\[([^\]]+)\])?\s*(.*)$/);
	if (!m) return null;

	const name = m[1];
	const extras = m[2] ? m[2].split(',').map(s => s.trim()).filter(Boolean) : [];
	const specifier = m[3]?.trim() ?? '';

	return {
		name,
		specifier,
		extras,
		group,
		sourceFile,
	};
}

function parseRequirementsTxt(raw        , filePath        , group = 'requirements')                         {
	const deps                         = [];
	const seen = new Set        ();
	for (const line of raw.replace(/\r\n/g, '\n').split('\n')) {
		const parsed = parseRequirementSpec(line, group, filePath);
		if (parsed) {
			const key = `${parsed.name.toLowerCase()}::${parsed.group}`;
			if (!seen.has(key)) {
				seen.add(key);
				deps.push(parsed);
			}
		}
	}
	return deps;
}

function extractTomlQuotedStrings(rawArray        )           {
	const out           = [];
	const re = /"((?:\\.|[^"\\])*)"|'((?:\\.|[^'\\])*)'/g;
	let m                        ;
	while ((m = re.exec(rawArray)) !== null) {
		out.push(m[1] ?? m[2] ?? '');
	}
	return out;
}

// Lightweight zero-dep TOML subset parser for PEP 621 / Poetry / Pytest / Pyright pyproject.toml.
function parsePyprojectToml(raw        , filePath        )                      {
	const absPath = resolve(filePath);
	const lines = raw.replace(/\r\n/g, '\n').split('\n');

	let section = '';
	let projectName                = null;
	let version                = null;
	let requiresPython                = null;
	const dependencies                         = [];
	const optionalDependencies                                         = {};
	const pytestAddopts           = [];
	const pytestTestpaths           = [];
	let pyrightTypeCheckingMode                = null;

	for (let i = 0; i < lines.length; i++) {
		const rawLine = lines[i];
		const trimmed = rawLine.trim();
		if (!trimmed || trimmed.startsWith('#')) continue;

		const headerMatch = trimmed.match(/^\[([^\]]+)\]$/);
		if (headerMatch) {
			section = headerMatch[1].trim();
			continue;
		}

		// Accumulate multi-line array values `key = [ ... ]`
		const eqIdx = trimmed.indexOf('=');
		if (eqIdx < 0) continue;
		const key = trimmed.slice(0, eqIdx).trim().replace(/^['"]|['"]$/g, '');
		let valuePart = trimmed.slice(eqIdx + 1).trim();

		if (valuePart.startsWith('[')) {
			let bracketBalance = (valuePart.match(/\[/g)?.length ?? 0) - (valuePart.match(/\]/g)?.length ?? 0);
			while (bracketBalance > 0 && i + 1 < lines.length) {
				i++;
				const next = lines[i].replace(/#.*$/, '');
				valuePart += '\n' + next;
				bracketBalance += (next.match(/\[/g)?.length ?? 0) - (next.match(/\]/g)?.length ?? 0);
			}
		} else {
			valuePart = valuePart.replace(/\s+#.*$/, '').trim();
		}

		const unquote = (val        ) => {
			const m = val.match(/^["']([\s\S]*)["']$/);
			return m ? m[1] : val;
		};

		if (section === 'project') {
			if (key === 'name') projectName = unquote(valuePart);
			else if (key === 'version') version = unquote(valuePart);
			else if (key === 'requires-python') requiresPython = unquote(valuePart);
			else if (key === 'dependencies' && valuePart.startsWith('[')) {
				for (const item of extractTomlQuotedStrings(valuePart)) {
					const parsed = parseRequirementSpec(item, 'main', absPath);
					if (parsed) dependencies.push(parsed);
				}
			}
		} else if (section === 'project.optional-dependencies' && valuePart.startsWith('[')) {
			const groupList                         = [];
			for (const item of extractTomlQuotedStrings(valuePart)) {
				const parsed = parseRequirementSpec(item, key, absPath);
				if (parsed) groupList.push(parsed);
			}
			optionalDependencies[key] = groupList;
		} else if (section === 'tool.poetry') {
			if (key === 'name' && !projectName) projectName = unquote(valuePart);
			else if (key === 'version' && !version) version = unquote(valuePart);
		} else if (section === 'tool.poetry.dependencies') {
			if (key.toLowerCase() === 'python') {
				if (!requiresPython) requiresPython = unquote(valuePart);
			} else {
				const spec = unquote(valuePart);
				dependencies.push({ name: key, specifier: spec, extras: [], group: 'poetry', sourceFile: absPath });
			}
		} else if (section === 'tool.pytest.ini_options') {
			if (key === 'addopts') {
				const rawOpts = unquote(valuePart).split(/\s+/).filter(Boolean);
				pytestAddopts.push(...rawOpts);
			} else if (key === 'testpaths' && valuePart.startsWith('[')) {
				pytestTestpaths.push(...extractTomlQuotedStrings(valuePart));
			}
		} else if (section === 'tool.pyright') {
			if (key === 'typeCheckingMode') {
				pyrightTypeCheckingMode = unquote(valuePart);
			}
		}
	}

	return {
		filePath: absPath,
		projectName,
		version,
		requiresPython,
		dependencies,
		optionalDependencies,
		pytestAddopts,
		pytestTestpaths,
		pyrightTypeCheckingMode,
	};
}

function parsePyvenvCfg(raw        )                                                                         {
	let version                = null;
	let prompt                = null;
	let home                = null;
	for (const line of raw.replace(/\r\n/g, '\n').split('\n')) {
		const m = line.match(/^\s*([A-Za-z0-9_.-]+)\s*=\s*(.+?)\s*$/);
		if (!m) continue;
		const key = m[1].toLowerCase();
		const val = m[2].trim();
		if (key === 'version' || key === 'version_info') {
			const verMatch = val.match(/(\d+\.\d+(?:\.\d+)?)/);
			if (verMatch && !version) version = verMatch[1];
		} else if (key === 'prompt') {
			prompt = val.replace(/^['"]|['"]$/g, '');
		} else if (key === 'home') {
			home = val;
		}
	}
	return { version, prompt, home };
}

function probePythonVersion(pythonPath        )                {
	try {
		const out = execFileSync(pythonPath, ['--version'], {
			encoding: 'utf8',
			timeout: 3000,
			stdio: ['ignore', 'pipe', 'pipe'],
		}).trim();
		const m = out.match(/Python\s+(\d+\.\d+(?:\.\d+)?)/i);
		return m ? m[1] : (out || null);
	} catch {
		return null;
	}
}

function resolveVenvPythonExecutable(venvDir        )                {
	const candidates = process.platform === 'win32'
		? [join(venvDir, 'Scripts', 'python.exe'), join(venvDir, 'python.exe')]
		: [join(venvDir, 'bin', 'python3'), join(venvDir, 'bin', 'python')];
	for (const c of candidates) {
		if (isFile(c)) return c;
	}
	return null;
}

function makeInterpreterEntry(
	pythonPath        ,
	kind               ,
	envName        ,
	envDir               ,
	knownVersion                
)                        {
	const abs = resolve(pythonPath);
	const version = knownVersion ?? probePythonVersion(abs);
	const shortVer = version ? version.split('.').slice(0, 3).join('.') : '3.x';
	const displayLabel = envName ? `Python ${shortVer} (${envName})` : `Python ${shortVer}`;
	return {
		id: `${kind}:${abs}`,
		path: abs,
		envName,
		envDir,
		kind,
		version,
		displayLabel,
		isVirtualEnv: kind === 'venv' || kind === 'conda',
	};
}

function detectPythonInterpreters(
	roots          ,
	options                                                             
)                          {
	const found                          = [];
	const seenPaths = new Set        ();

	const pushIfNew = (info                       ) => {
		const norm = info.path.toLowerCase();
		if (seenPaths.has(norm)) return;
		seenPaths.add(norm);
		found.push(info);
	};

	// 1. Workspace local virtual environments (.venv, venv, env, .env)
	const localVenvNames = ['.venv', 'venv', 'env', '.env'];
	for (const root of roots) {
		const absRoot = resolve(root);
		for (const folderName of localVenvNames) {
			const venvDir = join(absRoot, folderName);
			if (!isDir(venvDir)) continue;
			const pyExe = resolveVenvPythonExecutable(venvDir);
			const cfgPath = join(venvDir, 'pyvenv.cfg');
			let cfgVersion                = null;
			let cfgPrompt                = null;
			if (isFile(cfgPath)) {
				try {
					const parsed = parsePyvenvCfg(readFileSync(cfgPath, 'utf8'));
					cfgVersion = parsed.version;
					cfgPrompt = parsed.prompt;
				} catch {
					// Ignore malformed pyvenv.cfg.
				}
			}
			if (pyExe) {
				pushIfNew(makeInterpreterEntry(pyExe, 'venv', cfgPrompt || folderName, venvDir, cfgVersion));
			} else if (isFile(cfgPath)) {
				// Synthetic or minimal venv layout with pyvenv.cfg present
				const fallbackExe = process.platform === 'win32'
					? join(venvDir, 'Scripts', 'python.exe')
					: join(venvDir, 'bin', 'python');
				pushIfNew({
					id: `venv:${resolve(fallbackExe)}`,
					path: resolve(fallbackExe),
					envName: cfgPrompt || folderName,
					envDir: venvDir,
					kind: 'venv',
					version: cfgVersion,
					displayLabel: `Python ${cfgVersion ?? '3.x'} (${cfgPrompt || folderName})`,
					isVirtualEnv: true,
				});
			}
		}
	}

	// 2. Active VIRTUAL_ENV or CONDA_PREFIX environment variables
	if (process.env.VIRTUAL_ENV && isDir(process.env.VIRTUAL_ENV)) {
		const pyExe = resolveVenvPythonExecutable(process.env.VIRTUAL_ENV);
		if (pyExe) {
			pushIfNew(makeInterpreterEntry(pyExe, 'venv', basename(process.env.VIRTUAL_ENV), process.env.VIRTUAL_ENV));
		}
	}
	if (process.env.CONDA_PREFIX && isDir(process.env.CONDA_PREFIX)) {
		const pyExe = resolveVenvPythonExecutable(process.env.CONDA_PREFIX);
		if (pyExe) {
			pushIfNew(makeInterpreterEntry(pyExe, 'conda', `conda:${basename(process.env.CONDA_PREFIX)}`, process.env.CONDA_PREFIX));
		}
	}

	// 3. Configured defaultInterpreterPath (if absolute path)
	const cfgPath = options?.defaultInterpreterPath?.trim();
	if (cfgPath && cfgPath !== 'python3' && cfgPath !== 'python' && isFile(resolve(cfgPath))) {
		pushIfNew(makeInterpreterEntry(resolve(cfgPath), 'configured', 'configured', null));
	}

	// 4. pyenv & uv & conda standard home installations
	const home = homedir();
	const pyenvRoot = process.env.PYENV_ROOT || join(home, '.pyenv');
	const pyenvVersionsDir = join(pyenvRoot, 'versions');
	if (isDir(pyenvVersionsDir)) {
		try {
			for (const ver of readdirSync(pyenvVersionsDir).sort()) {
				const verDir = join(pyenvVersionsDir, ver);
				const pyExe = resolveVenvPythonExecutable(verDir);
				if (pyExe) {
					pushIfNew(makeInterpreterEntry(pyExe, 'pyenv', `pyenv:${ver}`, verDir, ver.match(/^\d+\.\d+/) ? ver : null));
				}
			}
		} catch {
			// Skip unreadable dir.
		}
	}

	const uvPythonDir = join(home, '.local', 'share', 'uv', 'python');
	if (isDir(uvPythonDir)) {
		try {
			for (const entry of readdirSync(uvPythonDir).sort()) {
				const dir = join(uvPythonDir, entry);
				const pyExe = resolveVenvPythonExecutable(dir);
				if (pyExe) {
					const verMatch = entry.match(/(\d+\.\d+\.\d+)/);
					pushIfNew(makeInterpreterEntry(pyExe, 'uv', `uv:${entry}`, dir, verMatch?.[1] ?? null));
				}
			}
		} catch {
			// Skip.
		}
	}

	// 5. System python3 / python on PATH
	if (options?.probeSystem !== false) {
		const names = process.platform === 'win32' ? ['python.exe', 'python3.exe'] : ['python3', 'python'];
		for (const dir of (process.env.PATH ?? '').split(delimiter).filter(Boolean)) {
			for (const name of names) {
				const candidate = join(dir, name);
				if (isFile(candidate)) {
					pushIfNew(makeInterpreterEntry(candidate, 'system', 'system', null));
					break;
				}
			}
		}
	}

	return found;
}

class PythonWorkspaceModel {
	        snapshot                                 = null;

	       getSnapshot()                                 {
		return this.snapshot;
	}

	       scan(
		roots          ,
		options    
			                         
			                                
		 
	)                          {
		const normalizedRoots = roots.map(r => resolve(r)).filter(r => existsSync(r));
		const interpreters = detectPythonInterpreters(normalizedRoots, {
			defaultInterpreterPath: options?.defaultInterpreterPath,
		});

		const persistedPath = options?.workspaceState?.get        (STATE_ACTIVE_INTERPRETER);
		let activeInterpreter                               = null;
		if (persistedPath) {
			activeInterpreter = interpreters.find(i => resolve(i.path) === resolve(persistedPath)) ?? null;
			if (!activeInterpreter && isFile(persistedPath)) {
				activeInterpreter = makeInterpreterEntry(persistedPath, 'configured', 'selected', null);
				interpreters.unshift(activeInterpreter);
			}
		}
		if (!activeInterpreter) {
			activeInterpreter = interpreters[0] ?? null;
		}

		let pyproject                             = null;
		const requirementFiles           = [];
		const allDependencies                         = [];
		let hasPyrightConfig = false;
		let hasPytestIni = false;

		for (const root of normalizedRoots) {
			const pyprojPath = join(root, 'pyproject.toml');
			if (!pyproject && isFile(pyprojPath)) {
				try {
					pyproject = parsePyprojectToml(readFileSync(pyprojPath, 'utf8'), pyprojPath);
					allDependencies.push(...pyproject.dependencies);
					for (const groupDeps of Object.values(pyproject.optionalDependencies)) {
						allDependencies.push(...groupDeps);
					}
				} catch {
					// Ignore malformed pyproject.toml.
				}
			}

			for (const reqName of ['requirements.txt', 'requirements-dev.txt', 'requirements-test.txt']) {
				const reqPath = join(root, reqName);
				if (isFile(reqPath)) {
					requirementFiles.push(reqPath);
					try {
						const group = reqName === 'requirements.txt' ? 'requirements' : reqName.replace(/\.txt$/, '');
						allDependencies.push(...parseRequirementsTxt(readFileSync(reqPath, 'utf8'), reqPath, group));
					} catch {
						// Ignore.
					}
				}
			}

			if (isFile(join(root, 'pyrightconfig.json'))) hasPyrightConfig = true;
			if (isFile(join(root, 'pytest.ini'))) hasPytestIni = true;
		}

		this.snapshot = {
			roots: normalizedRoots,
			interpreters,
			activeInterpreter,
			pyproject,
			requirementFiles,
			dependencies: allDependencies,
			hasPyrightConfig,
			hasPytestIni,
		};
		return this.snapshot;
	}
}

Object.defineProperty(exports, "STATE_ACTIVE_INTERPRETER", { enumerable: true, get: () => STATE_ACTIVE_INTERPRETER });
Object.defineProperty(exports, "parseRequirementSpec", { enumerable: true, get: () => parseRequirementSpec });
Object.defineProperty(exports, "parseRequirementsTxt", { enumerable: true, get: () => parseRequirementsTxt });
Object.defineProperty(exports, "parsePyprojectToml", { enumerable: true, get: () => parsePyprojectToml });
Object.defineProperty(exports, "parsePyvenvCfg", { enumerable: true, get: () => parsePyvenvCfg });
Object.defineProperty(exports, "detectPythonInterpreters", { enumerable: true, get: () => detectPythonInterpreters });
Object.defineProperty(exports, "PythonWorkspaceModel", { enumerable: true, get: () => PythonWorkspaceModel });

};

__awaModules["src/extension.ts"] = function(module, exports, require) {
// AwA Python & Pytest (`awacode.python`) v0.1.0 entry point.
// 100% open-source MIT, zero external runtime dependencies.
// Compatible with both AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code.

const vscodeModule = __awaRequire("vscode");
const { registerPythonCommands } = __awaRequire("src/commands/pythonCommands.ts");
const { registerPythonDebugProvider } = __awaRequire("src/debug/pythonDebugManager.ts");
const { detectPythonInterpreters, parsePyprojectToml, parsePyvenvCfg, parseRequirementsTxt, parseRequirementSpec, PythonWorkspaceModel, STATE_ACTIVE_INTERPRETER } = __awaRequire("src/env/pythonEnvironmentDetector.ts");
const { CONFIG_SECTION, createHostRuntime } = __awaRequire("src/host/vscodeSafe.ts");
                                                                         
const { addTypeAnnotationsStubText, buildPyprojectTomlTemplate, organizePythonImportsText, PYTHON_STDLIB_MODULES } = __awaRequire("src/refactor/pythonRefactorEngine.ts");
const { buildPythonDoctorReport, detectPythonTooling } = __awaRequire("src/server/pythonToolingDetector.ts");
const { discoverPythonTestsInSource, discoverPythonTestsInWorkspace, findPythonTestAtLine, parsePytestOutput, parseUnittestOutput, PythonTestManager } = __awaRequire("src/testing/pythonTestDiscovery.ts");
const { registerPythonEnvironmentsView } = __awaRequire("src/views/environmentsTreeProvider.ts");
const { registerPythonTestExplorerView } = __awaRequire("src/views/pythonTestExplorerProvider.ts");
const { PythonStatusBarManager } = __awaRequire("src/views/statusBarManager.ts");

let activeRuntime                     = null;

const REGISTERED_COMMANDS = [
	'awacode.python.doctor',
	'awacode.python.selectInterpreter',
	'awacode.python.refreshEnvironments',
	'awacode.python.discoverTests',
	'awacode.python.runAllTests',
	'awacode.python.runTestAtCursor',
	'awacode.python.runFailedTests',
	'awacode.python.debugCurrentFile',
	'awacode.python.organizeImports',
	'awacode.python.addTypeAnnotationsStub',
	'awacode.python.createVirtualEnv',
	'awacode.python.inspectDependencies',
	'awacode.python.generatePyprojectToml',
	'awacode.python.showOutput',
	'awacode.python.goToTest',
]         ;

function activate(context                  ) {
	const vscode = vscodeModule                        ;
	const runtime = createHostRuntime(vscode, context);
	activeRuntime = runtime;

	const workspaceModel = new PythonWorkspaceModel();
	const statusBar = new PythonStatusBarManager(runtime);
	context.subscriptions.push({ dispose: () => statusBar.dispose() });

	const environmentsView = registerPythonEnvironmentsView(runtime, workspaceModel);
	const debugSetup = registerPythonDebugProvider(runtime, workspaceModel);

	const testManager = new PythonTestManager(runtime, workspaceModel);
	const testExplorerView = registerPythonTestExplorerView(runtime, testManager);

	registerPythonCommands(
		runtime,
		workspaceModel,
		environmentsView.provider,
		testManager,
		testExplorerView.provider,
		statusBar,
		debugSetup.manager
	);

	try {
		if (typeof vscode.workspace?.onDidChangeConfiguration === 'function') {
			context.subscriptions.push(
				vscode.workspace.onDidChangeConfiguration(evt => {
					if (evt.affectsConfiguration(CONFIG_SECTION)) {
						const snap = environmentsView.provider.refresh();
						statusBar.updateFromWorkspace(snap);
					}
				})
			);
		}
	} catch {
		// Guard optional configuration listener differences.
	}

	const initialSnap = environmentsView.provider.refresh();
	statusBar.updateFromWorkspace(initialSnap);
	if (initialSnap.roots.length > 0) {
		testManager.discoverWorkspaceTests();
	}

	runtime.log(
		`Activated awacode.python v0.1.0 (${REGISTERED_COMMANDS.length} commands, ${initialSnap.interpreters.length} interpreters, ${initialSnap.dependencies.length} dependencies, capabilities=${JSON.stringify(runtime.capabilities)}).`
	);

	context.subscriptions.push({
		dispose: () => runtime.dispose(),
	});

	return {
		id: 'awacode.python',
		version: '0.1.0',
		commands: [...REGISTERED_COMMANDS],
		capabilities: { ...runtime.capabilities },
		workspaceModel,
		environmentsProvider: environmentsView.provider,
		testExplorerProvider: testExplorerView.provider,
		testManager,
		statusBar,
		debugManager: debugSetup.manager,
		getSettings: () => runtime.getSettings(),
		getLogs: () => [...runtime.logs],
		env: {
			STATE_ACTIVE_INTERPRETER,
			detectPythonInterpreters,
			parsePyprojectToml,
			parseRequirementsTxt,
			parseRequirementSpec,
			parsePyvenvCfg,
		},
		refactor: {
			organizePythonImportsText,
			addTypeAnnotationsStubText,
			buildPyprojectTomlTemplate,
			PYTHON_STDLIB_MODULES,
		},
		testing: {
			discoverPythonTestsInSource,
			discoverPythonTestsInWorkspace,
			findPythonTestAtLine,
			parsePytestOutput,
			parseUnittestOutput,
		},
		tooling: {
			detectPythonTooling: () => detectPythonTooling(runtime.getSettings(), workspaceModel.getSnapshot()),
			runDoctor: () => {
				const settings = runtime.getSettings();
				const snap = environmentsView.provider.refresh();
				const report = buildPythonDoctorReport(detectPythonTooling(settings, snap), snap);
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
// Dual-host compatibility wrapper ensuring awacode.python works cleanly in BOTH
// AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code without ever throwing
// "Unsupported MainThread RPC" errors for optional UI/TreeView/StatusBar/Debug/OutputChannel APIs.

             
	                   
	                           
	           
	             
	                 
	              
	              
	             
	           
	           
	          
	                 
	         
	         
	          
                          

const CONFIG_SECTION = 'awacode.python';

                                          
	                               
	                                                          
	                               
	                                              
	                       
	                         
	                     
	                   
	                                                           
	             
		                       
		                             
		                                             
		                          
	  
	                   
 

                                   
	                       
	                   
	                   
	                       
 

                              
	                           
	                                   
	                        
	                                        
	                           
	                      
	                                                                            
	                                       
	                                                                                                                                                 
	                              
	                                                                                                            
	                                                                                 
	                                                                                                             
	                                         
	                                                                   
	                                                         
	                                                     
	                                                                                          
	                                                                                                                                                                        
	                                                                                                                                                  
	                                                                 
	                
 

const MAX_LOG_ENTRIES = 600;
const STATE_CONFIG_PREFIX = 'awacode.python.override.';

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
		debugProvider: false,
	};

	let outputChannel                           ;
	try {
		if (typeof vscode.window?.createOutputChannel === 'function') {
			outputChannel = vscode.window.createOutputChannel('AwA Python & Pytest');
			capabilities.outputChannel = true;
		}
	} catch {
		outputChannel = undefined;
	}

	function log(message        )       {
		const line = `[AwA Python] ${message}`;
		logs.push(line);
		if (logs.length > MAX_LOG_ENTRIES) {
			logs.shift();
		}
		if (outputChannel) {
			try {
				outputChannel.appendLine(line);
			} catch {
				// Swallow optional UI transport failures.
			}
		}
	}

	function showOutput()          {
		if (!outputChannel) return false;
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
			// Minimal hosts may not implement MainThreadMessageService.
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
			// Fallback.
		}
		return defaultValue;
	}

	function getSettings()                          {
		const rawCheck = readConfigOrState        ('analysis.typeCheckingMode', 'basic', 'workspace');
		const typeCheckingMode = (rawCheck === 'off' || rawCheck === 'standard' || rawCheck === 'strict') ? rawCheck : 'basic';

		const rawDiag = readConfigOrState        ('analysis.diagnosticMode', 'openFilesOnly', 'workspace');
		const diagnosticMode = rawDiag === 'workspace' ? 'workspace' : 'openFilesOnly';

		const rawFmt = readConfigOrState        ('formatting.provider', 'ruff', 'workspace');
		const formattingProvider = (rawFmt === 'black' || rawFmt === 'autopep8' || rawFmt === 'none') ? rawFmt : 'ruff';

		const rawCallArgs = readConfigOrState        ('inlayHints.callArgumentNames', 'partial', 'workspace');
		const callArgumentNames = (rawCallArgs === 'off' || rawCallArgs === 'all') ? rawCallArgs : 'partial';

		const rawPytestArgs = readConfigOrState         ('testing.pytestArgs', [], 'workspace');
		const pytestArgs = Array.isArray(rawPytestArgs)
			? rawPytestArgs.filter((a)              => typeof a === 'string')
			: [];

		return {
			defaultInterpreterPath: readConfigOrState        ('defaultInterpreterPath', 'python3', 'workspace'),
			typeCheckingMode,
			autoImportCompletions: Boolean(readConfigOrState         ('analysis.autoImportCompletions', true, 'workspace')),
			diagnosticMode,
			pytestEnabled: Boolean(readConfigOrState         ('testing.pytestEnabled', true, 'workspace')),
			unittestEnabled: Boolean(readConfigOrState         ('testing.unittestEnabled', false, 'workspace')),
			pytestArgs,
			testingCwd: readConfigOrState        ('testing.cwd', '', 'workspace'),
			formattingProvider,
			inlayHints: {
				variableTypes: Boolean(readConfigOrState         ('inlayHints.variableTypes', true, 'workspace')),
				functionReturnTypes: Boolean(readConfigOrState         ('inlayHints.functionReturnTypes', true, 'workspace')),
				callArgumentNames,
				pytestParameters: Boolean(readConfigOrState         ('inlayHints.pytestParameters', true, 'workspace')),
			},
			serverPath: readConfigOrState        ('server.path', '', 'global'),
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

		const firstPy = (vscode.workspace?.textDocuments ?? []).find(d => d.languageId === 'python');
		if (firstPy) {
			return { document: firstPy };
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
			// Fallback.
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
			// Fallback.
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
			// Try fallback below.
		}
		try {
			if (typeof vscode.window?.registerTreeDataProvider === 'function') {
				const disp = vscode.window.registerTreeDataProvider(viewId, provider);
				capabilities.treeViews = true;
				ownedDisposables.push(disp);
				return { registered: true, disposable: disp };
			}
		} catch {
			// Host does not support TreeViews yet.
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
		safeRegisterDebugConfigurationProvider,
		safeStartDebugging,
		dispose,
	};
}

Object.defineProperty(exports, "CONFIG_SECTION", { enumerable: true, get: () => CONFIG_SECTION });
Object.defineProperty(exports, "createSimpleEventEmitter", { enumerable: true, get: () => createSimpleEventEmitter });
Object.defineProperty(exports, "createHostRuntime", { enumerable: true, get: () => createHostRuntime });

};

__awaModules["src/refactor/pythonRefactorEngine.ts"] = function(module, exports, require) {
// Pure Python refactoring & scaffolding engine (zero external dependencies):
// - organizePythonImportsText: PEP 8 / isort grouping (__future__, stdlib, third-party, local/relative), dedup & merge
// - addTypeAnnotationsStubText: generates type annotation stubs on Python def / async def signatures
// - buildPyprojectTomlTemplate: generates clean PEP 621 pyproject.toml

const PYTHON_STDLIB_MODULES = new Set([
	'__future__', 'abc', 'aifc', 'argparse', 'array', 'ast', 'asyncio', 'atexit', 'base64',
	'bdb', 'binascii', 'bisect', 'builtins', 'bz2', 'calendar', 'cgi', 'cmath', 'cmd', 'code',
	'codecs', 'codeop', 'collections', 'colorsys', 'compileall', 'concurrent', 'configparser',
	'contextlib', 'contextvars', 'copy', 'copyreg', 'cProfile', 'csv', 'ctypes', 'curses',
	'dataclasses', 'datetime', 'dbm', 'decimal', 'difflib', 'dis', 'doctest', 'email',
	'encodings', 'enum', 'errno', 'faulthandler', 'fcntl', 'filecmp', 'fileinput', 'fnmatch',
	'fractions', 'ftplib', 'functools', 'gc', 'getopt', 'getpass', 'gettext', 'glob', 'graphlib',
	'grp', 'gzip', 'hashlib', 'heapq', 'hmac', 'html', 'http', 'idlelib', 'imaplib', 'importlib',
	'inspect', 'io', 'ipaddress', 'itertools', 'json', 'keyword', 'linecache', 'locale', 'logging',
	'lzma', 'mailbox', 'marshal', 'math', 'mimetypes', 'mmap', 'modulefinder', 'multiprocessing',
	'netrc', 'numbers', 'operator', 'optparse', 'os', 'pathlib', 'pdb', 'pickle', 'pickletools',
	'pkgutil', 'platform', 'plistlib', 'poplib', 'posix', 'posixpath', 'pprint', 'profile',
	'pstats', 'pty', 'pwd', 'py_compile', 'pyclbr', 'pydoc', 'queue', 'quopri', 'random', 're',
	'readline', 'reprlib', 'resource', 'rlcompleter', 'runpy', 'sched', 'secrets', 'select',
	'selectors', 'shelve', 'shlex', 'shutil', 'signal', 'site', 'smtplib', 'socket',
	'socketserver', 'sqlite3', 'ssl', 'stat', 'statistics', 'string', 'stringprep', 'struct',
	'subprocess', 'sys', 'sysconfig', 'syslog', 'tabnanny', 'tarfile', 'tempfile', 'termios',
	'test', 'textwrap', 'threading', 'time', 'timeit', 'tkinter', 'token', 'tokenize', 'tomllib',
	'trace', 'traceback', 'tracemalloc', 'tty', 'turtle', 'types', 'typing', 'unicodedata',
	'unittest', 'urllib', 'uuid', 'venv', 'warnings', 'wave', 'weakref', 'webbrowser', 'winreg',
	'winsound', 'wsgiref', 'xml', 'xmlrpc', 'zipapp', 'zipfile', 'zipimport', 'zlib', 'zoneinfo',
]);

                                               
	                         
 

                          
	                        
	               
	                      
	                                                     
 

function classifyPythonImportGroup(moduleName        , localPackages             )         {
	if (moduleName === '__future__') return 0;
	if (moduleName.startsWith('.')) return 3;
	const top = moduleName.split('.')[0];
	if (localPackages.has(top)) return 3;
	if (PYTHON_STDLIB_MODULES.has(top)) return 1;
	return 2;
}

function parseFromNames(rawNames        )                                                {
	const cleaned = rawNames
		.replace(/^\(/, '')
		.replace(/\)$/, '')
		.replace(/#[^\n]*/g, '');
	const results                                                = [];
	for (const part of cleaned.split(',')) {
		const trimmed = part.trim();
		if (!trimmed) continue;
		const aliasMatch = trimmed.match(/^([A-Za-z_*][\w]*)\s+as\s+([A-Za-z_][\w]*)$/);
		if (aliasMatch) {
			results.push({ name: aliasMatch[1], alias: aliasMatch[2] });
		} else {
			results.push({ name: trimmed, alias: null });
		}
	}
	return results;
}

function organizePythonImportsText(source        , options                               )         {
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const localSet = new Set(options?.localPackages ?? []);

	// Preserve leading shebang, encoding comments, blank lines, and module docstring
	let idx = 0;
	const headerLines           = [];
	while (idx < lines.length) {
		const trimmed = lines[idx].trim();
		if (trimmed === '' || trimmed.startsWith('#')) {
			headerLines.push(lines[idx]);
			idx++;
			continue;
		}
		if (trimmed.startsWith('"""') || trimmed.startsWith("'''")) {
			const delim = trimmed.slice(0, 3);
			headerLines.push(lines[idx]);
			if (trimmed.length >= 6 && trimmed.endsWith(delim)) {
				idx++;
				continue;
			}
			idx++;
			while (idx < lines.length) {
				headerLines.push(lines[idx]);
				const closed = lines[idx].includes(delim);
				idx++;
				if (closed) break;
			}
			continue;
		}
		break;
	}

	const plainImports = new Map                                                  ();
	const fromImports = new Map                                                       ();
	let scanIdx = idx;
	let lastImportEnd = idx;
	let parsedCount = 0;

	while (scanIdx < lines.length) {
		const rawLine = lines[scanIdx];
		const trimmed = rawLine.trim();
		if (trimmed === '') {
			scanIdx++;
			continue;
		}
		// Stop on indented lines or non-import statements
		if (/^\s/.test(rawLine) || (!trimmed.startsWith('import ') && !trimmed.startsWith('from '))) {
			break;
		}

		// Accumulate parenthesized or backslash-continued multi-line import
		const chunk           = [rawLine];
		let endIdx = scanIdx;
		let parenDepth = (rawLine.match(/\(/g)?.length ?? 0) - (rawLine.match(/\)/g)?.length ?? 0);
		while ((parenDepth > 0 || chunk[chunk.length - 1].trimEnd().endsWith('\\')) && endIdx + 1 < lines.length) {
			endIdx++;
			const nextLine = lines[endIdx];
			chunk.push(nextLine);
			parenDepth += (nextLine.match(/\(/g)?.length ?? 0) - (nextLine.match(/\)/g)?.length ?? 0);
		}

		const joined = chunk
			.map(l => l.replace(/#[^\n]*$/, '').replace(/\\\s*$/, '').trim())
			.join(' ')
			.trim();

		const mPlain = joined.match(/^import\s+(.+)$/);
		const mFrom = joined.match(/^from\s+(\.+[A-Za-z0-9_.]*|[A-Za-z0-9_.]+)\s+import\s+([\s\S]+)$/);

		if (mPlain) {
			const specs = mPlain[1].split(',').map(s => s.trim()).filter(Boolean);
			for (const spec of specs) {
				const aliasM = spec.match(/^([A-Za-z0-9_.]+)\s+as\s+([A-Za-z_][\w]*)$/);
				const mod = aliasM ? aliasM[1] : spec;
				const alias = aliasM ? aliasM[2] : null;
				const key = `${mod}|${alias ?? ''}`;
				if (!plainImports.has(key)) {
					plainImports.set(key, { module: mod, alias });
				}
			}
			parsedCount++;
			scanIdx = endIdx + 1;
			lastImportEnd = scanIdx;
			continue;
		}

		if (mFrom) {
			const mod = mFrom[1];
			const names = parseFromNames(mFrom[2]);
			const list = fromImports.get(mod) ?? [];
			for (const n of names) {
				if (!list.some(e => e.name === n.name && e.alias === n.alias)) {
					list.push(n);
				}
			}
			fromImports.set(mod, list);
			parsedCount++;
			scanIdx = endIdx + 1;
			lastImportEnd = scanIdx;
			continue;
		}

		break;
	}

	if (parsedCount === 0) {
		return normalized;
	}

	const entries                                                                           = [];

	for (const { module, alias } of plainImports.values()) {
		entries.push({
			group: classifyPythonImportGroup(module, localSet),
			kindRank: 0,
			module,
			line: alias ? `import ${module} as ${alias}` : `import ${module}`,
		});
	}

	for (const [module, names] of fromImports.entries()) {
		const sortedNames = [...names].sort((a, b) => a.name.localeCompare(b.name));
		const formatted = sortedNames.map(n => (n.alias ? `${n.name} as ${n.alias}` : n.name)).join(', ');
		entries.push({
			group: classifyPythonImportGroup(module, localSet),
			kindRank: 1,
			module,
			line: `from ${module} import ${formatted}`,
		});
	}

	entries.sort((a, b) => {
		if (a.group !== b.group) return a.group - b.group;
		if (a.kindRank !== b.kindRank) return a.kindRank - b.kindRank;
		return a.module.localeCompare(b.module) || a.line.localeCompare(b.line);
	});

	const groupBlocks           = [];
	let currentGroup = -1;
	let currentBlock           = [];
	for (const e of entries) {
		if (e.group !== currentGroup) {
			if (currentBlock.length > 0) groupBlocks.push(currentBlock.join('\n'));
			currentGroup = e.group;
			currentBlock = [];
		}
		currentBlock.push(e.line);
	}
	if (currentBlock.length > 0) groupBlocks.push(currentBlock.join('\n'));

	while (headerLines.length > 0 && headerLines[headerLines.length - 1].trim() === '') {
		headerLines.pop();
	}

	let restStart = lastImportEnd;
	while (restStart < lines.length && lines[restStart].trim() === '') {
		restStart++;
	}
	const restLines = lines.slice(restStart);

	const sections           = [];
	if (headerLines.length > 0) sections.push(headerLines.join('\n'));
	sections.push(groupBlocks.join('\n\n'));
	if (restLines.length > 0) sections.push(restLines.join('\n'));

	const result = sections.join('\n\n');
	return normalized.endsWith('\n') && !result.endsWith('\n') ? `${result}\n` : result;
}

function inferTypeFromDefaultValue(rawDefault        )         {
	const v = rawDefault.trim();
	if (v === 'True' || v === 'False') return 'bool';
	if (/^-?\d+$/.test(v)) return 'int';
	if (/^-?\d+\.\d+$/.test(v)) return 'float';
	if ((v.startsWith('"') && v.endsWith('"')) || (v.startsWith("'") && v.endsWith("'"))) return 'str';
	if (v === '[]') return 'list[Any]';
	if (v === '{}') return 'dict[str, Any]';
	if (v === 'None') return 'Any | None';
	return 'Any';
}

function inferReturnTypeFromBody(lines          , defLineIdx        , defIndent        , fnName        )         {
	if (fnName === '__init__') return 'None';
	let sawReturnWithValue = false;
	let sawStringReturn = false;
	let sawIntReturn = false;
	let sawBoolReturn = false;

	for (let i = defLineIdx + 1; i < lines.length; i++) {
		const line = lines[i];
		const trimmed = line.trim();
		if (!trimmed || trimmed.startsWith('#')) continue;
		const indent = line.length - line.trimStart().length;
		if (indent <= defIndent) break;

		const retMatch = trimmed.match(/^return(?:\s+(.*))?$/);
		if (retMatch) {
			const expr = retMatch[1]?.trim() ?? '';
			if (!expr || expr === 'None') continue;
			sawReturnWithValue = true;
			if (expr === 'True' || expr === 'False') sawBoolReturn = true;
			else if (/^-?\d+$/.test(expr)) sawIntReturn = true;
			else if (/^(?:f?["'])/.test(expr)) sawStringReturn = true;
		}
	}

	if (!sawReturnWithValue) return 'None';
	if (sawBoolReturn && !sawIntReturn && !sawStringReturn) return 'bool';
	if (sawIntReturn && !sawBoolReturn && !sawStringReturn) return 'int';
	if (sawStringReturn && !sawIntReturn && !sawBoolReturn) return 'str';
	return 'Any';
}

function splitTopLevelParams(rawParams        )           {
	const out           = [];
	let current = '';
	let depth = 0;
	for (const ch of rawParams) {
		if (ch === '[' || ch === '(' || ch === '{') depth++;
		else if (ch === ']' || ch === ')' || ch === '}') depth = Math.max(0, depth - 1);
		if (ch === ',' && depth === 0) {
			out.push(current);
			current = '';
		} else {
			current += ch;
		}
	}
	if (current.trim()) out.push(current);
	return out;
}

// Add type annotation stubs to a Python `def` / `async def` at or near `cursorLine` (0-based).
function addTypeAnnotationsStubText(
	source        ,
	cursorLine = 0
)                                                                               {
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const clamped = Math.max(0, Math.min(cursorLine, Math.max(0, lines.length - 1)));

	const defRe = /^(\s*)((?:async\s+)?def\s+)([A-Za-z_][\w]*)(\[[^\]]+\])?\s*\(([^)]*)\)(\s*->\s*[^:]+)?\s*:(.*)$/;

	const searchOrder           = [clamped];
	for (let d = 1; d <= 10; d++) {
		if (clamped - d >= 0) searchOrder.push(clamped - d);
	}
	for (let d = 1; d <= 5; d++) {
		if (clamped + d < lines.length) searchOrder.push(clamped + d);
	}

	let targetLine = -1;
	let match                          = null;
	for (const lineIdx of searchOrder) {
		const m = lines[lineIdx].match(defRe);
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
	const defPrefix = match[2];
	const fnName = match[3];
	const generics = match[4] ?? '';
	const rawParams = match[5] ?? '';
	const existingReturn = match[6];
	const trailing = match[7] ?? '';

	let usedAny = false;
	const params = rawParams.trim() ? splitTopLevelParams(rawParams) : [];
	const annotatedParams = params.map(raw => {
		const p = raw.trim();
		if (!p || p === 'self' || p === 'cls' || p === '/' || p === '*') {
			return p;
		}
		// Already annotated if it has `:` outside brackets
		if (/:/.test(p)) {
			return p;
		}
		const eqIdx = p.indexOf('=');
		if (eqIdx >= 0) {
			const namePart = p.slice(0, eqIdx).trim();
			const defaultPart = p.slice(eqIdx + 1).trim();
			const inferred = inferTypeFromDefaultValue(defaultPart);
			if (inferred.includes('Any')) usedAny = true;
			return `${namePart}: ${inferred} = ${defaultPart}`;
		}
		usedAny = true;
		return `${p}: Any`;
	});

	let returnAnnotation = existingReturn ?? '';
	if (!returnAnnotation) {
		const inferredRet = inferReturnTypeFromBody(lines, targetLine, indent.length, fnName);
		if (inferredRet.includes('Any')) usedAny = true;
		returnAnnotation = ` -> ${inferredRet}`;
	}

	const nextDefLine = `${indent}${defPrefix}${fnName}${generics}(${annotatedParams.join(', ')})${returnAnnotation}:${trailing}`;
	if (nextDefLine === lines[targetLine]) {
		return { text: normalized, changed: false, functionName: fnName, usedAny: false };
	}

	lines[targetLine] = nextDefLine;
	let updated = lines.join('\n');

	if (usedAny && !/\bfrom\s+typing\s+import\b[^\n]*\bAny\b/.test(updated)) {
		// Insert `from typing import Any` after shebang/docstring or at line 0
		const insertAt = updated.startsWith('#!') ? updated.indexOf('\n') + 1 : 0;
		updated = updated.slice(0, insertAt) + 'from typing import Any\n' + updated.slice(insertAt);
	}

	return { text: updated, changed: true, functionName: fnName, usedAny };
}

                                           
	              
	                 
	                     
	                        
 

function buildPyprojectTomlTemplate(options                           )         {
	const name = (options?.name || 'my-python-project').toLowerCase().replace(/[^a-z0-9_-]/g, '-');
	const version = options?.version || '0.1.0';
	const description = options?.description || 'Python project configured for AwA.Code & Pytest';
	const requiresPython = options?.requiresPython || '>=3.12';

	return [
		'[build-system]',
		'requires = ["hatchling"]',
		'build-backend = "hatchling.build"',
		'',
		'[project]',
		`name = "${name}"`,
		`version = "${version}"`,
		`description = "${description}"`,
		`requires-python = "${requiresPython}"`,
		'dependencies = []',
		'',
		'[project.optional-dependencies]',
		'dev = [',
		'    "pytest>=8.0",',
		'    "pyright>=1.1.380",',
		'    "ruff>=0.6.0",',
		'    "debugpy>=1.8.0",',
		']',
		'',
		'[tool.pytest.ini_options]',
		'minversion = "8.0"',
		'addopts = "-ra -q"',
		'testpaths = ["tests"]',
		'',
		'[tool.pyright]',
		'pythonVersion = "3.12"',
		'typeCheckingMode = "standard"',
		'',
		'[tool.ruff]',
		'line-length = 100',
		'target-version = "py312"',
		'',
	].join('\n');
}

Object.defineProperty(exports, "PYTHON_STDLIB_MODULES", { enumerable: true, get: () => PYTHON_STDLIB_MODULES });
Object.defineProperty(exports, "organizePythonImportsText", { enumerable: true, get: () => organizePythonImportsText });
Object.defineProperty(exports, "addTypeAnnotationsStubText", { enumerable: true, get: () => addTypeAnnotationsStubText });
Object.defineProperty(exports, "buildPyprojectTomlTemplate", { enumerable: true, get: () => buildPyprojectTomlTemplate });

};

__awaModules["src/server/pythonToolingDetector.ts"] = function(module, exports, require) {
// Read-only Python tooling detector (python3, active venv, pyright-langserver, debugpy, pytest, ruff, black).
// Never modifies user environments or global packages.

const { execFileSync } = __awaRequire("node:child_process");
const { existsSync, statSync } = __awaRequire("node:fs");
const { homedir } = __awaRequire("node:os");
const { delimiter, dirname, join, resolve } = __awaRequire("node:path");
                                                                                   
                                                                     

                                     
	                   
	                    
	                       
	                                                                                            
 

                                      
	                          
	             
	                           
	             
		                
		                    
		                    
	  
	                            
	                            
	                           
	                         
	                          
 

                                     
	                                                  
	                             
	            
		                
		                         
		                                 
		                        
		                      
		                         
	  
	                          
	                       
 

function isFile(filePath        )          {
	try {
		return existsSync(filePath) && statSync(filePath).isFile();
	} catch {
		return false;
	}
}

function searchPath(executableNames          )                {
	for (const dir of (process.env.PATH ?? '').split(delimiter).filter(Boolean)) {
		for (const name of executableNames) {
			const candidate = join(dir, name);
			if (isFile(candidate)) return candidate;
		}
	}
	return null;
}

function safeExecFirstLine(exe        , args          , timeoutMs = 4000)                {
	try {
		const out = execFileSync(exe, args, {
			encoding: 'utf8',
			timeout: timeoutMs,
			stdio: ['ignore', 'pipe', 'pipe'],
		}).trim();
		const first = out.split(/\r?\n/)[0]?.trim() ?? '';
		return first || null;
	} catch {
		return null;
	}
}

function exeNames(base        )           {
	return process.platform === 'win32' ? [`${base}.exe`, `${base}.cmd`, base] : [base];
}

function detectCliTool(
	baseName        ,
	versionArgs          ,
	options                                                                                   
)                     {
	if (options?.configuredPath && options.configuredPath.trim()) {
		const abs = resolve(options.configuredPath.trim());
		if (isFile(abs)) {
			return {
				available: true,
				path: abs,
				version: safeExecFirstLine(abs, versionArgs),
				source: 'config',
			};
		}
	}

	const names = exeNames(baseName);
	if (options?.venvBinDir) {
		for (const name of names) {
			const venvCandidate = join(options.venvBinDir, name);
			if (isFile(venvCandidate)) {
				return {
					available: true,
					path: venvCandidate,
					version: safeExecFirstLine(venvCandidate, versionArgs),
					source: 'active-venv',
				};
			}
		}
	}

	const fromPath = searchPath(names);
	if (fromPath) {
		return {
			available: true,
			path: fromPath,
			version: safeExecFirstLine(fromPath, versionArgs),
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
					version: safeExecFirstLine(candidate, versionArgs),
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

function detectPythonModule(pythonPath               , moduleName        )                     {
	if (!pythonPath || !isFile(pythonPath)) {
		return { available: false, path: null, version: null, source: 'not-found' };
	}
	const out = safeExecFirstLine(pythonPath, [
		'-c',
		`import ${moduleName}; print(getattr(${moduleName}, '__version__', 'installed'))`,
	]);
	if (out) {
		return {
			available: true,
			path: pythonPath,
			version: out,
			source: 'python-module',
		};
	}
	return { available: false, path: null, version: null, source: 'not-found' };
}

function detectPythonTooling(
	settings                                   ,
	workspace                                 
)                      {
	const active = workspace?.activeInterpreter ?? null;
	const activeExe = active?.path && isFile(active.path) ? active.path : null;
	const systemPython = activeExe
		? {
			available: true,
			path: activeExe,
			version: active?.version ?? safeExecFirstLine(activeExe, ['--version']),
			source: (active?.isVirtualEnv ? 'active-venv' : 'path')                                ,
		}
		: detectCliTool('python3', ['--version'], { configuredPath: settings?.defaultInterpreterPath !== 'python3' ? settings?.defaultInterpreterPath : undefined });

	const venvBinDir = active?.isVirtualEnv && activeExe ? dirname(activeExe) : null;

	const pyright = detectCliTool('pyright-langserver', ['--version'], {
		configuredPath: settings?.serverPath,
		venvBinDir,
		checkAwaTools: true,
	});

	const pytestCli = detectCliTool('pytest', ['--version'], { venvBinDir });
	const pytest = pytestCli.available ? pytestCli : detectPythonModule(systemPython.path, 'pytest');
	const debugpy = detectPythonModule(systemPython.path, 'debugpy');
	const ruff = detectCliTool('ruff', ['--version'], { venvBinDir });
	const black = detectCliTool('black', ['--version'], { venvBinDir });

	return {
		platform: process.platform,
		arch: process.arch,
		python: systemPython,
		activeVenv: {
			active: Boolean(active?.isVirtualEnv),
			name: active?.isVirtualEnv ? active.envName : null,
			path: active?.isVirtualEnv ? active.envDir : null,
		},
		pyright,
		debugpy,
		pytest,
		ruff,
		black,
	};
}

function buildPythonDoctorReport(
	tooling                     ,
	workspace                                
)                     {
	const recommendations           = [];

	if (!tooling.python.available) {
		recommendations.push('Install Python 3.12+ (https://www.python.org) or configure awacode.python.defaultInterpreterPath.');
	}
	if (!tooling.activeVenv.active) {
		recommendations.push('Create a project virtual environment (`.venv`) via "Create Virtual Environment" to isolate dependencies.');
	}
	if (!tooling.pyright.available) {
		recommendations.push('Install `pyright` (`npm i -g pyright` or `pip install pyright`) so `pyright-langserver --stdio` provides full LSP IntelliSense.');
	}
	if (!tooling.pytest.available) {
		recommendations.push('Install `pytest` (`pip install pytest`) for rich test discovery & execution.');
	}
	if (!tooling.debugpy.available) {
		recommendations.push('Install `debugpy` (`pip install debugpy`) to enable `awa-debugpy` interactive debugging.');
	}
	if (!tooling.ruff.available && !tooling.black.available) {
		recommendations.push('Install `ruff` (`pip install ruff`) or `black` for fast linting and formatting.');
	}

	const health                               = !tooling.python.available
		? 'missing-python'
		: (!tooling.pyright.available || !tooling.pytest.available)
			? 'degraded'
			: 'healthy';

	const summaryLines           = [
		`AwA Python Doctor — status: ${health.toUpperCase()} (${tooling.platform}/${tooling.arch})`,
		`  python: ${tooling.python.available ? `${tooling.python.version ?? 'ok'} (${tooling.python.path})` : 'not found'}`,
		`  active venv: ${tooling.activeVenv.active ? `${tooling.activeVenv.name} (${tooling.activeVenv.path})` : 'none (using system interpreter)'}`,
		`  pyright-langserver: ${tooling.pyright.available ? `${tooling.pyright.version ?? 'ok'} (${tooling.pyright.path})` : 'not found'}`,
		`  debugpy: ${tooling.debugpy.available ? `${tooling.debugpy.version ?? 'ok'} (${tooling.debugpy.path})` : 'not found'}`,
		`  pytest: ${tooling.pytest.available ? `${tooling.pytest.version ?? 'ok'} (${tooling.pytest.path})` : 'not found'}`,
		`  ruff: ${tooling.ruff.available ? `${tooling.ruff.version ?? 'ok'} (${tooling.ruff.path})` : 'not found'}`,
		`  black: ${tooling.black.available ? `${tooling.black.version ?? 'ok'} (${tooling.black.path})` : 'not found'}`,
		`  workspace: ${(workspace?.interpreters.length ?? 0)} interpreter(s), ${(workspace?.dependencies.length ?? 0)} dependency(ies), pyproject=${workspace?.pyproject ? 'yes' : 'no'}`,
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
			interpreterCount: workspace?.interpreters.length ?? 0,
			activeInterpreter: workspace?.activeInterpreter?.path ?? null,
			dependencyCount: workspace?.dependencies.length ?? 0,
			hasPyproject: Boolean(workspace?.pyproject),
			requirementFiles: workspace?.requirementFiles.length ?? 0,
		},
		recommendations,
		summaryLines,
	};
}

Object.defineProperty(exports, "detectPythonTooling", { enumerable: true, get: () => detectPythonTooling });
Object.defineProperty(exports, "buildPythonDoctorReport", { enumerable: true, get: () => buildPythonDoctorReport });

};

__awaModules["src/testing/pythonTestDiscovery.ts"] = function(module, exports, require) {
// Multi-framework Python test discovery (pytest & unittest) + stateful PythonTestManager.
// Discovers `def test_*`, `async def test_*`, `class Test*`, `unittest.TestCase` subclasses,
// and `@pytest.mark.parametrize` decorators with exact 1-based line numbers.

const { spawnSync } = __awaRequire("node:child_process");
const { existsSync, readdirSync, readFileSync, statSync } = __awaRequire("node:fs");
const { basename, join, relative, resolve } = __awaRequire("node:path");
                                                                                
                                                         
                                                                  

                                                        
                                                                          

                                       
	           
	               
	             
	                         
	                 
	                     
	                                                     
	                 
	                        
	                          
	                               
 

                                            
	             
	                 
	                     
	             
	                               
	                              
 

                                           
	                 
	                     
	                                     
	                                      
	                                 
 

                                            
	                                  
	                   
 

                                       
	            
	                               
	                
	                 
	               
	               
	                
	               
	               
	                    
 

const SKIP_DIRS = new Set([
	'.git',
	'.venv',
	'venv',
	'env',
	'.env',
	'__pycache__',
	'.pytest_cache',
	'.mypy_cache',
	'.ruff_cache',
	'node_modules',
	'dist',
	'build',
	'.tox',
]);

function isPythonTestFileName(fileName        , relPosix        )          {
	if (!fileName.endsWith('.py')) return false;
	if (/^test_.*\.py$/i.test(fileName) || /.*_test\.py$/i.test(fileName)) return true;
	if (/(?:^|\/)tests\/.*\.py$/i.test(relPosix) && fileName !== '__init__.py' && fileName !== 'conftest.py') {
		return true;
	}
	return false;
}

function discoverPythonTestsInSource(
	source        ,
	filePath        ,
	workspaceRoot         
)                           {
	const absPath = resolve(filePath);
	const relPath = workspaceRoot
		? relative(resolve(workspaceRoot), absPath).replace(/\\/g, '/')
		: basename(absPath);
	const lines = source.replace(/\r\n/g, '\n').split('\n');

	const classes                              = [];
	const topLevelTests                         = [];
	const allTests                         = [];

	let activeClass                                                             = null;
	let pendingParametrize           = [];
	let pendingDecoratorIndent = -1;

	const classRe = /^(\s*)class\s+([A-Za-z_][\w]*)(?:\s*\(([^)]*)\))?\s*:/;
	const defRe = /^(\s*)(async\s+)?def\s+(test_[A-Za-z0-9_]*)\s*\(/;
	const paramRe = /^(\s*)@pytest\.mark\.parametrize\s*\((.*)$/;

	for (let i = 0; i < lines.length; i++) {
		const rawLine = lines[i];
		const trimmed = rawLine.trim();
		const lineNum = i + 1;

		if (!trimmed || trimmed.startsWith('#')) continue;
		const indent = rawLine.length - rawLine.trimStart().length;

		// Close active class when dedenting back to or below its indent level
		if (activeClass && indent <= activeClass.indent) {
			activeClass = null;
		}

		// Reset stale pending decorators if we encounter non-decorator non-def code
		if (pendingParametrize.length > 0 && !trimmed.startsWith('@') && !defRe.test(rawLine)) {
			if (indent <= pendingDecoratorIndent) {
				pendingParametrize = [];
				pendingDecoratorIndent = -1;
			}
		}

		const mParam = rawLine.match(paramRe);
		if (mParam) {
			let argText = mParam[2].trim();
			// Check first quoted argument on same or next line
			let argMatch = argText.match(/^["']([^"']+)["']/) ?? argText.match(/^\(\s*["']([^"']+)["']/);
			if (!argMatch && i + 1 < lines.length) {
				argMatch = lines[i + 1].trim().match(/^[\(\[]?\s*["']([^"']+)["']/);
			}
			pendingParametrize.push(argMatch ? argMatch[1] : 'parametrized');
			pendingDecoratorIndent = indent;
			continue;
		}

		if (trimmed.startsWith('@')) {
			// Preserve pendingParametrize across stacked decorators
			continue;
		}

		const mClass = rawLine.match(classRe);
		if (mClass) {
			const clsName = mClass[2];
			const bases = mClass[3] ?? '';
			const isUnittest = /\b(?:unittest\.)?TestCase\b/.test(bases);
			const isPytestClass = clsName.startsWith('Test');
			if (isUnittest || isPytestClass) {
				const clsInfo                            = {
					name: clsName,
					filePath: absPath,
					relativePath: relPath,
					line: lineNum,
					framework: isUnittest ? 'unittest' : 'pytest',
					tests: [],
				};
				classes.push(clsInfo);
				activeClass = { info: clsInfo, indent };
			} else {
				activeClass = null;
			}
			pendingParametrize = [];
			pendingDecoratorIndent = -1;
			continue;
		}

		const mDef = rawLine.match(defRe);
		if (mDef) {
			const isAsync = Boolean(mDef[2]);
			const fnName = mDef[3];
			const inClass = activeClass && indent > activeClass.indent ? activeClass.info : null;
			const framework                      = inClass ? inClass.framework : 'pytest';
			const nodeId = inClass ? `${relPath}::${inClass.name}::${fnName}` : `${relPath}::${fnName}`;

			const testObj                       = {
				id: nodeId,
				nodeId,
				name: fnName,
				className: inClass ? inClass.name : null,
				filePath: absPath,
				relativePath: relPath,
				line: lineNum,
				isAsync,
				isParametrized: pendingParametrize.length > 0,
				parametrizeArgs: [...pendingParametrize],
				framework,
			};

			allTests.push(testObj);
			if (inClass) {
				inClass.tests.push(testObj);
			} else {
				topLevelTests.push(testObj);
			}
			pendingParametrize = [];
			pendingDecoratorIndent = -1;
		}
	}

	return {
		filePath: absPath,
		relativePath: relPath,
		classes,
		topLevelTests,
		allTests,
	};
}

function collectPythonTestFiles(root        , dir        , depth        , maxDepth        , out          )       {
	if (depth > maxDepth) return;
	let names          ;
	try {
		names = readdirSync(dir).sort();
	} catch {
		return;
	}
	for (const name of names) {
		if (SKIP_DIRS.has(name)) continue;
		const full = join(dir, name);
		try {
			const st = statSync(full);
			if (st.isDirectory()) {
				if (!name.startsWith('.')) {
					collectPythonTestFiles(root, full, depth + 1, maxDepth, out);
				}
			} else if (st.isFile()) {
				const rel = relative(root, full).replace(/\\/g, '/');
				if (isPythonTestFileName(name, rel)) {
					out.push(full);
				}
			}
		} catch {
			// Skip unreadable entries.
		}
	}
}

function discoverPythonTestsInWorkspace(roots          , maxDepth = 5)                            {
	const files                             = [];
	let totalTests = 0;

	for (const root of roots) {
		const absRoot = resolve(root);
		if (!existsSync(absRoot)) continue;
		const candidates           = [];
		collectPythonTestFiles(absRoot, absRoot, 0, maxDepth, candidates);
		for (const f of candidates) {
			try {
				const parsed = discoverPythonTestsInSource(readFileSync(f, 'utf8'), f, absRoot);
				if (parsed.allTests.length > 0) {
					files.push(parsed);
					totalTests += parsed.allTests.length;
				}
			} catch {
				// Skip unreadable file.
			}
		}
	}

	return { files, totalTests };
}

function findPythonTestAtLine(testFile                          , oneBasedLine        )                              {
	let best                              = null;
	for (const t of testFile.allTests) {
		if (t.line <= oneBasedLine) {
			best = t;
		} else {
			break;
		}
	}
	return best ?? testFile.allTests[0] ?? null;
}

function parsePytestOutput(output        )   
	               
	               
	                
	                                             
  {
	const nodeOutcomes = new Map                           ();
	let passed = 0;
	let failed = 0;
	let skipped = 0;

	for (const line of output.replace(/\r\n/g, '\n').split('\n')) {
		const mNode = line.match(/^([^\s]+::[^\s]+?)(?:\[[^\]]*\])?\s+(PASSED|FAILED|ERROR|SKIPPED|XFAIL)\b/);
		if (mNode) {
			const id = mNode[1];
			const status = mNode[2];
			if (status === 'PASSED') nodeOutcomes.set(id, 'passed');
			else if (status === 'FAILED' || status === 'ERROR') nodeOutcomes.set(id, 'failed');
			else nodeOutcomes.set(id, 'skipped');
		}
	}

	const summaryMatch = output.match(/=+\s*([^=]+?)\s+in\s+[\d.]+s\s*=+/);
	if (summaryMatch) {
		const body = summaryMatch[1];
		const pM = body.match(/(\d+)\s+passed/);
		const fM = body.match(/(\d+)\s+(?:failed|error)/);
		const sM = body.match(/(\d+)\s+skipped/);
		if (pM) passed = Number(pM[1]);
		if (fM) failed = Number(fM[1]);
		if (sM) skipped = Number(sM[1]);
	} else {
		for (const st of nodeOutcomes.values()) {
			if (st === 'passed') passed++;
			else if (st === 'failed') failed++;
			else if (st === 'skipped') skipped++;
		}
	}

	return { passed, failed, skipped, nodeOutcomes };
}

function parseUnittestOutput(output        )                                                      {
	const ranMatch = output.match(/Ran\s+(\d+)\s+tests?\s+in\s+[\d.]+s/);
	const total = ranMatch ? Number(ranMatch[1]) : 0;
	let failed = 0;
	let skipped = 0;
	const failMatch = output.match(/failures=(\d+)/);
	const errMatch = output.match(/errors=(\d+)/);
	const skipMatch = output.match(/skipped=(\d+)/);
	if (failMatch) failed += Number(failMatch[1]);
	if (errMatch) failed += Number(errMatch[1]);
	if (skipMatch) skipped += Number(skipMatch[1]);
	const passed = Math.max(0, total - failed - skipped);
	return { passed, failed, skipped };
}

class PythonTestManager {
	                 runtime             ;
	                 workspaceModel                      ;
	                 emitter                    ;
	                onDidChangeTests             ;

	        lastDiscovery                            = { files: [], totalTests: 0 };
	                 outcomes = new Map                           ();

	constructor(runtime             , workspaceModel                      ) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.emitter = runtime.createEventEmitter      ();
		this.onDidChangeTests = this.emitter.event;
	}

	       getDiscovery()                            {
		return this.lastDiscovery;
	}

	       getOutcome(nodeId        )                    {
		return this.outcomes.get(nodeId) ?? 'unrun';
	}

	       setOutcome(nodeId        , outcome                   )       {
		this.outcomes.set(nodeId, outcome);
		this.emitter.fire(undefined);
	}

	       getFailedNodeIds()           {
		const failed           = [];
		for (const [id, st] of this.outcomes.entries()) {
			if (st === 'failed') failed.push(id);
		}
		return failed;
	}

	       discoverWorkspaceTests()                            {
		const roots = this.runtime.getWorkspaceRoots();
		this.lastDiscovery = discoverPythonTestsInWorkspace(roots);
		this.emitter.fire(undefined);
		return this.lastDiscovery;
	}

	       runTests(options                                                          )                       {
		const settings = this.runtime.getSettings();
		const snap = this.workspaceModel.getSnapshot() ?? this.workspaceModel.scan(this.runtime.getWorkspaceRoots(), {
			workspaceState: this.runtime.context.workspaceState,
			defaultInterpreterPath: settings.defaultInterpreterPath,
		});

		const pythonExe = snap.activeInterpreter?.path ?? settings.defaultInterpreterPath ?? 'python3';
		const cwd = settings.testingCwd ? resolve(settings.testingCwd) : (snap.roots[0] ?? process.cwd());
		const framework                      = options?.framework
			?? (settings.unittestEnabled && !settings.pytestEnabled ? 'unittest' : 'pytest');

		const args = framework === 'pytest'
			? ['-m', 'pytest', '-v', ...settings.pytestArgs, ...(options?.nodeIds ?? [])]
			: ['-m', 'unittest', 'discover', '-v'];

		const proc = spawnSync(pythonExe, args, {
			cwd,
			encoding: 'utf8',
			timeout: 60_000,
			stdio: ['ignore', 'pipe', 'pipe'],
		});

		const exitCode = typeof proc.status === 'number' ? proc.status : 1;
		const ok = !proc.error && exitCode === 0;
		const stdout = typeof proc.stdout === 'string' ? proc.stdout : '';
		const stderr = typeof proc.stderr === 'string'
			? proc.stderr
			: (proc.error ? proc.error.message : '');

		const combined = `${stdout}\n${stderr}`;
		let passed = 0;
		let failed = 0;
		let skipped = 0;
		const failedIds           = [];

		if (framework === 'pytest') {
			const parsed = parsePytestOutput(combined);
			passed = parsed.passed;
			failed = parsed.failed;
			skipped = parsed.skipped;
			for (const [id, status] of parsed.nodeOutcomes.entries()) {
				this.outcomes.set(id, status);
				if (status === 'failed') failedIds.push(id);
			}
		} else {
			const parsed = parseUnittestOutput(combined);
			passed = parsed.passed;
			failed = parsed.failed;
			skipped = parsed.skipped;
			// Mark discovered tests when unittest ran cleanly
			if (ok && passed > 0) {
				for (const f of this.lastDiscovery.files) {
					for (const t of f.allTests) {
						this.outcomes.set(t.nodeId, 'passed');
					}
				}
			}
		}

		this.emitter.fire(undefined);

		return {
			ok,
			framework,
			command: [pythonExe, ...args].join(' '),
			exitCode,
			passed,
			failed,
			skipped,
			stdout,
			stderr,
			failedIds,
		};
	}
}

Object.defineProperty(exports, "discoverPythonTestsInSource", { enumerable: true, get: () => discoverPythonTestsInSource });
Object.defineProperty(exports, "discoverPythonTestsInWorkspace", { enumerable: true, get: () => discoverPythonTestsInWorkspace });
Object.defineProperty(exports, "findPythonTestAtLine", { enumerable: true, get: () => findPythonTestAtLine });
Object.defineProperty(exports, "parsePytestOutput", { enumerable: true, get: () => parsePytestOutput });
Object.defineProperty(exports, "parseUnittestOutput", { enumerable: true, get: () => parseUnittestOutput });
Object.defineProperty(exports, "PythonTestManager", { enumerable: true, get: () => PythonTestManager });

};

__awaModules["src/views/environmentsTreeProvider.ts"] = function(module, exports, require) {
// Explorer TreeView (`awacode.python.environments`, "Python 环境与依赖"):
// Displays discovered Python interpreters/virtual environments (with active marker + click-to-select)
// and project dependencies parsed from pyproject.toml & requirements*.txt.

const { basename } = __awaRequire("node:path");
             
	                     
	                      
	                     
	                        
                                             
                                                         
                                                                                                                    

                               
	              
	           
	                                           
	              
	              
 

                                  
	                    
	           
	                                   
	                  
 

                                 
	                   
	           
	                                 
 

                               
	              
	           
	                
 

                                                                                               

class PythonEnvironmentsTreeProvider                                                {
	                 runtime             ;
	                 workspaceModel                      ;
	                 emitter                                                           ;
	                onDidChangeTreeData                                                    ;

	constructor(runtime             , workspaceModel                      ) {
		this.runtime = runtime;
		this.workspaceModel = workspaceModel;
		this.emitter = runtime.createEventEmitter                                             ();
		this.onDidChangeTreeData = this.emitter.event;
	}

	       refresh()                          {
		const settings = this.runtime.getSettings();
		const snap = this.workspaceModel.scan(this.runtime.getWorkspaceRoots(), {
			workspaceState: this.runtime.context.workspaceState,
			defaultInterpreterPath: settings.defaultInterpreterPath,
		});
		this.emitter.fire(undefined);
		return snap;
	}

	       getTreeItem(element                   )           {
		const collapsible = this.runtime.vscode.TreeItemCollapsibleState ?? { None: 0, Collapsed: 1, Expanded: 2 };

		if (element.kind === 'group') {
			const item = this.runtime.createTreeItem(element.label, collapsible.Expanded);
			item.id = element.id;
			item.description = `${element.count}`;
			item.contextValue = element.groupKind === 'interpreters' ? 'awaPythonInterpretersGroup' : 'awaPythonDependenciesGroup';
			item.iconPath = this.runtime.createThemeIcon(element.groupKind === 'interpreters' ? 'vm' : 'library');
			return item;
		}

		if (element.kind === 'interpreter') {
			const label = element.isActive ? `★ ${element.interpreter.displayLabel}` : element.interpreter.displayLabel;
			const item = this.runtime.createTreeItem(label, collapsible.None);
			item.id = element.id;
			item.description = `${element.interpreter.kind} · ${element.interpreter.path}`;
			item.tooltip = `${element.interpreter.displayLabel}\nKind: ${element.interpreter.kind}\nPath: ${element.interpreter.path}${element.isActive ? '\n(Active Interpreter)' : ''}`;
			item.contextValue = 'awaPythonInterpreter';
			item.iconPath = this.runtime.createThemeIcon(element.isActive ? 'check' : 'terminal-python');
			item.command = {
				command: 'awacode.python.selectInterpreter',
				title: 'Select Interpreter',
				arguments: [element.interpreter.path],
			};
			return item;
		}

		if (element.kind === 'dependency') {
			const extrasStr = element.dependency.extras.length > 0 ? `[${element.dependency.extras.join(',')}]` : '';
			const item = this.runtime.createTreeItem(`${element.dependency.name}${extrasStr}`, collapsible.None);
			item.id = element.id;
			item.description = `${element.dependency.specifier || '*'} · ${element.dependency.group}`;
			item.tooltip = `${element.dependency.name}${extrasStr} ${element.dependency.specifier}\nGroup: ${element.dependency.group}\nSource: ${basename(element.dependency.sourceFile)}`;
			item.contextValue = 'awaPythonDependency';
			item.iconPath = this.runtime.createThemeIcon('package');
			return item;
		}

		const item = this.runtime.createTreeItem(element.message, collapsible.None);
		item.id = element.id;
		item.contextValue = 'awaPythonEmpty';
		item.iconPath = this.runtime.createThemeIcon('info');
		return item;
	}

	       getChildren(element                    )                      {
		const snap = this.workspaceModel.getSnapshot() ?? this.refresh();

		if (!element) {
			return [
				{
					kind: 'group',
					id: 'group:interpreters',
					groupKind: 'interpreters',
					label: '解释器与虚拟环境 (Interpreters)',
					count: snap.interpreters.length,
				},
				{
					kind: 'group',
					id: 'group:dependencies',
					groupKind: 'dependencies',
					label: '项目依赖 (Dependencies)',
					count: snap.dependencies.length,
				},
			];
		}

		if (element.kind === 'group' && element.groupKind === 'interpreters') {
			if (snap.interpreters.length === 0) {
				return [{ kind: 'empty', id: 'empty:interpreters', message: '未检测到 Python 解释器' }];
			}
			const activePath = snap.activeInterpreter?.path ?? '';
			return snap.interpreters.map(interp => ({
				kind: 'interpreter',
				id: `interp:${interp.id}`,
				interpreter: interp,
				isActive: interp.path === activePath,
			}));
		}

		if (element.kind === 'group' && element.groupKind === 'dependencies') {
			if (snap.dependencies.length === 0) {
				return [{ kind: 'empty', id: 'empty:dependencies', message: '无 pyproject.toml 或 requirements.txt 依赖' }];
			}
			return snap.dependencies.map((dep, idx) => ({
				kind: 'dependency',
				id: `dep:${dep.group}:${dep.name}:${idx}`,
				dependency: dep,
			}));
		}

		return [];
	}
}

function registerPythonEnvironmentsView(
	runtime             ,
	workspaceModel                      
)                                                                                                                                 {
	const provider = new PythonEnvironmentsTreeProvider(runtime, workspaceModel);
	const reg = runtime.safeRegisterTreeView('awacode.python.environments', provider, true);
	return { provider, ...reg };
}

Object.defineProperty(exports, "PythonEnvironmentsTreeProvider", { enumerable: true, get: () => PythonEnvironmentsTreeProvider });
Object.defineProperty(exports, "registerPythonEnvironmentsView", { enumerable: true, get: () => registerPythonEnvironmentsView });

};

__awaModules["src/views/pythonTestExplorerProvider.ts"] = function(module, exports, require) {
// Activity Bar Test Explorer (`awacode.python.testExplorer`, "Python 测试资源管理器"):
// Displays File -> Class (optional) -> Test Function/Method with parametrize badges,
// live pass/fail/unrun ThemeIcons, and click-to-jump navigation.

                                                         
                                                                                                                    
             
	                     
	                          
	                         
	                  
	                  
                                           

                                 
	             
	           
	                               
 

                                  
	              
	           
	                               
 

                                     
	             
	           
	                           
	                           
 

                                  
	              
	           
	                
 

                                                                                                         

class PythonTestExplorerProvider                                                 {
	                 runtime             ;
	                 testManager                   ;
	                 emitter                                                            ;
	                onDidChangeTreeData                                                     ;

	constructor(runtime             , testManager                   ) {
		this.runtime = runtime;
		this.testManager = testManager;
		this.emitter = runtime.createEventEmitter                                              ();
		this.onDidChangeTreeData = this.emitter.event;

		const sub = this.testManager.onDidChangeTests(() => {
			this.emitter.fire(undefined);
		});
		runtime.context.subscriptions.push(sub);
	}

	       refresh()       {
		this.testManager.discoverWorkspaceTests();
		this.emitter.fire(undefined);
	}

	       getTreeItem(element                    )           {
		const collapsible = this.runtime.vscode.TreeItemCollapsibleState ?? { None: 0, Collapsed: 1, Expanded: 2 };

		if (element.kind === 'empty') {
			const item = this.runtime.createTreeItem(element.message, collapsible.None);
			item.id = element.id;
			item.contextValue = 'awaPythonTestEmpty';
			item.iconPath = this.runtime.createThemeIcon('beaker');
			return item;
		}

		if (element.kind === 'file') {
			const item = this.runtime.createTreeItem(element.file.relativePath, collapsible.Expanded);
			item.id = element.id;
			item.description = `${element.file.allTests.length} tests`;
			item.tooltip = element.file.filePath;
			item.contextValue = 'awaPythonTestFile';
			item.iconPath = this.runtime.createThemeIcon('file-code');
			return item;
		}

		if (element.kind === 'class') {
			const item = this.runtime.createTreeItem(element.cls.name, collapsible.Expanded);
			item.id = element.id;
			item.description = `${element.cls.framework} · ${element.cls.tests.length} tests`;
			item.tooltip = `${element.cls.relativePath}:${element.cls.line}`;
			item.contextValue = 'awaPythonTestClass';
			item.iconPath = this.runtime.createThemeIcon('symbol-class');
			item.command = {
				command: 'awacode.python.goToTest',
				title: 'Go to Test Class',
				arguments: [{ filePath: element.cls.filePath, line: element.cls.line }],
			};
			return item;
		}

		const t = element.test;
		const badges           = [];
		if (t.isAsync) badges.push('async');
		if (t.isParametrized) badges.push(`parametrize(${t.parametrizeArgs.join(', ')})`);
		badges.push(`L${t.line}`);

		const item = this.runtime.createTreeItem(t.name, collapsible.None);
		item.id = element.id;
		item.description = badges.join(' · ');
		item.tooltip = `${t.nodeId}\nFramework: ${t.framework}\nLine: ${t.line}\nStatus: ${element.outcome}`;
		item.contextValue = 'awaPythonTestFunction';
		item.iconPath = this.pickOutcomeIcon(element.outcome);
		item.command = {
			command: 'awacode.python.goToTest',
			title: 'Go to Test',
			arguments: [t],
		};
		return item;
	}

	        pickOutcomeIcon(outcome                   ) {
		if (outcome === 'passed') return this.runtime.createThemeIcon('pass', 'testing.iconPassed');
		if (outcome === 'failed') return this.runtime.createThemeIcon('error', 'testing.iconFailed');
		if (outcome === 'skipped') return this.runtime.createThemeIcon('debug-step-over', 'testing.iconSkipped');
		return this.runtime.createThemeIcon('beaker');
	}

	       getChildren(element                     )                       {
		const discovery = this.testManager.getDiscovery();

		if (!element) {
			if (discovery.files.length === 0) {
				return [
					{
						kind: 'empty',
						id: 'empty:python-tests',
						message: '未发现 Python 测试 (No pytest/unittest tests found)',
					},
				];
			}
			return discovery.files.map(file => ({
				kind: 'file',
				id: `pyfile:${file.filePath}`,
				file,
			}));
		}

		if (element.kind === 'file') {
			const nodes                       = [];
			for (const cls of element.file.classes) {
				nodes.push({
					kind: 'class',
					id: `pycls:${cls.filePath}:${cls.name}`,
					cls,
				});
			}
			for (const t of element.file.topLevelTests) {
				nodes.push({
					kind: 'test',
					id: `pytest:${t.nodeId}`,
					test: t,
					outcome: this.testManager.getOutcome(t.nodeId),
				});
			}
			return nodes;
		}

		if (element.kind === 'class') {
			return element.cls.tests.map(t => ({
				kind: 'test',
				id: `pytest:${t.nodeId}`,
				test: t,
				outcome: this.testManager.getOutcome(t.nodeId),
			}));
		}

		return [];
	}
}

function registerPythonTestExplorerView(
	runtime             ,
	testManager                   
)                                                                                                                              {
	const provider = new PythonTestExplorerProvider(runtime, testManager);
	const reg = runtime.safeRegisterTreeView('awacode.python.testExplorer', provider, true);
	return { provider, ...reg };
}

Object.defineProperty(exports, "PythonTestExplorerProvider", { enumerable: true, get: () => PythonTestExplorerProvider });
Object.defineProperty(exports, "registerPythonTestExplorerView", { enumerable: true, get: () => registerPythonTestExplorerView });

};

__awaModules["src/views/statusBarManager.ts"] = function(module, exports, require) {
// Live Status Bar Manager for AwA Python & Pytest:
// - Active interpreter badge: "Python 3.x (.venv)" -> awacode.python.selectInterpreter
// - Doctor health badge: "Python Doctor ✓" / "Python Doctor ⚠" -> awacode.python.doctor

                                                                                   
                                                         
                                                            
                                                                             

                                          
	                      
	                        
	                   
	                               
	                                                       
 

class PythonStatusBarManager {
	                 runtime             ;
	                 interpreterItem                           ;
	                 doctorItem                           ;

	        interpreterText = 'Python (未选择)';
	        interpreterPath                = null;
	        doctorText = 'Python Doctor';
	        doctorHealth                                           = 'unknown';

	constructor(runtime             ) {
		this.runtime = runtime;
		const left = runtime.vscode.StatusBarAlignment?.Left ?? 1;

		this.interpreterItem = runtime.safeCreateStatusBarItem(left, 96);
		if (this.interpreterItem) {
			this.interpreterItem.command = 'awacode.python.selectInterpreter';
			this.interpreterItem.tooltip = '当前 Python 解释器 — 点击切换 (Select Python Interpreter)';
		}

		this.doctorItem = runtime.safeCreateStatusBarItem(left, 95);
		if (this.doctorItem) {
			this.doctorItem.command = 'awacode.python.doctor';
			this.doctorItem.tooltip = '运行 Python 环境诊断 (Run Python Doctor)';
		}

		this.renderAll();
	}

	       updateFromWorkspace(snapshot                                )       {
		const active = snapshot?.activeInterpreter ?? null;
		if (active) {
			this.interpreterText = active.displayLabel;
			this.interpreterPath = active.path;
			if (this.interpreterItem) {
				this.interpreterItem.tooltip = `${active.displayLabel}\nPath: ${active.path}\nClick to switch interpreter`;
			}
		} else {
			this.interpreterText = 'Python (未检测到)';
			this.interpreterPath = null;
		}
		this.renderAll();
	}

	       updateFromDoctor(report                    )       {
		this.doctorHealth = report.health;
		if (report.health === 'healthy') {
			this.doctorText = 'Python Doctor ✓';
		} else if (report.health === 'degraded') {
			this.doctorText = `Python Doctor ⚠ ${report.recommendations.length}`;
		} else {
			this.doctorText = 'Python Doctor ⊗';
		}
		this.renderAll();
	}

	        renderAll()       {
		try {
			if (this.interpreterItem) {
				this.interpreterItem.text = this.interpreterText;
				this.interpreterItem.show();
			}
			if (this.doctorItem) {
				this.doctorItem.text = this.doctorText;
				if (this.doctorHealth === 'missing-python') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.errorBackground');
				} else if (this.doctorHealth === 'degraded') {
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

	       getSnapshot()                          {
		const attachedCount = [this.interpreterItem, this.doctorItem].filter(Boolean).length;
		return {
			attachedCount,
			interpreterText: this.interpreterText,
			doctorText: this.doctorText,
			interpreterPath: this.interpreterPath,
			doctorHealth: this.doctorHealth,
		};
	}

	       dispose()       {
		for (const item of [this.interpreterItem, this.doctorItem]) {
			try {
				item?.dispose();
			} catch {
				// Ignore.
			}
		}
	}
}

Object.defineProperty(exports, "PythonStatusBarManager", { enumerable: true, get: () => PythonStatusBarManager });

};

const __awaEntry = __awaRequire("src/extension.ts");
module.exports = __awaEntry;
