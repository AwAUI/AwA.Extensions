using AwaCSharp;

namespace AwaCSharp.Tests;

// Expected texts were produced by running src/refactor/csharpRefactorEngine.ts under Node on the same inputs
// (byte-for-byte parity is the contract).
public sealed class RefactorTests
{
    private static string L(params string[] lines) => string.Join("\n", lines);

    // ---- Port of test/csharp-extension.test.mjs, test 3 ("All 8 C# refactorings ...") ----

    [Fact]
    public void Test3_AllEightRefactorings()
    {
        string messyUsings = L(
            "using System.Xml.Linq;",
            "using Acme.Services;",
            "using System.Text;",
            "using System.Text;",
            "using UnusedAlias = System.Guid;",
            "using UsedAlias = System.TimeSpan;",
            "using System;",
            "",
            "namespace Demo;",
            "",
            "public sealed class Worker",
            "{",
            "    private const string Raw = \"\"\"",
            "        using System.IO;",
            "        XDocument fakeInsideRawString;",
            "        \"\"\";",
            "    // Comment mentioning UnusedAlias should be ignored",
            "    public StringBuilder Build(UsedAlias delay) => new StringBuilder(delay.ToString());",
            "}",
            "");

        var organized = CSharpRefactorEngine.OrganizeUsingsText(messyUsings, new OrganizeUsingsOptions { SortSystemFirst = true, RemoveUnused = true });
        Assert.DoesNotContain("using System.Xml.Linq;", organized.Text);
        Assert.DoesNotContain("using UnusedAlias = System.Guid;", organized.Text);
        Assert.True(organized.Text.IndexOf("using System.Text;", StringComparison.Ordinal) < organized.Text.IndexOf("using Acme.Services;", StringComparison.Ordinal));

        var toFile = CSharpRefactorEngine.ConvertNamespaceStyleText("namespace Demo.App\n{\n    public class A { }\n}\n");
        Assert.Equal("file-scoped", toFile.ToStyle);
        var toBlock = CSharpRefactorEngine.ConvertNamespaceStyleText(toFile.Text);
        Assert.Equal("block-scoped", toBlock.ToStyle);

        var ctor = CSharpRefactorEngine.GenerateConstructorText(
            "namespace D;\npublic class S\n{\n    private readonly IFoo _foo;\n    private readonly int _n;\n}\n",
            new GenerateConstructorOptions { CursorLine = 3, GenerateNullChecks = true });
        Assert.Contains("ArgumentNullException.ThrowIfNull(foo);", ctor.Text);
        Assert.DoesNotContain("ThrowIfNull(n)", ctor.Text);

        var xmlDoc = CSharpRefactorEngine.GenerateXmlDocText("namespace D;\npublic class M\n{\n    [Obsolete]\n    public T Map<T>(string x) => default!;\n}\n", 4);
        Assert.Contains("/// <typeparam name=\"T\">", xmlDoc.Text);
        Assert.Contains("/// <param name=\"x\">", xmlDoc.Text);
        Assert.True(xmlDoc.Text.IndexOf("/// <summary>", StringComparison.Ordinal) < xmlDoc.Text.IndexOf("[Obsolete]", StringComparison.Ordinal));

        var ext = CSharpRefactorEngine.ExtractInterfaceText("namespace D;\npublic class Gw\n{\n    public string Name { get; }\n    public void Ping() { }\n}\n", 2);
        Assert.Contains("public interface IGw", ext.Text);
        Assert.Contains("public class Gw : IGw", ext.Text);

        var ifaceDoc = CSharpAstLite.ParseCSharpDocument("namespace D;\npublic interface IClock { void Tick(); }\n");
        var impl = CSharpRefactorEngine.ImplementInterfaceText("namespace D;\npublic class Clock : IClock { }\n", 1, ifaceDoc.Types);
        Assert.Contains("public void Tick()", impl.Text);

        var added = CSharpRefactorEngine.AddMissingUsingText("namespace D;\npublic class C { public string S(object o) => JsonSerializer.Serialize(o); }\n", "JsonSerializer");
        Assert.Contains("using System.Text.Json;", added.Text);

        var asyncRes = CSharpRefactorEngine.ToggleAsyncMethodText("namespace D;\npublic class C { public int Add(int a, int b) => a + b; }\n", 1);
        Assert.Contains("public async Task<int> Add(int a, int b)", asyncRes.Text);
        var syncRes = CSharpRefactorEngine.ToggleAsyncMethodText(asyncRes.Text, 3);
        Assert.Contains("public int Add(int a, int b)", syncRes.Text);
    }

