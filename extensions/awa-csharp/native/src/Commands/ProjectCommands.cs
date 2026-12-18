using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using Js = AwaCSharp.ProjectWizardCommands.Js;

namespace AwaCSharp;

// Port of src/commands/projectCommands.ts — project item scaffolding command:
// - awacode.csharp.newItem (10 C# / C# 15 / xUnit item templates with exact .csproj RootNamespace calculation)
// (Project & solution wizard commands live in ProjectWizardCommands.cs)

/// <summary>TS <c>CSharpItemTemplate</c>; Id is one of the <c>CSharpItemTemplateId</c> strings.</summary>
public sealed record CSharpItemTemplate(string Id, string Label, string Description, string DefaultName);

/// <summary>TS <c>ProjectTemplateOption</c>; Id is "classlib" | "console" | "xunit" | "webapi".</summary>
public sealed record ProjectTemplateOption(string Id, string Label, string Description);

public static class ProjectCommands
{
    public static readonly IReadOnlyList<CSharpItemTemplate> ItemTemplates =
    [
        new("class", "Class (类)", "public sealed class", "NewClass"),
        new("interface", "Interface (接口)", "public interface I...", "INewService"),
        new("record", "Record (记录类)", "public sealed record", "NewRecord"),
        new("record-struct", "Record Struct (只读记录结构体)", "public readonly record struct", "NewValue"),
        new("struct", "Struct (结构体)", "public readonly struct", "NewStruct"),
        new("enum", "Enum (枚举)", "public enum", "NewKind"),
        new("union", "C# 15 Union (联合类型)", "public union (C# 15 / .NET 11)", "OperationResult"),
        new("static-class", "Static Class (静态工具类)", "public static class", "NewHelpers"),
        new("exception", "Exception (自定义异常)", "public sealed class : Exception", "DomainException"),
        new("xunit", "xUnit Test Class (xUnit 测试类)", "xUnit [Fact] test fixture", "FeatureTests"),
    ];

    public static readonly IReadOnlyList<ProjectTemplateOption> ProjectTemplates =
    [
        new("classlib", "Class Library (classlib)", "Reusable .NET class library"),
        new("console", "Console App (console)", "Command-line .NET application"),
        new("xunit", "xUnit Test Project (xunit)", "Unit test project using xUnit"),
        new("webapi", "ASP.NET Core Web API (webapi)", "Minimal / HTTP API service"),
    ];

    public static string RenderCSharpItemTemplate(
        string templateId,
        string rawTypeName,
        string namespaceName,
        bool? useFileScopedNamespace = null,
        bool? insertXmlDocHeader = null)
    {
        string typeName = rawTypeName.EndsWith(".cs", StringComparison.Ordinal) ? rawTypeName[..^3] : rawTypeName;
        bool fileScoped = useFileScopedNamespace ?? true;
        bool xmlDoc = insertXmlDocHeader ?? true;

        var usings = new List<string>();
        if (templateId == "xunit") usings.Add("using Xunit;");
        if (templateId == "exception") usings.Add("using System;");

        string[] docLines = xmlDoc
            ?
            [
                "/// <summary>",
                $"/// Represents <see cref=\"{typeName}\"/>.",
                "/// </summary>",
            ]
            : [];

        string[] bodyLines = templateId switch
        {
            "interface" =>
            [
                .. docLines,
                $"public interface {typeName}",
                "{",
                "}",
            ],
            "record" =>
            [
                .. docLines,
                $"public sealed record {typeName}(string Name);",
            ],
            "record-struct" =>
            [
                .. docLines,
                $"public readonly record struct {typeName}(int Value);",
            ],
            "struct" =>
            [
                .. docLines,
                $"public readonly struct {typeName}",
                "{",
                "}",
            ],
            "enum" =>
            [
                .. docLines,
                $"public enum {typeName}",
                "{",
                "    None = 0,",
                "}",
            ],
            "union" =>
            [
                .. docLines,
                $"public union {typeName}({typeName}Success, {typeName}Failure);",
                "",
                $"public sealed record {typeName}Success(string Value);",
                $"public sealed record {typeName}Failure(string Error);",
            ],
            "static-class" =>
            [
                .. docLines,
                $"public static class {typeName}",
                "{",
                "}",
            ],
            "exception" =>
            [
                .. docLines,
                $"public sealed class {typeName} : Exception",
                "{",
                $"    public {typeName}(string message) : base(message)",
                "    {",
                "    }",
                "",
                $"    public {typeName}(string message, Exception innerException) : base(message, innerException)",
                "    {",
                "    }",
                "}",
            ],
            "xunit" =>
            [
                .. docLines,
                $"public sealed class {typeName}",
                "{",
                "    [Fact]",
                "    public void ShouldPassBaselineCheck()",
                "    {",
                "        Assert.True(true);",
                "    }",
                "}",
            ],
            _ =>
            [
                .. docLines,
                $"public sealed class {typeName}",
                "{",
                "}",
            ],
        };

        var sections = new List<string>();
        if (usings.Count > 0)
            sections.Add(string.Join('\n', usings));

        if (fileScoped)
        {
            sections.Add($"namespace {namespaceName};");
            sections.Add(string.Join('\n', bodyLines));
        }
        else
        {
            string indented = string.Join('\n', bodyLines.Select(l => l.Length > 0 ? $"    {l}" : ""));
            sections.Add($"namespace {namespaceName}\n{{\n{indented}\n}}");
        }

        return string.Join("\n\n", sections) + "\n";
    }

