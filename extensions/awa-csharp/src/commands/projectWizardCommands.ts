// .NET Project & Solution Scaffolding Wizard:
// - awacode.csharp.newProject (runs `dotnet new list` with built-in fallback -> dotnet new -> optional sln add)
// - awacode.csharp.newSolution (creates .slnx or .sln and activates it)
// - awacode.csharp.addProjectToSolution (adds .csproj to active .slnx / .sln)
// - awacode.csharp.removeProjectFromSolution (removes .csproj from active .slnx / .sln)
// - awacode.csharp.generateEditorConfig (generates standard Roslyn-aligned C#/.NET .editorconfig)

import { execFile } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { basename, dirname, extname, join, relative, resolve } from 'node:path';
import { promisify } from 'node:util';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import { detectCSharpTooling } from '../server/serverDetector.ts';
import { STATE_ACTIVE_SOLUTION, type CSharpWorkspaceModel } from '../solution/workspaceModel.ts';

const execFileAsync = promisify(execFile);

export interface DotnetTemplateDescriptor {
	shortName: string;
	displayName: string;
	description: string;
	languages: string[];
	tags: string;
	isTestTemplate?: boolean;
}

export const BUILTIN_DOTNET_TEMPLATES: readonly DotnetTemplateDescriptor[] = [
	{ shortName: 'console', displayName: 'Console App', description: 'Command-line .NET application', languages: ['C#'], tags: 'Common/Console' },
	{ shortName: 'classlib', displayName: 'Class Library', description: 'Reusable .NET class library', languages: ['C#'], tags: 'Common/Library' },
	{ shortName: 'webapi', displayName: 'ASP.NET Core Web API', description: 'RESTful / Minimal HTTP API service', languages: ['C#'], tags: 'Web/WebAPI' },
	{ shortName: 'mvc', displayName: 'ASP.NET Core Web App (MVC)', description: 'Model-View-Controller web application', languages: ['C#'], tags: 'Web/MVC' },
	{ shortName: 'blazor', displayName: 'Blazor Web App', description: 'Interactive Razor / Blazor web app', languages: ['C#'], tags: 'Web/Blazor' },
	{ shortName: 'xunit', displayName: 'xUnit Test Project', description: 'Unit test project using xUnit', languages: ['C#'], tags: 'Test/xUnit', isTestTemplate: true },
	{ shortName: 'nunit', displayName: 'NUnit 3 Test Project', description: 'Unit test project using NUnit', languages: ['C#'], tags: 'Test/NUnit', isTestTemplate: true },
	{ shortName: 'mstest', displayName: 'MSTest Test Project', description: 'Unit test project using MSTest', languages: ['C#'], tags: 'Test/MSTest', isTestTemplate: true },
	{ shortName: 'worker', displayName: 'Worker Service', description: 'Background hosted worker service', languages: ['C#'], tags: 'Common/Worker' },
];

export function parseDotnetNewListOutput(stdout: string): DotnetTemplateDescriptor[] {
	const lines = stdout.split(/\r?\n/);
	const templates: DotnetTemplateDescriptor[] = [];
	const seen = new Set<string>();
	let passedSeparator = false;

	for (const rawLine of lines) {
		const trimmed = rawLine.trim();
		if (!trimmed) continue;
		if (/^-{3,}/.test(trimmed)) {
			passedSeparator = true;
			continue;
		}
		if (!passedSeparator) continue;

		// Columns are separated by 2+ spaces: Template Name | Short Name | Language | Tags
		const cols = rawLine.trim().split(/\s{2,}/);
		if (cols.length < 2) continue;
		const displayName = cols[0].trim();
		const shortNames = cols[1].split(',').map(s => s.trim()).filter(Boolean);
		const langCol = (cols[2] ?? '').trim();
		const tags = (cols[3] ?? '').trim();
		const shortName = shortNames[0];
		if (!shortName || seen.has(shortName.toLowerCase())) continue;

		// Keep C#-compatible templates (or language-agnostic templates like sln/editorconfig excluded if not project)
		const langs = langCol
			? langCol.split(',').map(l => l.replace(/^\[|\]$/g, '').trim()).filter(Boolean)
			: [];
		if (langs.length > 0 && !langs.some(l => l.toLowerCase() === 'c#')) {
			continue;
		}

		seen.add(shortName.toLowerCase());
		const isTest = /\btest\b/i.test(tags) || /^(xunit|nunit|mstest)/i.test(shortName);
		templates.push({
			shortName,
			displayName,
			description: tags || displayName,
			languages: langs.length > 0 ? langs : ['C#'],
			tags,
			isTestTemplate: isTest,
		});
	}

	return templates;
}

