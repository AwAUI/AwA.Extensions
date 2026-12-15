// Real NuGet v3 Search & Install, Outdated Package Scanner, and CPM-Aware Package Removal commands:
// - awacode.csharp.nuget.searchAndInstall
// - awacode.csharp.nuget.checkOutdated
// - awacode.csharp.nuget.removePackage

import { execFile } from 'node:child_process';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { promisify } from 'node:util';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { QuickPickItem } from '../host/vscodeTypes.ts';
import {
	compareNuGetVersions,
	discoverNuGetConfigSources,
	fetchNuGetPackageVersions,
	formatDownloadCount,
	removeCpmPackageVersion,
	removeCsprojPackageReference,
	searchNuGetPackages,
	upsertCpmPackageVersion,
	upsertCsprojPackageReference,
	type NuGetSearchResultItem,
} from '../nuget/nugetClient.ts';
import { detectCSharpTooling } from '../server/serverDetector.ts';
import type { ParsedProject } from '../solution/solutionParser.ts';
import type { CSharpWorkspaceModel } from '../solution/workspaceModel.ts';

const execFileAsync = promisify(execFile);

interface SearchPickItem extends QuickPickItem {
	pkg?: NuGetSearchResultItem;
}

export interface OutdatedPackageEntry {
	id: string;
	installedVersion: string;
	latestVersion: string;
	projectNames: string[];
	projectPaths: string[];
	cpmPropsPath: string | null;
	isOutdated: boolean;
}

function isCpmEnabledForProject(project: ParsedProject, snap: ReturnType<CSharpWorkspaceModel['scan']>): string | null {
	if (!project.directoryPackagesPropsPath) return null;
	const found = snap.directoryPackagesProps.find(
		d => resolve(d.filePath) === resolve(project.directoryPackagesPropsPath!)
	);
	return found?.managePackageVersionsCentrally ? found.filePath : null;
}

export async function installPackageWithCpmAwareness(options: {
	project: ParsedProject;
	packageId: string;
	version: string;
	cpmPropsPath: string | null;
	dotnetPath: string | null;
	useDotnetCli?: boolean;
}): Promise<{
	ok: boolean;
	mode: 'cpm-xml' | 'dotnet-cli' | 'csproj-xml';
	cpmPropsPath: string | null;
	projectPath: string;
	packageId: string;
	version: string;
	error?: string;
}> {
	const { project, packageId, version, cpmPropsPath, dotnetPath } = options;

	if (cpmPropsPath && existsSync(cpmPropsPath)) {
		const rawProps = readFileSync(cpmPropsPath, 'utf8');
		const updatedProps = upsertCpmPackageVersion(rawProps, packageId, version);
		if (updatedProps.changed) {
			writeFileSync(cpmPropsPath, updatedProps.xml, 'utf8');
		}
		const rawProj = readFileSync(project.filePath, 'utf8');
		const updatedProj = upsertCsprojPackageReference(rawProj, packageId, null);
		if (updatedProj.changed) {
			writeFileSync(project.filePath, updatedProj.xml, 'utf8');
		}
		return {
			ok: true,
			mode: 'cpm-xml',
			cpmPropsPath,
			projectPath: project.filePath,
			packageId,
			version,
		};
	}

	if (options.useDotnetCli !== false && dotnetPath) {
		try {
			await execFileAsync(
				dotnetPath,
				['add', project.filePath, 'package', packageId, '--version', version, '--no-restore'],
				{ cwd: dirname(project.filePath), timeout: 60_000 }
			);
			return {
				ok: true,
				mode: 'dotnet-cli',
				cpmPropsPath: null,
				projectPath: project.filePath,
				packageId,
				version,
			};
		} catch {
			// Fallback cleanly to deterministic XML update below
		}
	}

	const rawProj = readFileSync(project.filePath, 'utf8');
	const updatedProj = upsertCsprojPackageReference(rawProj, packageId, version);
	if (updatedProj.changed) {
		writeFileSync(project.filePath, updatedProj.xml, 'utf8');
	}
	return {
		ok: true,
		mode: 'csproj-xml',
		cpmPropsPath: null,
		projectPath: project.filePath,
		packageId,
		version,
	};
}

