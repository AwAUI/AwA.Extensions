using AwaCSharp;

namespace AwaCSharp.Tests;

// Expected values were produced by running src/utils/csharpAstLite.ts under Node on the same inputs.
public sealed class CSharpAstLiteTests
{
    [Fact]
    public void Mask_BlanksCommentsStringsAndCharLiterals_PreservingNewlines()
    {
        const string src = "int a = 1; // note\nvar s = \"x\\\"y\"; /* b\nc */ char q = '\\'';";
        string masked = CSharpAstLite.MaskCommentsAndStrings(src);
        Assert.Equal("int a = 1;        \nvar s =       ;     \n     char q =     ;", masked);
        Assert.Equal(src.Length, masked.Length);
    }

    [Fact]
    public void Mask_InterpolatedAndVerbatimStrings_KeepInterpolationCode()
    {
        const string src = "var i = $\"a {Name} {{lit}} {(ok ? \"y\" : \"n\")}\";\nvar v = @\"p\"\"q\";\nvar w = $@\"r {X}\";";
        Assert.Equal(
            "var i =      Name           (ok ?     :    )  ;\nvar v =        ;\nvar w =       X  ;",
            CSharpAstLite.MaskCommentsAndStrings(src));
    }

    [Fact]
    public void Mask_RawStringLiterals_IncludingInterpolatedAndLongerDelimiters()
    {
        const string src = "var r = \"\"\"\n  Foo bar\n  \"\"\";\nvar t = $$\"\"\"\n  {{Value}} {x}\n  \"\"\";\nvar e = \"\"\"\"\n  has \"\"\" in\n  \"\"\"\";";
        Assert.Equal(
            "var r =    \n         \n     ;\nvar t =      \n    Value      \n     ;\nvar e =     \n            \n      ;",
            CSharpAstLite.MaskCommentsAndStrings(src));
    }

    [Fact]
    public void Mask_PreservesCarriageReturns()
    {
        Assert.Equal("a\r\n    \r\nb", CSharpAstLite.MaskCommentsAndStrings("a\r\n// c\r\nb"));
    }

    [Fact]
    public void Mask_UnterminatedConstructsRunToEndOfInput()
    {
        Assert.Equal("x" + new string(' ', 14), CSharpAstLite.MaskCommentsAndStrings("x /* never ends"));
        Assert.Equal("y       ", CSharpAstLite.MaskCommentsAndStrings("y \"\"\"abc"));
        Assert.Equal("", CSharpAstLite.MaskCommentsAndStrings(""));
    }

    private const string DocSource =
        "global using System;\nusing static System.Math;\nusing Map = System.Collections.Generic.Dictionary<string, int>;\nusing Acme.Unused;\n\n"
        + "namespace Demo\n{\n    // using Fake.Comment;\n    [Serializable]\n"
        + "    public sealed partial class Box<in TIn, out TOut> : Base<TIn>, IDisposable where TIn : class\n    {\n"
        + "        public const int Max = 10;\n"
        + "        private static readonly string s_name = \"using Fake.String;\";\n"
        + "        public event EventHandler? Changed;\n"
        + "        public Box(int size, string? label = null) : base(size) { }\n"
        + "        public string Label { get; private set; } = \"\";\n"
        + "        public int Size { get; init; }\n"
        + "        public bool Empty => Size == 0;\n"
        + "        public async Task<TOut> MapAsync<TX>(TX input, CancellationToken ct = default) where TX : notnull { using var scope = Begin(); return default!; }\n"
        + "        public void Dispose() { }\n"
        + "        private class Nested { }\n"
        + "    }\n\n"
        + "    public record struct Pt(int X, int Y);\n"
        + "    public enum Color { Red }\n"
        + "}\n";

    [Fact]
    public void Parse_UsingDirectives()
    {
        var doc = CSharpAstLite.ParseCSharpDocument(DocSource);
        Assert.Equal("\n", doc.Eol);
        Assert.Equal(4, doc.Usings.Count);

        Assert.Equal(new CSharpUsingDirective
        {
            Raw = "global using System;", LineStart = 0, LineEnd = 0, OffsetStart = 0, OffsetEnd = 20,
            IsGlobal = true, IsStatic = false, Alias = null, Target = "System",
        }, doc.Usings[0]);
        Assert.True(doc.Usings[1].IsStatic);
        Assert.Equal("System.Math", doc.Usings[1].Target);
        Assert.Equal("Map", doc.Usings[2].Alias);
        Assert.Equal("System.Collections.Generic.Dictionary<string, int>", doc.Usings[2].Target);
        Assert.Equal((111, 129), (doc.Usings[3].OffsetStart, doc.Usings[3].OffsetEnd));
        // "using" inside comments, strings and `using var` declarations is never a directive.
        Assert.DoesNotContain(doc.Usings, u => u.Target.StartsWith("Fake", StringComparison.Ordinal) || u.Target == "var");
    }

