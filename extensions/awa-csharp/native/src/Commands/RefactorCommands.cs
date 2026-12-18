using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>Symbols of every C# file in the workspace (port of <c>WorkspaceCSharpIndex</c>).</summary>
public sealed class WorkspaceCSharpIndex
{
    public Dictionary<string, List<string>> SymbolToNamespaces { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, HashSet<string>> NamespaceToTypes { get; } = new(StringComparer.Ordinal);
    public List<CSharpTypeDecl> Interfaces { get; } = [];

    public IReadOnlyDictionary<string, IReadOnlyList<string>> SymbolToNamespacesView =>
        SymbolToNamespaces.ToDictionary(static kv => kv.Key, static kv => (IReadOnlyList<string>)kv.Value, StringComparer.Ordinal);

    public IReadOnlyDictionary<string, IReadOnlySet<string>> NamespaceToTypesView =>
        NamespaceToTypes.ToDictionary(static kv => kv.Key, static kv => (IReadOnlySet<string>)kv.Value, StringComparer.Ordinal);
}

/// <summary>Port of commands/refactorCommands.ts: the 8 refactoring and code generation commands.</summary>
public static class RefactorCommands
{
    public static WorkspaceCSharpIndex IndexWorkspaceCSharpSymbols(
        CSharpWorkspaceModel workspaceModel,
        IReadOnlyList<string> workspaceRoots,
        IEnumerable<TextDocument>? openDocuments = null)
    {
        var index = new WorkspaceCSharpIndex();

        void Ingest(string src)
        {
            var parsed = CSharpAstLite.ParseCSharpDocument(src);
            string ns = parsed.NamespaceDecl?.Name ?? "";
            foreach (var t in parsed.Types)
            {
                if (t.Kind == "interface")
                    index.Interfaces.Add(t);
                if (ns.Length > 0)
                {
                    if (!index.SymbolToNamespaces.TryGetValue(t.Name, out var list))
                        index.SymbolToNamespaces[t.Name] = list = [];
                    if (!list.Contains(ns))
                        list.Add(ns);
                    if (!index.NamespaceToTypes.TryGetValue(ns, out var set))
                        index.NamespaceToTypes[ns] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(t.Name);
                }
            }
        }

        foreach (var file in workspaceModel.FindAllCSharpFiles(workspaceRoots, 400))
        {
            try
            {
                Ingest(File.ReadAllText(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable files.
            }
        }

        foreach (var doc in openDocuments ?? [])
        {
            if (doc.LanguageId == "csharp")
                Ingest(doc.GetText());
        }
        return index;
    }

    private sealed record Target(TextDocument Document, TextEditor? Editor, int CursorLine, int CursorCharacter);

    public static void Register(CSharpHost host, CSharpWorkspaceModel workspaceModel)
    {
        var subs = host.Context.Subscriptions;

        async Task<Target?> ResolveTargetAsync(JsonElement? args)
        {
            var resolved = await host.GetActiveDocumentAsync(CommandJs.Str(args, "targetUri"));
            if (resolved is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active C# document found.");
                return null;
            }
            int line = CommandJs.Prop(args, "cursorLine") is { ValueKind: JsonValueKind.Number } l
                ? l.GetInt32()
                : resolved.Editor?.Selection.Active.Line ?? 0;
            int character = CommandJs.Prop(args, "cursorCharacter") is { ValueKind: JsonValueKind.Number } c
                ? c.GetInt32()
                : resolved.Editor?.Selection.Active.Character ?? 0;
            return new Target(resolved.Document, resolved.Editor, line, character);
        }

        static JsonObject NoDocument() => new() { ["ok"] = false, ["reason"] = "no-active-document" };

        async Task<bool> ApplyAsync(Target target, bool changed, string text) =>
            changed && await host.ApplyFullDocumentEditAsync(target.Document, text);

        WorkspaceCSharpIndex Index() =>
            IndexWorkspaceCSharpSymbols(workspaceModel, host.GetWorkspaceRoots(), host.Workspace.TextDocuments);

        static string Js(string? value) => value ?? "null";

        // 1. Organize Usings
        subs.Add(host.Commands.Register("awacode.csharp.organizeUsings", async (rawArgs, _) =>
        {
            var target = await ResolveTargetAsync(CommandJs.ObjectArg(rawArgs));
            if (target is null) return NoDocument();
            var settings = host.GetSettings();
            var idx = Index();
            var res = CSharpRefactorEngine.OrganizeUsingsText(target.Document.GetText(), new OrganizeUsingsOptions
            {
                SortSystemFirst = settings.SortSystemUsingsFirst,
                RemoveUnused = settings.RemoveUnusedUsingsOnOrganize,
                WorkspaceNamespaceTypes = idx.NamespaceToTypesView,
            });
            bool applied = await ApplyAsync(target, res.Changed, res.Text);
            host.Log($"Organize Usings: kept={res.KeptCount}, removed={res.RemovedCount}, applied={Bool(applied)}");
            return new JsonObject
            {
                ["ok"] = true,
                ["applied"] = applied,
                ["changed"] = res.Changed,
                ["text"] = res.Text,
                ["keptCount"] = res.KeptCount,
                ["removedCount"] = res.RemovedCount,
                ["removedUsings"] = CommandJs.StringArray(res.RemovedUsings),
            };
        }));

        // 2. Convert Namespace Style
        subs.Add(host.Commands.Register("awacode.csharp.convertNamespaceStyle", async (rawArgs, _) =>
        {
            var target = await ResolveTargetAsync(CommandJs.ObjectArg(rawArgs));
            if (target is null) return NoDocument();
            var res = CSharpRefactorEngine.ConvertNamespaceStyleText(target.Document.GetText());
            bool applied = await ApplyAsync(target, res.Changed, res.Text);
            host.Log($"Convert Namespace Style: {res.FromStyle} -> {res.ToStyle}, applied={Bool(applied)}");
            return new JsonObject
            {
                ["ok"] = true,
                ["applied"] = applied,
                ["changed"] = res.Changed,
                ["text"] = res.Text,
                ["fromStyle"] = res.FromStyle,
                ["toStyle"] = res.ToStyle,
                ["namespaceName"] = res.NamespaceName,
            };
        }));

        // 3. Generate Constructor
        subs.Add(host.Commands.Register("awacode.csharp.generateConstructor", async (rawArgs, _) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var target = await ResolveTargetAsync(args);
            if (target is null) return NoDocument();

            string source = target.Document.GetText();
            var parsed = CSharpAstLite.ParseCSharpDocument(source);
            var enclosing = CSharpAstLite.FindEnclosingType(parsed, target.CursorLine);
            if (enclosing is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No enclosing C# type declaration found.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-enclosing-type" };
            }

            var eligible = enclosing.Members.Where(static m => (m.Kind is "field" or "property") && !m.IsStatic).ToList();
            if (eligible.Count == 0)
            {
                await host.NotifyAsync(NotifyLevel.Info, $"Type '{enclosing.Name}' has no instance fields or properties.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-members", ["typeName"] = enclosing.Name };
            }

            IReadOnlyList<string>? selected = CommandJs.Prop(args, "members") is { ValueKind: JsonValueKind.Array }
                ? CommandJs.StringList(args, "members")
                : null;
            if (selected is null && !CommandJs.Truthy(args, "nonInteractive"))
            {
                var picked = await host.Window.ShowQuickPickManyAsync(
                    eligible.Select(static m => new QuickPickItem(m.Name) { Description = $"{m.Type} ({m.Kind})", Picked = true }).ToList(),
                    new QuickPickOptions
                    {
                        Title = $"Generate Constructor for {enclosing.Name}",
                        PlaceHolder = "Select fields/properties to initialize",
                    });
                if (picked is null || picked.Count == 0)
                    return CommandJs.Cancelled();
                selected = picked.Select(static p => p.Label).ToList();
            }

            var settings = host.GetSettings();
            var res = CSharpRefactorEngine.GenerateConstructorText(source, new GenerateConstructorOptions
            {
                CursorLine = target.CursorLine,
                SelectedMemberNames = selected,
                GenerateNullChecks = settings.GenerateNullChecksInConstructors,
            });
            bool applied = await ApplyAsync(target, res.Changed, res.Text);
            host.Log($"Generate Constructor for {Js(res.TypeName)}: members=[{string.Join(", ", res.MemberNames)}], applied={Bool(applied)}");
            return new JsonObject
            {
                ["ok"] = true,
                ["applied"] = applied,
                ["changed"] = res.Changed,
                ["text"] = res.Text,
                ["typeName"] = res.TypeName,
                ["memberNames"] = CommandJs.StringArray(res.MemberNames),
            };
        }));

        // 4. Generate XML Documentation Comment
        subs.Add(host.Commands.Register("awacode.csharp.generateXmlDoc", async (rawArgs, _) =>
        {
            var target = await ResolveTargetAsync(CommandJs.ObjectArg(rawArgs));
            if (target is null) return NoDocument();
            var res = CSharpRefactorEngine.GenerateXmlDocText(target.Document.GetText(), target.CursorLine);
            bool applied = await ApplyAsync(target, res.Changed, res.Text);
            host.Log($"Generate XML Doc: target={Js(res.TargetKind)} {Js(res.TargetName)}, applied={Bool(applied)}");
            return new JsonObject
            {
                ["ok"] = true,
                ["applied"] = applied,
                ["changed"] = res.Changed,
                ["text"] = res.Text,
                ["targetKind"] = res.TargetKind,
                ["targetName"] = res.TargetName,
            };
        }));

        // 5. Extract Interface
        subs.Add(host.Commands.Register("awacode.csharp.extractInterface", async (rawArgs, _) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var target = await ResolveTargetAsync(args);
            if (target is null) return NoDocument();
            var res = CSharpRefactorEngine.ExtractInterfaceText(target.Document.GetText(), target.CursorLine, new ExtractInterfaceOptions
            {
                InterfaceName = CommandJs.Str(args, "interfaceName"),
            });
            bool applied = await ApplyAsync(target, res.Changed, res.Text);
            host.Log($"Extract Interface: {Js(res.InterfaceName)} ({res.ExtractedMembers.Count} members), applied={Bool(applied)}");
            return new JsonObject
            {
                ["ok"] = true,
                ["applied"] = applied,
                ["changed"] = res.Changed,
                ["text"] = res.Text,
                ["interfaceName"] = res.InterfaceName,
                ["interfaceCode"] = res.InterfaceCode,
                ["extractedMembers"] = CommandJs.StringArray(res.ExtractedMembers),
            };
        }));

        // 6. Implement Interface
        subs.Add(host.Commands.Register("awacode.csharp.implementInterface", async (rawArgs, _) =>
        {
            var target = await ResolveTargetAsync(CommandJs.ObjectArg(rawArgs));
            if (target is null) return NoDocument();
            var idx = Index();
            var res = CSharpRefactorEngine.ImplementInterfaceText(target.Document.GetText(), target.CursorLine, idx.Interfaces);
            bool applied = await ApplyAsync(target, res.Changed, res.Text);
            host.Log($"Implement Interface: added=[{string.Join(", ", res.AddedMembers)}], applied={Bool(applied)}");
            return new JsonObject
            {
                ["ok"] = true,
                ["applied"] = applied,
                ["changed"] = res.Changed,
                ["text"] = res.Text,
                ["implementedInterfaces"] = CommandJs.StringArray(res.ImplementedInterfaces),
                ["addedMembers"] = CommandJs.StringArray(res.AddedMembers),
            };
        }));

        // 7. Add Missing Using
        subs.Add(host.Commands.Register("awacode.csharp.addMissingUsing", async (rawArgs, _) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var target = await ResolveTargetAsync(args);
            if (target is null) return NoDocument();

            string source = target.Document.GetText();
            string symbol = CommandJs.Str(args, "symbol")
                ?? CSharpAstLite.ExtractIdentifierAtPosition(source, target.CursorLine, target.CursorCharacter)
                ?? "";
            if (symbol.Length == 0)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "Place the cursor on a C# type symbol to resolve its namespace.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-symbol-at-cursor" };
            }

            var idx = Index();
            var symbolMap = idx.SymbolToNamespacesView;
            var candidates = CSharpRefactorEngine.ResolveNamespaceCandidatesForSymbol(symbol, symbolMap);
            if (candidates.Count == 0)
            {
                await host.NotifyAsync(NotifyLevel.Info, $"No namespace found for symbol '{symbol}'.");
                return new JsonObject { ["ok"] = false, ["reason"] = "not-found", ["symbol"] = symbol, ["candidates"] = new JsonArray() };
            }

            string? chosen = CommandJs.Str(args, "namespace");
            if (string.IsNullOrEmpty(chosen) && candidates.Count > 1 && !CommandJs.Truthy(args, "nonInteractive"))
            {
                var items = candidates.Select(ns => new QuickPickItem($"using {ns};") { Description = symbol }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = $"Add Missing Using for '{symbol}'",
                    PlaceHolder = "Select namespace to import",
                });
                int i = CommandJs.IndexOfReference(items, picked);
                if (i < 0)
                    return new JsonObject { ["ok"] = false, ["cancelled"] = true, ["symbol"] = symbol, ["candidates"] = CommandJs.StringArray(candidates) };
                chosen = candidates[i];
            }