export function registerNuGetCommands(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel,
	onMutated?: () => void
): void {
	const { vscode, context } = runtime;

	function getNuGetEndpoints(overrides?: { searchUrl?: string; flatContainerUrl?: string }) {
		const settings = runtime.getSettings();
		return {
			searchUrl: overrides?.searchUrl || settings.nugetSearchUrl || undefined,
			flatContainerUrl: overrides?.flatContainerUrl || settings.nugetFlatContainerUrl || undefined,
		};
	}

	async function pickPackageInteractively(searchUrl?: string): Promise<NuGetSearchResultItem | undefined> {
		if (typeof vscode.window.createQuickPick === 'function') {
			return await new Promise<NuGetSearchResultItem | undefined>(resolvePromise => {
				const qp = vscode.window.createQuickPick!<SearchPickItem>();
				qp.title = 'NuGet Search & Install (搜索并安装 NuGet 包)';
				qp.placeholder = 'Type NuGet package name (e.g. Serilog, Humanizer, Dapper)...';
				qp.matchOnDescription = true;
				qp.matchOnDetail = true;

				let activeAbort: AbortController | null = null;
				let debounceTimer: ReturnType<typeof setTimeout> | null = null;
				let settled = false;

				const finish = (val: NuGetSearchResultItem | undefined) => {
					if (settled) return;
					settled = true;
					if (debounceTimer) clearTimeout(debounceTimer);
					activeAbort?.abort();
					qp.dispose();
					resolvePromise(val);
				};

				const runQuery = async (text: string) => {
					const trimmed = text.trim();
					if (!trimmed) {
						qp.items = [];
						qp.busy = false;
						return;
					}
					activeAbort?.abort();
					activeAbort = new AbortController();
					qp.busy = true;
					try {
						const results = await searchNuGetPackages(trimmed, {
							searchUrl,
							signal: activeAbort.signal,
							take: 20,
						});
						qp.items = results.map(pkg => ({
							label: `${pkg.verified ? '✓ ' : ''}${pkg.id}`,
							description: `${pkg.version} • ${formatDownloadCount(pkg.totalDownloads)} downloads`,
							detail: pkg.description || undefined,
							pkg,
						}));
					} catch {
						if (!activeAbort.signal.aborted) {
							qp.items = [{ label: 'NuGet search failed or timed out', description: trimmed }];
						}
					} finally {
						qp.busy = false;
					}
				};

				qp.onDidChangeValue(val => {
					if (debounceTimer) clearTimeout(debounceTimer);
					debounceTimer = setTimeout(() => { void runQuery(val); }, 180);
				});
				qp.onDidAccept(() => {
					const selected = qp.selectedItems[0] ?? qp.activeItems[0];
					finish(selected?.pkg);
				});
				qp.onDidHide(() => finish(undefined));
				qp.show();
			});
		}

		// Fallback for minimal hosts without createQuickPick
		const query = await vscode.window.showInputBox({
			title: 'NuGet Search & Install (搜索 NuGet 包)',
			prompt: 'Enter NuGet search query',
			placeHolder: 'Serilog',
		});
		if (!query) return undefined;
		const results = await searchNuGetPackages(query, { searchUrl, take: 20 });
		if (results.length === 0) return undefined;
		const picked = await vscode.window.showQuickPick(
			results.map(pkg => ({
				label: `${pkg.verified ? '✓ ' : ''}${pkg.id}`,
				description: `${pkg.version} • ${formatDownloadCount(pkg.totalDownloads)} downloads`,
				detail: pkg.description || undefined,
				pkg,
			})),
			{ title: `NuGet Results for '${query}'`, matchOnDetail: true }
		);
		return picked?.pkg;
	}

	// 1. NuGet v3 Search & Install (CPM-aware)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.nuget.searchAndInstall', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				query?: string;
				packageId?: string;
				version?: string;
				projectPath?: string;
				workspaceRoot?: string;
				searchUrl?: string;
				flatContainerUrl?: string;
				useDotnetCli?: boolean;
				nonInteractive?: boolean;
			} | undefined;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snap = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
			});
			const endpoints = getNuGetEndpoints(args);
			const sourcesInfo = discoverNuGetConfigSources(roots);

			if (snap.projects.length === 0) {
				await runtime.notify('warning', 'No .csproj / .fsproj projects found in workspace.');
				return { ok: false, reason: 'no-projects' };
			}

			// Select target project
			let project: ParsedProject | undefined = args?.projectPath
				? snap.projects.find(p => resolve(p.filePath) === resolve(args.projectPath!))
				: undefined;
			if (!project) {
				if (snap.projects.length === 1 || args?.nonInteractive) {
					project = snap.projects[0];
				} else {
					const pickedProj = await vscode.window.showQuickPick(
						snap.projects.map(p => ({ label: p.name, detail: p.filePath, project: p })),
						{ title: 'NuGet Install — Select Target Project', placeHolder: 'Choose target .csproj' }
					);
					if (!pickedProj) return { ok: false, cancelled: true };
					project = pickedProj.project;
				}
			}

			// Search NuGet v3 if packageId not provided directly
			let selectedId = args?.packageId;
			let selectedVersion = args?.version;
			let searchResults: NuGetSearchResultItem[] = [];

			if (!selectedId) {
				if (args?.query && args?.nonInteractive) {
					searchResults = await searchNuGetPackages(args.query, { searchUrl: endpoints.searchUrl, take: 20 });
					if (searchResults.length === 0) {
						return { ok: false, reason: 'no-search-results', query: args.query };
					}
					selectedId = searchResults[0].id;
					selectedVersion = selectedVersion ?? searchResults[0].version;
				} else {
					const pickedPkg = await pickPackageInteractively(endpoints.searchUrl);
					if (!pickedPkg) return { ok: false, cancelled: true };
					selectedId = pickedPkg.id;
					selectedVersion = selectedVersion ?? pickedPkg.version;
				}
			}

			// Fetch available versions from flatcontainer if version not pinned
			if (!selectedVersion) {
				const verInfo = await fetchNuGetPackageVersions(selectedId, { flatContainerUrl: endpoints.flatContainerUrl });
				if (args?.nonInteractive) {
					selectedVersion = verInfo.latestStable ?? verInfo.latestPrerelease ?? '';
				} else {
					const sortedDesc = [...verInfo.versions].reverse().slice(0, 30);
					const pickedVer = await vscode.window.showQuickPick(
						sortedDesc.map(v => ({
							label: v,
							description: v === verInfo.latestStable ? 'Latest Stable' : (v.includes('-') ? 'Prerelease' : ''),
						})),
						{ title: `Select Version for ${selectedId}`, placeHolder: 'Choose package version' }
					);
					if (!pickedVer) return { ok: false, cancelled: true };
					selectedVersion = pickedVer.label;
				}
			}

			if (!selectedVersion) {
				return { ok: false, reason: 'no-version-found', packageId: selectedId };
			}

			const cpmPropsPath = isCpmEnabledForProject(project, snap);
			const tooling = detectCSharpTooling(settings);
			const installRes = await installPackageWithCpmAwareness({
				project,
				packageId: selectedId,
				version: selectedVersion,
				cpmPropsPath,
				dotnetPath: tooling.dotnet.path,
				useDotnetCli: args?.useDotnetCli,
			});

			onMutated?.();
			await runtime.notify(
				'info',
				`Installed ${selectedId} ${selectedVersion} into ${project.name} (${installRes.mode}).`
			);

			return {
				...installRes,
				nugetConfigPath: sourcesInfo.configPath,
				searchResultCount: searchResults.length,
			};
		})
	);

	// 2. Check Outdated NuGet Packages + One-Click Upgrade
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.nuget.checkOutdated', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				workspaceRoot?: string;
				flatContainerUrl?: string;
				upgradePackageId?: string;
				upgradeAll?: boolean;
				useDotnetCli?: boolean;
				nonInteractive?: boolean;
			} | undefined;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snap = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
			});
			const endpoints = getNuGetEndpoints(args);

			// Group installed packages by ID
			const installedMap = new Map<string, {
				id: string;
				installedVersion: string;
				projectNames: string[];
				projectPaths: string[];
				cpmPropsPath: string | null;
			}>();

			for (const proj of snap.projects) {
				const cpmPath = isCpmEnabledForProject(proj, snap);
				for (const pkg of proj.packageReferences) {
					if (!pkg.resolvedVersion || pkg.versionSource === 'global') continue;
					const key = pkg.id.toLowerCase();
					let entry = installedMap.get(key);
					if (!entry) {
						entry = {
							id: pkg.id,
							installedVersion: pkg.resolvedVersion,
							projectNames: [],
							projectPaths: [],
							cpmPropsPath: cpmPath,
						};
						installedMap.set(key, entry);
					}
					if (!entry.projectPaths.includes(proj.filePath)) {
						entry.projectNames.push(proj.name);
						entry.projectPaths.push(proj.filePath);
					}
					if (!entry.cpmPropsPath && cpmPath) entry.cpmPropsPath = cpmPath;
				}
			}

			const entries: OutdatedPackageEntry[] = [];
			const list = [...installedMap.values()];
			// Bounded concurrency (6 parallel requests)
			const concurrency = 6;
			for (let i = 0; i < list.length; i += concurrency) {
				const slice = list.slice(i, i + concurrency);
				const batch = await Promise.all(
					slice.map(async item => {
						try {
							const verInfo = await fetchNuGetPackageVersions(item.id, {
								flatContainerUrl: endpoints.flatContainerUrl,
							});
							const latest = verInfo.latestStable ?? verInfo.latestPrerelease ?? item.installedVersion;
							const isOutdated = compareNuGetVersions(item.installedVersion, latest) < 0;
							return {
								...item,
								latestVersion: latest,
								isOutdated,
							};
						} catch {
							return {
								...item,
								latestVersion: item.installedVersion,
								isOutdated: false,
							};
						}
					})
				);
				entries.push(...batch);
			}

			const outdated = entries.filter(e => e.isOutdated).sort((a, b) => a.id.localeCompare(b.id));
			const upgraded: Array<{ id: string; from: string; to: string }> = [];
			const tooling = detectCSharpTooling(settings);

			const applyUpgrade = async (target: OutdatedPackageEntry) => {
				for (const projPath of target.projectPaths) {
					const proj = snap.projects.find(p => p.filePath === projPath);
					if (!proj) continue;
					await installPackageWithCpmAwareness({
						project: proj,
						packageId: target.id,
						version: target.latestVersion,
						cpmPropsPath: target.cpmPropsPath,
						dotnetPath: tooling.dotnet.path,
						useDotnetCli: args?.useDotnetCli,
					});
				}
				upgraded.push({ id: target.id, from: target.installedVersion, to: target.latestVersion });
			};

			if (args?.upgradeAll) {
				for (const item of outdated) {
					await applyUpgrade(item);
				}
			} else if (args?.upgradePackageId) {
				const found = outdated.find(o => o.id.toLowerCase() === args.upgradePackageId!.toLowerCase());
				if (found) await applyUpgrade(found);
			} else if (!args?.nonInteractive && outdated.length > 0) {
				const picked = await vscode.window.showQuickPick(
					outdated.map(o => ({
						label: `${o.id}: ${o.installedVersion} → ${o.latestVersion}`,
						description: o.projectNames.join(', '),
						detail: o.cpmPropsPath ? `CPM: ${o.cpmPropsPath}` : o.projectPaths[0],
						entry: o,
					})),
					{
						title: `Outdated NuGet Packages (${outdated.length}) — Select to Upgrade`,
						placeHolder: 'Pick a package to upgrade to latest stable version',
					}
				);
				if (picked) {
					await applyUpgrade(picked.entry);
				}
			}

			if (upgraded.length > 0) {
				onMutated?.();
			}

			return {
				ok: true,
				checkedCount: entries.length,
				outdatedCount: outdated.length,
				outdated,
				upgraded,
			};
		})
	);

	// 3. Remove NuGet Package (CPM-aware)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.nuget.removePackage', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				projectPath?: string;
				packageId?: string;
				pruneUnusedCpm?: boolean;
				workspaceRoot?: string;
			} | undefined;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snap = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
			});

			const allInstalled: Array<{ project: ParsedProject; id: string; version: string | null }> = [];
			for (const proj of snap.projects) {
				for (const pkg of proj.packageReferences) {
					if (pkg.versionSource === 'global') continue;
					allInstalled.push({ project: proj, id: pkg.id, version: pkg.resolvedVersion });
				}
			}

			let targetProject: ParsedProject | undefined = args?.projectPath
				? snap.projects.find(p => resolve(p.filePath) === resolve(args.projectPath!))
				: undefined;
			let packageId = args?.packageId;

			if (!targetProject || !packageId) {
				const candidates = targetProject
					? allInstalled.filter(i => i.project.filePath === targetProject!.filePath)
					: allInstalled;
				if (candidates.length === 0) {
					await runtime.notify('info', 'No removable NuGet packages found.');
					return { ok: false, reason: 'no-packages' };
				}
				const picked = await vscode.window.showQuickPick(
					candidates.map(c => ({
						label: `${c.id} ${c.version ?? ''}`.trim(),
						description: c.project.name,
						detail: c.project.filePath,
						item: c,
					})),
					{ title: 'Remove NuGet Package (移除 NuGet 包)', placeHolder: 'Select package to remove' }
				);
				if (!picked) return { ok: false, cancelled: true };
				targetProject = picked.item.project;
				packageId = picked.item.id;
			}

			const rawProj = readFileSync(targetProject.filePath, 'utf8');
			const removedProj = removeCsprojPackageReference(rawProj, packageId);
			if (removedProj.changed) {
				writeFileSync(targetProject.filePath, removedProj.xml, 'utf8');
			}

			let prunedFromCpm = false;
			const cpmPath = isCpmEnabledForProject(targetProject, snap);
			if (cpmPath && (args?.pruneUnusedCpm ?? true)) {
				const stillUsedElsewhere = snap.projects.some(
					p => resolve(p.filePath) !== resolve(targetProject!.filePath)
						&& p.packageReferences.some(pr => pr.id.toLowerCase() === packageId!.toLowerCase())
				);
				if (!stillUsedElsewhere && existsSync(cpmPath)) {
					const rawProps = readFileSync(cpmPath, 'utf8');
					const pruned = removeCpmPackageVersion(rawProps, packageId);
					if (pruned.changed) {
						writeFileSync(cpmPath, pruned.xml, 'utf8');
						prunedFromCpm = true;
					}
				}
			}

			onMutated?.();
			await runtime.notify(
				'info',
				`Removed ${packageId} from ${targetProject.name}${prunedFromCpm ? ' (and pruned Directory.Packages.props)' : ''}.`
			);

			return {
				ok: true,
				removedFromProject: removedProj.changed,
				prunedFromCpm,
				projectPath: targetProject.filePath,
				packageId,
			};
		})
	);
}
