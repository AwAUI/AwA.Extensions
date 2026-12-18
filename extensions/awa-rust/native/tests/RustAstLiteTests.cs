using AwaRust;

namespace AwaRust.Tests;

// Port of test 3 of test/awa-rust.test.mjs (Rust AST-lite) plus lexer / refactoring edge cases.
public sealed class RustAstLiteTests
{
    private static string Lines(params string[] lines) => string.Join('\n', lines);

    [Fact]
    public void InsertsDeriveAboveStructWithDocComment()
    {
        string bareStruct = Lines(
            "/// User profile record.",
            "pub struct UserProfile<'a> {",
            "    pub name: &'a str,",
            "}",
            "");
        var inserted = RustAstLite.InsertOrMergeDeriveTraits(bareStruct, 2);
        Assert.True(inserted.Changed);
        Assert.False(inserted.Merged);
        Assert.Equal("UserProfile", inserted.TargetName);
        Assert.Equal("struct", inserted.TargetKind);
        Assert.Equal(1, inserted.Line);
        Assert.Equal(["Debug", "Clone", "PartialEq", "Eq"], inserted.AddedTraits);
        Assert.Equal(Lines(
            "/// User profile record.",
            "#[derive(Debug, Clone, PartialEq, Eq)]",
            "pub struct UserProfile<'a> {",
            "    pub name: &'a str,",
            "}",
            ""), inserted.Text);
    }

    [Fact]
    public void MergesIntoExistingDeriveWithoutDuplicatesAndIsIdempotent()
    {
        string partialDerive = Lines(
            "#[derive(Debug, serde::Serialize)]",
            "pub enum Status {",
            "    Active,",
            "    Inactive,",
            "}",
            "");
        var merged = RustAstLite.InsertOrMergeDeriveTraits(partialDerive, 2);
        Assert.True(merged.Changed);
        Assert.True(merged.Merged);
        Assert.Equal("Status", merged.TargetName);
        Assert.Equal("enum", merged.TargetKind);
        Assert.Equal(["Clone", "PartialEq", "Eq"], merged.AddedTraits);
        Assert.StartsWith("#[derive(Debug, serde::Serialize, Clone, PartialEq, Eq)]\n", merged.Text);

        var idempotent = RustAstLite.InsertOrMergeDeriveTraits(merged.Text, 2);
        Assert.False(idempotent.Changed);
        Assert.True(idempotent.Merged);
        Assert.Equal(merged.Text, idempotent.Text);

        // Path-qualified traits match their short name (std::fmt::Debug == Debug).
        var qualified = RustAstLite.InsertOrMergeDeriveTraits("#[derive(std::fmt::Debug)]\nstruct A;", 1, ["Debug", "Hash"]);
        Assert.Equal(["Hash"], qualified.AddedTraits);
        Assert.Equal("#[derive(std::fmt::Debug, Hash)]\nstruct A;", qualified.Text);
    }

    [Fact]
    public void DeriveHandlesCrlfIndentMultiLineAttributesAndMisses()
    {
        string crlf = "mod m {\r\n    #[allow(dead_code)]\r\n    struct Tuple(u8, u16);\r\n}\r\n";
        var r = RustAstLite.InsertOrMergeDeriveTraits(crlf, 2, ["Copy"]);
        Assert.True(r.Changed);
        Assert.Equal(1, r.Line);
        Assert.Equal("mod m {\r\n    #[derive(Copy)]\r\n    #[allow(dead_code)]\r\n    struct Tuple(u8, u16);\r\n}\r\n", r.Text);

        string multiLine = Lines(
            "#[derive(",
            "    Debug,",
            "    Clone,",
            ")]",
            "struct Wide {",
            "    a: u8,",
            "}");
        var decl = RustAstLite.FindRustTypeDeclAtLine(multiLine, 5);
        Assert.NotNull(decl);
        Assert.Equal(0, decl!.StartLine);
        Assert.Equal(6, decl.EndLine);
        Assert.Equal(["Debug", "Clone"], decl.DeriveAttr!.Traits);
        var mergedWide = RustAstLite.InsertOrMergeDeriveTraits(multiLine, 5);
        Assert.Equal(Lines("#[derive(Debug, Clone, PartialEq, Eq)]", "struct Wide {", "    a: u8,", "}"), mergedWide.Text);

        var miss = RustAstLite.InsertOrMergeDeriveTraits("fn main() {}\n", 0);
        Assert.False(miss.Changed);
        Assert.Null(miss.TargetName);
        Assert.Null(miss.Line);
        Assert.Equal("fn main() {}\n", miss.Text);

        var empty = RustAstLite.InsertOrMergeDeriveTraits("struct S;", 0, ["  "]);
        Assert.False(empty.Changed);
        Assert.Equal("S", empty.TargetName);
        Assert.Equal(0, empty.Line);
    }

