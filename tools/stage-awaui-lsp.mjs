#!/usr/bin/env node
// Publishes the AwAUI language server (src/tools/AwAUI.LanguageServer in an AwAUI checkout) into
// extensions/awa-awaui/server/ so platform packages of awacode.awaui bundle it. awaui-lsp is not on NuGet yet.
//
//   node tools/stage-awaui-lsp.mjs                     # AwAUI checkout next to this repository (../AwAUI)
//   AWAUI_ROOT=/path/to/AwAUI node tools/stage-awaui-lsp.mjs
//
// The server is framework-dependent (net10.0, RollForward=LatestMajor), so one build serves every platform and
// AwA.Code starts it as `<absolute dotnet> server/awaui-lsp.dll`.

import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, rmSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = resolve(fileURLToPath(new URL('..', import.meta.url)));
export const SERVER_DIR = join(repoRoot, 'extensions', 'awa-awaui', 'server');
const PROJECT = join('src', 'tools', 'AwAUI.LanguageServer', 'AwAUI.LanguageServer.csproj');
const PREVIEW_WORKER_PROJECT = join('src', 'tools', 'AwAUI.PreviewWorker', 'AwAUI.PreviewWorker.csproj');

export function resolveAwaUiRoot() {
	return resolve(process.env.AWAUI_ROOT ?? join(repoRoot, '..', 'AwAUI'));
}

function publishTool(project, framework) {
	execFileSync('dotnet', [
		'publish', project,
		'-c', 'Release',
		'-f', framework,
		'-o', SERVER_DIR,
		'--nologo',
		'-p:UseAppHost=false',
		'-p:DebugType=none',
		'-p:GenerateDocumentationFile=false',
		// Roslyn ships a dozen satellite resource languages; the server only needs its neutral (English) messages.
		'-p:SatelliteResourceLanguages=en',
	], {
		stdio: 'inherit',
		env: { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' },
	});
}

export function stageAwaUiLanguageServer({ awauiRoot = resolveAwaUiRoot(), framework = 'net10.0' } = {}) {
	const project = join(awauiRoot, PROJECT);
	if (!existsSync(project)) {
		throw new Error(`AwAUI language server project not found at ${project}. Set AWAUI_ROOT to an AwAUI checkout.`);
	}
	const previewProject = join(awauiRoot, PREVIEW_WORKER_PROJECT);
	rmSync(SERVER_DIR, { recursive: true, force: true });
	mkdirSync(SERVER_DIR, { recursive: true });
	publishTool(project, framework);
	if (existsSync(previewProject)) {
		// Stages awaui-preview.dll (+ AwAUI.HotReload.Agent.dll) beside awaui-lsp.dll so PreviewOrchestrator
		// and HotReloadCoordinator find them in AppContext.BaseDirectory with zero extra configuration.
		publishTool(previewProject, framework);
	}
	const dll = join(SERVER_DIR, 'awaui-lsp.dll');
	if (!existsSync(dll)) throw new Error(`dotnet publish did not produce ${dll}.`);
	// XML docs and symbols only add size.
	for (const name of readdirSync(SERVER_DIR)) {
		if (name.endsWith('.xml') || name.endsWith('.pdb')) rmSync(join(SERVER_DIR, name), { force: true });
	}
	return {
		serverDir: SERVER_DIR,
		dll,
		previewWorkerDll: existsSync(join(SERVER_DIR, 'awaui-preview.dll')) ? join(SERVER_DIR, 'awaui-preview.dll') : null,
		hotReloadAgentDll: existsSync(join(SERVER_DIR, 'AwAUI.HotReload.Agent.dll')) ? join(SERVER_DIR, 'AwAUI.HotReload.Agent.dll') : null,
		files: readdirSync(SERVER_DIR).length,
	};
}

const isCli = resolve(process.argv[1] ?? '') === resolve(fileURLToPath(import.meta.url));
if (isCli) {
	console.log(JSON.stringify(stageAwaUiLanguageServer(), null, 2));
}