export async function discoverDotnetTemplates(dotnetPath: string | null): Promise<{
	source: 'dotnet-new-list' | 'builtin-fallback';
	templates: DotnetTemplateDescriptor[];
}> {
	if (dotnetPath) {
		try {
			const { stdout } = await execFileAsync(dotnetPath, ['new', 'list', '--language', 'C#'], {
				timeout: 10_000,
				maxBuffer: 4 * 1024 * 1024,
			});
			const parsed = parseDotnetNewListOutput(stdout);
			if (parsed.length > 0) {
				// Prioritize well-known templates at the top while keeping all discovered C# templates
				const priorityOrder = new Map(BUILTIN_DOTNET_TEMPLATES.map((t, idx) => [t.shortName, idx]));
				parsed.sort((a, b) => {
					const pa = priorityOrder.has(a.shortName) ? priorityOrder.get(a.shortName)! : 999;
					const pb = priorityOrder.has(b.shortName) ? priorityOrder.get(b.shortName)! : 999;
					if (pa !== pb) return pa - pb;
					return a.shortName.localeCompare(b.shortName);
				});
				return { source: 'dotnet-new-list', templates: parsed };
			}
		} catch {
			// Fall back cleanly to built-in catalog below.
		}
	}
	return { source: 'builtin-fallback', templates: [...BUILTIN_DOTNET_TEMPLATES] };
}

export function validateDotnetProjectOrSolutionName(input: string): string | undefined {
	const t = (input ?? '').trim();
	if (!t) return 'Name cannot be empty / 名称不能为空。';
	if (!/^[A-Za-z_][A-Za-z0-9_.-]*$/.test(t) || t.includes('..')) {
		return 'Invalid .NET name (letters, digits, dot, underscore, hyphen; no "..").';
	}
	return undefined;
}

