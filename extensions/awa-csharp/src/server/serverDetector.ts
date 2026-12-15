// Zero-config C# & .NET tooling detector (dotnet SDKs/runtimes, Roslyn Language Server, csharp-ls, netcoredbg).
// Strictly read-only inspection: never modifies ~/.vscode or global tool installations.

import { execFileSync } from 'node:child_process';
import { existsSync, readdirSync, statSync } from 'node:fs';
import { homedir } from 'node:os';
import { delimiter, join, resolve } from 'node:path';
import type { ExtensionSettings } from '../host/vscodeSafe.ts';
import type { WorkspaceModelSnapshot } from '../solution/workspaceModel.ts';

export interface DotnetSdkInfo {
	version: string;
	path: string;
}

export interface DotnetRuntimeInfo {
	name: string;
	version: string;
	path: string;
}

export interface DetectedToolInfo {
	available: boolean;
	path: string | null;
	source: 'config' | 'path' | 'awacode-tools' | 'dotnet-tools' | 'standard-location' | 'vscode-bundle-readonly' | 'not-found';
	version?: string | null;
	args?: string[];
}

export interface CSharpToolingStatus {
	platform: NodeJS.Platform;
	arch: string;
	dotnet: DetectedToolInfo & {
		sdks: DotnetSdkInfo[];
		runtimes: DotnetRuntimeInfo[];
		latestSdk: string | null;
	};
	roslyn: DetectedToolInfo;
	csharpLs: DetectedToolInfo;
	netcoredbg: DetectedToolInfo;
	selectedBackend: 'roslyn' | 'csharp-ls' | 'custom' | 'none';
	configuredBackend: ExtensionSettings['serverBackend'];
}

export interface CSharpDoctorReport {
	health: 'healthy' | 'degraded' | 'missing-sdk';
	tooling: CSharpToolingStatus;
	workspace: {
		roots: string[];
		solutionCount: number;
		activeSolution: string | null;
		projectCount: number;
		testProjectCount: number;
		globalJsonSdk: string | null;
		cpmEnabled: boolean;
		configuration: 'Debug' | 'Release';
		targetFramework: string;
	};
	recommendations: string[];
	summaryLines: string[];
}

function isExecutableFile(filePath: string): boolean {
	try {
		return existsSync(filePath) && statSync(filePath).isFile();
	} catch {
		return false;
	}
}

function searchPath(executableNames: string[]): string | null {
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

function safeExec(command: string, args: string[], timeoutMs = 8000): { ok: boolean; stdout: string; stderr: string } {
	try {
		const stdout = execFileSync(command, args, {
			encoding: 'utf8',
			timeout: timeoutMs,
			stdio: ['ignore', 'pipe', 'pipe'],
		});
		return { ok: true, stdout, stderr: '' };
	} catch (err) {
		const e = err as { stdout?: string; stderr?: string };
		return {
			ok: false,
			stdout: typeof e.stdout === 'string' ? e.stdout : '',
			stderr: typeof e.stderr === 'string' ? e.stderr : '',
		};
	}
}

function compareSemverLike(a: string, b: string): number {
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

export function parseDotnetListSdks(output: string): DotnetSdkInfo[] {
	const sdks: DotnetSdkInfo[] = [];
	for (const rawLine of output.split(/\r?\n/)) {
		const line = rawLine.trim();
		const m = line.match(/^([^\s]+)\s+\[(.+)\]$/);
		if (m) {
			sdks.push({ version: m[1], path: m[2] });
		}
	}
	return sdks;
}

export function parseDotnetListRuntimes(output: string): DotnetRuntimeInfo[] {
	const runtimes: DotnetRuntimeInfo[] = [];
	for (const rawLine of output.split(/\r?\n/)) {
		const line = rawLine.trim();
		const m = line.match(/^([^\s]+)\s+([^\s]+)\s+\[(.+)\]$/);
		if (m) {
			runtimes.push({ name: m[1], version: m[2], path: m[3] });
		}
	}
	return runtimes;
}

function detectDotnetExecutable(configuredPath?: string): { path: string | null; source: DetectedToolInfo['source'] } {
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

function detectRoslynLanguageServer(configuredServerPath?: string): DetectedToolInfo {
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

	const discovered: Array<{ version: string; path: string }> = [];
	for (const parent of extParents) {
		if (!existsSync(parent)) continue;
		let dirs: string[];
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

function detectCSharpLs(): DetectedToolInfo {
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

export function parseNetCoreDbgVersion(output: string): string | null {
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

function queryNetCoreDbgVersion(executablePath: string): string | null {
	const res = safeExec(executablePath, ['--version'], 5000);
	const combined = `${res.stdout}\n${res.stderr}`.trim();
	return combined ? parseNetCoreDbgVersion(combined) : null;
}

function detectNetCoreDbg(configuredPath?: string): DetectedToolInfo {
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

export function detectCSharpTooling(settings?: Partial<ExtensionSettings>): CSharpToolingStatus {
	const dotnetFound = detectDotnetExecutable(settings?.dotnetPath);
	let sdks: DotnetSdkInfo[] = [];
	let runtimes: DotnetRuntimeInfo[] = [];
	let dotnetVersion: string | null = null;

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
	let selectedBackend: CSharpToolingStatus['selectedBackend'] = 'none';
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

export function buildDoctorReport(
	tooling: CSharpToolingStatus,
	workspaceSnapshot: WorkspaceModelSnapshot | null
): CSharpDoctorReport {
	const recommendations: string[] = [];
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

	let health: CSharpDoctorReport['health'] = 'healthy';
	if (!tooling.dotnet.available || tooling.dotnet.sdks.length === 0) {
		health = 'missing-sdk';
	} else if (tooling.selectedBackend === 'none') {
		health = 'degraded';
	}

	const summaryLines: string[] = [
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