    [Fact]
    public void Test3_OrganizeUsings_ExactOutput()
    {
        string messy = L(
            "using System.Xml.Linq;", "using Acme.Services;", "using System.Text;", "using System.Text;",
            "using UnusedAlias = System.Guid;", "using UsedAlias = System.TimeSpan;", "using System;", "",
            "namespace Demo;", "", "public sealed class Worker", "{",
            "    private const string Raw = \"\"\"", "        using System.IO;", "        XDocument fakeInsideRawString;", "        \"\"\";",
            "    // Comment mentioning UnusedAlias should be ignored",
            "    public StringBuilder Build(UsedAlias delay) => new StringBuilder(delay.ToString());", "}", "");
        var r = CSharpRefactorEngine.OrganizeUsingsText(messy);
        Assert.Equal(L(
            "using System.Text;", "using Acme.Services;", "using UsedAlias = System.TimeSpan;", "",
            "namespace Demo;", "", "public sealed class Worker", "{",
            "    private const string Raw = \"\"\"", "        using System.IO;", "        XDocument fakeInsideRawString;", "        \"\"\";",
            "    // Comment mentioning UnusedAlias should be ignored",
            "    public StringBuilder Build(UsedAlias delay) => new StringBuilder(delay.ToString());", "}", ""), r.Text);
        Assert.True(r.Changed);
        Assert.Equal(3, r.KeptCount);
        Assert.Equal(4, r.RemovedCount);
        Assert.Equal(["using System.Xml.Linq;", "using System.Text;", "using UnusedAlias = System.Guid;", "using System;"], r.RemovedUsings);
    }

    // ---- 1. Organize usings ----

    [Fact]
    public void OrganizeUsings_GroupsSortsAndDeduplicates_WithIcuOrdering()
    {
        var r = CSharpRefactorEngine.OrganizeUsingsText(
            "using static System.Math;\nusing Z = System.Text.StringBuilder;\nglobal using Foo_Bar;\nusing FooBar;\nusing Foo_Bar;\nusing System.Linq;\nusing System;\nusing Acme;\nglobal using System.IO;\n\nnamespace N;\n\nclass C { Z z; void M() { Console.WriteLine(Max(1, 2)); } }\n");
        // global → normal (System first) → static → alias; '_' sorts before letters (ICU), not after (ordinal).
        Assert.Equal(
            "global using System.IO;\nglobal using Foo_Bar;\nusing System;\nusing System.Linq;\nusing Acme;\nusing Foo_Bar;\nusing FooBar;\nusing static System.Math;\nusing Z = System.Text.StringBuilder;\n\nnamespace N;\n\nclass C { Z z; void M() { Console.WriteLine(Max(1, 2)); } }\n",
            r.Text);
        Assert.Equal(9, r.KeptCount);
        Assert.Empty(r.RemovedUsings);
    }

    [Fact]
    public void OrganizeUsings_AllRemoved_DropsLeadingBlankLine()
    {
        var r = CSharpRefactorEngine.OrganizeUsingsText("using System.Linq;\nusing System.Text;\n\nnamespace N;\nclass C { }\n");
        Assert.Equal("namespace N;\nclass C { }\n", r.Text);
        Assert.Equal(0, r.KeptCount);
        Assert.Equal(["using System.Linq;", "using System.Text;"], r.RemovedUsings);
    }

    [Fact]
    public void OrganizeUsings_NoSystemFirst_NoRemoval_PreservesCrLf()
    {
        var r = CSharpRefactorEngine.OrganizeUsingsText(
            "using B.Two;\r\nusing System;\r\nusing A.One;\r\n\r\nnamespace N;\r\nclass C { }\r\n",
            new OrganizeUsingsOptions { SortSystemFirst = false, RemoveUnused = false });
        Assert.Equal("using A.One;\r\nusing B.Two;\r\nusing System;\r\n\r\nnamespace N;\r\nclass C { }\r\n", r.Text);
    }