    [Fact]
    public void DiscoversTestsInNestedModulesWithRawStringsAndLifetimes()
    {
        string src = Lines(
            "pub fn parse<'a>(input: &'a str) -> &'a str {",
            "    let _raw = r#\"{\"brace\": \"}\"}\"#;",
            "    input",
            "}",
            "",
            "#[cfg(test)]",
            "mod tests {",
            "    use super::*;",
            "",
            "    #[test]",
            "    fn parses_valid_slice() {",
            "        assert_eq!(parse(\"ok\"), \"ok\");",
            "    }",
            "",
            "    #[tokio::test(flavor = \"multi_thread\")]",
            "    #[ignore]",
            "    async fn fetches_async_payload() {",
            "        assert_eq!(1 + 1, 2);",
            "    }",
            "}",
            "");
        var discovered = RustAstLite.DiscoverRustTests(src);
        Assert.Equal(2, discovered.Count);
        Assert.Equal("parses_valid_slice", discovered[0].Name);
        Assert.Equal("tests::parses_valid_slice", discovered[0].FullPath);
        Assert.False(discovered[0].IsAsync);
        Assert.Equal(["tests"], discovered[0].ModulePath);
        Assert.Equal((9, 10, 12), (discovered[0].AttrStartLine, discovered[0].FnLine, discovered[0].EndLine));
        Assert.Equal("fetches_async_payload", discovered[1].Name);
        Assert.Equal("tests::fetches_async_payload", discovered[1].FullPath);
        Assert.True(discovered[1].IsAsync);
        Assert.True(discovered[1].Ignored);
        Assert.Equal("#[tokio::test(flavor = \"multi_thread\")]", discovered[1].Attribute);

        Assert.Equal("tests::parses_valid_slice", RustAstLite.FindRustTestAtLine(src, 11)?.FullPath);
        Assert.Equal("tests::fetches_async_payload", RustAstLite.FindRustTestAtLine(src, 17)?.FullPath);
        Assert.Null(RustAstLite.FindRustTestAtLine(src, 2));
    }

    [Fact]
    public void DiscoversNestedModulesCharLiteralsCommentsAndAttributeVariants()
    {
        string src = Lines(
            "mod outer {",
            "    pub(crate) mod inner {",
            "        /* { unbalanced in comment */",
            "        #[ignore]",
            "        #[test]",
            "        // comment between",
            "        fn braces_in_chars() {",
            "            let _a = '{';",
            "            let _b = '\\u{7b}';",
            "            let _s = \"}\";",
            "        }",
            "    }",
            "    #[rstest]",
            "    fn rs_case() {}",
            "    #[test_case(1)]",
            "    unsafe fn tc(_x: u8) {}",
            "}",
            "#[async_std::test]",
            "async fn top_level() {}");
        var tests = RustAstLite.DiscoverRustTests(src);
        Assert.Equal(["outer::inner::braces_in_chars", "outer::rs_case", "outer::tc", "top_level"], tests.Select(t => t.FullPath));
        Assert.True(tests[0].Ignored);
        Assert.Equal(3, tests[0].AttrStartLine);
        Assert.Equal(10, tests[0].EndLine);
        Assert.True(tests[3].IsAsync);
        Assert.Empty(tests[3].ModulePath);
    }