    [Fact]
    public void Parse_BlockScopedNamespace()
    {
        var ns = CSharpAstLite.ParseCSharpDocument(DocSource).NamespaceDecl;
        Assert.Equal(new CSharpNamespaceDecl
        {
            Kind = "block-scoped", Name = "Demo", LineStart = 5, LineEnd = 25, HeaderOffsetStart = 131, HeaderOffsetEnd = 147,
            OpenBraceOffset = 146, CloseBraceOffset = 950, CloseBraceLine = 25,
        }, ns);
    }

    [Fact]
    public void Parse_FileScopedNamespace()
    {
        var ns = CSharpAstLite.ParseCSharpDocument("using X;\r\n\r\nnamespace A.B.C;\r\nclass Q { }\r\n").NamespaceDecl;
        Assert.NotNull(ns);
        Assert.Equal("file-scoped", ns.Kind);
        Assert.Equal("A.B.C", ns.Name);
        Assert.Equal((2, 2), (ns.LineStart, ns.LineEnd));
        Assert.Null(ns.OpenBraceOffset);
        Assert.Null(ns.CloseBraceLine);
    }

    [Fact]
    public void Parse_TypeDeclarations()
    {
        var types = CSharpAstLite.ParseCSharpDocument(DocSource).Types;
        Assert.Equal(["Box", "Nested", "Pt", "Color"], types.Select(t => t.Name));

        var box = types[0];
        Assert.Equal("class", box.Kind);
        Assert.Equal(["public", "sealed", "partial"], box.Modifiers);
        Assert.Equal(["TIn", "TOut"], box.TypeParameters);
        Assert.Equal(["Base<TIn>", "IDisposable"], box.BaseTypes);
        Assert.Equal((9, 21), (box.LineStart, box.LineEnd));
        Assert.Equal((194, 296, 295, 874), (box.HeaderOffsetStart, box.HeaderOffsetEnd, box.OpenBraceOffset, box.CloseBraceOffset));
        Assert.Equal("    ", box.Indent);

        var pt = types[2];
        Assert.Equal("record struct", pt.Kind);
        Assert.Null(pt.OpenBraceOffset);
        Assert.Empty(pt.Members);
        Assert.Equal("enum", types[3].Kind);
    }

    [Fact]
    public void Parse_Members()
    {
        var members = CSharpAstLite.ParseCSharpDocument(DocSource).Types[0].Members;
        Assert.Equal(
            ["constant:Max", "field:s_name", "event:Changed", "constructor:Box", "property:Label", "property:Size", "property:Empty", "property:notnull", "method:Dispose"],
            members.Select(m => $"{m.Kind}:{m.Name}"));

        Assert.Equal("int Max;", members[0].Signature);
        Assert.True(members[0].IsStatic); // const implies static
        Assert.Equal(["private", "static", "readonly"], members[1].Modifiers);
        Assert.Equal("event EventHandler? Changed;", members[2].Signature);

        var ctor = members[3];
        Assert.Equal("Box(int size, string? label = null)", ctor.Signature);
        Assert.Equal(2, ctor.Parameters.Count);
        Assert.Equal("null", ctor.Parameters[1].DefaultValue);
        Assert.Equal((14, 14, 454, 513), (ctor.LineStart, ctor.LineEnd, ctor.OffsetStart, ctor.OffsetEnd));
        Assert.Equal("        ", ctor.Indent);

        Assert.Equal("string Label { get; }", members[4].Signature); // private set is not part of the public shape
        Assert.Equal("int Size { get; init; }", members[5].Signature);
        Assert.Equal("bool Empty { get; }", members[6].Signature);

        // TS parity quirk: a method with a `= default` parameter AND a where clause fails the method pattern
        // (beforeArrow contains '=') and is reported as a block property named after the last token.
        Assert.Equal("Task<TOut> MapAsync<TX>(TX input, CancellationToken ct = default) where TX : notnull { get; }", members[7].Signature);
        Assert.False(members[7].IsAsync);
    }

    [Fact]
    public void Parse_GenericMethodAndAsyncFlags()
    {
        var m = Assert.Single(CSharpAstLite.ParseCSharpDocument("class C\n{\n    internal static async Task<T> Get<T, U>(in T a, ref int b) where T : notnull { return a; }\n}\n").Types[0].Members);
        Assert.Equal("method", m.Kind);
        Assert.Equal("Task<T>", m.Type);
        Assert.Equal(["T", "U"], m.TypeParameters);
        Assert.True(m.IsAsync);
        Assert.True(m.IsStatic);
        Assert.False(m.IsPublic);
        Assert.Equal("Task<T> Get<T, U>(in T a, ref int b);", m.Signature);
        Assert.Equal(["in"], m.Parameters[0].Modifiers);
    }

    [Fact]
    public void Parse_MemberHeadersMentioningTypeKeywordsAreSkipped()
    {
        // TS parity: any header containing class/struct/interface/enum/record/union/delegate is treated as a nested type.
        Assert.Empty(CSharpAstLite.ParseCSharpDocument("class C\n{\n    public void M<T>() where T : struct { }\n}\n").Types[0].Members);
    }

