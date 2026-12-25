# AwA.Extensions

Official extensions monorepo for **AwA.Code**. Every official extension is a **NativeAOT C# extension host** built on the `AwA.Code.Extensibility` SDK (AwA.Code extension protocol v2) — there is no TypeScript/Node implementation.

**AwA.Extensions** 是 **AwA.Code** 的官方扩展集合仓库。所有官方扩展都是基于 `AwA.Code.Extensibility` SDK 的 **NativeAOT C# 原生插件**（不再提供 TypeScript/Node 实现），采用 100% 开源 MIT 协议、标准 OPC `.vsix` 封装、确定性 SHA-256 构建，只通过 GitHub Releases 分发（不发布到 Open VSX），AwA.Code 默认从最新 Release 加载官方扩展目录。

---

## Repository Layout / 仓库结构

```text
AwA.Extensions/
├── .github/workflows/
│   ├── ci.yml                    # Pack/verify + build & test every native host on push/PR
│   └── release.yml               # Tag/dispatch workflow publishing VSIX + catalog.json + SHA256SUMS.txt to GitHub Releases
├── package.json                  # Monorepo scripts (pack / verify:vsix / test / pack:native / test:native)
├── LICENSE                       # MIT License
├── README.md                     # Bilingual documentation
├── tools/                        # Zero-dependency Node build scripts (packaging only — no extension code)
│   ├── pack-vsix.mjs             # Deterministic OPC .vsix packager & release catalog generator
│   ├── build-native.mjs          # NativeAOT publish + platform .vsix packaging (npm run pack:native)
│   ├── test-native.mjs           # Builds every native host (warnings as errors, AOT analyzers) + runs its xUnit tests
│   └── stage-awaui-lsp.mjs       # Publishes awaui-lsp into extensions/awa-awaui/server/ for platform packages
└── extensions/                   # Each: package.json (contributes) + native/*.csproj (C# host) + native/tests (xUnit)
    ├── awa-awaui/                         # AwAUI Studio (awacode.awaui v0.1.1)
    ├── awa-csharp/                        # Flagship C# & .NET extension (awacode.csharp v0.6.0)
    ├── awa-go/                            # Go, gopls, Delve & Go Modules (awacode.go v0.2.0)
    ├── awa-python/                        # Python 3.12+, Pyright, Pytest & debugpy (awacode.python v0.2.0)
    ├── awa-rust/                          # Rust 2021/2024, rust-analyzer, Cargo & LLDB (awacode.rust v0.2.0)
    └── awa-typescript/                    # TypeScript 5.x, JS, TSX/JSX & Node (awacode.typescript v0.2.0)
```

> Packaged `.vsix` archives, `.sha256` checksums, `SHA256SUMS.txt`, and `catalog.json` are generated into the git-ignored `artifacts/` directory and published via **GitHub Releases** instead of being committed to git.

---

## Companion Extensions / 伴生语言扩展

### `awacode.go` v0.2.0 — AwA Go (`gopls` & Delve)

| Capability / 能力模块 | Details / 说明 |
| --- | --- |
| **LSP, Grammars & Snippets** | `gopls serve` LSP preset (`go`, `gomod`), Go (`source.go`), `go.mod`/`go.work` (`go.mod`) & `go.sum` language definitions, TextMate grammars with compiler directives & struct-tag highlighting, plus 30 idiomatic Go snippets (`func`, `meth`, `iferr`, `errw`, `struct`, `iface`, `test`, `tbench`, `ttable`, `goroutine`, `select`, `defer`, `http`, `main`, `ctx`, etc.) |
| **`go.mod` / `go.work` & AST-Lite** | Native C# `go.mod`/`go.work` parser (`module`, `go`, `toolchain`, direct/indirect `require`, `replace`, `exclude`, `retract`), `Add Struct Tags` (`json:"snake_case"` with comment & existing-tag preservation), and enclosing `TestXxx`/`t.Run`/`BenchmarkXxx`/`FuzzXxx` lookup for `testAtCursor` |
| **12 Toolchain Commands & `awa-delve`** | `testAll`, `testPackage`, `testAtCursor`, `build`, `run`, `vet`, `modTidy`, `formatFile` (`gofmt`), `addStructTags`, `inspectModule`, `generateLaunchJson` (`awa-delve` / `dlv`), `doctor`, plus editor context submenu `Go 工具与测试` and `awa-go` task definition |
| **Live Status Bar & Go Doctor** | Live Go module/version & Doctor status bar + read-only `Go Doctor` detecting `go`, `gofmt`, `gopls`, `dlv`, `staticcheck`, and `golangci-lint` |

