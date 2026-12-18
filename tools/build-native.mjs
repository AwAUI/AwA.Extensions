#!/usr/bin/env node
// Builds the NativeAOT host of every extension that declares `awa.nativeMain` (an `extensions/<name>/native/*.csproj`
// project) and packs a platform-specific VSIX (`<id>-<version>-<platform>.vsix`) next to the universal one.
//
//   node tools/build-native.mjs                       # current platform, every native extension
//   node tools/build-native.mjs --target linux-x64    # cross-target (needs the matching NativeAOT toolchain)
//   node tools/build-native.mjs --extension awa-csharp

import { execFileSync } from 'node:child_process';
import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { NATIVE_TARGETS, packNativeExtension } from './pack-vsix.mjs';

const repoRoot = resolve(fileURLToPath(new URL('..', import.meta.url)));
const extensionsRoot = join(repoRoot, 'extensions');

function hostTargetPlatform() {
	const os = process.platform === 'win32' ? 'win32' : process.platform;
	return `${os}-${process.arch}`;
}

function parseArgs(argv) {
	const options = { targetPlatform: hostTargetPlatform(), extension: null, outDir: null };
	for (let i = 0; i < argv.length; i++) {
		const arg = argv[i];
		if (arg === '--target') options.targetPlatform = argv[++i];
		else if (arg === '--extension') options.extension = argv[++i];
		else if (arg === '--out-dir') options.outDir = argv[++i];
		else throw new Error(`Unknown argument: ${arg}`);
	}
	return options;
}

/**
 * macOS arm64 refuses to run unsigned Mach-O binaries. The NativeAOT link step adds an ad-hoc (linker) signature;
 * verify it and fall back to an explicit ad-hoc signature. Developer ID signing, when configured, happens later.
 */
export function ensureMacSignature(executablePath) {
	if (process.platform !== 'darwin') {
		throw new Error(`darwin targets must be built on macOS (codesign is required for ${executablePath}).`);
	}
	try {
		execFileSync('codesign', ['--verify', '--strict', executablePath], { stdio: 'pipe' });
	} catch {
		execFileSync('codesign', ['--force', '--sign', '-', executablePath], { stdio: 'pipe' });
		execFileSync('codesign', ['--verify', '--strict', executablePath], { stdio: 'pipe' });
	}
}

export function buildNativeExtensions(options) {
	const rid = NATIVE_TARGETS[options.targetPlatform];
	if (!rid) {
		throw new Error(`Unsupported target platform '${options.targetPlatform}'. Expected one of ${Object.keys(NATIVE_TARGETS).join(', ')}.`);
	}
	const results = [];
	for (const name of readdirSync(extensionsRoot).sort()) {
		if (options.extension && name !== options.extension) continue;
		const extDir = join(extensionsRoot, name);
		const pkgPath = join(extDir, 'package.json');
		const nativeDir = join(extDir, 'native');
		if (!existsSync(pkgPath) || !existsSync(nativeDir)) continue;
		const pkg = JSON.parse(readFileSync(pkgPath, 'utf8'));
		if (!pkg.awa?.nativeMain?.path) continue;
		const project = readdirSync(nativeDir).find(f => f.endsWith('.csproj'));
		if (!project) throw new Error(`${nativeDir} has no .csproj`);

		const publishDir = mkdtempSync(join(tmpdir(), `awa-native-${name}-`));
		try {
			const publishArgs = ['publish', join(nativeDir, project), '-c', 'Release', '-r', rid, '-o', publishDir, '--nologo'];
			// CI checks out AwA.Code (the AwA.Code.Extensibility SDK) elsewhere; locally it sits next to this repository.
			if (process.env.AWA_CODE_ROOT) publishArgs.push(`-p:AwaCodeRoot=${resolve(process.env.AWA_CODE_ROOT)}/`);
			execFileSync('dotnet', publishArgs, {
				stdio: 'inherit',
				env: { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' },
			});
			const exeName = pkg.awa.nativeMain.path.split('/').pop() + (rid.startsWith('win-') ? '.exe' : '');
			if (options.targetPlatform.startsWith('darwin-')) ensureMacSignature(join(publishDir, exeName));
			results.push(packNativeExtension(extDir, {
				targetPlatform: options.targetPlatform,
				executablePath: join(publishDir, exeName),
				outDir: options.outDir ?? undefined,
			}));
		} finally {
			rmSync(publishDir, { recursive: true, force: true });
		}
	}
	return results;
}

const isCli = resolve(process.argv[1] ?? '') === resolve(fileURLToPath(import.meta.url));
if (isCli) {
	console.log(JSON.stringify(buildNativeExtensions(parseArgs(process.argv.slice(2))), null, 2));
}