    [Fact]
    public void MacroHintsCoverDeriveFunctionLikeAttributeMacroRulesAndNone()
    {
        string macroSrc = Lines(
            "#[derive(Debug, Clone)]",
            "struct Point { x: i32 }",
            "fn demo() {",
            "    println!(\"point: {:?}\", Point { x: 1 });",
            "}");
        var deriveHint = RustAstLite.FindMacroInvocationAtLine(macroSrc, 0);
        Assert.True(deriveHint.Found);
        Assert.Equal("derive", deriveHint.Kind);
        Assert.Equal("Debug, Clone", deriveHint.Name);
        Assert.Equal("cargo expand Point", deriveHint.CargoExpandCommand);
        Assert.Equal("Derive macro #[derive(Debug, Clone)] on struct Point", deriveHint.Summary);
        Assert.Equal(["Traits: Debug, Clone", "Target: Point", "CLI expansion: cargo expand Point", "LSP action: rust-analyzer `rust-analyzer/expandMacro`"], deriveHint.Details);

        var fnMacroHint = RustAstLite.FindMacroInvocationAtLine(macroSrc, 3);
        Assert.True(fnMacroHint.Found);
        Assert.Equal("function-like", fnMacroHint.Kind);
        Assert.Equal("println!", fnMacroHint.Name);
        Assert.Equal("cargo expand", fnMacroHint.CargoExpandCommand);
        Assert.Equal("Macro invocation `println!` at line 4", fnMacroHint.Summary);

        var rules = RustAstLite.FindMacroInvocationAtLine("macro_rules! square {\n    ($x:expr) => { $x * $x };\n}", 0);
        Assert.Equal(("macro_rules", "square", "cargo expand"), (rules.Kind, rules.Name, rules.CargoExpandCommand));
        Assert.Equal("Declarative macro definition `macro_rules! square`", rules.Summary);

        var attr = RustAstLite.FindMacroInvocationAtLine("#[tokio::main(flavor = \"current_thread\")]\nasync fn main() {}", 0);
        Assert.Equal(("attribute", "tokio::main"), (attr.Kind, attr.Name));
        Assert.Equal("Attribute: #[tokio::main(flavor = \"current_thread\")]", attr.Details[0]);

        var inTest = RustAstLite.FindMacroInvocationAtLine(Lines("mod tests {", "    #[test]", "    fn t() {", "        assert!(true);", "    }", "}"), 3);
        Assert.Equal("cargo expand tests::t", inTest.CargoExpandCommand);
        Assert.Equal("tests::t", inTest.EnclosingItem);

        var none = RustAstLite.FindMacroInvocationAtLine("struct S {\n    a: u8,\n}", 1);
        Assert.False(none.Found);
        Assert.Equal("none", none.Kind);
        Assert.Equal("cargo expand S", none.CargoExpandCommand);
        Assert.Equal("No macro invocation detected on line 2.", none.Summary);

        var outOfRange = RustAstLite.FindMacroInvocationAtLine("fn a() {}", 99);
        Assert.False(outOfRange.Found);
        Assert.Equal("cargo expand", outOfRange.CargoExpandCommand);
    }

    [Fact]
    public void JsonShapesMatchTheTsObjects()
    {
        var hint = RustAstLite.FindMacroInvocationAtLine("vec![1];", 0).ToJson();
        Assert.Equal(["found", "kind", "name", "line", "enclosingItem", "cargoExpandCommand", "summary", "details"], hint.Select(p => p.Key));
        var derive = RustAstLite.InsertOrMergeDeriveTraits("struct S;", 0).ToJson();
        Assert.Equal(["changed", "text", "targetName", "targetKind", "line", "merged", "addedTraits", "finalTraits"], derive.Select(p => p.Key));
        var test = RustAstLite.DiscoverRustTests("#[test]\nfn t() {}")[0].ToJson();
        Assert.Equal(["name", "fullPath", "modulePath", "attribute", "isAsync", "ignored", "attrStartLine", "fnLine", "endLine"], test.Select(p => p.Key));
    }
}