### `awacode.rust` v0.2.0 — AwA Rust (`rust-analyzer` & Cargo)

| Capability / 能力模块 | Details / 说明 |
| --- | --- |
| **LSP, Grammars & Lifetime-Safe Config** | `rust-analyzer` LSP preset (`rust`), Rust 2021/2024 (`source.rust`: lifetimes `'a`, attributes `#[...]`, raw strings `r#"..."#`, macros `println!`, `async`/`await`, `impl`, `trait`, `match`, `gen`) & TOML (`source.toml`) grammars, lifetime-safe `language-configuration.json` (no stray single-quote auto-close), plus 30 idiomatic Rust snippets |
| **`Cargo.toml` & Rust AST-Lite** | Native C# `Cargo.toml` workspace/crate parser (`[package]`, `[workspace]` members, `[dependencies]`, `[dev-dependencies]`, `[features]`, editions), `Derive Common Traits` (`#[derive(Debug, Clone, PartialEq, Eq)]` insert & deduplicating merge), enclosing `#[test]`/`#[tokio::test]` + `mod tests` lookup for `testAtCursor`, and `Expand Macro Hint` |
| **12 Cargo Commands & `awa-lldb`** | `check`, `build`, `testAll`, `testAtCursor`, `clippy`, `fmt` (`rustfmt`), `run`, `inspectCrate`, `deriveCommon`, `expandMacroHint`, `generateLaunchJson` (`awa-lldb`), `doctor`, plus editor context submenu `Rust / Cargo 工具` and `awa-cargo` task definition |
| **Live Status Bar & Rust Doctor** | Live crate/edition & Doctor status bar + read-only `Rust Doctor` detecting `rustc`, `cargo`, `rust-analyzer`, `rustfmt`, `cargo-clippy`, and `lldb`/`codelldb` |

### `awacode.typescript` v0.2.0 — AwA TypeScript & JavaScript

| Capability / 能力模块 | Details / 说明 |
| --- | --- |
| **LSP & Grammars** | `typescript-language-server --stdio` preset (`typescript`, `typescriptreact`, `javascript`, `javascriptreact`), TS 5.x (`satisfies`, `using`, `<const T>`, decorators, JSX/TSX, `#fields`) & JS TextMate grammars + 30 TS/React/Node/Vitest snippets |
| **NPM Scripts Explorer (`NPM 脚本`)** | Workspace `package.json` & JSONC `tsconfig.json` parser, lockfile package-manager auto-detection (`pnpm`/`yarn`/`bun`/`npm`), Explorer TreeView with click-to-run scripts & refresh |
| **AST-Lite Refactorings & Test Discovery** | `Organize Imports` (dedup/merge/group), `Convert to Arrow Function`, `Toggle Async/Await`, `Scaffold tsconfig.json`, `tsc --noEmit` typecheck, and Vitest/Jest/Node `describe`/`it`/`test` discovery with exact line numbers |
| **Live Status Bar & Doctor** | Live `TS <version> (<pm>)` & `TS Doctor` status bar items + read-only `TypeScript Doctor` detecting `node`, `npm`/`pnpm`/`yarn`/`bun`, `tsc`, and `typescript-language-server` |

### `awacode.python` v0.2.0 — AwA Python & Pytest

| Capability / 能力模块 | Details / 说明 |
| --- | --- |
| **LSP, Grammar & Snippets** | `pyright-langserver --stdio` preset, Python 3.12+ grammar (`match`/`case`, `type` statements, `[T]` generics, f-strings, async/await, decorators) + 30 Python/dataclass/asyncio/FastAPI/pytest snippets |
| **Environments & Dependencies (`Python 环境与依赖`)** | Auto-detects `.venv`/`venv`/`env`/`conda`/`pyenv`/`uv`/system `python3`, persists active interpreter in `workspaceState`, parses `pyproject.toml` & `requirements*.txt`, live Status Bar (`Python 3.x (.venv)`) |
| **Test Explorer (`Python 测试资源管理器`) & `awa-debugpy`** | Activity Bar container (`Python 测试`, beaker icon) discovering `def test_*`, `async def test_*`, `class Test*`, `unittest.TestCase`, and `@pytest.mark.parametrize` + zero-config `awa-debugpy` `DebugConfigurationProvider` |
| **Refactorings & Python Doctor** | PEP 8/isort Import Organizer (`__future__`/stdlib/third-party/local), Type Annotation Stub generator, `pyproject.toml` generator, and read-only `Python Doctor` checking `python3`, active venv, `pyright-langserver`, `debugpy`, `pytest`, `ruff`, `black` |