    [Fact]
    public void Parse_CodeIdentifiers_ExcludeUsingsCommentsAndStrings()
    {
        var ids = CSharpAstLite.ParseCSharpDocument(DocSource).CodeIdentifiers;
        Assert.Contains("Box", ids);
        Assert.Contains("CancellationToken", ids);
        Assert.Contains("using", ids); // `using var scope` inside a method body
        Assert.DoesNotContain("Acme", ids);
        Assert.DoesNotContain("Map", ids);
        Assert.DoesNotContain("Fake", ids);
        Assert.DoesNotContain("Comment", ids);
        Assert.DoesNotContain("String", ids);
        Assert.Equal(62, ids.Count);
    }

    [Fact]
    public void Parse_DetectsCrLf()
    {
        Assert.Equal("\r\n", CSharpAstLite.ParseCSharpDocument("class A\r\n{\r\n}\r\n").Eol);
        Assert.Equal("\n", CSharpAstLite.DetectEol("a\rb\n"));
    }

    [Fact]
    public void ParseParameters_HandlesAttributesModifiersDefaultsAndGenerics()
    {
        var ps = CSharpAstLite.ParseParameters("[NotNull] this string s, ref readonly Span<int> span, params int[] xs, Func<int, int> f = x => x, Dictionary<string, int>? d = null, scoped ref int r");
        Assert.Equal(6, ps.Count);
        Assert.Equal(new CSharpParameterInfo { Raw = "[NotNull] this string s", Modifiers = ps[0].Modifiers, Type = "string", Name = "s", DefaultValue = null }, ps[0]);
        Assert.Equal(["this"], ps[0].Modifiers);
        Assert.Equal(["ref readonly"], ps[1].Modifiers);
        Assert.Equal("Span<int>", ps[1].Type);
        Assert.Equal("int[]", ps[2].Type);
        Assert.Equal("x => x", ps[3].DefaultValue);
        Assert.Equal("Func<int, int>", ps[3].Type);
        Assert.Equal("Dictionary<string, int>?", ps[4].Type);
        Assert.Equal(["scoped", "ref"], ps[5].Modifiers);
        Assert.Empty(CSharpAstLite.ParseParameters("   "));
    }

    [Fact]
    public void LineHelpers()
    {
        var starts = CSharpAstLite.BuildLineStarts("ab\ncd\n\nx");
        Assert.Equal([0, 3, 6, 7], starts);
        Assert.Equal(0, CSharpAstLite.OffsetToLine(starts, 2));
        Assert.Equal(1, CSharpAstLite.OffsetToLine(starts, 3));
        Assert.Equal(3, CSharpAstLite.OffsetToLine(starts, 100));
        Assert.Equal(0, CSharpAstLite.OffsetToLine(starts, -5));
        Assert.Equal(" \t", CSharpAstLite.LineIndentAt("x\n \tfoo", CSharpAstLite.BuildLineStarts("x\n \tfoo"), 1));
        Assert.Equal(5, CSharpAstLite.FindMatchingBrace("{ {} }", 0));
        Assert.Equal(-1, CSharpAstLite.FindMatchingBrace("{ {", 0));
    }

    [Theory]
    [InlineData("var total = count + 1;", 0, 6, "total")]
    [InlineData("var total = count + 1;", 0, 9, "total")] // end of word
    [InlineData("var total = count + 1;", 0, 10, null)] // '=' preceded by a space
    [InlineData("var total = count + 1;", 0, 21, null)] // snaps back onto "1", which is not an identifier
    [InlineData("x = 9abc;", 0, 5, null)] // identifiers cannot start with a digit
    [InlineData("a\r\n  _field2;", 1, 4, "_field2")]
    [InlineData("a\r\nb", 5, 0, null)]
    [InlineData("abc", 0, -3, "abc")]
    [InlineData("abc", 0, 99, "abc")]
    public void ExtractIdentifierAtPosition(string source, int line, int character, string? expected)
    {
        Assert.Equal(expected, CSharpAstLite.ExtractIdentifierAtPosition(source, line, character));
    }

    [Fact]
    public void FindEnclosingType_PrefersInnermost_AndFallsBackToFirst()
    {
        var doc = CSharpAstLite.ParseCSharpDocument("class Outer\n{\n    class Inner\n    {\n    }\n}\nclass Other { }\n");
        Assert.Equal("Inner", CSharpAstLite.FindEnclosingType(doc, 3)?.Name);
        Assert.Equal("Outer", CSharpAstLite.FindEnclosingType(doc, 1)?.Name);
        Assert.Equal("Other", CSharpAstLite.FindEnclosingType(doc, 6)?.Name);
        Assert.Equal("Outer", CSharpAstLite.FindEnclosingType(doc, 99)?.Name);
        Assert.Null(CSharpAstLite.FindEnclosingType(CSharpAstLite.ParseCSharpDocument("// nothing"), 0));
    }
}
