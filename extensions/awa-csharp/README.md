# AwA C# (.NET & Roslyn — Dev Kit Edition) v0.6.0

100% open-source MIT **C# Dev Kit feature-parity** extension for **AwA.Code**, written in C# and compiled with NativeAOT. 中文说明见下文。

## Native C# host

The extension runs as a NativeAOT executable that AwA.Code starts out of process (`awa.nativeMain` → `dist/awa-csharp`) and drives over extension protocol v2 through the [AwA.Code.Extensibility](https://github.com/AwAUI/AwA.Code/tree/main/src/AwA.Code.Extensibility) SDK. There is no Node.js extension host and no npm dependency.

- **Platform packages** (`awacode.csharp-<version>-<platform>.vsix`) ship the native host for `darwin-arm64`, `darwin-x64`, `linux-x64`, `linux-arm64`, `win32-x64` and `win32-arm64`.
- The **universal package** (`awacode.csharp-<version>.vsix`) carries only the declarative parts — grammars, language configurations, snippets, settings, views and menus — for platforms without a native build.

## Highlights

- **Solution & NuGet Manager (`管理解决方案…` / `管理 NuGet 包…`)**: one tab for everything the Solution Explorer cannot show.
  - *Solution*: create / rename / nest / remove solution folders, drag projects between folders, solution items, project references with cycle detection, common project properties, `.sln` → `.slnx` migration and solution filters (`.slnf`), for both `.slnx` and classic `.sln`. Edits keep comments, formatting, line endings and BOM.
  - *NuGet*: Browse, Installed, Updates, Consolidate, Security audit (direct and transitive) and Sources, across many projects at once with a single restore. Honors the whole `nuget.config` hierarchy, source mapping, private feeds with clear-text credentials, local folder feeds, Central Package Management and `VersionOverride`.
  - Read-only in untrusted workspaces, whose own `nuget.config` is ignored.
- **Package CodeLens**: newer version, known vulnerability and deprecation hints above package versions in project files and `Directory.Packages.props` (`awacode.csharp.nuget.enableCodeLens`).
- **.NET Project & Solution Scaffolding Wizard**: `dotnet new list` template discovery (with 9 built-in fallbacks), `newSolution` (`.slnx`/`.sln`), `addProjectToSolution` / `removeProjectFromSolution`, and standard Roslyn `.editorconfig` generation.
- **Solution Explorer TreeView (`C# 项目详细信息`)**: Solution -> nested Solution Folders -> Projects (`contextValue: awaCSharpProject` with full context menu: Build / Rebuild / Clean / Run / Set Startup / Open `.csproj` / Add NuGet / Add Reference / Launch Profiles) -> **依赖项** (Frameworks / Direct & Transitive Packages from `obj/project.assets.json` / Project References / Roslyn Analyzers) -> **属性** (`Properties/launchSettings.json` profiles) -> Source files.
- **Test Explorer (`C# 测试资源管理器`), Real TRX Runner, Stack Frame Jump & CodeLens**: Multi-framework discovery (**xUnit**, **NUnit**, **MSTest**), Project -> Namespace -> Class -> Method -> Failed Stack Frames tree, `openStackFrame` (jumps straight to the failing line), and inline `▶ 运行测试` / `🐞 调试测试` CodeLenses.
- **Full Roslyn Inlay Hints & Live `netcoredbg` C# Doctor**: Complete `awacode.csharp.inlayHints.*` configuration + `C# Doctor` reporting live `netcoredbg --version` from `~/.awacode/tools/netcoredbg/netcoredbg` and `PATH`.
- **NuGet v3 Live Search & CPM-Aware Package Manager**: Live search-as-you-type quick pick, version picker, outdated scanner with one-click upgrade, and Central Package Management (`Directory.Packages.props`) aware add/update/remove.
- **Live 3-Piece Status Bar**: `Debug Any CPU` · `解决方案: <file> (项目: N)` · `C# Doctor ⊗ E ⚠ W`.
- **Zero-Config F5 Debugging (`netcoredbg`) & Hot Reload**: Resolves startup project DLL, merges `launchSettings.json` env & args, supports `dotnet watch run --non-interactive`, and provides open-source tooling management.
- **4 Languages & Grammars + 53 Snippets**: C# 1..15, MSBuild (`.csproj`/`.slnx`/`.props`), `.sln` and Razor/Blazor (`.razor`/`.cshtml`). AwAUI markup (`.awaui`) is provided by AwAUI Studio (`awacode.awaui`).
- **8 AST-Lite C# Refactorings, Scaffolding & .NET CLI**: Organize Usings, Convert Namespace Style, Generate Constructor, Generate XML Doc, Extract Interface, Implement Interface, Add Missing Using, Toggle Async/Sync, New C# Item/Project, and `dotnet build`/`test`/`restore`/`clean`/`format`.

## Development

```sh
dotnet test native/tests/AwaCSharp.Native.Tests.csproj    # unit + protocol-level host tests
node --no-warnings tools/build-native.mjs --extension awa-csharp   # publish NativeAOT + pack the platform VSIX (run from the repository root)
```

`awa.nativeMain.dev` lets AwA.Code run the host from source (`dotnet run --project native/AwaCSharp.Native.csproj`) when the extension is loaded in development mode. The AwA.Code.Extensibility SDK is referenced from an AwA.Code checkout next to this repository (override with `-p:AwaCodeRoot=...`).

## 中文说明

AwA C# 是 AwA.Code 的开源（MIT）C# Dev Kit 功能对等扩展，完全由 C# 编写并以 NativeAOT 编译：AwA.Code 通过 `awa.nativeMain`（`dist/awa-csharp`）在独立进程中启动原生宿主，经 AwA.Code.Extensibility SDK 以扩展协议 v2 通信，不依赖 Node.js 扩展宿主或任何 npm 包。

- 平台包 `awacode.csharp-<版本>-<平台>.vsix` 内含原生宿主；通用包 `awacode.csharp-<版本>.vsix` 仅包含语法、语言配置、代码片段、设置、视图与菜单等声明式内容。
- **解决方案与 NuGet 管理器**：解决方案文件夹（新建 / 重命名 / 嵌套 / 移除）、拖放移动项目、解决方案项、带循环检测的项目引用、项目属性、`.sln` 迁移到 `.slnx`、解决方案筛选器；NuGet 浏览 / 已安装 / 更新 / 合并版本 / 安全审计 / 包源，支持多项目批量操作、中央包管理、包源映射和私有源。入口：资源管理器中解决方案节点下的“管理…”，解决方案或项目文件的右键菜单，或命令面板。
- 功能：项目与解决方案向导（`.slnx`/`.sln`）、`.editorconfig` 生成、C# 项目详细信息（解决方案资源管理器）、C# 测试资源管理器（xUnit/NUnit/MSTest、TRX、堆栈帧跳转、CodeLens）、NuGet v3 搜索与 CPM 包管理、`netcoredbg` 零配置 F5 调试与 Hot Reload、三段式状态栏、C# Doctor 以及 8 种 AST-lite 重构。