---

## Flagship Extension: `awacode.csharp` v0.6.0 (Full C# Dev Kit Parity — 100% MIT)

| Capability / 能力模块 | Details / 说明 |
| --- | --- |
| **.NET Scaffolding Wizard & `.editorconfig`** | `dotnet new list` project wizard (`console`, `classlib`, `webapi`, `mvc`, `blazor`, `xunit`, `nunit`, `mstest`, `worker` + auto `sln add`), New Solution (`.slnx`/`.sln`), Add/Remove Project from Solution, and Roslyn-standard `.editorconfig` generator |
| **Solution & NuGet Manager / 解决方案与 NuGet 管理器** | Webview manager for solution folders, project placement, solution items, project references (cycle check), project properties, `.slnx` migration and `.slnf` filters; NuGet Browse / Installed / Updates / Consolidate / Security audit / Sources over the full `nuget.config` hierarchy, CPM-aware, multi-project; package CodeLens in `.csproj` / `Directory.Packages.props` |
| **Solution Explorer (`C# 项目详细信息`)** | Full `TreeDataProvider` in Explorer matching C# Dev Kit 1:1 with `awaCSharpProject` context actions (`构建此项目`, `重新生成`, `清理`, `运行此项目`, `设为启动项目`, `打开 .csproj`, `添加 NuGet 包`, `添加项目引用`, `管理启动配置文件`), `project.assets.json` dependency/analyzer graph & `launchSettings.json` |
| **Test Explorer, TRX Runner, Stack-Frame Jump & CodeLens** | Multi-framework discovery (**xUnit**, **NUnit**, **MSTest**), Project -> Namespace -> Class -> Method -> Failed Stack Frames tree, `awacode.csharp.test.openStackFrame` (`vscode.open` direct `file:line` jump), isolated TRX runner, and inline **`▶ 运行测试` / `🐞 调试测试` CodeLens** |
| **Roslyn Inlay Hints & Live `netcoredbg` Doctor** | Full `awacode.csharp.inlayHints.*` configuration (6 Roslyn settings) + `C# Doctor` auto-detecting `~/.awacode/tools/netcoredbg/netcoredbg` & `PATH` with live `netcoredbg --version` reporting |
| **NuGet v3 Search & CPM Package Manager** | Built-in `HttpClient` NuGet v3 live search (`createQuickPick`), version picker, outdated package scanner with one-click upgrade, `nuget.config` parsing, and full **Central Package Management (`Directory.Packages.props`)** aware add/update/remove |
| **Live 3-Piece Status Bar** | Matches C# Dev Kit 1:1: **`Debug Any CPU`** · **`解决方案: <file> (项目: N)`** · **`C# Doctor ⊗ E ⚠ W`** — reactively updated on solution/config/build/doctor changes |
| **Zero-Config F5 Debug & Hot Reload** | `DebugConfigurationProvider` for `awa-coreclr` (`netcoredbg`), startup project & `launchSettings.json` env/args merge, **`dotnet watch run --non-interactive`** Hot Reload, and open-source tooling guide |
| **Languages, Grammars & Snippets** | 4 languages & TextMate grammars: **C# 1..15** (`union`, `closed`, `extension`, `field`, raw strings `"""`, `[with(...)]`), **MSBuild** (`.csproj`/`.slnx`/`.props`), **Solution** (`.sln`), **Razor/Blazor** (`.razor`/`.cshtml`) + **53 snippets** (AwAUI markup is provided by AwAUI Studio) |
| **8 AST-Lite Refactorings & Scaffolding** | Organize Usings, Convert Namespace Style, Generate Constructor (`ThrowIfNull`), Generate XML Doc, Extract Interface, Implement Interface, Add Missing Using (100+ BCL + workspace symbols), Toggle Async/Sync, 10 C# item templates & `dotnet new` |
| **NativeAOT Host** | Single-file NativeAOT executable (no .NET runtime or Node required) speaking AwA.Code extension protocol v2 |

### `awacode.awaui` v0.1.1 — AwAUI Studio

