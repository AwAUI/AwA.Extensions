#!/usr/bin/env node
// Publishes the packaged AwA.Extensions .vsix archives listed in artifacts/catalog.json to Open VSX.
//
// Usage:
//   OVSX_PAT=<token> node tools/publish-ovsx.mjs [options]
//
// Options:
//   --dry-run            Verify archives and report what would be published; no network writes, no token needed.
//   --only <id[,id...]>  Restrict to extension ids (e.g. awacode.go,awacode.rust).
//   --create-namespace   Create the publisher namespace on Open VSX before publishing (idempotent: "already exists" is ignored).
//   --registry <url>     Open VSX registry URL (default: https://open-vsx.org).
//   --catalog <path>     Path to catalog.json (default: artifacts/catalog.json).
//
// Safety: every archive is checked against catalog.json (SHA-256 + byte length) and the on-disk .sha256 file
// before upload, and versions already present on the registry are skipped, so re-runs are safe.
// The token is read only from the OVSX_PAT environment variable and is never printed.

import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = resolve(fileURLToPath(new URL('..', import.meta.url)));
const defaultCatalogPath = join(repoRoot, 'artifacts', 'catalog.json');

function parseArgs(argv) {
	const opts = { dryRun: false, only: null, createNamespace: false, registry: 'https://open-vsx.org', catalogPath: defaultCatalogPath };
	for (let i = 0; i < argv.length; i++) {
		const a = argv[i];
		if (a === '--dry-run') opts.dryRun = true;
		else if (a === '--create-namespace') opts.createNamespace = true;
		else if (a === '--only') opts.only = new Set((argv[++i] ?? '').split(',').map(s => s.trim()).filter(Boolean));
		else if (a === '--registry') opts.registry = (argv[++i] ?? '').replace(/\/+$/, '');
		else if (a === '--catalog') opts.catalogPath = resolve(argv[++i] ?? '');
		else throw new Error(`Unknown option: ${a}`);
	}
	if (opts.only && opts.only.size === 0) throw new Error('--only requires at least one extension id');
	try {
		const u = new URL(opts.registry);
		if (u.protocol !== 'https:') throw new Error('not https');
	} catch {
		throw new Error(`--registry must be an https URL, got '${opts.registry}'`);
	}
	return opts;
}

function runOvsx(args, token) {
	// Token is passed through the environment (ovsx reads OVSX_PAT), never on the command line.
	const res = spawnSync('npx', ['--yes', 'ovsx', ...args], {
		cwd: repoRoot,
		encoding: 'utf8',
		env: { ...process.env, OVSX_PAT: token },
		shell: process.platform === 'win32',
	});
	return { status: res.status ?? 1, out: `${res.stdout ?? ''}${res.stderr ?? ''}`.trim() };
}

async function isPublished(registry, publisher, name, version, targetPlatform = 'universal') {
	// Open VSX keeps one upload per (version, target platform); platform packages are looked up under their target.
	const target = targetPlatform === 'universal' ? '' : `/${encodeURIComponent(targetPlatform)}`;
	const url = `${registry}/api/${encodeURIComponent(publisher)}/${encodeURIComponent(name)}${target}/${encodeURIComponent(version)}`;
	const res = await fetch(url, { headers: { accept: 'application/json' } });
	if (res.status === 404) return false;
	if (!res.ok) throw new Error(`Registry lookup failed (${res.status}) for ${url}`);
	const body = await res.json();
	// Open VSX answers 200 with an "error" field for unknown namespaces / versions in some deployments.
	return !body.error;
}

