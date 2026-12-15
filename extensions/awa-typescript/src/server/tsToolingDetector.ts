// Read-only TypeScript & Node.js tooling detector (node, npm/pnpm/yarn/bun, tsc, typescript-language-server).
// Never modifies global tools or user configuration.

import { execFileSync } from 'node:child_process';
import { existsSync, statSync } from 'node:fs';
import { homedir } from 'node:os';
import { delimiter, join, resolve } from 'node:path';
import type { TypeScriptExtensionSettings } from '../host/vscodeSafe.ts';
import type { TsWorkspaceSnapshot } from '../workspace/packageWorkspace.ts';

export interface DetectedTsTool {
	available: boolean;
	path: string | null;
	version: string | null;
	source: 'config' | 'workspace-node-modules' | 'path' | 'awacode-tools' | 'not-found';
}

export interface TypeScriptToolingStatus {
	platform: NodeJS.Platform;
	arch: string;
	node: DetectedTsTool;
	npm: DetectedTsTool;
	pnpm: DetectedTsTool;
	yarn: DetectedTsTool;
	bun: DetectedTsTool;
	tsc: DetectedTsTool;
	languageServer: DetectedTsTool;
}

export interface TypeScriptDoctorReport {
	health: 'healthy' | 'degraded' | 'missing-runtime';
	tooling: TypeScriptToolingStatus;
	workspace: {
		roots: string[];
		packageCount: number;
		tsconfigCount: number;
		scriptCount: number;
		packageManager: string;
		packageManagerSource: string;
		typescriptVersion: string | null;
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

function searchPath(executableNames: string[]): string | null {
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

function safeVersionExec(executable: string, args: string[], timeoutMs = 4000): string | null {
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

function exeNames(base: string): string[] {
	return process.platform === 'win32' ? [`${base}.cmd`, `${base}.exe`, base] : [base];
}

function detectBinary(
	baseName: string,
	versionArgs: string[],
	options?: {
		configuredPath?: string;
		workspaceRoots?: string[];
		checkAwaTools?: boolean;
	}
): DetectedTsTool {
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

export function detectTypeScriptTooling(
	settings?: Partial<TypeScriptExtensionSettings>,
	workspaceRoots: string[] = []
): TypeScriptToolingStatus {
	let tsdkTscPath: string | undefined;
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

export function buildTypeScriptDoctorReport(
	tooling: TypeScriptToolingStatus,
	workspace: TsWorkspaceSnapshot | null
): TypeScriptDoctorReport {
	const recommendations: string[] = [];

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

	const health: TypeScriptDoctorReport['health'] = !tooling.node.available
		? 'missing-runtime'
		: (!tooling.languageServer.available || !tooling.tsc.available)
			? 'degraded'
			: 'healthy';

	const scriptCount = (workspace?.packages ?? []).reduce((sum, p) => sum + Object.keys(p.scripts).length, 0);

	const summaryLines: string[] = [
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