Bundled `awaui-lsp` language server, live `awaui dev --agent` session explorer, one-click Run with Hot Reload, verify-on-save, the AW diagnostics encyclopedia, a new-project wizard and AwAUI Doctor — see [extensions/awa-awaui/README.md](./extensions/awa-awaui/README.md).

---

## Build, Pack & Test / 构建、打包与测试

Requires the **.NET 11 SDK** (NativeAOT hosts, checkout of [AwA.Code](https://github.com/AwAUI/AwA.Code) next to this repository for the `AwA.Code.Extensibility` SDK, or `AWA_CODE_ROOT`) and **Node.js >= 22.18 / 24** for the zero-dependency packaging scripts.

需要 **.NET 11 SDK**（NativeAOT 原生宿主；`AwA.Code.Extensibility` SDK 来自与本仓库同级的 AwA.Code 检出目录，或用 `AWA_CODE_ROOT` 指定）以及 **Node.js >= 22.18 / 24**（仅用于零依赖的打包脚本）。

```bash
# 1. Build every native host (warnings as errors, AOT/trim analyzers) and run its xUnit tests
npm run test:native

# 2. NativeAOT-publish the hosts for this machine and pack platform .vsix packages into artifacts/
npm run pack:native

# 3. Package the universal .vsix fallbacks, SHA256SUMS.txt and catalog.json into git-ignored artifacts/
npm run pack

# 4. Verify on-disk .vsix matches deterministic rebuild, .sha256, SHA256SUMS.txt & catalog.json
npm run verify:vsix

# 5. Pack + run the manifest/VSIX test suite across all extensions
npm test
```

Run a host from source while developing: every `package.json` declares `awa.nativeMain.dev` (`dotnet run --project native/<Name>.Native.csproj`), which AwA.Code uses when the extension is loaded from a folder.

---

## Publishing Releases / 通过 GitHub Releases 发布

Official extensions are distributed **only** through **GitHub Releases** — never committed to git and never uploaded to Open VSX. AwA.Code reads `catalog.json` from the latest (non-prerelease) release of `AwAUI/AwA.Extensions` by default, verifies every download against its SHA-256, and ignores Open VSX entries in the `awacode` namespace.

官方扩展**只**通过 **GitHub Releases** 分发：不提交到 git，也不上传 Open VSX。AwA.Code 默认读取 `AwAUI/AwA.Extensions` 最新正式 Release 中的 `catalog.json`，下载后逐个校验 SHA-256，并忽略 Open VSX 上 `awacode` 命名空间的条目。

```bash
# Tag and push to trigger .github/workflows/release.yml
git tag v0.3.0
git push origin v0.3.0
```

The Release workflow builds all extensions deterministically, runs the full test suite, and uploads the following assets to the GitHub Release:
- `<id>-<version>-<platform>.vsix` — Platform packages with the NativeAOT executable (`darwin-arm64`, `darwin-x64`, `linux-x64`, `linux-arm64`, `win32-x64`, `win32-arm64`), built by the `native` job matrix; AwA.Code picks the one matching the host
- `*.vsix` — Universal declarative fallback (grammars, language configuration, snippets, settings) without the native host
- `*.vsix.sha256` & `SHA256SUMS.txt` — SHA-256 verification checksums
- `catalog.json` — Official extension catalog consumed directly by AwA.Code's **Official Extensions** (`官方插件`) section; each entry lists its platform packages under `platforms`

You can also run `Release` manually from GitHub Actions (`workflow_dispatch`) with `dry_run=true` to verify packaging without publishing.

---

## Installing `.vsix` / 安装扩展

### Install in AwA.Code / 在 AwA.Code 中安装
1. Open the Extensions sidebar in AwA.Code and expand **Official Extensions** (`官方插件`) to one-click install directly from the latest GitHub Release (with automatic SHA-256 verification). AwA.Code installs the platform package for its OS/architecture.
2. Or for local development, run `npm run pack:native` to generate the platform `.vsix` packages in `artifacts/` and use **Install from VSIX...** (`从 VSIX 安装...`).

Official extensions are native AwA.Code extensions; they do not run in Visual Studio Code (the universal package only carries declarative contributions).

官方扩展是 AwA.Code 原生插件，不能在 VS Code 中运行（通用包只包含语法、片段、设置等声明式贡献）。

---

## License

MIT — see [LICENSE](./LICENSE).
