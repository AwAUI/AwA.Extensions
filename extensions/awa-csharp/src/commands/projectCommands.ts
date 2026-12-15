// Project item scaffolding command:
// - awacode.csharp.newItem (10 C# / C# 15 / xUnit item templates with exact .csproj RootNamespace calculation)
// (Project & solution wizard commands live in projectWizardCommands.ts)

import { existsSync, mkdirSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { CSharpWorkspaceModel } from '../solution/workspaceModel.ts';
import { resolveCSharpNamespace, validateCSharpItemName } from '../utils/namespaceResolver.ts';

export type CSharpItemTemplateId =
	| 'class'
	| 'interface'
	| 'record'
	| 'record-struct'
	| 'struct'
	| 'enum'
	| 'union'
	| 'static-class'
	| 'exception'
	| 'xunit';

export interface CSharpItemTemplate {
	id: CSharpItemTemplateId;
	label: string;
	description: string;
	defaultName: string;
}

export const ITEM_TEMPLATES: readonly CSharpItemTemplate[] = [
	{ id: 'class', label: 'Class (类)', description: 'public sealed class', defaultName: 'NewClass' },
	{ id: 'interface', label: 'Interface (接口)', description: 'public interface I...', defaultName: 'INewService' },
	{ id: 'record', label: 'Record (记录类)', description: 'public sealed record', defaultName: 'NewRecord' },
	{ id: 'record-struct', label: 'Record Struct (只读记录结构体)', description: 'public readonly record struct', defaultName: 'NewValue' },
	{ id: 'struct', label: 'Struct (结构体)', description: 'public readonly struct', defaultName: 'NewStruct' },
	{ id: 'enum', label: 'Enum (枚举)', description: 'public enum', defaultName: 'NewKind' },
	{ id: 'union', label: 'C# 15 Union (联合类型)', description: 'public union (C# 15 / .NET 11)', defaultName: 'OperationResult' },
	{ id: 'static-class', label: 'Static Class (静态工具类)', description: 'public static class', defaultName: 'NewHelpers' },
	{ id: 'exception', label: 'Exception (自定义异常)', description: 'public sealed class : Exception', defaultName: 'DomainException' },
	{ id: 'xunit', label: 'xUnit Test Class (xUnit 测试类)', description: 'xUnit [Fact] test fixture', defaultName: 'FeatureTests' },
];

export interface ProjectTemplateOption {
	id: 'classlib' | 'console' | 'xunit' | 'webapi';
	label: string;
	description: string;
}

export const PROJECT_TEMPLATES: readonly ProjectTemplateOption[] = [
	{ id: 'classlib', label: 'Class Library (classlib)', description: 'Reusable .NET class library' },
	{ id: 'console', label: 'Console App (console)', description: 'Command-line .NET application' },
	{ id: 'xunit', label: 'xUnit Test Project (xunit)', description: 'Unit test project using xUnit' },
	{ id: 'webapi', label: 'ASP.NET Core Web API (webapi)', description: 'Minimal / HTTP API service' },
];

export function renderCSharpItemTemplate(
	templateId: CSharpItemTemplateId,
	rawTypeName: string,
	namespaceName: string,
	options?: {
		useFileScopedNamespace?: boolean;
		insertXmlDocHeader?: boolean;
	}
): string {
	const typeName = rawTypeName.endsWith('.cs') ? rawTypeName.slice(0, -3) : rawTypeName;
	const fileScoped = options?.useFileScopedNamespace ?? true;
	const xmlDoc = options?.insertXmlDocHeader ?? true;

	const usings: string[] = [];
	if (templateId === 'xunit') usings.push('using Xunit;');
	if (templateId === 'exception') usings.push('using System;');

	const docLines = xmlDoc
		? [
			'/// <summary>',
			`/// Represents <see cref="${typeName}"/>.`,
			'/// </summary>',
		]
		: [];

	let bodyLines: string[];
	switch (templateId) {
		case 'interface':
			bodyLines = [
				...docLines,
				`public interface ${typeName}`,
				'{',
				'}',
			];
			break;
		case 'record':
			bodyLines = [
				...docLines,
				`public sealed record ${typeName}(string Name);`,
			];
			break;
		case 'record-struct':
			bodyLines = [
				...docLines,
				`public readonly record struct ${typeName}(int Value);`,
			];
			break;
		case 'struct':
			bodyLines = [
				...docLines,
				`public readonly struct ${typeName}`,
				'{',
				'}',
			];
			break;
		case 'enum':
			bodyLines = [
				...docLines,
				`public enum ${typeName}`,
				'{',
				'    None = 0,',
				'}',
			];
			break;
		case 'union':
			bodyLines = [
				...docLines,
				`public union ${typeName}(${typeName}Success, ${typeName}Failure);`,
				'',
				`public sealed record ${typeName}Success(string Value);`,
				`public sealed record ${typeName}Failure(string Error);`,
			];
			break;
		case 'static-class':
			bodyLines = [
				...docLines,
				`public static class ${typeName}`,
				'{',
				'}',
			];
			break;
		case 'exception':
			bodyLines = [
				...docLines,
				`public sealed class ${typeName} : Exception`,
				'{',
				`    public ${typeName}(string message) : base(message)`,
				'    {',
				'    }',
				'',
				`    public ${typeName}(string message, Exception innerException) : base(message, innerException)`,
				'    {',
				'    }',
				'}',
			];
			break;
		case 'xunit':
			bodyLines = [
				...docLines,
				`public sealed class ${typeName}`,
				'{',
				'    [Fact]',
				'    public void ShouldPassBaselineCheck()',
				'    {',
				'        Assert.True(true);',
				'    }',
				'}',
			];
			break;
		case 'class':
		default:
			bodyLines = [
				...docLines,
				`public sealed class ${typeName}`,
				'{',
				'}',
			];
			break;
	}

	const sections: string[] = [];
	if (usings.length > 0) {
		sections.push(usings.join('\n'));
	}

	if (fileScoped) {
		sections.push(`namespace ${namespaceName};`);
		sections.push(bodyLines.join('\n'));
	} else {
		const indented = bodyLines.map(l => (l.length > 0 ? `    ${l}` : '')).join('\n');
		sections.push(`namespace ${namespaceName}\n{\n${indented}\n}`);
	}

	return sections.join('\n\n') + '\n';
}

interface NewItemArgs {
	templateId?: CSharpItemTemplateId;
	name?: string;
	directory?: string;
	overwrite?: boolean;
}

interface NewProjectArgs {
	template?: ProjectTemplateOption['id'];
	name?: string;
	parentDirectory?: string;
	addToSolution?: boolean;
}

export function registerProjectCommands(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel
): void {
	const { vscode, context } = runtime;

	// 9. New C# Item...
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.newItem', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as NewItemArgs | undefined;
			const settings = runtime.getSettings();
			const roots = runtime.getWorkspaceRoots();
			const snapshot = workspaceModel.scan(roots, {
				workspaceState: context.workspaceState,
				defaultSolutionSetting: settings.defaultSolution,
				defaultConfiguration: settings.buildConfiguration,
				defaultTargetFramework: settings.targetFramework,
			});

			let templateId: CSharpItemTemplateId | undefined = args?.templateId;
			let defaultName = 'NewClass';
			if (!templateId) {
				const picked = await vscode.window.showQuickPick(
					ITEM_TEMPLATES.map(t => ({
						label: t.label,
						description: t.description,
						template: t,
					})),
					{
						title: 'New C# Item (新建 C# 项)',
						placeHolder: 'Select C# item template',
					}
				);
				if (!picked) return { ok: false, cancelled: true };
				templateId = picked.template.id;
				defaultName = picked.template.defaultName;
			} else {
				defaultName = ITEM_TEMPLATES.find(t => t.id === templateId)?.defaultName ?? 'NewClass';
			}

			let rawName = args?.name;
			if (!rawName) {
				rawName = await vscode.window.showInputBox({
					title: `New C# ${templateId}`,
					prompt: 'Enter C# type name (e.g. OrderService)',
					placeHolder: defaultName,
					value: defaultName,
					validateInput: value => validateCSharpItemName(value),
				});
				if (!rawName) return { ok: false, cancelled: true };
			} else {
				const err = validateCSharpItemName(rawName);
				if (err) {
					return { ok: false, error: err };
				}
			}

			const typeName = rawName.trim().endsWith('.cs') ? rawName.trim().slice(0, -3) : rawName.trim();
			const treeNodeArg = args as ({ kind?: string; filePath?: string; projectPath?: string } & NewItemArgs) | undefined;
			let targetDir = args?.directory;
			if (!targetDir && treeNodeArg?.kind === 'directory' && treeNodeArg.filePath) {
				targetDir = treeNodeArg.filePath;
			} else if (!targetDir && treeNodeArg?.projectPath) {
				targetDir = dirname(treeNodeArg.projectPath);
			}
			if (!targetDir) {
				const activeFile = vscode.window.activeTextEditor?.document.fileName;
				if (activeFile && !activeFile.startsWith('untitled')) {
					targetDir = dirname(activeFile);
				} else if (roots.length > 0) {
					targetDir = roots[0];
				}
			}
			if (!targetDir) {
				await runtime.notify('warning', 'Open a workspace folder or C# file before creating a new C# item.');
				return { ok: false, reason: 'no-target-directory' };
			}

			const absDir = resolve(targetDir);
			const filePath = join(absDir, `${typeName}.cs`);
			if (existsSync(filePath) && !args?.overwrite) {
				await runtime.notify('warning', `File already exists: ${filePath}`);
				return { ok: false, reason: 'already-exists', filePath };
			}

			const owningProject = workspaceModel.findOwningProject(filePath, snapshot);
			const namespaceName = resolveCSharpNamespace(filePath, owningProject);
			const content = renderCSharpItemTemplate(templateId, typeName, namespaceName, {
				useFileScopedNamespace: settings.useFileScopedNamespaces,
				insertXmlDocHeader: settings.insertXmlDocHeaders,
			});

			mkdirSync(absDir, { recursive: true });
			writeFileSync(filePath, content, 'utf8');
			const opened = await runtime.openAndShowFile(filePath);
			runtime.log(`Created ${templateId} '${typeName}' in namespace '${namespaceName}' at ${filePath}`);

			return {
				ok: true,
				templateId,
				typeName,
				namespaceName,
				filePath,
				owningProject: owningProject?.name ?? null,
				content,
				...opened,
			};
		})
	);
}
