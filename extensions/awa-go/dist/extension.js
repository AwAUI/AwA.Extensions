'use strict';
// Built deterministically by AwA.Extensions tools/build-extensions.mjs
// Extension: awacode.go@0.1.0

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

__awaModules["src/extension.ts"] = function(module, exports, require) {
// AwA Go (`awacode.go`) v0.1.0 entry point.
// 100% open-source MIT, zero external runtime dependencies.
// Compatible with both AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code.

const { spawnSync } = __awaRequire("node:child_process");
const { existsSync, mkdirSync, readFileSync, writeFileSync } = __awaRequire("node:fs");
const { dirname, join, resolve } = __awaRequire("node:path");
const vscodeModule = __awaRequire("vscode");
const { addStructTagsToText, convertFieldName, discoverGoTests, findGoTestAtLine, parseGoStructs, toSnakeCase } = __awaRequire("src/go/goAstLite.ts");
const { buildGoDoctorReport, detectGoTooling } = __awaRequire("src/go/goDetector.ts");
const { discoverGoWorkspace, findEnclosingGoModule, formatGoModuleSummary, parseGoMod, parseGoWork } = __awaRequire("src/go/goModParser.ts");
const { CONFIG_SECTION, createHostRuntime } = __awaRequire("src/host/vscodeSafe.ts");
             
	                   
	                           
	                 
	              
	          
                               

let activeRuntime                     = null;

const REGISTERED_COMMANDS = [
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
]         ;

                                           
	            
	                
	                 
	               
	               
	            
	                
 

                                      
	                      
	                   
	                   
	                                             
 

class GoStatusBarManager {
	                 runtime             ;
	                 moduleItem                           ;
	                 doctorItem                           ;
	        moduleText = 'Go';
	        doctorText = 'Go Doctor';
	        health                                       = 'unknown';

	constructor(runtime             ) {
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

	       updateFromWorkspace(snapshot                            )       {
		const mod = snapshot?.primaryModule;
		if (mod?.modulePath) {
			const shortName = mod.modulePath.split('/').pop() ?? mod.modulePath;
			this.moduleText = mod.goVersion ? `Go ${mod.goVersion} (${shortName})` : `Go (${shortName})`;
		} else {
			this.moduleText = 'Go';
		}
		this.render();
	}

	       updateFromDoctor(report                )       {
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

	        render()       {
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

	       getSnapshot()                      {
		return {
			attachedCount: [this.moduleItem, this.doctorItem].filter(Boolean).length,
			moduleText: this.moduleText,
			doctorText: this.doctorText,
			health: this.health,
		};
	}

	       dispose()       {
		for (const item of [this.moduleItem, this.doctorItem]) {
			try {
				item?.dispose();
			} catch {
				// Ignore.
			}
		}
	}
}

function buildGoLaunchConfigurations(workspace                            )                       {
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

function buildGoEnv(settings                     )                    {
	const env                    = { ...process.env };
	if (settings.goroot) env.GOROOT = settings.goroot;
	if (settings.gopath) env.GOPATH = settings.gopath;
	return env;
}

function runGoSubprocess(
	executable        ,
	args          ,
	cwd        ,
	settings                     ,
	options                                         
)                           {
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

function resolveGoBinary(settings                     )                {
	const tooling = detectGoTooling(settings);
	return tooling.go.path;
}

function resolveWorkingDirectory(runtime             , preferredPath         )                {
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

function activate(context                  ) {
	const vscode = vscodeModule                        ;
	const runtime = createHostRuntime(vscode, context);
	activeRuntime = runtime;

	const statusBar = new GoStatusBarManager(runtime);
	context.subscriptions.push({ dispose: () => statusBar.dispose() });

	let cachedWorkspace = discoverGoWorkspace(runtime.getWorkspaceRoots());
	statusBar.updateFromWorkspace(cachedWorkspace);

	const debugProvider                             = {
		provideDebugConfigurations() {
			return buildGoLaunchConfigurations(cachedWorkspace);
		},
		resolveDebugConfiguration(_folder, config) {
			const settings = runtime.getSettings();
			const tooling = detectGoTooling(settings);
			const next                     = {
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

	const register = (id        , cb                                 ) => {
		context.subscriptions.push(vscode.commands.registerCommand(id, cb));
	};

	const buildTestArgs = (settings                     , target        , extraArgs           = [])           => {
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
	register('awacode.go.testAll', async (targetDir          )                                    => {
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
	register('awacode.go.testPackage', async (targetPath          )                                    => {
		const settings = runtime.getSettings();
		const goBin = resolveGoBinary(settings);
		let pkgDir                = null;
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
	register('awacode.go.testAtCursor', async (targetUri          , explicitLine          ) => {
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
	register('awacode.go.build', async (targetDir          )                                    => {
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
	register('awacode.go.run', async (targetPath          )                                    => {
		const settings = runtime.getSettings();
		const goBin = resolveGoBinary(settings);
		let runTarget = '.';
		let cwd                = null;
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
	register('awacode.go.vet', async (targetDir          )                                    => {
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
	register('awacode.go.modTidy', async (targetDir          )                                    => {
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
	register('awacode.go.formatFile', async (targetUri          ) => {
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
	register('awacode.go.addStructTags', async (argOrUri          , explicitOptions          ) => {
		let targetUri                    ;
		let opts                       = {};
		if (typeof argOrUri === 'string') {
			targetUri = argOrUri;
		} else if (argOrUri && typeof argOrUri === 'object') {
			opts = { ...(argOrUri                        ) };
		}
		if (explicitOptions && typeof explicitOptions === 'object') {
			opts = { ...opts, ...(explicitOptions                        ) };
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
		const style                     = opts.style ?? settings.structTagsDefaultStyle;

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
	register('awacode.go.inspectModule', async (targetRoot          ) => {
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
	register('awacode.go.generateLaunchJson', async (targetRoot          ) => {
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

		let existing                                                              = { version: '0.2.0', configurations: [] };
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
		const added                       = [];
		for (const cfg of newConfigs) {
			if (!existingNames.has(cfg.name)) {
				existing.configurations .push(cfg);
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
	register('awacode.go.doctor', async ()                          => {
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

function deactivate()       {
	if (activeRuntime) {
		activeRuntime.dispose();
		activeRuntime = null;
	}
}

Object.defineProperty(exports, "REGISTERED_COMMANDS", { enumerable: true, get: () => REGISTERED_COMMANDS });
Object.defineProperty(exports, "buildGoLaunchConfigurations", { enumerable: true, get: () => buildGoLaunchConfigurations });
Object.defineProperty(exports, "activate", { enumerable: true, get: () => activate });
Object.defineProperty(exports, "deactivate", { enumerable: true, get: () => deactivate });

};

__awaModules["src/go/goAstLite.ts"] = function(module, exports, require) {
// Pure TypeScript Go AST-lite analyzer & code transformer:
// - Go struct & field parser + automatic Struct Tags generator (`json:"snake_case"`, etc.)
// - Go test/benchmark/fuzz/subtest discovery & enclosing test lookup for testAtCursor

                                                                

                                
	             
	                 
	                      
	                
	                        
	                    
	                    
	                        
 

                               
	             
	                                                          
	                                                 
	                        
 

                                       
	                    
	                
	                           
	                    
	                            
	                            
	                     
 

                                      
	                   
	                  
	               
	                 
	                        
 

                                      
	                 
	             
	                      
	                         
	                              
 

                                
	             
	                             
	                             
 

                                     
	             
	                                                
	                             
	                             
	                          
 

                                       
	                         
	                              
	                   
 

function splitGoIdentifierWords(name        )           {
	const cleaned = name.replace(/^_+/, '').replace(/_+$/, '');
	if (!cleaned) return [];
	const separated = cleaned
		.replace(/([A-Z]+)([A-Z][a-z])/g, '$1_$2')
		.replace(/([a-z0-9])([A-Z])/g, '$1_$2')
		.replace(/[-\s]+/g, '_');
	return separated
		.split('_')
		.map(w => w.trim().toLowerCase())
		.filter(Boolean);
}

function toSnakeCase(name        )         {
	return splitGoIdentifierWords(name).join('_');
}

function convertFieldName(name        , style                     = 'snake_case')         {
	const words = splitGoIdentifierWords(name);
	if (words.length === 0) return name.toLowerCase();
	if (style === 'snake_case') {
		return words.join('_');
	}
	if (style === 'kebab-case') {
		return words.join('-');
	}
	if (style === 'camelCase') {
		return words[0] + words.slice(1).map(w => w[0].toUpperCase() + w.slice(1)).join('');
	}
	// pascalCase
	return words.map(w => w[0].toUpperCase() + w.slice(1)).join('');
}

function splitCodeAndLineComment(line        )                                    {
	let inDouble = false;
	let inRaw = false;
	let inRune = false;
	for (let i = 0; i < line.length; i++) {
		const ch = line[i];
		if (inDouble) {
			if (ch === '\\') { i++; continue; }
			if (ch === '"') inDouble = false;
			continue;
		}
		if (inRaw) {
			if (ch === '`') inRaw = false;
			continue;
		}
		if (inRune) {
			if (ch === '\\') { i++; continue; }
			if (ch === '\'') inRune = false;
			continue;
		}
		if (ch === '"') { inDouble = true; continue; }
		if (ch === '`') { inRaw = true; continue; }
		if (ch === '\'') { inRune = true; continue; }
		if (ch === '/' && line[i + 1] === '/') {
			return { code: line.slice(0, i), comment: line.slice(i) };
		}
	}
	return { code: line, comment: '' };
}

function countBracesOutsideLiterals(
	line        ,
	state                                                   
)                                    {
	let opens = 0;
	let closes = 0;
	let inDouble = false;
	let inRune = false;
	for (let i = 0; i < line.length; i++) {
		const ch = line[i];
		const next = line[i + 1];

		if (state.inBlockComment) {
			if (ch === '*' && next === '/') {
				state.inBlockComment = false;
				i++;
			}
			continue;
		}
		if (state.inRawString) {
			if (ch === '`') state.inRawString = false;
			continue;
		}
		if (inDouble) {
			if (ch === '\\') { i++; continue; }
			if (ch === '"') inDouble = false;
			continue;
		}
		if (inRune) {
			if (ch === '\\') { i++; continue; }
			if (ch === '\'') inRune = false;
			continue;
		}

		if (ch === '/' && next === '/') {
			break;
		}
		if (ch === '/' && next === '*') {
			state.inBlockComment = true;
			i++;
			continue;
		}
		if (ch === '"') { inDouble = true; continue; }
		if (ch === '`') { state.inRawString = true; continue; }
		if (ch === '\'') { inRune = true; continue; }
		if (ch === '{') opens++;
		else if (ch === '}') closes++;
	}
	return { opens, closes };
}

function findMatchingClosingBraceLine(lines          , startLine        )         {
	const state = { inBlockComment: false, inRawString: false };
	let depth = 0;
	let sawOpen = false;
	for (let i = startLine; i < lines.length; i++) {
		const { opens, closes } = countBracesOutsideLiterals(lines[i], state);
		if (opens > 0) sawOpen = true;
		depth += opens - closes;
		if (sawOpen && depth <= 0) {
			return i;
		}
	}
	return lines.length - 1;
}

function parseStructFieldLine(lineText        , lineIndex        )                       {
	const { code, comment } = splitCodeAndLineComment(lineText);
	const trimmed = code.trim();
	if (!trimmed || trimmed.startsWith('/*') || trimmed.startsWith('*') || trimmed === '{' || trimmed === '}') {
		return null;
	}

	// Extract optional trailing backtick struct tag
	let rawTag                = null;
	let withoutTag = trimmed;
	const backtickTagMatch = trimmed.match(/^(.*?)(\s+`[^`]*`)$/);
	if (backtickTagMatch) {
		withoutTag = backtickTagMatch[1].trim();
		rawTag = backtickTagMatch[2].trim();
	}

	// Embedded field check: single token like `BaseModel`, `*sync.Mutex`, `pkg.Type[T]`
	const fieldMatch = withoutTag.match(/^([A-Za-z_][A-Za-z0-9_]*)\s+(.+)$/);
	if (!fieldMatch) {
		// Embedded / anonymous field
		const embeddedName = withoutTag.replace(/^\*/, '').split('.').pop()?.replace(/\[.*\]$/, '') ?? withoutTag;
		return {
			name: embeddedName,
			typeExpr: withoutTag,
			rawTag,
			hasTag: rawTag !== null,
			line: lineIndex,
			isEmbedded: true,
			isExported: /^[A-Z]/.test(embeddedName),
			trailingComment: comment.trim(),
		};
	}

	const namePart = fieldMatch[1];
	const typePart = fieldMatch[2].trim();
	// Multi-name field declarations like `First, Last string` -> skip direct single-field tagging
	if (namePart.includes(',') || typePart.startsWith(',')) {
		return null;
	}

	return {
		name: namePart,
		typeExpr: typePart,
		rawTag,
		hasTag: rawTag !== null,
		line: lineIndex,
		isEmbedded: false,
		isExported: /^[A-Z]/.test(namePart),
		trailingComment: comment.trim(),
	};
}

function parseGoStructs(source        )                 {
	const lines = source.replace(/\r\n/g, '\n').split('\n');
	const structs                 = [];

	for (let i = 0; i < lines.length; i++) {
		const { code } = splitCodeAndLineComment(lines[i]);
		const structHeader = code.match(/^\s*(?:type\s+)?([A-Za-z_][A-Za-z0-9_]*)(?:\s*\[[^\]]+\])?\s+struct\s*\{/);
		if (!structHeader) continue;

		// Ensure this is a `type Name struct {` or inside a `type ( ... )` block
		const isExplicitType = /^\s*type\s+/.test(code);
		const isTypeGroupEntry = !isExplicitType && i > 0 && lines.slice(Math.max(0, i - 15), i).some(l => /^\s*type\s*\(/.test(l));
		if (!isExplicitType && !isTypeGroupEntry) continue;

		const name = structHeader[1];
		const endLine = findMatchingClosingBraceLine(lines, i);
		const fields                  = [];

		// Parse direct top-level fields of this struct (depth === 1)
		const state = { inBlockComment: false, inRawString: false };
		const headerDelta = countBracesOutsideLiterals(lines[i], state);
		let depth = headerDelta.opens - headerDelta.closes;

		for (let j = i + 1; j < endLine; j++) {
			const beforeDepth = depth;
			const delta = countBracesOutsideLiterals(lines[j], state);
			if (beforeDepth === 1 && !state.inBlockComment) {
				const field = parseStructFieldLine(lines[j], j);
				if (field) {
					fields.push(field);
				}
			}
			depth += delta.opens - delta.closes;
		}

		structs.push({
			name,
			startLine: i,
			endLine,
			fields,
		});
	}

	return structs;
}

function escapeRegExp(str        )         {
	return str.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

function hasTagKey(rawTag        , tagKey        )          {
	const inner = rawTag.startsWith('`') && rawTag.endsWith('`') ? rawTag.slice(1, -1) : rawTag;
	const rx = new RegExp(`(?:^|\\s)${escapeRegExp(tagKey)}:"[^"]*"`);
	return rx.test(inner);
}

function mergeOrReplaceTag(rawTag        , tagKey        , tagValue        , overwriteExisting         )                {
	const inner = rawTag.startsWith('`') && rawTag.endsWith('`') ? rawTag.slice(1, -1) : rawTag;
	const rx = new RegExp(`((?:^|\\s))${escapeRegExp(tagKey)}:"[^"]*"`);
	if (rx.test(inner)) {
		if (!overwriteExisting) {
			return null;
		}
		const replaced = inner.replace(rx, `$1${tagKey}:"${tagValue}"`);
		return `\`${replaced.trim()}\``;
	}
	const combined = inner.trim() ? `${inner.trim()} ${tagKey}:"${tagValue}"` : `${tagKey}:"${tagValue}"`;
	return `\`${combined}\``;
}

function addStructTagsToText(source        , options                       = {})                      {
	const eol = source.includes('\r\n') ? '\r\n' : '\n';
	const normalized = source.replace(/\r\n/g, '\n');
	const lines = normalized.split('\n');
	const tagKey = (options.tagKey ?? 'json').trim() || 'json';
	const style                     = options.style ?? 'snake_case';
	const omitempty = Boolean(options.omitempty);
	const includeUnexported = Boolean(options.includeUnexported);
	const overwriteExisting = Boolean(options.overwriteExisting);

	const allStructs = parseGoStructs(normalized);
	if (allStructs.length === 0) {
		return {
			changed: false,
			text: source,
			updatedFields: 0,
			structsUpdated: [],
			fields: [],
		};
	}

	let targetStructs = allStructs;
	if (!options.allStructs && typeof options.cursorLine === 'number') {
		const enclosing = allStructs.filter(s => options.cursorLine  >= s.startLine && options.cursorLine  <= s.endLine);
		if (enclosing.length > 0) {
			targetStructs = enclosing;
		}
	}

	const addedFields                        = [];
	const updatedStructSet = new Set        ();

	for (const st of targetStructs) {
		for (const field of st.fields) {
			if (field.isEmbedded) continue;
			if (!field.isExported && !includeUnexported) continue;

			const baseVal = convertFieldName(field.name, style);
			const tagValue = omitempty ? `${baseVal},omitempty` : baseVal;
			const origLine = lines[field.line];
			const { code, comment } = splitCodeAndLineComment(origLine);
			const codeTrimmedEnd = code.trimEnd();
			const commentPart = comment ? ` ${comment.trim()}` : '';

			if (field.rawTag) {
				if (hasTagKey(field.rawTag, tagKey) && !overwriteExisting) {
					continue;
				}
				const nextTag = mergeOrReplaceTag(field.rawTag, tagKey, tagValue, overwriteExisting);
				if (!nextTag) continue;
				const tagIdx = codeTrimmedEnd.lastIndexOf(field.rawTag);
				if (tagIdx < 0) continue;
				lines[field.line] = `${codeTrimmedEnd.slice(0, tagIdx)}${nextTag}${commentPart}`;
				updatedStructSet.add(st.name);
				addedFields.push({
					structName: st.name,
					fieldName: field.name,
					tagKey,
					tagValue,
					line: field.line,
				});
			} else {
				lines[field.line] = `${codeTrimmedEnd} \`${tagKey}:"${tagValue}"\`${commentPart}`;
				updatedStructSet.add(st.name);
				addedFields.push({
					structName: st.name,
					fieldName: field.name,
					tagKey,
					tagValue,
					line: field.line,
				});
			}
		}
	}

	const changed = addedFields.length > 0;
	return {
		changed,
		text: changed ? lines.join(eol) : source,
		updatedFields: addedFields.length,
		structsUpdated: [...updatedStructSet],
		fields: addedFields,
	};
}

function discoverGoTests(source        )                       {
	const lines = source.replace(/\r\n/g, '\n').split('\n');
	const tests                       = [];

	const fnPattern = /^\s*func\s+(Test[A-Z0-9_]\w*|Benchmark[A-Z0-9_]\w*|Fuzz[A-Z0-9_]\w*|Example\w*)\s*\(([^)]*)\)/;

	for (let i = 0; i < lines.length; i++) {
		const { code } = splitCodeAndLineComment(lines[i]);
		const match = code.match(fnPattern);
		if (!match) continue;

		const name = match[1];
		const params = match[2].trim();
		let kind                             = 'test';
		if (name.startsWith('Test')) {
			if (!/\*testing\.T\b/.test(params)) continue;
			kind = 'test';
		} else if (name.startsWith('Benchmark')) {
			if (!/\*testing\.B\b/.test(params)) continue;
			kind = 'benchmark';
		} else if (name.startsWith('Fuzz')) {
			if (!/\*testing\.F\b/.test(params)) continue;
			kind = 'fuzz';
		} else {
			kind = 'example';
		}

		const endLine = findMatchingClosingBraceLine(lines, i);
		const subtests                  = [];

		for (let j = i + 1; j < endLine; j++) {
			const subMatch = lines[j].match(/\b[A-Za-z_][A-Za-z0-9_]*\.Run\s*\(\s*"([^"]+)"\s*,/);
			if (subMatch) {
				const subEnd = findMatchingClosingBraceLine(lines, j);
				subtests.push({
					name: subMatch[1],
					startLine: j,
					endLine: Math.min(subEnd, endLine),
				});
			}
		}

		tests.push({
			name,
			kind,
			startLine: i,
			endLine,
			subtests,
		});
	}

	return tests;
}

function findGoTestAtLine(source        , lineZeroBased        )                              {
	const tests = discoverGoTests(source);
	if (tests.length === 0) return null;

	const enclosing = tests.find(t => lineZeroBased >= t.startLine && lineZeroBased <= t.endLine);
	if (!enclosing) {
		return null;
	}

	const subtest = enclosing.subtests.find(st => lineZeroBased >= st.startLine && lineZeroBased <= st.endLine) ?? null;
	const escapedTest = escapeRegExp(enclosing.name);
	const runPattern = subtest
		? `^${escapedTest}$/^${escapeRegExp(subtest.name.replace(/\s+/g, '_'))}$`
		: `^${escapedTest}$`;

	return {
		test: enclosing,
		subtest,
		runPattern,
	};
}

Object.defineProperty(exports, "splitGoIdentifierWords", { enumerable: true, get: () => splitGoIdentifierWords });
Object.defineProperty(exports, "toSnakeCase", { enumerable: true, get: () => toSnakeCase });
Object.defineProperty(exports, "convertFieldName", { enumerable: true, get: () => convertFieldName });
Object.defineProperty(exports, "parseGoStructs", { enumerable: true, get: () => parseGoStructs });
Object.defineProperty(exports, "addStructTagsToText", { enumerable: true, get: () => addStructTagsToText });
Object.defineProperty(exports, "discoverGoTests", { enumerable: true, get: () => discoverGoTests });
Object.defineProperty(exports, "findGoTestAtLine", { enumerable: true, get: () => findGoTestAtLine });

};

__awaModules["src/go/goDetector.ts"] = function(module, exports, require) {
// Read-only Go toolchain & companion tools detector (go, gopls, dlv, staticcheck, golangci-lint, gofmt).
// Never modifies user environments, GOPATH, or installed binaries.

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

function exeNames(base        )           {
	return process.platform === 'win32' ? [`${base}.exe`, `${base}.cmd`, base] : [base];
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

function searchDirs(dirs          , names          )                {
	for (const dir of dirs) {
		if (!dir) continue;
		for (const name of names) {
			const candidate = join(dir, name);
			if (isFile(candidate)) return candidate;
		}
	}
	return null;
}

function detectGoTool(
	baseName        ,
	versionArgs          ,
	options    
		                        
		                
		                
	 
)                 {
	const names = exeNames(baseName);

	if (options?.configuredPath && options.configuredPath.trim()) {
		const abs = resolve(options.configuredPath.trim());
		if (isFile(abs)) {
			return {
				available: true,
				path: abs,
				version: versionArgs.length > 0 ? safeExecFirstLine(abs, versionArgs) : 'installed',
				source: 'config',
			};
		}
	}

	const pathDirs = (process.env.PATH ?? '').split(delimiter).filter(Boolean);
	const fromPath = searchDirs(pathDirs, names);
	if (fromPath) {
		return {
			available: true,
			path: fromPath,
			version: versionArgs.length > 0 ? safeExecFirstLine(fromPath, versionArgs) : 'installed',
			source: 'path',
		};
	}

	const gorootCandidates           = [];
	if (options?.goroot) gorootCandidates.push(join(options.goroot, 'bin'));
	if (process.env.GOROOT) gorootCandidates.push(join(process.env.GOROOT, 'bin'));
	if (process.platform !== 'win32') {
		gorootCandidates.push('/usr/local/go/bin', '/opt/homebrew/bin');
	}
	const fromGoroot = searchDirs(gorootCandidates, names);
	if (fromGoroot) {
		return {
			available: true,
			path: fromGoroot,
			version: versionArgs.length > 0 ? safeExecFirstLine(fromGoroot, versionArgs) : 'installed',
			source: 'goroot',
		};
	}

	const home = homedir();
	const gopathCandidates           = [];
	if (process.env.GOBIN) gopathCandidates.push(process.env.GOBIN);
	if (options?.gopath) {
		for (const entry of options.gopath.split(delimiter).filter(Boolean)) {
			gopathCandidates.push(join(entry, 'bin'));
		}
	}
	if (process.env.GOPATH) {
		for (const entry of process.env.GOPATH.split(delimiter).filter(Boolean)) {
			gopathCandidates.push(join(entry, 'bin'));
		}
	}
	gopathCandidates.push(join(home, 'go', 'bin'));

	const fromGopath = searchDirs(gopathCandidates, names);
	if (fromGopath) {
		return {
			available: true,
			path: fromGopath,
			version: versionArgs.length > 0 ? safeExecFirstLine(fromGopath, versionArgs) : 'installed',
			source: 'gopath',
		};
	}

	const awaDir = join(home, '.awacode', 'tools', baseName);
	const fromAwa = searchDirs([awaDir], names);
	if (fromAwa) {
		return {
			available: true,
			path: fromAwa,
			version: versionArgs.length > 0 ? safeExecFirstLine(fromAwa, versionArgs) : 'installed',
			source: 'awacode-tools',
		};
	}

	return {
		available: false,
		path: null,
		version: null,
		source: 'not-found',
	};
}

function detectGoTooling(settings                               )                  {
	const common = {
		goroot: settings?.goroot,
		gopath: settings?.gopath,
	};

	const goTool = detectGoTool('go', ['version'], {
		...common,
		configuredPath: settings?.goPath,
	});
	const gofmt = detectGoTool('gofmt', [], common);
	const gopls = detectGoTool('gopls', ['version'], {
		...common,
		configuredPath: settings?.goplsPath,
	});
	const dlv = detectGoTool('dlv', ['version'], common);
	const staticcheck = detectGoTool('staticcheck', ['-version'], common);
	const golangciLint = detectGoTool('golangci-lint', ['--version'], common);

	return {
		platform: process.platform,
		arch: process.arch,
		go: goTool,
		gofmt,
		gopls,
		dlv,
		staticcheck,
		golangciLint,
	};
}

function buildGoDoctorReport(
	tooling                 ,
	workspace                            
)                 {
	const recommendations           = [];

	if (!tooling.go.available) {
		recommendations.push('Install the Go toolchain (https://go.dev/dl/) or set `awacode.go.goPath`.');
	}
	if (!tooling.gopls.available) {
		recommendations.push('Install `gopls` (`go install golang.org/x/tools/gopls@latest`) for full Go LSP IntelliSense.');
	}
	if (!tooling.dlv.available) {
		recommendations.push('Install Delve (`go install github.com/go-delve/delve/cmd/dlv@latest`) to enable `awa-delve` debugging.');
	}
	if (!tooling.staticcheck.available && !tooling.golangciLint.available) {
		recommendations.push('Install `staticcheck` (`go install honnef.co/go/tools/cmd/staticcheck@latest`) or `golangci-lint` for extended linting.');
	}

	const health                           = !tooling.go.available
		? 'missing-go'
		: (!tooling.gopls.available || !tooling.dlv.available)
			? 'degraded'
			: 'healthy';

	const primary = workspace?.primaryModule ?? null;
	const summaryLines           = [
		`AwA Go Doctor — status: ${health.toUpperCase()} (${tooling.platform}/${tooling.arch})`,
		`  go: ${tooling.go.available ? `${tooling.go.version ?? 'ok'} (${tooling.go.path})` : 'not found'}`,
		`  gofmt: ${tooling.gofmt.available ? `${tooling.gofmt.path}` : 'not found'}`,
		`  gopls: ${tooling.gopls.available ? `${tooling.gopls.version ?? 'ok'} (${tooling.gopls.path})` : 'not found'}`,
		`  dlv: ${tooling.dlv.available ? `${tooling.dlv.version ?? 'ok'} (${tooling.dlv.path})` : 'not found'}`,
		`  staticcheck: ${tooling.staticcheck.available ? `${tooling.staticcheck.version ?? 'ok'} (${tooling.staticcheck.path})` : 'not found'}`,
		`  golangci-lint: ${tooling.golangciLint.available ? `${tooling.golangciLint.version ?? 'ok'} (${tooling.golangciLint.path})` : 'not found'}`,
		`  workspace: ${workspace?.modules.length ?? 0} module(s), ${workspace?.workFiles.length ?? 0} go.work file(s)` +
		(primary?.modulePath ? `, primary=${primary.modulePath} (go ${primary.goVersion ?? '?'})` : ''),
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
			moduleCount: workspace?.modules.length ?? 0,
			workFileCount: workspace?.workFiles.length ?? 0,
			primaryModule: primary?.modulePath ?? null,
			primaryGoVersion: primary?.goVersion ?? null,
		},
		recommendations,
		summaryLines,
	};
}

Object.defineProperty(exports, "detectGoTooling", { enumerable: true, get: () => detectGoTooling });
Object.defineProperty(exports, "buildGoDoctorReport", { enumerable: true, get: () => buildGoDoctorReport });

};

__awaModules["src/go/goModParser.ts"] = function(module, exports, require) {
// Pure TypeScript parser for Go module (`go.mod`) and Go workspace (`go.work`) files.
// Supports module, go version, toolchain, single-line and parenthesized blocks for
// require (with // indirect tracking), replace, exclude, retract, and go.work use directives.

const { existsSync, readdirSync, readFileSync, statSync } = __awaRequire("node:fs");
const { dirname, join, relative, resolve } = __awaRequire("node:path");

                               
	             
	                
	                  
	             
 

                               
	                
	                          
	                
	                          
	                 
	             
 

                               
	             
	                
	             
 

                               
	            
	                    
	                         
	             
 

                              
	                        
	                   
	                          
	                         
	                         
	                         
	                         
	                         
	                         
 

                            
	            
	                           
	             
 

                               
	                        
	                   
	                         
	                         
	                  
	                         
 

                                      
	                
	                          
	                       
	                                  
 

function unquoteGoToken(token        )         {
	const trimmed = token.trim();
	if (trimmed.length >= 2 && ((trimmed.startsWith('"') && trimmed.endsWith('"')) || (trimmed.startsWith('`') && trimmed.endsWith('`')))) {
		return trimmed.slice(1, -1);
	}
	return trimmed;
}

function splitLineAndComment(rawLine        )                                    {
	let inDouble = false;
	let inRaw = false;
	for (let i = 0; i < rawLine.length; i++) {
		const ch = rawLine[i];
		if (inDouble) {
			if (ch === '\\') {
				i++;
				continue;
			}
			if (ch === '"') inDouble = false;
			continue;
		}
		if (inRaw) {
			if (ch === '`') inRaw = false;
			continue;
		}
		if (ch === '"') {
			inDouble = true;
			continue;
		}
		if (ch === '`') {
			inRaw = true;
			continue;
		}
		if (ch === '/' && rawLine[i + 1] === '/') {
			return {
				code: rawLine.slice(0, i).trim(),
				comment: rawLine.slice(i + 2).trim(),
			};
		}
	}
	return { code: rawLine.trim(), comment: '' };
}

function tokenizeDirectiveArgs(text        )           {
	const tokens           = [];
	let i = 0;
	const len = text.length;
	while (i < len) {
		while (i < len && /\s/.test(text[i])) i++;
		if (i >= len) break;
		const ch = text[i];
		if (ch === '"' || ch === '`') {
			const quote = ch;
			const start = i;
			i++;
			while (i < len) {
				if (quote === '"' && text[i] === '\\') {
					i += 2;
					continue;
				}
				if (text[i] === quote) {
					i++;
					break;
				}
				i++;
			}
			tokens.push(text.slice(start, i));
			continue;
		}
		if (ch === '=' && text[i + 1] === '>') {
			tokens.push('=>');
			i += 2;
			continue;
		}
		const start = i;
		while (i < len && !/\s/.test(text[i])) {
			if (text[i] === '=' && text[i + 1] === '>') break;
			i++;
		}
		tokens.push(text.slice(start, i));
	}
	return tokens;
}

function parseReplaceEntry(body        , lineNumber        )                      {
	const tokens = tokenizeDirectiveArgs(body);
	const arrowIdx = tokens.indexOf('=>');
	if (arrowIdx < 1 || arrowIdx >= tokens.length - 1) {
		return null;
	}
	const left = tokens.slice(0, arrowIdx);
	const right = tokens.slice(arrowIdx + 1);
	const oldPath = unquoteGoToken(left[0]);
	const oldVersion = left.length >= 2 ? unquoteGoToken(left[1]) : null;
	const newPath = unquoteGoToken(right[0]);
	const newVersion = right.length >= 2 ? unquoteGoToken(right[1]) : null;
	const isLocal = !newVersion && (
		newPath.startsWith('./') ||
		newPath.startsWith('../') ||
		newPath.startsWith('/') ||
		/^[A-Za-z]:[\\/]/.test(newPath)
	);
	return {
		oldPath,
		oldVersion,
		newPath,
		newVersion,
		isLocal,
		line: lineNumber,
	};
}

function parseRetractEntry(body        , comment        , lineNumber        )                      {
	const trimmed = body.trim();
	if (!trimmed) return null;
	const rangeMatch = trimmed.match(/^\[\s*([^,\s]+)\s*,\s*([^\]\s]+)\s*\]$/);
	if (rangeMatch) {
		return {
			low: unquoteGoToken(rangeMatch[1]),
			high: unquoteGoToken(rangeMatch[2]),
			rationale: comment || null,
			line: lineNumber,
		};
	}
	const tokens = tokenizeDirectiveArgs(trimmed);
	if (tokens.length >= 1) {
		return {
			low: unquoteGoToken(tokens[0]),
			high: null,
			rationale: comment || null,
			line: lineNumber,
		};
	}
	return null;
}

function parseGoMod(content        , filePath                = null)              {
	const result              = {
		filePath,
		dir: filePath ? dirname(filePath) : null,
		modulePath: null,
		goVersion: null,
		toolchain: null,
		requires: [],
		replaces: [],
		excludes: [],
		retracts: [],
	};

	const lines = content.replace(/\r\n/g, '\n').split('\n');
	let activeBlock                                                       = null;

	for (let idx = 0; idx < lines.length; idx++) {
		const lineNumber = idx + 1;
		const { code, comment } = splitLineAndComment(lines[idx]);
		if (!code) continue;

		if (activeBlock) {
			if (code === ')') {
				activeBlock = null;
				continue;
			}
			const cleanEntry = code.endsWith(')') ? code.slice(0, -1).trim() : code;
			if (cleanEntry) {
				if (activeBlock === 'require') {
					const tokens = tokenizeDirectiveArgs(cleanEntry);
					if (tokens.length >= 2) {
						result.requires.push({
							path: unquoteGoToken(tokens[0]),
							version: unquoteGoToken(tokens[1]),
							indirect: /\bindirect\b/i.test(comment),
							line: lineNumber,
						});
					}
				} else if (activeBlock === 'replace') {
					const rep = parseReplaceEntry(cleanEntry, lineNumber);
					if (rep) result.replaces.push(rep);
				} else if (activeBlock === 'exclude') {
					const tokens = tokenizeDirectiveArgs(cleanEntry);
					if (tokens.length >= 2) {
						result.excludes.push({
							path: unquoteGoToken(tokens[0]),
							version: unquoteGoToken(tokens[1]),
							line: lineNumber,
						});
					}
				} else if (activeBlock === 'retract') {
					const ret = parseRetractEntry(cleanEntry, comment, lineNumber);
					if (ret) result.retracts.push(ret);
				}
			}
			if (code.endsWith(')')) {
				activeBlock = null;
			}
			continue;
		}

		// Block opener: require ( / replace ( / exclude ( / retract (
		const blockMatch = code.match(/^(require|replace|exclude|retract)\s*\(\s*(.*)$/);
		if (blockMatch) {
			const kind = blockMatch[1]                                                 ;
			const trailing = blockMatch[2].trim();
			if (trailing === ')') {
				continue;
			}
			activeBlock = kind;
			if (trailing) {
				const closesInline = trailing.endsWith(')');
				const inner = closesInline ? trailing.slice(0, -1).trim() : trailing;
				if (inner) {
					if (kind === 'require') {
						const tokens = tokenizeDirectiveArgs(inner);
						if (tokens.length >= 2) {
							result.requires.push({
								path: unquoteGoToken(tokens[0]),
								version: unquoteGoToken(tokens[1]),
								indirect: /\bindirect\b/i.test(comment),
								line: lineNumber,
							});
						}
					} else if (kind === 'replace') {
						const rep = parseReplaceEntry(inner, lineNumber);
						if (rep) result.replaces.push(rep);
					} else if (kind === 'exclude') {
						const tokens = tokenizeDirectiveArgs(inner);
						if (tokens.length >= 2) {
							result.excludes.push({
								path: unquoteGoToken(tokens[0]),
								version: unquoteGoToken(tokens[1]),
								line: lineNumber,
							});
						}
					} else if (kind === 'retract') {
						const ret = parseRetractEntry(inner, comment, lineNumber);
						if (ret) result.retracts.push(ret);
					}
				}
				if (closesInline) {
					activeBlock = null;
				}
			}
			continue;
		}

		// Single-line directives
		const tokens = tokenizeDirectiveArgs(code);
		if (tokens.length === 0) continue;
		const kw = tokens[0];
		if (kw === 'module' && tokens.length >= 2) {
			result.modulePath = unquoteGoToken(tokens[1]);
		} else if (kw === 'go' && tokens.length >= 2) {
			result.goVersion = unquoteGoToken(tokens[1]);
		} else if (kw === 'toolchain' && tokens.length >= 2) {
			result.toolchain = unquoteGoToken(tokens[1]);
		} else if (kw === 'require' && tokens.length >= 3) {
			result.requires.push({
				path: unquoteGoToken(tokens[1]),
				version: unquoteGoToken(tokens[2]),
				indirect: /\bindirect\b/i.test(comment),
				line: lineNumber,
			});
		} else if (kw === 'replace') {
			const rep = parseReplaceEntry(code.slice('replace'.length).trim(), lineNumber);
			if (rep) result.replaces.push(rep);
		} else if (kw === 'exclude' && tokens.length >= 3) {
			result.excludes.push({
				path: unquoteGoToken(tokens[1]),
				version: unquoteGoToken(tokens[2]),
				line: lineNumber,
			});
		} else if (kw === 'retract') {
			const ret = parseRetractEntry(code.slice('retract'.length).trim(), comment, lineNumber);
			if (ret) result.retracts.push(ret);
		}
	}

	return result;
}

function parseGoWork(content        , filePath                = null)               {
	const dir = filePath ? dirname(filePath) : null;
	const result               = {
		filePath,
		dir,
		goVersion: null,
		toolchain: null,
		uses: [],
		replaces: [],
	};

	const lines = content.replace(/\r\n/g, '\n').split('\n');
	let activeBlock                           = null;

	const pushUse = (rawDir        , lineNumber        ) => {
		const cleaned = unquoteGoToken(rawDir);
		if (!cleaned) return;
		result.uses.push({
			dir: cleaned,
			resolvedDir: dir ? resolve(dir, cleaned) : null,
			line: lineNumber,
		});
	};

	for (let idx = 0; idx < lines.length; idx++) {
		const lineNumber = idx + 1;
		const { code } = splitLineAndComment(lines[idx]);
		if (!code) continue;

		if (activeBlock) {
			if (code === ')') {
				activeBlock = null;
				continue;
			}
			const cleanEntry = code.endsWith(')') ? code.slice(0, -1).trim() : code;
			if (cleanEntry) {
				if (activeBlock === 'use') {
					const tokens = tokenizeDirectiveArgs(cleanEntry);
					if (tokens.length >= 1) pushUse(tokens[0], lineNumber);
				} else if (activeBlock === 'replace') {
					const rep = parseReplaceEntry(cleanEntry, lineNumber);
					if (rep) result.replaces.push(rep);
				}
			}
			if (code.endsWith(')')) {
				activeBlock = null;
			}
			continue;
		}

		const blockMatch = code.match(/^(use|replace)\s*\(\s*(.*)$/);
		if (blockMatch) {
			const kind = blockMatch[1]                     ;
			const trailing = blockMatch[2].trim();
			if (trailing === ')') continue;
			activeBlock = kind;
			if (trailing) {
				const closesInline = trailing.endsWith(')');
				const inner = closesInline ? trailing.slice(0, -1).trim() : trailing;
				if (inner) {
					if (kind === 'use') {
						const tokens = tokenizeDirectiveArgs(inner);
						if (tokens.length >= 1) pushUse(tokens[0], lineNumber);
					} else if (kind === 'replace') {
						const rep = parseReplaceEntry(inner, lineNumber);
						if (rep) result.replaces.push(rep);
					}
				}
				if (closesInline) activeBlock = null;
			}
			continue;
		}

		const tokens = tokenizeDirectiveArgs(code);
		if (tokens.length === 0) continue;
		const kw = tokens[0];
		if (kw === 'go' && tokens.length >= 2) {
			result.goVersion = unquoteGoToken(tokens[1]);
		} else if (kw === 'toolchain' && tokens.length >= 2) {
			result.toolchain = unquoteGoToken(tokens[1]);
		} else if (kw === 'use' && tokens.length >= 2) {
			pushUse(tokens[1], lineNumber);
		} else if (kw === 'replace') {
			const rep = parseReplaceEntry(code.slice('replace'.length).trim(), lineNumber);
			if (rep) result.replaces.push(rep);
		}
	}

	return result;
}

const IGNORED_DIRS = new Set(['.git', 'node_modules', 'vendor', 'dist', 'build', 'bin', '.idea', '.vscode', 'target']);

function walkForFiles(root        , targetNames             , maxDepth = 4)           {
	const found           = [];
	function visit(dir        , depth        ) {
		if (depth > maxDepth) return;
		let entries          ;
		try {
			entries = readdirSync(dir).sort();
		} catch {
			return;
		}
		for (const name of entries) {
			const full = join(dir, name);
			let st;
			try {
				st = statSync(full);
			} catch {
				continue;
			}
			if (st.isFile() && targetNames.has(name)) {
				found.push(full);
			} else if (st.isDirectory() && !IGNORED_DIRS.has(name) && !name.startsWith('.')) {
				visit(full, depth + 1);
			}
		}
	}
	visit(root, 0);
	return found;
}

function discoverGoWorkspace(roots          )                      {
	const workFiles                 = [];
	const modules                = [];
	const seenModules = new Set        ();

	for (const root of roots) {
		if (!existsSync(root)) continue;
		const matches = walkForFiles(root, new Set(['go.work', 'go.mod']));
		for (const filePath of matches) {
			try {
				const raw = readFileSync(filePath, 'utf8');
				if (filePath.endsWith('go.work')) {
					const parsed = parseGoWork(raw, filePath);
					workFiles.push(parsed);
					for (const u of parsed.uses) {
						if (u.resolvedDir) {
							const modPath = join(u.resolvedDir, 'go.mod');
							if (existsSync(modPath) && !seenModules.has(modPath)) {
								seenModules.add(modPath);
								modules.push(parseGoMod(readFileSync(modPath, 'utf8'), modPath));
							}
						}
					}
				} else if (filePath.endsWith('go.mod') && !seenModules.has(filePath)) {
					seenModules.add(filePath);
					modules.push(parseGoMod(raw, filePath));
				}
			} catch {
				// Skip unreadable files.
			}
		}
	}

	// Prefer root-level go.mod as primary module
	modules.sort((a, b) => {
		const aDepth = a.filePath ? a.filePath.split(/[\\/]/).length : 999;
		const bDepth = b.filePath ? b.filePath.split(/[\\/]/).length : 999;
		if (aDepth !== bDepth) return aDepth - bDepth;
		return (a.filePath ?? '').localeCompare(b.filePath ?? '');
	});

	return {
		roots: [...roots],
		workFiles,
		modules,
		primaryModule: modules[0] ?? null,
	};
}

function findEnclosingGoModule(filePath        , roots           = [])                     {
	let current = existsSync(filePath) && statSync(filePath).isDirectory() ? resolve(filePath) : dirname(resolve(filePath));
	const normalizedRoots = roots.map(r => resolve(r));

	while (true) {
		const candidate = join(current, 'go.mod');
		if (existsSync(candidate)) {
			try {
				return parseGoMod(readFileSync(candidate, 'utf8'), candidate);
			} catch {
				return null;
			}
		}
		const parent = dirname(current);
		if (parent === current) break;
		if (normalizedRoots.length > 0 && normalizedRoots.some(r => r === current)) {
			break;
		}
		current = parent;
	}
	return null;
}

function formatGoModuleSummary(snapshot                     )           {
	const lines           = [];
	if (snapshot.workFiles.length > 0) {
		for (const wf of snapshot.workFiles) {
			lines.push(`go.work (${wf.filePath ?? 'in-memory'}): go ${wf.goVersion ?? 'unspecified'}, ${wf.uses.length} module(s)`);
			for (const u of wf.uses) {
				lines.push(`  use ${u.dir}`);
			}
		}
	}
	for (const mod of snapshot.modules) {
		const directCount = mod.requires.filter(r => !r.indirect).length;
		const indirectCount = mod.requires.filter(r => r.indirect).length;
		const relPath = mod.filePath && snapshot.roots[0]
			? (relative(snapshot.roots[0], mod.filePath) || 'go.mod')
			: (mod.filePath ?? 'go.mod');
		lines.push(
			`module ${mod.modulePath ?? '(unnamed)'} [${relPath}] — go ${mod.goVersion ?? '?'}` +
			(mod.toolchain ? ` (${mod.toolchain})` : '') +
			` · requires: ${directCount} direct, ${indirectCount} indirect · replaces: ${mod.replaces.length} · excludes: ${mod.excludes.length}`
		);
	}
	if (lines.length === 0) {
		lines.push('No go.mod or go.work files found in workspace.');
	}
	return lines;
}

Object.defineProperty(exports, "parseGoMod", { enumerable: true, get: () => parseGoMod });
Object.defineProperty(exports, "parseGoWork", { enumerable: true, get: () => parseGoWork });
Object.defineProperty(exports, "discoverGoWorkspace", { enumerable: true, get: () => discoverGoWorkspace });
Object.defineProperty(exports, "findEnclosingGoModule", { enumerable: true, get: () => findEnclosingGoModule });
Object.defineProperty(exports, "formatGoModuleSummary", { enumerable: true, get: () => formatGoModuleSummary });

};

__awaModules["src/host/vscodeSafe.ts"] = function(module, exports, require) {
// Dual-host compatibility wrapper ensuring awacode.go runs cleanly in BOTH
// AwA.Code (MIT Code OSS 1.150.0 Extension Host) and Visual Studio Code without ever throwing
// "Unsupported MainThread RPC" errors for optional UI/StatusBar/Debug/OutputChannel APIs.

             
	                   
	                           
	           
	                 
	              
	              
	             
	           
	           
	          
                          

const CONFIG_SECTION = 'awacode.go';

                                                                                          

                                      
	               
	               
	               
	                  
	                          
	                              
	             
		                        
		                             
	  
	                    
	                  
	                    
	                                                     
	                                  
	                                           
 

                                   
	                       
	                   
	                       
 

                              
	                           
	                                   
	                        
	                                        
	                           
	                      
	                                                                            
	                                   
	                                                                                                                                                 
	                              
	                                                                                                            
	                                                                                 
	                                                                                                             
	                                                     
	                                                                                          
	                                                                                                                                                  
	                                                                 
	                
 

const MAX_LOG_ENTRIES = 600;
const STATE_CONFIG_PREFIX = 'awacode.go.override.';

function createHostRuntime(vscode           , context                  )              {
	const logs           = [];
	const ownedDisposables               = [];
	const capabilities                   = {
		outputChannel: false,
		statusBar: false,
		debugProvider: false,
	};

	let outputChannel                           ;
	try {
		if (typeof vscode.window?.createOutputChannel === 'function') {
			outputChannel = vscode.window.createOutputChannel('AwA Go');
			capabilities.outputChannel = true;
		}
	} catch {
		outputChannel = undefined;
	}

	function log(message        )       {
		const line = `[AwA Go] ${message}`;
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

	function getSettings()                      {
		const rawFlags = readConfigOrState         ('test.flags', ['-v'], 'workspace');
		const testFlags = Array.isArray(rawFlags)
			? rawFlags.filter((f)              => typeof f === 'string' && f.trim().length > 0)
			: ['-v'];

		const rawLint = readConfigOrState        ('lint.tool', 'go-vet', 'workspace');
		const lintTool = (rawLint === 'staticcheck' || rawLint === 'golangci-lint') ? rawLint : 'go-vet';

		const rawFmt = readConfigOrState        ('format.tool', 'gofmt', 'workspace');
		const formatTool = rawFmt === 'goimports' ? 'goimports' : 'gofmt';

		const rawStyle = readConfigOrState        ('structTags.defaultStyle', 'snake_case', 'workspace');
		const structTagsDefaultStyle                     = (
			rawStyle === 'camelCase' || rawStyle === 'pascalCase' || rawStyle === 'kebab-case'
		) ? rawStyle : 'snake_case';

		return {
			goPath: readConfigOrState        ('goPath', '', 'global'),
			goroot: readConfigOrState        ('goroot', '', 'workspace'),
			gopath: readConfigOrState        ('gopath', '', 'workspace'),
			goplsPath: readConfigOrState        ('gopls.path', '', 'global'),
			goplsStaticcheck: Boolean(readConfigOrState         ('gopls.staticcheck', true, 'workspace')),
			goplsUsePlaceholders: Boolean(readConfigOrState         ('gopls.usePlaceholders', true, 'workspace')),
			inlayHints: {
				parameterNames: Boolean(readConfigOrState         ('gopls.inlayHints.parameterNames', true, 'workspace')),
				assignVariableTypes: Boolean(readConfigOrState         ('gopls.inlayHints.assignVariableTypes', true, 'workspace')),
			},
			testFlags,
			testRace: Boolean(readConfigOrState         ('test.race', false, 'workspace')),
			testTimeout: readConfigOrState        ('test.timeout', '30s', 'workspace') || '30s',
			lintTool,
			formatTool,
			structTagsDefaultStyle,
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

		const firstGo = (vscode.workspace?.textDocuments ?? []).find(d => d.languageId === 'go' || d.fileName.endsWith('.go'));
		if (firstGo) {
			return { document: firstGo };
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
		createThemeColor,
		safeCreateStatusBarItem,
		safeRegisterDebugConfigurationProvider,
		safeStartDebugging,
		dispose,
	};
}

Object.defineProperty(exports, "CONFIG_SECTION", { enumerable: true, get: () => CONFIG_SECTION });
Object.defineProperty(exports, "createHostRuntime", { enumerable: true, get: () => createHostRuntime });

};

const __awaEntry = __awaRequire("src/extension.ts");
module.exports = __awaEntry;
