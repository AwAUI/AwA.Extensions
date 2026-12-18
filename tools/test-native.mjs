#!/usr/bin/env node
// Builds every official extension's NativeAOT C# host (`extensions/<name>/native/*.csproj`, warnings as errors with the
// AOT/trim analyzers) and runs its xUnit tests (`extensions/<name>/native/tests/*.csproj`).
//
//   node tools/test-native.mjs                          # Debug, every extension
//   node tools/test-native.mjs --configuration Release
//   node tools/test-native.mjs --extension awa-go
//
// AWA_CODE_ROOT points at an AwA.Code checkout (the AwA.Code.Extensibility SDK); locally it sits next to this repository.

import { execFileSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = resolve(fileURLToPath(new URL('..', import.meta.url)));
const extensionsRoot = join(repoRoot, 'extensions');

function parseArgs(argv) {
	const options = { configuration: 'Debug', extension: null };
	for (let i = 0; i < argv.length; i++) {
		const arg = argv[i];
		if (arg === '--configuration' || arg === '-c') options.configuration = argv[++i];
		else if (arg === '--extension') options.extension = argv[++i];
		else throw new Error(`Unknown argument: ${arg}`);
	}
	return options;
}

function findProject(dir) {
	if (!existsSync(dir)) return null;
	const project = readdirSync(dir).find(f => f.endsWith('.csproj'));
	return project ? join(dir, project) : null;
}

function dotnet(args) {
	const extra = process.env.AWA_CODE_ROOT ? [`-p:AwaCodeRoot=${resolve(process.env.AWA_CODE_ROOT)}/`] : [];
	execFileSync('dotnet', [...args, '--nologo', ...extra], {
		stdio: 'inherit',
		env: { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' },
	});
}

const options = parseArgs(process.argv.slice(2));
const tested = [];
for (const name of readdirSync(extensionsRoot).sort()) {
	if (options.extension && name !== options.extension) continue;
	const extDir = join(extensionsRoot, name);
	const pkgPath = join(extDir, 'package.json');
	if (!existsSync(pkgPath)) continue;
	const pkg = JSON.parse(readFileSync(pkgPath, 'utf8'));
	const project = findProject(join(extDir, 'native'));
	if (!pkg.awa?.nativeMain || !project) {
		throw new Error(`${name}: official extensions must declare awa.nativeMain and provide native/*.csproj.`);
	}
	const testProject = findProject(join(extDir, 'native', 'tests'));
	if (!testProject) throw new Error(`${name}: missing native/tests/*.csproj.`);

	console.log(`\n▶ ${name}: build ${options.configuration}`);
	dotnet(['build', project, '-c', options.configuration]);
	console.log(`\n▶ ${name}: test`);
	dotnet(['test', testProject, '-c', options.configuration]);
	tested.push(name);
}
if (tested.length === 0) throw new Error('No native extensions matched.');
console.log(`\n✔ Native hosts built and tested: ${tested.join(', ')}`);