            var settings = host.GetSettings();
            var res = CSharpRefactorEngine.AddMissingUsingText(source, symbol, new AddMissingUsingOptions
            {
                PreferredNamespace = string.IsNullOrEmpty(chosen) ? candidates[0] : chosen,
                WorkspaceSymbolToNamespaces = symbolMap,
                SortSystemFirst = settings.SortSystemUsingsFirst,
            });
            bool applied = await ApplyAsync(target, res.Changed, res.Text);
            host.Log($"Add Missing Using ({symbol}): ns={Js(res.ResolvedNamespace)}, applied={Bool(applied)}");
            return new JsonObject
            {
                ["ok"] = true,
                ["applied"] = applied,
                ["changed"] = res.Changed,
                ["text"] = res.Text,
                ["symbol"] = res.Symbol,
                ["resolvedNamespace"] = res.ResolvedNamespace,
                ["candidates"] = CommandJs.StringArray(res.Candidates),
                ["alreadyImported"] = res.AlreadyImported,
            };
        }));

        // 8. Toggle Async / Sync Method
        subs.Add(host.Commands.Register("awacode.csharp.toggleAsyncMethod", async (rawArgs, _) =>
        {
            var target = await ResolveTargetAsync(CommandJs.ObjectArg(rawArgs));
            if (target is null) return NoDocument();
            var settings = host.GetSettings();
            var res = CSharpRefactorEngine.ToggleAsyncMethodText(target.Document.GetText(), target.CursorLine, new ToggleAsyncMethodOptions
            {
                SortSystemFirst = settings.SortSystemUsingsFirst,
            });
            bool applied = await ApplyAsync(target, res.Changed, res.Text);
            host.Log($"Toggle Async Method ({Js(res.MethodName)}): {res.Direction}, applied={Bool(applied)}");
            return new JsonObject
            {
                ["ok"] = true,
                ["applied"] = applied,
                ["changed"] = res.Changed,
                ["text"] = res.Text,
                ["methodName"] = res.MethodName,
                ["direction"] = res.Direction,
                ["addedTasksUsing"] = res.AddedTasksUsing,
            };
        }));
    }

    private static string Bool(bool value) => value ? "true" : "false";
}
