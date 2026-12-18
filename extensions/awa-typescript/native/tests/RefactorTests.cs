using System.Text.Json.Nodes;

namespace AwaTypeScript.Tests;

/// <summary>Pure TS/JS AST-lite refactorings (former Node test 3 plus Node-generated parity cases).</summary>
public sealed class RefactorTests
{
    [Fact]
    public void OrganizeImportsDedupMergesAndGroupsLikeNode()
    {
        string messyTs = string.Join('\n',
            "'use strict';",
            "import { z, a } from './local';",
            "import { b } from './local';",
            "import React from 'react';",
            "import { useState } from 'react';",
            "import { readFileSync } from 'node:fs';",
            "import type { Config } from '@/types';",
            "import 'reflect-metadata';",
            "import 'reflect-metadata';",
            "",
            "export const x = readFileSync;",
            "");

        string expected = string.Join('\n',
            "'use strict';",
            "",
            "import 'reflect-metadata';",
            "",
            "import { readFileSync } from 'node:fs';",
            "",
            "import React, { useState } from 'react';",
            "",
            "import type { Config } from '@/types';",
            "",
            "import { a, b, z } from './local';",
            "",
            "export const x = readFileSync;",
            "");

        Assert.Equal(expected, TsRefactorEngine.OrganizeImportsText(messyTs));
    }

    [Fact]
    public void ConvertToArrowFunctionKeepsGenericsAsyncAndReturnType()
    {
        string fnCode = string.Join('\n',
            "export async function computeTotal<T>(items: T[], tax: number): Promise<number> {",
            "  return items.length * tax;",
            "}");
        var res = TsRefactorEngine.ConvertToArrowFunctionText(fnCode, 0);
        Assert.True(res.Changed);
        Assert.Equal("computeTotal", res.FunctionName);
        Assert.StartsWith("export const computeTotal = async <T>(items: T[], tax: number): Promise<number> => {", res.Text, StringComparison.Ordinal);
        Assert.EndsWith("};", res.Text.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void ToggleAsyncAwaitWrapsAndUnwrapsPromise()
    {
        string syncCode = "export function loadUser(id: string): User {\n  return { id };\n}";
        var toAsync = TsRefactorEngine.ToggleAsyncAwaitText(syncCode, 0);
        Assert.True(toAsync.Changed);
        Assert.True(toAsync.IsAsync);
        Assert.StartsWith("export async function loadUser(id: string): Promise<User> {", toAsync.Text, StringComparison.Ordinal);

        var backSync = TsRefactorEngine.ToggleAsyncAwaitText(toAsync.Text, 0);
        Assert.True(backSync.Changed);
        Assert.False(backSync.IsAsync);
        Assert.StartsWith("export function loadUser(id: string): User {", backSync.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void OrganizeImportsMatchesNodeForEveryFixture()
    {
        foreach (var c in Parity.Array("organize"))
        {
            var opts = c!["options"] as JsonObject;
            var options = opts is null ? null : new OrganizeImportsOptions
            {
                SingleQuote = opts["singleQuote"]?.GetValue<bool>(),
                Semicolons = opts["semicolons"]?.GetValue<string>(),
            };
            string input = Parity.Str(c["input"]);
            Assert.True(Parity.Str(c["output"]) == TsRefactorEngine.OrganizeImportsText(input, options),
                $"organizeImports({opts?.ToJsonString() ?? "undefined"}) differs for:\n{input}\nExpected:\n{Parity.Str(c["output"])}\nActual:\n{TsRefactorEngine.OrganizeImportsText(input, options)}");
        }
    }

    [Fact]
    public void ConvertToArrowFunctionMatchesNodeForEveryFixture()
    {
        foreach (var c in Parity.Array("arrow"))
        {
            string input = Parity.Str(c!["input"]);
            int line = c["line"]!.GetValue<int>();
            var expected = c["result"]!;
            var actual = TsRefactorEngine.ConvertToArrowFunctionText(input, line);
            string ctx = $"convertToArrowFunctionText(line {line}):\n{input}";
            Assert.True(expected["changed"]!.GetValue<bool>() == actual.Changed, ctx);
            Assert.True(Parity.Str(expected["text"]) == actual.Text, $"{ctx}\nExpected:\n{Parity.Str(expected["text"])}\nActual:\n{actual.Text}");
            Assert.Equal(expected["functionName"]?.GetValue<string>(), actual.FunctionName);
        }
    }

    [Fact]
    public void ToggleAsyncAwaitMatchesNodeForEveryFixture()
    {
        foreach (var c in Parity.Array("toggle"))
        {
            string input = Parity.Str(c!["input"]);
            int line = c["line"]!.GetValue<int>();
            var expected = c["result"]!;
            var actual = TsRefactorEngine.ToggleAsyncAwaitText(input, line);
            string ctx = $"toggleAsyncAwaitText(line {line}):\n{input}";
            Assert.True(expected["changed"]!.GetValue<bool>() == actual.Changed, ctx);
            Assert.True(Parity.Str(expected["text"]) == actual.Text, $"{ctx}\nExpected:\n{Parity.Str(expected["text"])}\nActual:\n{actual.Text}");
            Assert.Equal(expected["isAsync"]?.GetValue<bool>(), actual.IsAsync);
        }
    }

    [Fact]
    public void TsConfigTemplatesAreByteIdenticalToJsonStringify()
    {
        foreach (string preset in TsRefactorEngine.TsConfigPresets)
        {
            string raw = TsRefactorEngine.BuildTsConfigTemplate(preset);
            Assert.Equal(Parity.Str(Parity.Fixture["templates"]![preset]), raw);
            var parsed = JsonNode.Parse(raw)!;
            Assert.True(parsed["compilerOptions"]!["strict"]!.GetValue<bool>());
        }
        Assert.Equal(Parity.Str(Parity.Fixture["templateDefault"]), TsRefactorEngine.BuildTsConfigTemplate());
        Assert.False(TsRefactorEngine.IsTsConfigPreset("vite"));
        Assert.True(TsRefactorEngine.IsTsConfigPreset("strict-ts5"));
    }

    [Fact]
    public void CollatorMatchesJavaScriptLocaleCompare()
    {
        var fixture = Parity.Fixture["collation"]!;
        var input = fixture["input"]!.AsArray().Select(static n => n!.GetValue<string>()).ToList();
        var expected = fixture["sorted"]!.AsArray().Select(static n => n!.GetValue<string>()).ToList();
        Assert.Equal(expected, JsCollator.StableSorted(input, JsCollator.Compare));
        Assert.True(JsCollator.Compare("e", "é") < 0);
        Assert.True(JsCollator.Compare("é", "f") < 0);
        Assert.Equal(0, JsCollator.Compare("same", "same"));
    }
}