    [Fact]
    public void OrganizeUsings_WorkspaceNamespaceTypes_RemoveUnusedWorkspaceNamespaces()
    {
        var r = CSharpRefactorEngine.OrganizeUsingsText(
            "using Acme.Models;\nusing Acme.Unused;\nnamespace L;\nclass Q { Order o; }\n",
            new OrganizeUsingsOptions
            {
                WorkspaceNamespaceTypes = new Dictionary<string, IReadOnlySet<string>>
                {
                    ["Acme.Models"] = new HashSet<string> { "Order" },
                    ["Acme.Unused"] = new HashSet<string> { "Nope" },
                },
            });
        Assert.Equal("using Acme.Models;\nnamespace L;\nclass Q { Order o; }\n", r.Text);
        Assert.Equal(["using Acme.Unused;"], r.RemovedUsings);
    }

    [Fact]
    public void OrganizeUsings_NoUsings_Unchanged()
    {
        var r = CSharpRefactorEngine.OrganizeUsingsText("namespace N;\nclass C { }\n");
        Assert.Equal(new OrganizeUsingsResult(false, "namespace N;\nclass C { }\n", 0, 0, r.RemovedUsings), r);
        Assert.Empty(r.RemovedUsings);
    }

    [Fact]
    public void LocaleCompareEnBase_MatchesIcuRootBaseStrength()
    {
        // Values checked against V8: a.localeCompare(b, 'en', { sensitivity: 'base' }).
        Assert.Equal(0, CSharpRefactorEngine.LocaleCompareEnBase("System.IO", "system.io"));
        Assert.Equal(-1, CSharpRefactorEngine.LocaleCompareEnBase("Foo_Bar", "FooBar"));
        Assert.Equal(-1, CSharpRefactorEngine.LocaleCompareEnBase("ab", "abc"));
        Assert.Equal(-1, CSharpRefactorEngine.LocaleCompareEnBase("x.", "x9"));
        Assert.Equal(-1, CSharpRefactorEngine.LocaleCompareEnBase("x<", "x="));
        Assert.Equal(-1, CSharpRefactorEngine.LocaleCompareEnBase("x$", "x0"));
        Assert.Equal(1, CSharpRefactorEngine.LocaleCompareEnBase("x[", "x?"));
        Assert.Equal(-1, CSharpRefactorEngine.LocaleCompareEnBase("b c", "b,c"));
    }

    // ---- 2. Convert namespace style ----

    [Fact]
    public void ConvertNamespace_BlockToFile_DedentsAndTrimsBlankLines()
    {
        var r = CSharpRefactorEngine.ConvertNamespaceStyleText("using System;\n\nnamespace Demo.App\n{\n\n    public class A\n    {\n        public int X;\n    }\n\n}\n");
        Assert.Equal(new ConvertNamespaceResult(true, "using System;\n\nnamespace Demo.App;\n\npublic class A\n{\n    public int X;\n}\n", "block-scoped", "file-scoped", "Demo.App"), r);
    }

    [Fact]
    public void ConvertNamespace_FileToBlock_IndentsBody()
    {
        var r = CSharpRefactorEngine.ConvertNamespaceStyleText("namespace Demo.App;\n\npublic class A\n{\n\n    public int X;\n}\n");
        Assert.Equal(new ConvertNamespaceResult(true, "namespace Demo.App\n{\n    public class A\n    {\n\n        public int X;\n    }\n}\n", "file-scoped", "block-scoped", "Demo.App"), r);
    }

    [Fact]
    public void ConvertNamespace_TabsAndCrLf_NoTrailingNewline()
    {
        var r = CSharpRefactorEngine.ConvertNamespaceStyleText("namespace T\r\n{\r\n\tclass A { }\r\n}");
        Assert.Equal("namespace T;\r\n\r\nclass A { }", r.Text);
    }

    [Fact]
    public void ConvertNamespace_NoNamespace()
    {
        Assert.Equal(new ConvertNamespaceResult(false, "class A { }\n", "none", "none", null), CSharpRefactorEngine.ConvertNamespaceStyleText("class A { }\n"));
    }

    // ---- 3. Generate constructor ----