    public static void Register(CSharpHost host, CSharpWorkspaceModel workspaceModel)
    {
        // 9. New C# Item...
        host.Context.Subscriptions.Add(host.Commands.Register("awacode.csharp.newItem", async (rawArgs, ct) =>
        {
            var args = Js.ObjectArg(rawArgs);
            var settings = host.GetSettings();
            var roots = host.GetWorkspaceRoots();
            var snapshot = workspaceModel.Scan(roots, new WorkspaceScanOptions
            {
                WorkspaceState = host.WorkspaceStore,
                DefaultSolutionSetting = settings.DefaultSolution,
                DefaultConfiguration = settings.BuildConfiguration,
                DefaultTargetFramework = settings.TargetFramework,
            });

            string? templateId = Js.Str(args, "templateId");
            string defaultName;
            if (string.IsNullOrEmpty(templateId))
            {
                var items = ItemTemplates.Select(t => new QuickPickItem(t.Label) { Description = t.Description }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "New C# Item (新建 C# 项)",
                    PlaceHolder = "Select C# item template",
                }, ct);
                int index = Js.IndexOfReference(items, picked);
                if (index < 0) return Js.Cancelled();
                templateId = ItemTemplates[index].Id;
                defaultName = ItemTemplates[index].DefaultName;
            }
            else
            {
                defaultName = ItemTemplates.FirstOrDefault(t => t.Id == templateId)?.DefaultName ?? "NewClass";
            }

            string? rawName = Js.Str(args, "name");
            if (string.IsNullOrEmpty(rawName))
            {
                rawName = await host.Window.ShowInputBoxAsync(new InputBoxOptions
                {
                    Title = $"New C# {templateId}",
                    Prompt = "Enter C# type name (e.g. OrderService)",
                    PlaceHolder = defaultName,
                    Value = defaultName,
                    ValidateInput = static value => Task.FromResult(NamespaceResolver.ValidateCSharpItemName(value)),
                }, ct);
                if (string.IsNullOrEmpty(rawName)) return Js.Cancelled();
            }
            else
            {
                string? err = NamespaceResolver.ValidateCSharpItemName(rawName);
                if (err is not null)
                    return new JsonObject { ["ok"] = false, ["error"] = err };
            }

            string trimmedName = Js.Trim(rawName);
            string typeName = trimmedName.EndsWith(".cs", StringComparison.Ordinal) ? trimmedName[..^3] : trimmedName;

            // Tree nodes from the Solution Explorer pass { kind, filePath, projectPath }.
            string? targetDir = Js.Str(args, "directory");
            if (string.IsNullOrEmpty(targetDir) && Js.Str(args, "kind") == "directory" && Js.Str(args, "filePath") is { Length: > 0 } nodePath)
                targetDir = nodePath;
            else if (string.IsNullOrEmpty(targetDir) && Js.Str(args, "projectPath") is { Length: > 0 } nodeProject)
                targetDir = SolutionNodeCompat.Dirname(nodeProject);
            if (string.IsNullOrEmpty(targetDir))
            {
                string? activeFile = host.Window.ActiveTextEditor?.Document.FileName;
                if (!string.IsNullOrEmpty(activeFile) && !activeFile.StartsWith("untitled", StringComparison.Ordinal))
                    targetDir = SolutionNodeCompat.Dirname(activeFile);
                else if (roots.Count > 0)
                    targetDir = roots[0];
            }
            if (string.IsNullOrEmpty(targetDir))
            {
                await host.NotifyAsync(NotifyLevel.Warning, "Open a workspace folder or C# file before creating a new C# item.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-target-directory" };
            }

            string absDir = SolutionNodeCompat.Resolve(targetDir);
            string filePath = SolutionNodeCompat.Join(absDir, $"{typeName}.cs");
            if (Js.Exists(filePath) && !Js.Truthy(args, "overwrite"))
            {
                await host.NotifyAsync(NotifyLevel.Warning, $"File already exists: {filePath}");
                return new JsonObject { ["ok"] = false, ["reason"] = "already-exists", ["filePath"] = filePath };
            }

            var owningProject = workspaceModel.FindOwningProject(filePath, snapshot);
            string namespaceName = NamespaceResolver.ResolveCSharpNamespace(filePath, owningProject);
            string content = RenderCSharpItemTemplate(templateId, typeName, namespaceName,
                settings.UseFileScopedNamespaces, settings.InsertXmlDocHeaders);

            Directory.CreateDirectory(absDir);
            Js.WriteUtf8(filePath, content);
            var opened = await host.OpenAndShowFileAsync(filePath);
            host.Log($"Created {templateId} '{typeName}' in namespace '{namespaceName}' at {filePath}");

            var result = new JsonObject
            {
                ["ok"] = true,
                ["templateId"] = templateId,
                ["typeName"] = typeName,
                ["namespaceName"] = namespaceName,
                ["filePath"] = filePath,
                ["owningProject"] = owningProject?.Name,
                ["content"] = content,
            };
            return Js.SpreadOpened(result, opened);
        }));
    }
}