function verifyArchive(entry) {
	const vsixPath = join(repoRoot, entry.vsixRelativePath);
	if (!existsSync(vsixPath)) throw new Error(`Missing archive: ${entry.vsixRelativePath} (run 'npm run pack')`);
	const bytes = readFileSync(vsixPath);
	const digest = createHash('sha256').update(bytes).digest('hex');
	if (digest !== entry.sha256) throw new Error(`${entry.id}: SHA-256 differs from catalog.json (run 'npm run pack')`);
	if (bytes.length !== entry.byteLength) throw new Error(`${entry.id}: byte length differs from catalog.json`);
	const shaFile = `${vsixPath}.sha256`;
	if (!existsSync(shaFile)) throw new Error(`${entry.id}: missing ${entry.vsixRelativePath}.sha256`);
	if (!readFileSync(shaFile, 'utf8').startsWith(digest)) throw new Error(`${entry.id}: .sha256 file does not match archive`);
	return vsixPath;
}

async function main() {
	const opts = parseArgs(process.argv.slice(2));
	const token = process.env.OVSX_PAT ?? '';
	if (!opts.dryRun && !token) throw new Error('OVSX_PAT is not set. Export your Open VSX access token, or use --dry-run.');

	if (!existsSync(opts.catalogPath)) throw new Error(`Missing catalog: ${opts.catalogPath} (run 'npm run pack')`);
	const catalog = JSON.parse(readFileSync(opts.catalogPath, 'utf8'));
	let entries = catalog.extensions;
	if (opts.only) {
		const known = new Set(entries.map(e => e.id));
		for (const id of opts.only) if (!known.has(id)) throw new Error(`--only: unknown extension id '${id}'`);
		entries = entries.filter(e => opts.only.has(e.id));
	}

	// Each extension publishes its universal package plus any platform packages (NativeAOT host) from the catalog;
	// ovsx reads the target platform from extension.vsixmanifest.
	const packages = entries.flatMap(entry => [
		{ ...entry, targetPlatform: 'universal' },
		...(entry.platforms ?? []).map(p => ({
			id: entry.id, publisher: entry.publisher, name: entry.name, version: entry.version, ...p,
		})),
	]);

	// Verify everything before touching the network so a bad archive never leaves a partial release.
	const plan = packages.map(entry => ({ entry, vsixPath: verifyArchive(entry) }));

	if (opts.createNamespace && !opts.dryRun) {
		for (const publisher of new Set(entries.map(e => e.publisher))) {
			const r = runOvsx(['create-namespace', publisher, '--registryUrl', opts.registry], token);
			if (r.status === 0) console.log(`namespace '${publisher}': created`);
			else if (/already exists/i.test(r.out)) console.log(`namespace '${publisher}': already exists`);
			else throw new Error(`create-namespace '${publisher}' failed:\n${r.out}`);
		}
	}

	const summary = [];
	for (const { entry, vsixPath } of plan) {
		const label = `${entry.id}@${entry.version}${entry.targetPlatform === 'universal' ? '' : ` (${entry.targetPlatform})`}`;
		if (await isPublished(opts.registry, entry.publisher, entry.name, entry.version, entry.targetPlatform)) {
			console.log(`skip     ${label} (already on ${opts.registry})`);
			summary.push({ id: entry.id, version: entry.version, targetPlatform: entry.targetPlatform, result: 'skipped' });
			continue;
		}
		if (opts.dryRun) {
			console.log(`would publish ${label}  ${entry.vsixRelativePath}`);
			summary.push({ id: entry.id, version: entry.version, targetPlatform: entry.targetPlatform, result: 'dry-run' });
			continue;
		}
		const r = runOvsx(['publish', vsixPath, '--registryUrl', opts.registry], token);
		if (r.status !== 0) {
			console.error(`FAILED   ${label}\n${r.out}`);
			summary.push({ id: entry.id, version: entry.version, targetPlatform: entry.targetPlatform, result: 'failed' });
			continue;
		}
		console.log(`published ${label}`);
		summary.push({ id: entry.id, version: entry.version, targetPlatform: entry.targetPlatform, result: 'published' });
	}

	console.log(JSON.stringify({ registry: opts.registry, dryRun: opts.dryRun, summary }, null, 2));
	if (summary.some(s => s.result === 'failed')) process.exitCode = 1;
}

main().catch(err => {
	console.error(err instanceof Error ? err.message : err);
	process.exitCode = 1;
});