    private const string CtorSource =
        "namespace D;\npublic class S\n{\n    private readonly IFoo _foo;\n    private readonly int _n;\n    public string? Name { get; set; }\n    private string[] m_items;\n    private string value;\n    public static int Shared;\n}\n";

    [Fact]
    public void GenerateConstructor_AllInstanceMembers_WithNullChecks()
    {
        var r = CSharpRefactorEngine.GenerateConstructorText(CtorSource, new GenerateConstructorOptions { CursorLine = 3 });
        Assert.Equal(
            "namespace D;\npublic class S\n{\n    private readonly IFoo _foo;\n    private readonly int _n;\n    public string? Name { get; set; }\n    private string[] m_items;\n    private string value;\n\n"
            + "    public S(IFoo foo, int n, string? name, string[] items, string value)\n    {\n"
            + "        ArgumentNullException.ThrowIfNull(foo);\n        ArgumentNullException.ThrowIfNull(items);\n        ArgumentNullException.ThrowIfNull(value);\n"
            + "        _foo = foo;\n        _n = n;\n        Name = name;\n        m_items = items;\n        this.value = value;\n    }\n"
            + "    public static int Shared;\n}\n",
            r.Text);
        Assert.Equal("S", r.TypeName);
        Assert.Equal(["_foo", "_n", "Name", "m_items", "value"], r.MemberNames);
    }

    [Fact]
    public void GenerateConstructor_SelectedMembers_NoNullChecks()
    {
        var r = CSharpRefactorEngine.GenerateConstructorText(CtorSource, new GenerateConstructorOptions { CursorLine = 3, SelectedMemberNames = ["value", "_n"], GenerateNullChecks = false });
        Assert.Equal(
            "namespace D;\npublic class S\n{\n    private readonly IFoo _foo;\n    private readonly int _n;\n    public string? Name { get; set; }\n    private string[] m_items;\n    private string value;\n\n"
            + "    public S(int n, string value)\n    {\n        _n = n;\n        this.value = value;\n    }\n    public static int Shared;\n}\n",
            r.Text);
        Assert.Equal(["_n", "value"], r.MemberNames);
    }

    [Fact]
    public void GenerateConstructor_NoEligibleMembers_Unchanged()
    {
        const string src = "namespace D;\npublic class E\n{\n    public static int X;\n}\n";
        var r = CSharpRefactorEngine.GenerateConstructorText(src);
        Assert.False(r.Changed);
        Assert.Equal(src, r.Text);
        Assert.Equal("E", r.TypeName);
        Assert.False(CSharpRefactorEngine.GenerateConstructorText(CtorSource, new GenerateConstructorOptions { SelectedMemberNames = [] }).Changed);
    }

    // ---- 4. Generate XML doc ----

    [Fact]
    public void GenerateXmlDoc_Constructor()
    {
        var r = CSharpRefactorEngine.GenerateXmlDocText("namespace D;\npublic class M\n{\n    public M(int a) { }\n    public Task<List<int>> GetAsync(string id, CancellationToken ct) => null!;\n    public Task RunAsync() => Task.CompletedTask;\n}\n", 3);
        Assert.Equal(
            "namespace D;\npublic class M\n{\n    /// <summary>\n    /// Initializes a new instance of the <see cref=\"M\"/> class.\n    /// </summary>\n    /// <param name=\"a\">The a parameter.</param>\n    public M(int a) { }\n    public Task<List<int>> GetAsync(string id, CancellationToken ct) => null!;\n    public Task RunAsync() => Task.CompletedTask;\n}\n",
            r.Text);
        Assert.Equal(("constructor", "M"), (r.TargetKind, r.TargetName));
    }

    [Fact]
    public void GenerateXmlDoc_MethodWithGenericReturn()
    {
        var r = CSharpRefactorEngine.GenerateXmlDocText("namespace D;\npublic class M\n{\n    public M(int a) { }\n    public Task<List<int>> GetAsync(string id, CancellationToken ct) => null!;\n}\n", 4);
        Assert.Equal(
            "namespace D;\npublic class M\n{\n    public M(int a) { }\n    /// <summary>\n    /// Represents or performs <c>GetAsync</c>.\n    /// </summary>\n    /// <param name=\"id\">The id parameter.</param>\n    /// <param name=\"ct\">The ct parameter.</param>\n    /// <returns>The resulting <see cref=\"Task\"/> value.</returns>\n    public Task<List<int>> GetAsync(string id, CancellationToken ct) => null!;\n}\n",
            r.Text);
    }

