// Read-only Rust toolchain & companion tools detector:
// rustc, cargo, rust-analyzer, rustfmt, cargo-clippy, and lldb / codelldb.
// Never modifies user toolchains, rustup settings, or installed binaries.

import { execFileSync } from 'node:child_process';
import { existsSync, statSync } from 'node:fs';
import { homedir } from 'node:os';
import { delimiter, join, resolve } from 'node:path';
import type { CargoWorkspaceSnapshot } from '../cargo/cargoTomlParser.ts';
import type { RustExtensionSettings } from '../host/vscodeSafe.ts';

export interface DetectedRustTool {
	available: boolean;
	path: string | null;
	version: string | null;
	source: 'config' | 'path' | 'cargo-home' | 'awacode-tools' | 'cargo-subcommand' | 'not-found';
}

export interface RustToolingStatus {
	platform: NodeJS.Platform;
	arch: string;
	rustc: DetectedRustTool;
	cargo: DetectedRustTool;
	rustAnalyzer: DetectedRustTool;
	rustfmt: DetectedRustTool;
	clippy: DetectedRustTool;
	debugger: DetectedRustTool & { debuggerKind: 'codelldb' | 'lldb' | null };
}

export interface RustDoctorReport {
	health: 'healthy' | 'degraded' | 'missing-rustc';
	tooling: RustToolingStatus;
	workspace: {
		roots: string[];
		manifestCount: number;
		hasWorkspace: boolean;
		memberCount: number;
		primaryCrate: string | null;
		edition: string | null;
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

function detectRustTool(
	baseName: string,
	versionArgs: string[],
	options?: { configuredPath?: string }
): DetectedRustTool {
	const names = exeNames(baseName);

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

	const pathDirs = (process.env.PATH ?? '').split(delimiter).filter(Boolean);
	const fromPath = searchDirs(pathDirs, names);
	if (fromPath) {
		return {
			available: true,
			path: fromPath,
			version: safeExecFirstLine(fromPath, versionArgs),
			source: 'path',
		};
	}

	const home = homedir();
	const cargoHomeBins: string[] = [];
	if (process.env.CARGO_HOME) cargoHomeBins.push(join(process.env.CARGO_HOME, 'bin'));
	cargoHomeBins.push(join(home, '.cargo', 'bin'));
	const fromCargoHome = searchDirs(cargoHomeBins, names);
	if (fromCargoHome) {
		return {
			available: true,
			path: fromCargoHome,
			version: safeExecFirstLine(fromCargoHome, versionArgs),
			source: 'cargo-home',
		};
	}

	const awaDir = join(home, '.awacode', 'tools', baseName);
	const fromAwa = searchDirs([awaDir], names);
	if (fromAwa) {
		return {
			available: true,
			path: fromAwa,
			version: safeExecFirstLine(fromAwa, versionArgs),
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

export function detectRustTooling(settings?: Partial<RustExtensionSettings>): RustToolingStatus {
	const rustc = detectRustTool('rustc', ['--version'], { configuredPath: settings?.rustcPath });
	const cargo = detectRustTool('cargo', ['--version'], { configuredPath: settings?.cargoPath });
	const rustAnalyzer = detectRustTool('rust-analyzer', ['--version'], { configuredPath: settings?.rustAnalyzerPath });
	const rustfmt = detectRustTool('rustfmt', ['--version']);

	let clippy = detectRustTool('cargo-clippy', ['--version']);
	if (!clippy.available && cargo.available && cargo.path) {
		const clippyVer = safeExecFirstLine(cargo.path, ['clippy', '--version']);
		if (clippyVer) {
			clippy = {
				available: true,
				path: cargo.path,
				version: clippyVer,
				source: 'cargo-subcommand',
			};
		}
	}

	const codelldb = detectRustTool('codelldb', ['--version']);
	const lldb = codelldb.available ? null : detectRustTool('lldb', ['--version']);
	const debuggerTool: RustToolingStatus['debugger'] = codelldb.available
		? { ...codelldb, debuggerKind: 'codelldb' }
		: (lldb && lldb.available
			? { ...lldb, debuggerKind: 'lldb' }
			: { available: false, path: null, version: null, source: 'not-found', debuggerKind: null });

	return {
		platform: process.platform,
		arch: process.arch,
		rustc,
		cargo,
		rustAnalyzer,
		rustfmt,
		clippy,
		debugger: debuggerTool,
	};
}

export function buildRustDoctorReport(
	tooling: RustToolingStatus,
	workspace: CargoWorkspaceSnapshot | null
): RustDoctorReport {
	const recommendations: string[] = [];

	if (!tooling.rustc.available || !tooling.cargo.available) {
		recommendations.push('Install the Rust toolchain via rustup (https://rustup.rs) or configure `awacode.rust.cargoPath` / `awacode.rust.rustcPath`.');
	}
	if (!tooling.rustAnalyzer.available) {
		recommendations.push('Install `rust-analyzer` (`rustup component add rust-analyzer`) for full Rust LSP IntelliSense and macro expansion.');
	}
	if (!tooling.rustfmt.available) {
		recommendations.push('Install `rustfmt` (`rustup component add rustfmt`) for automatic formatting.');
	}
	if (!tooling.clippy.available) {
		recommendations.push('Install `clippy` (`rustup component add clippy`) for idiomatic Rust linting.');
	}
	if (!tooling.debugger.available) {
		recommendations.push('Install `lldb` or `codelldb` to enable `awa-lldb` native Rust debugging.');
	}

	const health: RustDoctorReport['health'] = (!tooling.rustc.available || !tooling.cargo.available)
		? 'missing-rustc'
		: (!tooling.rustAnalyzer.available || !tooling.clippy.available || !tooling.rustfmt.available)
			? 'degraded'
			: 'healthy';

	const primary = workspace?.primaryCrate ?? null;
	const wsSection = workspace?.workspaceManifest?.workspace ?? null;
	const edition = primary?.package?.edition ?? wsSection?.packageEdition ?? null;

	const summaryLines: string[] = [
		`AwA Rust Doctor — status: ${health.toUpperCase()} (${tooling.platform}/${tooling.arch})`,
		`  rustc: ${tooling.rustc.available ? `${tooling.rustc.version ?? 'ok'} (${tooling.rustc.path})` : 'not found'}`,
		`  cargo: ${tooling.cargo.available ? `${tooling.cargo.version ?? 'ok'} (${tooling.cargo.path})` : 'not found'}`,
		`  rust-analyzer: ${tooling.rustAnalyzer.available ? `${tooling.rustAnalyzer.version ?? 'ok'} (${tooling.rustAnalyzer.path})` : 'not found'}`,
		`  rustfmt: ${tooling.rustfmt.available ? `${tooling.rustfmt.version ?? 'ok'} (${tooling.rustfmt.path})` : 'not found'}`,
		`  cargo-clippy: ${tooling.clippy.available ? `${tooling.clippy.version ?? 'ok'} (${tooling.clippy.path})` : 'not found'}`,
		`  debugger (lldb/codelldb): ${tooling.debugger.available ? `${tooling.debugger.debuggerKind} ${tooling.debugger.version ?? 'ok'} (${tooling.debugger.path})` : 'not found'}`,
		`  workspace: ${workspace?.manifests.length ?? 0} Cargo.toml manifest(s)` +
		(primary?.package?.name ? `, primary=${primary.package.name}` : '') +
		(edition ? ` (edition ${edition})` : ''),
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
			manifestCount: workspace?.manifests.length ?? 0,
			hasWorkspace: Boolean(wsSection),
			memberCount: wsSection?.members.length ?? 0,
			primaryCrate: primary?.package?.name ?? null,
			edition,
		},
		recommendations,
		summaryLines,
	};
}