export function buildEmptySlnxXml(projectRelativePaths: string[] = []): string {
	if (projectRelativePaths.length === 0) {
		return '<Solution>\n</Solution>\n';
	}
	const lines = ['<Solution>'];
	for (const rel of projectRelativePaths) {
		const normalized = rel.replace(/\\/g, '/').replace(/^\.\//, '');
		lines.push(`  <Project Path="${normalized}" />`);
	}
	lines.push('</Solution>');
	return lines.join('\n') + '\n';
}

export function buildEmptySlnContent(): string {
	return [
		'',
		'Microsoft Visual Studio Solution File, Format Version 12.00',
		'# Visual Studio Version 17',
		'VisualStudioVersion = 17.0.31903.59',
		'MinimumVisualStudioVersion = 10.0.40219.1',
		'Global',
		'\tGlobalSection(SolutionConfigurationPlatforms) = preSolution',
		'\t\tDebug|Any CPU = Debug|Any CPU',
		'\t\tRelease|Any CPU = Release|Any CPU',
		'\tEndGlobalSection',
		'\tGlobalSection(SolutionProperties) = preSolution',
		'\t\tHideSolutionNode = FALSE',
		'\tEndGlobalSection',
		'EndGlobal',
		'',
	].join('\n');
}

export function addProjectToSlnxXml(
	xml: string,
	relativeProjectPath: string,
	folderName?: string | null
): { changed: boolean; xml: string; alreadyPresent: boolean } {
	const normalized = relativeProjectPath.replace(/\\/g, '/').replace(/^\.\//, '');
	const escapedCheck = normalized.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
	if (new RegExp(`<Project\\b[^>]*?Path\\s*=\\s*"${escapedCheck}"`, 'i').test(xml)) {
		return { changed: false, xml, alreadyPresent: true };
	}

	const eol = xml.includes('\r\n') ? '\r\n' : '\n';
	if (folderName) {
		const cleanFolder = `/${folderName.replace(/^\/+|\/+$/g, '')}/`;
		const escapedFolder = cleanFolder.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
		const folderRe = new RegExp(`(<Folder\\b[^>]*?Name\\s*=\\s*"${escapedFolder}"[^>]*>)([\\s\\S]*?)([ \\t]*</Folder>)`, 'i');
		if (folderRe.test(xml)) {
			const next = xml.replace(folderRe, `$1$2    <Project Path="${normalized}" />${eol}$3`);
			return { changed: true, xml: next, alreadyPresent: false };
		}
		const closeSolRe = /([ \t]*<\/Solution>)/i;
		if (closeSolRe.test(xml)) {
			const folderBlock = `  <Folder Name="${cleanFolder}">${eol}    <Project Path="${normalized}" />${eol}  </Folder>${eol}`;
			return { changed: true, xml: xml.replace(closeSolRe, `${folderBlock}$1`), alreadyPresent: false };
		}
	}

	const closeSolRe = /([ \t]*<\/Solution>)/i;
	if (closeSolRe.test(xml)) {
		const next = xml.replace(closeSolRe, `  <Project Path="${normalized}" />${eol}$1`);
		return { changed: true, xml: next, alreadyPresent: false };
	}

	return { changed: false, xml, alreadyPresent: false };
}

export function removeProjectFromSlnxXml(
	xml: string,
	relativeProjectPath: string
): { changed: boolean; xml: string } {
	const normalized = relativeProjectPath.replace(/\\/g, '/').replace(/^\.\//, '');
	const escaped = normalized.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
	const lineRe = new RegExp(`^[ \\t]*<Project\\b[^>]*?Path\\s*=\\s*"${escaped}"[^>]*/?>[ \\t]*\\r?\\n?`, 'gim');
	const next = xml.replace(lineRe, '');
	return { changed: next !== xml, xml: next };
}

export function buildStandardCSharpEditorConfig(options?: {
	useFileScopedNamespaces?: boolean;
	sortSystemUsingsFirst?: boolean;
}): string {
	const nsStyle = (options?.useFileScopedNamespaces ?? true) ? 'file_scoped:suggestion' : 'block_scoped:suggestion';
	const sortSys = (options?.sortSystemUsingsFirst ?? true) ? 'true' : 'false';

	return `# Standard C# / .NET Roslyn .editorconfig (generated by AwA C# v0.3.1)
root = true

[*]
charset = utf-8
end_of_line = lf
insert_final_newline = true
trim_trailing_whitespace = true
indent_style = space
indent_size = 4

[*.{json,yml,yaml,xml,csproj,fsproj,vbproj,props,targets,slnx,razor,cshtml,awaui}]
indent_size = 2

[*.md]
trim_trailing_whitespace = false

[*.{cs,csx}]
indent_style = space
indent_size = 4

# Organize usings
dotnet_sort_system_directives_first = ${sortSys}
dotnet_separate_import_directive_groups = false
csharp_using_directive_placement = outside_namespace:silent

# Namespace & code-block preferences
csharp_style_namespace_declarations = ${nsStyle}
csharp_prefer_braces = when_multiline:silent
csharp_new_line_before_open_brace = all
csharp_new_line_before_else = true
csharp_new_line_before_catch = true
csharp_new_line_before_finally = true

# Language keywords & var preferences
dotnet_style_predefined_type_for_locals_parameters_members = true:suggestion
dotnet_style_predefined_type_for_member_access = true:suggestion
csharp_style_var_for_built_in_types = false:silent
csharp_style_var_when_type_is_apparent = true:suggestion
csharp_style_var_elsewhere = false:silent

# Modern C# expression & pattern matching preferences
csharp_style_expression_bodied_methods = when_on_single_line:silent
csharp_style_expression_bodied_constructors = false:silent
csharp_style_expression_bodied_properties = true:silent
csharp_style_expression_bodied_accessors = true:silent
csharp_style_pattern_matching_over_is_with_cast_check = true:suggestion
csharp_style_pattern_matching_over_as_with_null_check = true:suggestion
csharp_style_prefer_switch_expression = true:suggestion
csharp_style_prefer_pattern_matching = true:suggestion
csharp_style_prefer_not_pattern = true:suggestion
csharp_style_prefer_index_operator = true:suggestion
csharp_style_prefer_range_operator = true:suggestion
csharp_prefer_simple_using_statement = true:suggestion
csharp_style_implicit_object_creation_when_type_is_apparent = true:suggestion
dotnet_style_collection_initializer = true:suggestion
dotnet_style_object_initializer = true:suggestion
dotnet_style_coalesce_expression = true:suggestion
dotnet_style_null_propagation = true:suggestion
dotnet_style_prefer_is_null_check_over_reference_equality_method = true:suggestion

# Qualification & modifier preferences
dotnet_style_qualification_for_field = false:silent
dotnet_style_qualification_for_property = false:silent
dotnet_style_qualification_for_method = false:silent
dotnet_style_qualification_for_event = false:silent
dotnet_style_require_accessibility_modifiers = for_non_interface_members:suggestion
dotnet_style_readonly_field = true:suggestion
csharp_preferred_modifier_order = public,private,protected,internal,file,static,extern,new,virtual,abstract,sealed,override,readonly,unsafe,required,volatile,async:suggestion

# Naming conventions
dotnet_naming_style.pascal_case.capitalization = pascal_case
dotnet_naming_style.camel_case.capitalization = camel_case
dotnet_naming_style.interface_style.capitalization = pascal_case
dotnet_naming_style.interface_style.required_prefix = I
dotnet_naming_style.private_field_style.capitalization = camel_case
dotnet_naming_style.private_field_style.required_prefix = _

dotnet_naming_symbols.interfaces.applicable_kinds = interface
dotnet_naming_rule.interfaces_begin_with_i.severity = suggestion
dotnet_naming_rule.interfaces_begin_with_i.symbols = interfaces
dotnet_naming_rule.interfaces_begin_with_i.style = interface_style

dotnet_naming_symbols.private_fields.applicable_kinds = field
dotnet_naming_symbols.private_fields.applicable_accessibilities = private
dotnet_naming_rule.private_fields_camel_underscore.severity = silent
dotnet_naming_rule.private_fields_camel_underscore.symbols = private_fields
dotnet_naming_rule.private_fields_camel_underscore.style = private_field_style

dotnet_naming_symbols.types_and_members.applicable_kinds = class,struct,enum,property,method,event
dotnet_naming_symbols.types_and_members.applicable_accessibilities = public,internal,protected
dotnet_naming_rule.public_members_pascal_case.severity = suggestion
dotnet_naming_rule.public_members_pascal_case.symbols = types_and_members
dotnet_naming_rule.public_members_pascal_case.style = pascal_case
`;
}

export function registerProjectWizardCommands(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel,
	onMutated?: () => void
): void {
	const { vscode, context } = runtime;

	async function addProjectFileToSolutionFile(
		solutionPath: string,
		projectPath: string,
		dotnetPath: string | null
	): Promise<{ ok: boolean; method: 'slnx-xml' | 'dotnet-sln'; alreadyPresent?: boolean; error?: string }> {
		const slnAbs = resolve(solutionPath);
		const projAbs = resolve(projectPath);
		const relPath = relative(dirname(slnAbs), projAbs).replace(/\\/g, '/');

		if (slnAbs.toLowerCase().endsWith('.slnx')) {
			const raw = readFileSync(slnAbs, 'utf8');
			const folderHint = relPath.startsWith('src/') ? 'src' : (relPath.startsWith('tests/') ? 'tests' : null);
			const updated = addProjectToSlnxXml(raw, relPath, folderHint);
			if (updated.changed) {
				writeFileSync(slnAbs, updated.xml, 'utf8');
			}
			return { ok: true, method: 'slnx-xml', alreadyPresent: updated.alreadyPresent };
		}

		if (!dotnetPath) {
			return { ok: false, method: 'dotnet-sln', error: 'dotnet CLI not found to modify classic .sln file.' };
		}
		try {
			await execFileAsync(dotnetPath, ['sln', slnAbs, 'add', projAbs], {
				cwd: dirname(slnAbs),
				timeout: 30_000,
			});
			return { ok: true, method: 'dotnet-sln' };
		} catch (err) {
			return { ok: false, method: 'dotnet-sln', error: String(err) };
		}
	}

	async function removeProjectFileFromSolutionFile(
		solutionPath: string,
		projectPath: string,
		dotnetPath: string | null
	): Promise<{ ok: boolean; method: 'slnx-xml' | 'dotnet-sln'; changed?: boolean; error?: string }> {
		const slnAbs = resolve(solutionPath);
		const projAbs = resolve(projectPath);
		const relPath = relative(dirname(slnAbs), projAbs).replace(/\\/g, '/');

		if (slnAbs.toLowerCase().endsWith('.slnx')) {
			const raw = readFileSync(slnAbs, 'utf8');
			const updated = removeProjectFromSlnxXml(raw, relPath);
			if (updated.changed) {
				writeFileSync(slnAbs, updated.xml, 'utf8');
			}
			return { ok: true, method: 'slnx-xml', changed: updated.changed };
		}

		if (!dotnetPath) {
			return { ok: false, method: 'dotnet-sln', error: 'dotnet CLI not found to modify classic .sln file.' };
		}
		try {
			await execFileAsync(dotnetPath, ['sln', slnAbs, 'remove', projAbs], {
				cwd: dirname(slnAbs),
				timeout: 30_000,
			});
			return { ok: true, method: 'dotnet-sln', changed: true };
		} catch (err) {
			return { ok: false, method: 'dotnet-sln', error: String(err) };
		}
	}

	// 1. New .NET Project from `dotnet new list` templates
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.newProject', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				template?: string;
				name?: string;
				parentDirectory?: string;
				addToSolution?: boolean;
				workspaceRoot?: string;
				dryRun?: boolean;
				skipTemplateDiscovery?: boolean;
			} | undefined;

			const settings = runtime.getSettings();
			const tooling = detectCSharpTooling(settings);
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const baseRoot = args?.parentDirectory ? resolve(args.parentDirectory) : roots[0];
			if (!baseRoot) {
				await runtime.notify('warning', 'Open a workspace folder before creating a new .NET project.');
				return { ok: false, reason: 'no-workspace' };
			}

			const discovered = args?.skipTemplateDiscovery
				? { source: 'builtin-fallback' as const, templates: [...BUILTIN_DOTNET_TEMPLATES] }
				: await discoverDotnetTemplates(tooling.dotnet.path);

			let template = args?.template;
			if (!template) {
				const picked = await vscode.window.showQuickPick(
					discovered.templates.map(t => ({
						label: `${t.displayName} (${t.shortName})`,
						description: t.tags,
						detail: t.description,
						shortName: t.shortName,
					})),
					{
						title: 'C#: 从 dotnet 模板新建项目 (New .NET Project)',
						placeHolder: `Select template (${discovered.templates.length} available via ${discovered.source})`,
						matchOnDescription: true,
						matchOnDetail: true,
					}
				);
				if (!picked) return { ok: false, cancelled: true };
				template = picked.shortName;
			}

			let projectName = args?.name;
			if (!projectName) {
				projectName = await vscode.window.showInputBox({
					title: `New .NET ${template} Project`,
					prompt: 'Enter project name (e.g. MyApp.Core)',
					placeHolder: 'MyApp.Core',
					validateInput: val => validateDotnetProjectOrSolutionName(val),
				});
				if (!projectName) return { ok: false, cancelled: true };
			} else {
				const err = validateDotnetProjectOrSolutionName(projectName);
				if (err) return { ok: false, error: err };
			}

			const trimmedName = projectName.trim();
			const isTestTemplate = /^(xunit|nunit|mstest)/i.test(template);
			let targetParent = baseRoot;
			if (!args?.parentDirectory) {
				if (isTestTemplate && existsSync(join(baseRoot, 'tests'))) {
					targetParent = join(baseRoot, 'tests');
				} else if (!isTestTemplate && existsSync(join(baseRoot, 'src'))) {
					targetParent = join(baseRoot, 'src');
				}
			}

			const outDir = join(targetParent, trimmedName);
			const expectedCsproj = join(outDir, `${trimmedName}.csproj`);

			if (args?.dryRun) {
				return {
					ok: true,
					dryRun: true,
					template,
					templateSource: discovered.source,
					availableTemplateCount: discovered.templates.length,
					projectName: trimmedName,
					projectDirectory: outDir,
					csprojPath: expectedCsproj,
				};
			}

			if (!tooling.dotnet.available || !tooling.dotnet.path) {
				await runtime.notify('error', 'dotnet CLI was not found. Configure awacode.csharp.dotnetPath or install the .NET SDK.');
				return { ok: false, reason: 'dotnet-not-found' };
			}

			try {
				const { stdout, stderr } = await execFileAsync(
					tooling.dotnet.path,
					['new', template, '-n', trimmedName, '-o', outDir],
					{ cwd: baseRoot, timeout: 60_000 }
				);

				let addedToSolution: string | null = null;
				const snapshot = workspaceModel.scan(roots.length > 0 ? roots : [baseRoot], {
					workspaceState: context.workspaceState,
					defaultSolutionSetting: settings.defaultSolution,
				});

				let shouldAdd = args?.addToSolution;
				if (shouldAdd === undefined && snapshot.activeSolution && existsSync(expectedCsproj)) {
					const choice = await vscode.window.showQuickPick(
						[
							{ label: `Add to ${basename(snapshot.activeSolution.filePath)}`, description: 'Recommended', add: true },
							{ label: 'Skip adding to solution', description: 'Keep standalone project', add: false },
						],
						{ title: 'Add New Project to Active Solution?', placeHolder: snapshot.activeSolution.filePath }
					);
					shouldAdd = choice ? choice.add : false;
				}

				if (shouldAdd && snapshot.activeSolution && existsSync(expectedCsproj)) {
					const addRes = await addProjectFileToSolutionFile(
						snapshot.activeSolution.filePath,
						expectedCsproj,
						tooling.dotnet.path
					);
					if (addRes.ok) {
						addedToSolution = snapshot.activeSolution.filePath;
					}
				}

				onMutated?.();
				const opened = existsSync(expectedCsproj)
					? await runtime.openAndShowFile(expectedCsproj)
					: { opened: false, shown: false };

				await runtime.notify('info', `Created .NET ${template} project '${trimmedName}'.`);
				return {
					ok: true,
					template,
					templateSource: discovered.source,
					projectName: trimmedName,
					projectDirectory: outDir,
					csprojPath: expectedCsproj,
					addedToSolution,
					stdout,
					stderr,
					...opened,
				};
			} catch (err) {
				const e = err as { message?: string; stdout?: string; stderr?: string };
				await runtime.notify('error', `dotnet new failed: ${e.message ?? String(err)}`);
				return {
					ok: false,
					error: e.message ?? String(err),
					stdout: e.stdout ?? '',
					stderr: e.stderr ?? '',
				};
			}
		})
	);

	// 2. New Solution (.slnx / .sln)
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.newSolution', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				name?: string;
				format?: 'slnx' | 'sln';
				directory?: string;
				includeWorkspaceProjects?: boolean;
				overwrite?: boolean;
			} | undefined;

			const roots = runtime.getWorkspaceRoots();
			const targetDir = args?.directory ? resolve(args.directory) : roots[0];
			if (!targetDir) {
				await runtime.notify('warning', 'Open a workspace folder before creating a solution.');
				return { ok: false, reason: 'no-workspace' };
			}

			let format = args?.format;
			if (!format) {
				const picked = await vscode.window.showQuickPick(
					[
						{ label: '.slnx (Modern XML Solution — Recommended)', description: '.NET 9/10/11', value: 'slnx' as const },
						{ label: '.sln (Classic Visual Studio Solution)', description: 'Legacy compatibility', value: 'sln' as const },
					],
					{ title: 'C#: 新建解决方案 (.slnx / .sln)', placeHolder: 'Select solution format' }
				);
				if (!picked) return { ok: false, cancelled: true };
				format = picked.value;
			}

			let rawName = args?.name;
			if (!rawName) {
				rawName = await vscode.window.showInputBox({
					title: `New .${format} Solution`,
					prompt: 'Enter solution name',
					value: basename(targetDir),
					validateInput: val => validateDotnetProjectOrSolutionName(val),
				});
				if (!rawName) return { ok: false, cancelled: true };
			} else {
				const err = validateDotnetProjectOrSolutionName(rawName);
				if (err) return { ok: false, error: err };
			}

			const cleanName = rawName.trim().replace(/\.(slnx|sln)$/i, '');
			const filePath = join(targetDir, `${cleanName}.${format}`);
			if (existsSync(filePath) && !args?.overwrite) {
				await runtime.notify('warning', `Solution already exists: ${filePath}`);
				return { ok: false, reason: 'already-exists', filePath };
			}

			mkdirSync(targetDir, { recursive: true });
			const snap = workspaceModel.scan([targetDir]);
			const relProjects = args?.includeWorkspaceProjects
				? snap.projects.map(p => relative(targetDir, p.filePath).replace(/\\/g, '/'))
				: [];

			if (format === 'slnx') {
				writeFileSync(filePath, buildEmptySlnxXml(relProjects), 'utf8');
			} else {
				writeFileSync(filePath, buildEmptySlnContent(), 'utf8');
				if (relProjects.length > 0) {
					const tooling = detectCSharpTooling(runtime.getSettings());
					for (const p of snap.projects) {
						await addProjectFileToSolutionFile(filePath, p.filePath, tooling.dotnet.path);
					}
				}
			}

			await context.workspaceState.update(STATE_ACTIVE_SOLUTION, filePath);
			await runtime.updateSetting('defaultSolution', filePath, 'workspace');
			onMutated?.();
			const opened = await runtime.openAndShowFile(filePath);
			await runtime.notify('info', `Created solution '${basename(filePath)}'.`);

			return {
				ok: true,
				format,
				name: cleanName,
				filePath,
				includedProjects: relProjects.length,
				...opened,
			};
		})
	);

	// 3. Add Project to Active Solution
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.addProjectToSolution', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				solutionPath?: string;
				projectPath?: string;
				workspaceRoot?: string;
			} | undefined;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snap = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
			});

			const solutionPath = args?.solutionPath ? resolve(args.solutionPath) : snap.activeSolution?.filePath;
			if (!solutionPath || !existsSync(solutionPath)) {
				await runtime.notify('warning', 'No active .slnx or .sln solution found.');
				return { ok: false, reason: 'no-active-solution' };
			}

			let projectPath = args?.projectPath ? resolve(args.projectPath) : undefined;
			if (!projectPath) {
				const existingInSln = new Set(
					(snap.activeSolution?.projects ?? []).map(p => resolve(p.fullPath))
				);
				const unadded = snap.projects.filter(p => !existingInSln.has(resolve(p.filePath)));
				const candidates = unadded.length > 0 ? unadded : snap.projects;
				if (candidates.length === 0) {
					await runtime.notify('info', 'No .csproj / .fsproj projects found in workspace.');
					return { ok: false, reason: 'no-projects' };
				}
				const picked = await vscode.window.showQuickPick(
					candidates.map(p => ({
						label: p.name,
						description: existingInSln.has(resolve(p.filePath)) ? 'Already in solution' : 'Not yet in solution',
						detail: p.filePath,
						filePath: p.filePath,
					})),
					{ title: `Add Project to ${basename(solutionPath)}`, placeHolder: 'Select project to add' }
				);
				if (!picked) return { ok: false, cancelled: true };
				projectPath = picked.filePath;
			}

			const tooling = detectCSharpTooling(settings);
			const res = await addProjectFileToSolutionFile(solutionPath, projectPath, tooling.dotnet.path);
			if (res.ok) {
				onMutated?.();
				await runtime.notify('info', `Added ${basename(projectPath, extname(projectPath))} to ${basename(solutionPath)}.`);
			}
			return { ...res, solutionPath, projectPath };
		})
	);

	// 4. Remove Project from Active Solution
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.removeProjectFromSolution', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				solutionPath?: string;
				projectPath?: string;
				filePath?: string;
				workspaceRoot?: string;
			} | undefined;

			const settings = runtime.getSettings();
			const roots = args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots();
			const snap = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
			});

			const solutionPath = args?.solutionPath ? resolve(args.solutionPath) : snap.activeSolution?.filePath;
			if (!solutionPath || !existsSync(solutionPath)) {
				await runtime.notify('warning', 'No active .slnx or .sln solution found.');
				return { ok: false, reason: 'no-active-solution' };
			}

			let projectPath = args?.projectPath ? resolve(args.projectPath) : undefined;
			if (!projectPath) {
				const slnProjects = snap.activeSolution?.projects ?? [];
				if (slnProjects.length === 0) {
					await runtime.notify('info', 'Active solution has no projects to remove.');
					return { ok: false, reason: 'no-solution-projects' };
				}
				const picked = await vscode.window.showQuickPick(
					slnProjects.map(p => ({
						label: p.name,
						description: p.relativePath,
						detail: p.fullPath,
						fullPath: p.fullPath,
					})),
					{ title: `Remove Project from ${basename(solutionPath)}`, placeHolder: 'Select project to remove' }
				);
				if (!picked) return { ok: false, cancelled: true };
				projectPath = picked.fullPath;
			}

			const tooling = detectCSharpTooling(settings);
			const res = await removeProjectFileFromSolutionFile(solutionPath, projectPath, tooling.dotnet.path);
			if (res.ok) {
				onMutated?.();
				await runtime.notify('info', `Removed ${basename(projectPath, extname(projectPath))} from ${basename(solutionPath)}.`);
			}
			return { ...res, solutionPath, projectPath };
		})
	);

	// 5. Generate Standard Roslyn .editorconfig
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.generateEditorConfig', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as {
				workspaceRoot?: string;
				overwrite?: boolean;
				nonInteractive?: boolean;
			} | undefined;

			const roots = runtime.getWorkspaceRoots();
			const targetRoot = args?.workspaceRoot ? resolve(args.workspaceRoot) : roots[0];
			if (!targetRoot) {
				await runtime.notify('warning', 'Open a workspace folder before generating .editorconfig.');
				return { ok: false, reason: 'no-workspace' };
			}

			const filePath = join(targetRoot, '.editorconfig');
			let allowOverwrite = Boolean(args?.overwrite);
			if (existsSync(filePath) && !allowOverwrite) {
				if (args?.nonInteractive) {
					return { ok: true, filePath, written: false, skipped: true };
				}
				const choice = await vscode.window.showQuickPick(
					[
						{ label: 'Open existing .editorconfig', description: 'Keep current file', overwrite: false },
						{ label: 'Overwrite with standard Roslyn .editorconfig', description: 'Replace file contents', overwrite: true },
					],
					{ title: '.editorconfig already exists', placeHolder: filePath }
				);
				if (!choice) return { ok: false, cancelled: true };
				allowOverwrite = choice.overwrite;
				if (!allowOverwrite) {
					const opened = await runtime.openAndShowFile(filePath);
					return { ok: true, filePath, written: false, skipped: true, ...opened };
				}
			}

			const settings = runtime.getSettings();
			const content = buildStandardCSharpEditorConfig({
				useFileScopedNamespaces: settings.useFileScopedNamespaces,
				sortSystemUsingsFirst: settings.sortSystemUsingsFirst,
			});
			mkdirSync(targetRoot, { recursive: true });
			writeFileSync(filePath, content, 'utf8');
			const opened = await runtime.openAndShowFile(filePath);
			runtime.log(`Generated standard C#/.NET .editorconfig at ${filePath}`);
			await runtime.notify('info', 'Generated standard C# / .NET .editorconfig.');

			return {
				ok: true,
				filePath,
				written: true,
				skipped: false,
				content,
				...opened,
			};
		})
	);
}