    [Fact]
    public void GenerateXmlDoc_TaskReturnAndTypeParameters()
    {
        var task = CSharpRefactorEngine.GenerateXmlDocText("class M\n{\n    public Task RunAsync() => Task.CompletedTask;\n}\n", 2);
        Assert.Contains("    /// <returns>A task representing the asynchronous operation.</returns>\n", task.Text);

        var box = CSharpRefactorEngine.GenerateXmlDocText("namespace D;\npublic class Box<T> { }\n");
        Assert.Equal("namespace D;\n/// <summary>\n/// Represents or performs <c>Box</c>.\n/// </summary>\n/// <typeparam name=\"T\">Type parameter T.</typeparam>\npublic class Box<T> { }\n", box.Text);
    }

    [Fact]
    public void GenerateXmlDoc_AlreadyDocumented_Unchanged()
    {
        const string src = "namespace D;\n/// <summary>x</summary>\npublic class M { }\n";
        Assert.Equal(new GenerateXmlDocResult(false, src, "class", "M"), CSharpRefactorEngine.GenerateXmlDocText(src, 2));
        Assert.Equal(new GenerateXmlDocResult(false, "", null, null), CSharpRefactorEngine.GenerateXmlDocText(""));
    }

    // ---- 5. Extract interface ----

    [Fact]
    public void ExtractInterface_GenericTypeAboveDocsAndAttributes()
    {
        var r = CSharpRefactorEngine.ExtractInterfaceText(
            "namespace D;\n\n/// <summary>Repo</summary>\n[Serializable]\npublic sealed class Repo<T> : Base where T : class\n{\n    public event EventHandler? Changed;\n    public T? Find(int id) => default;\n    public int Count { get; private set; }\n    public static Repo<T> Create() => new();\n    private void Hidden() { }\n}\n",
            5);
        // TS parity: the interface is appended after the where clause (the TS wires it in just before '{').
        Assert.Equal(
            "namespace D;\n\npublic interface IRepo<T>\n{\n    event EventHandler? Changed;\n    T? Find(int id);\n    int Count { get; }\n}\n\n/// <summary>Repo</summary>\n[Serializable]\npublic sealed class Repo<T> : Base where T : class, IRepo<T>\n{\n    public event EventHandler? Changed;\n    public T? Find(int id) => default;\n    public int Count { get; private set; }\n    public static Repo<T> Create() => new();\n    private void Hidden() { }\n}\n",
            r.Text);
        Assert.Equal("IRepo", r.InterfaceName);
        Assert.Equal("public interface IRepo<T>\n{\n    event EventHandler? Changed;\n    T? Find(int id);\n    int Count { get; }\n}", r.InterfaceCode);
        Assert.Equal(["Changed", "Find", "Count"], r.ExtractedMembers);
    }

    [Fact]
    public void ExtractInterface_AlreadyImplemented_DoesNotRewireHeader()
    {
        var r = CSharpRefactorEngine.ExtractInterfaceText("namespace D;\npublic class Gw : IGw\n{\n    public void Ping() { }\n}\n", 1, new ExtractInterfaceOptions { InterfaceName = "IGw" });
        Assert.Equal("namespace D;\npublic interface IGw\n{\n    void Ping();\n}\n\npublic class Gw : IGw\n{\n    public void Ping() { }\n}\n", r.Text);
    }

    [Fact]
    public void ExtractInterface_NoPublicMembers_Unchanged()
    {
        const string src = "namespace D;\npublic class Gw\n{\n    private void Ping() { }\n}\n";
        var r = CSharpRefactorEngine.ExtractInterfaceText(src, 1);
        Assert.False(r.Changed);
        Assert.Equal(src, r.Text);
        Assert.Null(r.InterfaceName);
        Assert.Null(r.InterfaceCode);
    }

    // ---- 6. Implement interface ----

