using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>Port of commands/doctorCommand.ts: awacode.csharp.doctor and awacode.csharp.selectLanguageServer.</summary>
public static class DoctorCommand
{
    public static void Register(
        CSharpHost host,
        CSharpWorkspaceModel workspaceModel,
        Action<CSharpDoctorReport>? onDoctorUpdated = null,
        Action? onLanguageServerConfigChanged = null)
    {
        var subs = host.Context.Subscriptions;

        // 23. C# & .NET Doctor
        subs.Add(host.Commands.Register("awacode.csharp.doctor", async (rawArgs, _) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var roots = CommandJs.Str(args, "workspaceRoot") is { Length: > 0 } root
                ? (IReadOnlyList<string>)[Path.GetFullPath(root)]
                : host.GetWorkspaceRoots();
            var settings = host.GetSettings();
            var snapshot = CommandJs.ScanWorkspace(host, workspaceModel, roots);

            var tooling = ServerDetector.DetectCSharpTooling(settings);
            var report = ServerDetector.BuildDoctorReport(tooling, snapshot);
            onDoctorUpdated?.Invoke(report);
            foreach (var line in report.SummaryLines)
                host.Log(line);

            if (!CommandJs.Truthy(args, "nonInteractive"))
            {
                string netcoredbg = tooling.Netcoredbg.Available
                    ? (tooling.Netcoredbg.Version is { Length: > 0 } v ? $"Detected ({v})" : "Detected")
                    : "Not detected (optional)";
                QuickPickItem[] quickItems =
                [
                    new($"Health: {report.Health.ToUpperInvariant()}")
                    {
                        Description = $"{tooling.Platform}/{tooling.Arch}",
                        Detail = $"Active LSP: {tooling.SelectedBackend} (configured: {tooling.ConfiguredBackend})",
                    },
                    new($".NET SDK: {(tooling.Dotnet.Available ? tooling.Dotnet.LatestSdk ?? "detected" : "NOT FOUND")}")
                    {
                        Description = $"{tooling.Dotnet.Sdks.Count} SDKs, {tooling.Dotnet.Runtimes.Count} runtimes",
                        Detail = tooling.Dotnet.Path ?? "Configure awacode.csharp.dotnetPath",
                    },
                    new($"Roslyn LS: {(tooling.Roslyn.Available ? "Detected" : "Not detected")}")
                    {
                        Description = tooling.Roslyn.Source,
                        Detail = tooling.Roslyn.Path ?? "Microsoft.CodeAnalysis.LanguageServer",
                    },
                    new($"csharp-ls: {(tooling.CsharpLs.Available ? "Detected" : "Not detected")}")
                    {
                        Description = tooling.CsharpLs.Source,
                        Detail = tooling.CsharpLs.Path ?? "Install via: dotnet tool install -g csharp-ls",
                    },
                    new($"netcoredbg: {netcoredbg}")
                    {
                        Description = tooling.Netcoredbg.Source,
                        Detail = tooling.Netcoredbg.Path ?? "Optional CoreCLR debugger adapter",
                    },
                    new($"Workspace: {report.Workspace.ProjectCount} projects ({report.Workspace.TestProjectCount} tests)")
                    {
                        Description = $"CPM: {(report.Workspace.CpmEnabled ? "enabled" : "off")} • {report.Workspace.Configuration}",
                        Detail = report.Workspace.ActiveSolution ?? "No active solution file",
                    },
                ];
                await host.Window.ShowQuickPickAsync(quickItems, new QuickPickOptions
                {
                    Title = "AwA C# & .NET Doctor (环境诊断报告)",
                    PlaceHolder = "Inspect detected .NET SDKs, language servers, debugger, and workspace health",
                    MatchOnDetail = true,
                });
            }

            return new JsonObject
            {
                ["ok"] = true,
                ["report"] = ModelJson.ToJson(report),
            };
        }));

        // 24. Select C# Language Server Backend
        subs.Add(host.Commands.Register("awacode.csharp.selectLanguageServer", async (rawArgs, _) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var settings = host.GetSettings();
            var tooling = ServerDetector.DetectCSharpTooling(settings);
            string? backend = CommandJs.Str(args, "backend");
            string? customPath = CommandJs.Str(args, "customPath");

            if (string.IsNullOrEmpty(backend))
            {
                QuickPickItem[] items =
                [
                    new("Auto (自动选择)")
                    {
                        Description = $"Current effective: {tooling.SelectedBackend}",
                        Detail = "Prefer Microsoft Roslyn Language Server, fallback to csharp-ls",
                    },
                    new("Roslyn Language Server")
                    {
                        Description = tooling.Roslyn.Available ? "Available" : "Not detected",
                        Detail = tooling.Roslyn.Path ?? "Microsoft.CodeAnalysis.LanguageServer (--stdio)",
                    },
                    new("csharp-ls")
                    {
                        Description = tooling.CsharpLs.Available ? "Available" : "Not detected",
                        Detail = tooling.CsharpLs.Path ?? "dotnet tool install -g csharp-ls",
                    },
                    new("Custom Language Server Path")
                    {
                        Description = settings.ServerPath.Length > 0 ? settings.ServerPath : "Not configured",
                        Detail = "Specify an absolute path to a custom C# LSP binary",
                    },
                ];
                string[] values = ["auto", "roslyn", "csharp-ls", "custom"];
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Select C# Language Server Backend (选择 C# 语言服务器)",
                    PlaceHolder = $"Current setting: {settings.ServerBackend}",
                });
                int index = CommandJs.IndexOfReference(items, picked);
                if (index < 0)
                    return CommandJs.Cancelled();
                backend = values[index];
            }

            if (backend == "custom" && customPath is null)
            {
                customPath = await host.Window.ShowInputBoxAsync(new InputBoxOptions
                {
                    Title = "Custom C# Language Server Path",
                    Prompt = "Enter absolute path to the C# LSP executable",
                    Value = settings.ServerPath,
                    ValidateInput = static val =>
                    {
                        string t = (val ?? "").Trim();
                        if (t.Length == 0) return Task.FromResult<string?>("Executable path is required for custom backend.");
                        if (t.Contains("..", StringComparison.Ordinal)) return Task.FromResult<string?>("Path must not contain parent traversal segments (..).");
                        return Task.FromResult<string?>(null);
                    },
                });
                if (string.IsNullOrEmpty(customPath))
                    return CommandJs.Cancelled();
            }

            var persistBackend = await host.UpdateSettingAsync("server.backend", backend, SettingScope.Workspace);
            JsonNode? persistPath = null;
            if (customPath is not null)
                persistPath = (await host.UpdateSettingAsync("server.path", customPath.Trim(), SettingScope.Global)).ToJson();

            onLanguageServerConfigChanged?.Invoke();
            await host.NotifyAsync(NotifyLevel.Info, $"C# Language Server backend updated to '{backend}'.");
            return new JsonObject
            {
                ["ok"] = true,
                ["backend"] = backend,
                ["customPath"] = customPath?.Trim() ?? settings.ServerPath,
                ["persistBackend"] = persistBackend.ToJson(),
                ["persistPath"] = persistPath,
            };
        }));
    }
}
