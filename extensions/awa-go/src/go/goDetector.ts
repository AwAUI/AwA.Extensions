// Read-only Go toolchain & companion tools detector (go, gopls, dlv, staticcheck, golangci-lint, gofmt).
// Never modifies user environments, GOPATH, or installed binaries.

import { execFileSync } from 'node:child_process';
import { existsSync, statSync } from 'node:fs';
import { homedir } from 'node:os';
import { delimiter, join, resolve } from 'node:path';
import type { GoExtensionSettings } from '../host/vscodeSafe.ts';
import type { GoWorkspaceSnapshot } from './goModParser.ts';

export interface DetectedGoTool {
	available: boolean;
	path: string | null;
	version: string | null;
	source: 'config' | 'path' | 'gopath' | 'goroot' | 'awacode-tools' | 'not-found';
}

export interface GoToolingStatus {
	platform: NodeJS.Platform;
	arch: string;
	go: DetectedGoTool;
	gofmt: DetectedGoTool;
	gopls: DetectedGoTool;
	dlv: DetectedGoTool;
	staticcheck: DetectedGoTool;
	golangciLint: DetectedGoTool;
}

export interface GoDoctorReport {
	health: 'healthy' | 'degraded' | 'missing-go';
	tooling: GoToolingStatus;
	workspace: {
		roots: string[];
		moduleCount: number;
		workFileCount: number;
		primaryModule: string | null;
		primaryGoVersion: string | null;
	};
	recommendations: string[];
	summaryLines: string[];
}

function isFile(filePath: string): boolean {
	try {
		return existsSync(filePath) && statSync(filePath).isFile();
	} catch {
		return false;
	}
}

function exeNames(base: string): string[] {
	return process.platform === 'win32' ? [`${base}.exe`, `${base}.cmd`, base] : [base];
}

function safeExecFirstLine(exe: string, args: string[], timeoutMs = 4000): string | null {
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

function searchDirs(dirs: string[], names: string[]): string | null {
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
	baseName: string,
	versionArgs: string[],
	options?: {
		configuredPath?: string;
		goroot?: string;
		gopath?: string;
	}
): DetectedGoTool {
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

	const gorootCandidates: string[] = [];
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
	const gopathCandidates: string[] = [];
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

export function detectGoTooling(settings?: Partial<GoExtensionSettings>): GoToolingStatus {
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

export function buildGoDoctorReport(
	tooling: GoToolingStatus,
	workspace: GoWorkspaceSnapshot | null
): GoDoctorReport {
	const recommendations: string[] = [];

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

	const health: GoDoctorReport['health'] = !tooling.go.available
		? 'missing-go'
		: (!tooling.gopls.available || !tooling.dlv.available)
			? 'degraded'
			: 'healthy';

	const primary = workspace?.primaryModule ?? null;
	const summaryLines: string[] = [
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