    [Fact]
    public void ImplementInterface_PropertiesEventsAndSkipsExisting()
    {
        var ifaces = CSharpAstLite.ParseCSharpDocument(
            "namespace D;\npublic interface IStore<T>\n{\n    T Get<TKey>(TKey key, int depth = 1);\n    string Name { get; set; }\n    int Id { get; init; }\n    bool Ready { get; }\n    event EventHandler Changed;\n    void Existing();\n}\n").Types;
        var r = CSharpRefactorEngine.ImplementInterfaceText("namespace D;\npublic class Store : IStore<int>\n{\n    public void Existing() { }\n}\n", 2, ifaces);
        // TS parity: `Get` has a defaulted parameter, so the AST-lite parser does not list it as a method.
        Assert.Equal(
            "namespace D;\npublic class Store : IStore<int>\n{\n    public void Existing() { }\n\n"
            + "    public string Name\n    {\n        get => throw new NotImplementedException();\n        set => throw new NotImplementedException();\n    }\n"
            + "    public int Id { get; init; }\n    public bool Ready => throw new NotImplementedException();\n    public event EventHandler Changed;\n}\n",
            r.Text);
        Assert.Equal(["IStore"], r.ImplementedInterfaces);
        Assert.Equal(["Name", "Id", "Ready", "Changed"], r.AddedMembers);
    }

    [Fact]
    public void ImplementInterface_LocalInterfaceMethodStub()
    {
        var r = CSharpRefactorEngine.ImplementInterfaceText("namespace D;\npublic interface ILocal { void A(); }\npublic class X : ILocal\n{\n}\n", 3);
        Assert.Equal("namespace D;\npublic interface ILocal { void A(); }\npublic class X : ILocal\n{\n    public void A()\n    {\n        throw new NotImplementedException();\n    }\n}\n", r.Text);
    }

    [Fact]
    public void ImplementInterface_UnknownInterface_Unchanged()
    {
        var r = CSharpRefactorEngine.ImplementInterfaceText("namespace D;\npublic class X : IUnknown\n{\n}\n", 1);
        Assert.False(r.Changed);
        Assert.Empty(r.ImplementedInterfaces);
        Assert.Empty(r.AddedMembers);
    }

    // ---- 7. Add missing using ----

    [Fact]
    public void AddMissingUsing_NoUsings_InsertsAfterHeaderComments()
    {
        var r = CSharpRefactorEngine.AddMissingUsingText("// Copyright\n#nullable enable\nnamespace D;\npublic class C { StringBuilder sb; }\n", "StringBuilder");
        Assert.Equal(
            new AddMissingUsingResult(true, "// Copyright\n#nullable enable\nusing System.Text;\n\nnamespace D;\npublic class C { StringBuilder sb; }\n", "StringBuilder", "System.Text", r.Candidates, false),
            r);
        Assert.Equal(["System.Text"], r.Candidates);
    }

    [Fact]
    public void AddMissingUsing_ExistingUsings_ResortsGenericSymbol()
    {
        var r = CSharpRefactorEngine.AddMissingUsingText("using Zeta;\nusing System;\n\nnamespace D;\nclass C { }\n", "List<int>");
        Assert.Equal("using System;\nusing System.Collections.Generic;\nusing Zeta;\n\nnamespace D;\nclass C { }\n", r.Text);
        Assert.Equal("System.Collections.Generic", r.ResolvedNamespace);
    }

    [Fact]
    public void AddMissingUsing_AlreadyImported()
    {
        var r = CSharpRefactorEngine.AddMissingUsingText("using System.Text.Json;\nnamespace D;\n", "JsonSerializer");
        Assert.False(r.Changed);
        Assert.True(r.AlreadyImported);

        var sameNs = CSharpRefactorEngine.AddMissingUsingText("namespace Acme.Models;\n", "Order", new AddMissingUsingOptions { PreferredNamespace = "Acme.Models" });
        Assert.Equal(new AddMissingUsingResult(false, "namespace Acme.Models;\n", "Order", "Acme.Models", sameNs.Candidates, true), sameNs);
        Assert.Empty(sameNs.Candidates);
    }

