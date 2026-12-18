namespace AwaGo.Tests;

// Port of awa-go.test.mjs test 3 ("Go AST-lite: Add Struct Tags & testAtCursor detection") plus option coverage.
public sealed class GoAstLiteTests
{
    private static readonly string StructSource = string.Join('\n',
        "package models",
        "",
        "import \"sync\"",
        "",
        "type Account struct {",
        "\tsync.Mutex",
        "\tUserID        int64",
        "\tHTTPServerURL string // primary endpoint",
        "\tEmail         string `db:\"email\"`",
        "\tCustomName    string `json:\"custom_name\"`",
        "\tsecretToken   string",
        "}",
        "",
        "type Other struct {",
        "\tItemCount int",
        "}",
        "");

    private static readonly string TestSource = string.Join('\n',
        "package calc",
        "",
        "import \"testing\"",
        "",
        "func TestCalculator(t *testing.T) {",
        "\tt.Run(\"add numbers\", func(t *testing.T) {",
        "\t\tif 1+2 != 3 {",
        "\t\t\tt.Fatal(\"bad math\")",
        "\t\t}",
        "\t})",
        "}",
        "",
        "func BenchmarkHash(b *testing.B) {",
        "\tfor i := 0; i < b.N; i++ {",
        "\t\t_ = i * 2",
        "\t}",
        "}",
        "");

    [Fact]
    public void AcronymAwareCaseConversion()
    {
        Assert.Equal("user_id", GoAstLite.ToSnakeCase("UserID"));
        Assert.Equal("http_server_url", GoAstLite.ToSnakeCase("HTTPServerURL"));
        Assert.Equal("first_name", GoAstLite.ToSnakeCase("FirstName"));
        Assert.Equal("userId", GoAstLite.ConvertFieldName("UserID", "camelCase"));
        Assert.Equal("user-id", GoAstLite.ConvertFieldName("UserID", "kebab-case"));
        Assert.Equal("UserId", GoAstLite.ConvertFieldName("UserID", "pascalCase"));
        Assert.Equal("UserId", GoAstLite.ConvertFieldName("UserID", "unknown-style"));
        Assert.Equal("id2_value", GoAstLite.ToSnakeCase("__ID2Value__"));
        Assert.Equal("___", GoAstLite.ConvertFieldName("___"));
        Assert.Equal(["a", "b", "c"], GoAstLite.SplitGoIdentifierWords("a-b c"));
    }

    [Fact]
    public void AddStructTagsAtCursorTagsOnlyEnclosingStruct()
    {
        var tagged = GoAstLite.AddStructTagsToText(StructSource, new AddStructTagsOptions { CursorLine = 6 });
        Assert.True(tagged.Changed);
        Assert.Equal(3, tagged.UpdatedFields);
        Assert.Equal(["Account"], tagged.StructsUpdated);
        Assert.Contains("\tUserID        int64 `json:\"user_id\"`", tagged.Text);
        Assert.Contains("\tHTTPServerURL string `json:\"http_server_url\"` // primary endpoint", tagged.Text);
        Assert.Contains("\tEmail         string `db:\"email\" json:\"email\"`", tagged.Text);
        Assert.Contains("\tCustomName    string `json:\"custom_name\"`", tagged.Text);
        Assert.DoesNotContain("secret_token", tagged.Text);
        Assert.DoesNotContain("item_count", tagged.Text);
        Assert.Equal(
            [
                new AddedStructTagEntry("Account", "UserID", "json", "user_id", 6),
                new AddedStructTagEntry("Account", "HTTPServerURL", "json", "http_server_url", 7),
                new AddedStructTagEntry("Account", "Email", "json", "email", 8),
            ],
            tagged.Fields);

        // Re-running on Account is idempotent
        var secondPass = GoAstLite.AddStructTagsToText(tagged.Text, new AddStructTagsOptions { CursorLine = 6 });
        Assert.False(secondPass.Changed);
        Assert.Equal(0, secondPass.UpdatedFields);
        Assert.Same(tagged.Text, secondPass.Text);
    }

    [Fact]
    public void AddStructTagsOptions()
    {
        // No cursor: every struct; omitempty + camelCase + unexported + custom key
        var all = GoAstLite.AddStructTagsToText(StructSource, new AddStructTagsOptions
        {
            TagKey = " yaml ",
            Style = "camelCase",
            Omitempty = true,
            IncludeUnexported = true,
        });
        Assert.Equal(["Account", "Other"], all.StructsUpdated);
        Assert.Contains("\tEmail         string `db:\"email\" yaml:\"email,omitempty\"`", all.Text);
        Assert.Contains("\tsecretToken   string `yaml:\"secretToken,omitempty\"`", all.Text);
        Assert.Contains("\tItemCount int `yaml:\"itemCount,omitempty\"`", all.Text);
        Assert.Contains("\tCustomName    string `json:\"custom_name\" yaml:\"customName,omitempty\"`", all.Text);
        Assert.Equal(6, all.UpdatedFields);

        // Overwrite existing json key in place
        var overwritten = GoAstLite.AddStructTagsToText(StructSource, new AddStructTagsOptions { CursorLine = 9, OverwriteExisting = true, Style = "kebab-case" });
        Assert.Contains("\tCustomName    string `json:\"custom-name\"`", overwritten.Text);
        Assert.Equal(4, overwritten.UpdatedFields);

        // allStructs ignores the cursor
        var both = GoAstLite.AddStructTagsToText(StructSource, new AddStructTagsOptions { CursorLine = 6, AllStructs = true });
        Assert.Equal(["Account", "Other"], both.StructsUpdated);

        // Cursor outside every struct falls back to all structs
        var outside = GoAstLite.AddStructTagsToText(StructSource, new AddStructTagsOptions { CursorLine = 0 });
        Assert.Equal(4, outside.UpdatedFields);

        // No structs: unchanged source
        var none = GoAstLite.AddStructTagsToText("package x\n");
        Assert.False(none.Changed);
        Assert.Empty(none.StructsUpdated);
    }

