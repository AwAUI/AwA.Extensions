# AwA C# (.NET & Roslyn — Dev Kit Edition) v0.3.1

100% open-source MIT **C# Dev Kit feature-parity** extension for **AwA.Code** and **Visual Studio Code** with zero proprietary restrictions and zero external runtime npm dependencies.

## Highlights

- **.NET Project & Solution Scaffolding Wizard**: `dotnet new list` template discovery (with 9 built-in fallbacks), `newSolution` (`.slnx`/`.sln`), `addProjectToSolution` / `removeProjectFromSolution`, and standard Roslyn `.editorconfig` generation.
- **Solution Explorer TreeView (`C# 项目详细信息`)**: Solution -> nested Solution Folders -> Projects (`contextValue: awaCSharpProject` with full context menu: Build / Rebuild / Clean / Run / Set Startup / Open `.csproj` / Add NuGet / Add Reference / Launch Profiles) -> **依赖项** (Frameworks / Direct & Transitive Packages from `obj/project.assets.json` / Project References / Roslyn Analyzers) -> **属性** (`Properties/launchSettings.json` profiles) -> Source files.
- **Test Explorer (`C# 测试资源管理器`), Real TRX Runner, Stack Frame Jump & CodeLens**: Multi-framework discovery (**xUnit**, **NUnit**, **MSTest**), Project -> Namespace -> Class -> Method -> Failed Stack Frames tree, `openStackFrame` (`vscode.open` direct jump), and inline `▶ 运行测试` / `🐞 调试测试` CodeLenses.
- **Full Roslyn Inlay Hints & Live `netcoredbg` C# Doctor**: Complete `awacode.csharp.inlayHints.*` configuration + `C# Doctor` reporting live `netcoredbg --version` from `~/.awacode/tools/netcoredbg/netcoredbg` and `PATH`.
- **NuGet v3 Live Search & CPM-Aware Package Manager**: Live search-as-you-type (`createQuickPick`), version picker, outdated scanner with one-click upgrade, and Central Package Management (`Directory.Packages.props`) aware add/update/remove.
- **Live 3-Piece Status Bar**: `Debug Any CPU` · `解决方案: <file> (项目: N)` · `C# Doctor ⊗ E ⚠ W`.
- **Zero-Config F5 Debugging (`netcoredbg`) & Hot Reload**: Resolves startup project DLL, merges `launchSettings.json` env & args, supports `dotnet watch run --non-interactive`, and provides open-source tooling management.
- **5 Languages & Grammars + 53 Snippets**: C# 1..15, MSBuild (`.csproj`/`.slnx`/`.props`), `.sln`, Razor/Blazor (`.razor`/`.cshtml`), and AwAUI Markup (`.awaui`).
- **8 AST-Lite C# Refactorings, Scaffolding & .NET CLI**: Organize Usings, Convert Namespace Style, Generate Constructor, Generate XML Doc, Extract Interface, Implement Interface, Add Missing Using, Toggle Async/Sync, New C# Item/Project, and `dotnet build`/`test`/`restore`/`clean`/`format`.