    [Fact]
    public void AddMissingUsing_AttributeSuffixAndWorkspaceCandidates()
    {
        Assert.Equal("using System.Text.Json.Serialization;\n\nnamespace D;\n", CSharpRefactorEngine.AddMissingUsingText("namespace D;\n", "JsonPropertyName").Text);

        var ws = new Dictionary<string, IReadOnlyList<string>> { ["Order"] = ["Acme.Models", "Acme.Legacy"] };
        var r = CSharpRefactorEngine.AddMissingUsingText("namespace D;\n", "Order", new AddMissingUsingOptions { WorkspaceSymbolToNamespaces = ws });
        Assert.Equal("using Acme.Models;\n\nnamespace D;\n", r.Text);
        Assert.Equal(["Acme.Models", "Acme.Legacy"], r.Candidates);

        var unknown = CSharpRefactorEngine.AddMissingUsingText("namespace D;\n", "Nope");
        Assert.Equal(new AddMissingUsingResult(false, "namespace D;\n", "Nope", null, unknown.Candidates, false), unknown);
        Assert.Empty(unknown.Candidates);
    }

    [Fact]
    public void ResolveNamespaceCandidates_BclFirstThenWorkspace()
    {
        var ws = new Dictionary<string, IReadOnlyList<string>> { ["Task"] = ["My.Tasks", "System.Threading.Tasks"] };
        Assert.Equal(["System.Threading.Tasks", "My.Tasks"], CSharpRefactorEngine.ResolveNamespaceCandidatesForSymbol("Task", ws));
        Assert.Equal("System.Collections.Generic", CSharpRefactorEngine.BclTypeToNamespace["Dictionary"]);
        Assert.Equal(187, CSharpRefactorEngine.BclTypeToNamespace.Count);
    }

    [Fact]
    public void InsertUsingDirective_KeepsExistingIndentAndSorts()
    {
        var r = CSharpRefactorEngine.InsertUsingDirective("namespace N\n{\n    using System;\n    class C { }\n}\n", "System.IO");
        Assert.Equal(new InsertUsingDirectiveResult(true, "namespace N\n{\n    using System;\n    using System.IO;\n    class C { }\n}\n", false), r);
    }

    // ---- 8. Toggle async ----

    [Fact]
    public void ToggleAsync_VoidToAsyncTask_AddsTasksUsing()
    {
        var r = CSharpRefactorEngine.ToggleAsyncMethodText("using System;\n\nnamespace D;\npublic class C\n{\n    public void Save(string path)\n    {\n        Console.WriteLine(path);\n    }\n}\n", 5);
        Assert.Equal(
            new ToggleAsyncMethodResult(true, "using System;\nusing System.Threading.Tasks;\n\nnamespace D;\npublic class C\n{\n    public async Task Save(string path)\n    {\n        Console.WriteLine(path);\n    }\n}\n", "Save", "sync-to-async", true),
            r);
    }

    [Fact]
    public void ToggleAsync_GenericTaskToSync()
    {
        var r = CSharpRefactorEngine.ToggleAsyncMethodText("using System.Threading.Tasks;\nnamespace D;\npublic class C\n{\n    public static async Task<IReadOnlyList<int>> LoadAsync() => [];\n}\n", 4);
        Assert.Equal(new ToggleAsyncMethodResult(true, "using System.Threading.Tasks;\nnamespace D;\npublic class C\n{\n    public static IReadOnlyList<int> LoadAsync() => [];\n}\n", "LoadAsync", "async-to-sync", false), r);
    }

    [Fact]
    public void ToggleAsync_ValueTaskToVoid_BlockBody()
    {
        var r = CSharpRefactorEngine.ToggleAsyncMethodText("namespace D;\npublic class C\n{\n    public async ValueTask FlushAsync()\n    {\n        await Task.Yield();\n    }\n}\n", 3);
        Assert.Equal("namespace D;\npublic class C\n{\n    public void FlushAsync()\n    {\n        await Task.Yield();\n    }\n}\n", r.Text);
        Assert.Equal("async-to-sync", r.Direction);
    }

    [Fact]
    public void ToggleAsync_NoMethods_Unchanged()
    {
        const string src = "namespace D;\npublic class C\n{\n    public int X { get; set; }\n}\n";
        Assert.Equal(new ToggleAsyncMethodResult(false, src, null, "none", false), CSharpRefactorEngine.ToggleAsyncMethodText(src, 3));
    }
}