    [Fact]
    public void AddStructTagsPreservesCrlfAndHandlesTypeGroupsAndGenerics()
    {
        string src = string.Join("\r\n",
            "package p",
            "type (",
            "\tPair[K comparable, V any] struct {",
            "\t\tKey K",
            "\t\tValue V",
            "\t\tNested struct {",
            "\t\t\tInner int",
            "\t\t}",
            "\t\tFirst, Last string",
            "\t\t/* block",
            "\t\tHidden int */",
            "\t\tRaw string `json:\"raw\" xml:\"raw\"`",
            "\t}",
            ")",
            "");
        var structs = GoAstLite.ParseGoStructs(src);
        var pair = Assert.Single(structs, s => s.Name == "Pair");
        Assert.Equal(2, pair.StartLine);
        Assert.Equal(12, pair.EndLine);
        // Same quirks as the TS line scanner: the closing line of a block comment is parsed as a field, and a nested
        // struct is reported as its own struct (it is within 15 lines of `type (`).
        Assert.Equal(["Key", "Value", "Nested", "First, Last string", "Hidden", "Raw"], pair.Fields.Select(f => f.Name));
        Assert.Equal(["Pair", "Nested"], structs.Select(s => s.Name));
        var multi = Assert.Single(pair.Fields, f => f.TypeExpr == "First, Last string");
        Assert.True(multi.IsEmbedded);

        var result = GoAstLite.AddStructTagsToText(src, new AddStructTagsOptions { CursorLine = 3 });
        Assert.Contains("\r\n", result.Text);
        Assert.DoesNotContain("\n\t\tKey K `json:\"key\"`\n", result.Text);
        Assert.Contains("\t\tKey K `json:\"key\"`\r\n", result.Text);
        Assert.Contains("\t\tValue V `json:\"value\"`", result.Text);
        Assert.Contains("\t\tRaw string `json:\"raw\" xml:\"raw\"`", result.Text);
        Assert.Contains("\t\tNested struct { `json:\"nested\"`\r\n", result.Text);
        Assert.Equal(["Key", "Value", "Nested", "Hidden"], result.Fields.Select(f => f.FieldName));
    }

    [Fact]
    public void DiscoversTestsSubtestsAndBenchmarks()
    {
        var discovered = GoAstLite.DiscoverGoTests(TestSource);
        Assert.Equal(2, discovered.Count);
        Assert.Equal("TestCalculator", discovered[0].Name);
        Assert.Single(discovered[0].Subtests);
        Assert.Equal("add numbers", discovered[0].Subtests[0].Name);
        Assert.Equal(new GoSubtestInfo("add numbers", 5, 9), discovered[0].Subtests[0]);
        Assert.Equal("BenchmarkHash", discovered[1].Name);
        Assert.Equal("benchmark", discovered[1].Kind);

        var atSubtest = GoAstLite.FindGoTestAtLine(TestSource, 7);
        Assert.NotNull(atSubtest);
        Assert.Equal("TestCalculator", atSubtest.Test.Name);
        Assert.Equal("add numbers", atSubtest.Subtest?.Name);
        Assert.Equal("^TestCalculator$/^add_numbers$", atSubtest.RunPattern);

        var atBench = GoAstLite.FindGoTestAtLine(TestSource, 14);
        Assert.NotNull(atBench);
        Assert.Equal("BenchmarkHash", atBench.Test.Name);
        Assert.Equal("benchmark", atBench.Test.Kind);
        Assert.Equal("^BenchmarkHash$", atBench.RunPattern);

        Assert.Null(GoAstLite.FindGoTestAtLine(TestSource, 2));
        Assert.Null(GoAstLite.FindGoTestAtLine("package x", 0));
    }

    [Fact]
    public void TestKindsRequireMatchingTestingParameter()
    {
        string src = string.Join('\n',
            "func TestWrong(b *testing.B) {}",
            "func Testlower(t *testing.T) {}",
            "func FuzzParse(f *testing.F) {",
            "}",
            "func ExampleHello() {",
            "}",
            "// func TestCommented(t *testing.T) {}",
            "func Test_Under(t *testing.T) { t.Run(\"same line\", nil) }",
            "func TestEscape(t *testing.T) {",
            "\tt.Run(\"a.b (c)\", func(t *testing.T) {",
            "\t})",
            "}");
        var tests = GoAstLite.DiscoverGoTests(src);
        Assert.Equal(["FuzzParse", "ExampleHello", "Test_Under", "TestEscape"], tests.Select(t => t.Name));
        Assert.Equal(["fuzz", "example", "test", "test"], tests.Select(t => t.Kind));
        Assert.Empty(tests[2].Subtests); // t.Run on the declaration line is not a subtest
        Assert.Equal("^Test_Under$", GoAstLite.FindGoTestAtLine(src, 7)?.RunPattern);
        Assert.Equal(@"^TestEscape$/^a\.b_\(c\)$", GoAstLite.FindGoTestAtLine(src, 10)?.RunPattern);
        Assert.Equal(@"\.\*\+\?\^\$\{\}\(\)\|\[\]\\", GoAstLite.EscapeRegExp(@".*+?^${}()|[]\"));
    }
}
