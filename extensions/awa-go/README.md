# AwA Go (`awacode.go`) v0.2.0

100% open-source MIT Go, `gopls`, Delve (`dlv`), and Go Module companion extension for **AwA.Code**, written in C# and compiled with NativeAOT. 中文说明见下文。

## Native C# host

The extension runs as a NativeAOT executable that AwA.Code starts out of process (`awa.nativeMain` → `dist/awa-go`) and drives over extension protocol v2 through the [AwA.Code.Extensibility](https://github.com/AwAUI/AwA.Code/tree/main/src/AwA.Code.Extensibility) SDK. There is no Node.js extension host and no npm dependency.

- **Platform packages** (`awacode.go-<version>-<platform>.vsix`) ship the native host.
- The **universal package** (`awacode.go-<version>.vsix`) carries only the declarative parts — grammars, language configurations, snippets, settings, the `gopls` preset, the `awa-delve` debugger schema, menus and keybindings — for platforms without a native build.

## Highlights

- **LSP Preset (`gopls`)**: Pre-configured `contributes.awacode.languageServers` preset (`gopls serve`) for `go` and `gomod` with root markers (`go.work`, `go.mod`, `go.sum`).
- **Languages, Grammars & 30 Snippets**: Go (`source.go`), `go.mod` / `go.work` (`go.mod`), and `go.sum` language definitions, TextMate grammars covering Go 1.22+ generics, compiler directives (`//go:build`, `//go:embed`), struct tags, and 30 idiomatic Go snippets (`func`, `meth`, `iferr`, `errw`, `struct`, `iface`, `test`, `tbench`, `ttable`, `goroutine`, `select`, `defer`, `http`, `main`, `ctx`, etc.).
- **Go AST-Lite Refactoring & Cursor Test Runner**:
  - `Add Struct Tags` — parses Go structs and adds idiomatic `` `json:"snake_case"` `` (or custom tag/case style) tags to untagged exported fields while preserving existing tags and trailing comments.
  - `Run Test at Cursor` — locates the enclosing `func TestXxx(t *testing.T)` (including `t.Run("subtest", ...)` subtests and `BenchmarkXxx` / `FuzzXxx`) and executes targeted `go test -run`.
- **Module & Workspace Inspection**: `go.mod` and `go.work` parser inspecting `module`, `go` version, `toolchain`, direct/indirect `require`, `replace`, `exclude`, `retract` and `use` directives.
- **Full Go Toolchain Commands (12 Commands)**: `testAll`, `testPackage`, `testAtCursor`, `build`, `run`, `vet`, `modTidy`, `formatFile`, `addStructTags`, `inspectModule`, `generateLaunchJson`, and read-only `doctor`. Tools run without a shell, with a 60 s timeout that stops the whole process tree.
- **Zero-Config `awa-delve` Debugger**: Debugger schema, snippets, debug configuration provider, and `.vscode/launch.json` generator for Delve (`dlv`).
- **Read-Only Go Doctor**: Detects `go`, `gopls`, `dlv`, `staticcheck`, `golangci-lint`, and `gofmt` across the configured absolute paths, `PATH`, `GOROOT/bin`, `GOBIN`, `GOPATH/bin`, and `~/.awacode/tools` without mutating user environments.
- **Status Bar**: `Go <version> (<module>)` and `Go Doctor ✓ / ⚠ N / ⊗`.

## Development

```sh
dotnet test native/tests/AwaGo.Native.Tests.csproj               # unit, end-to-end (real Go toolchain) and protocol-level host tests
node --no-warnings tools/build-native.mjs --extension awa-go     # publish NativeAOT + pack the platform VSIX (run from the repository root)
```

`awa.nativeMain.dev` lets AwA.Code run the host from source (`dotnet run --project native/AwaGo.Native.csproj`) when the extension is loaded in development mode. The AwA.Code.Extensibility SDK is referenced from an AwA.Code checkout next to this repository (override with `-p:AwaCodeRoot=...`).

## 中文说明

AwA Go 是 AwA.Code 的开源（MIT）Go 语言扩展，完全由 C# 编写并以 NativeAOT 编译：AwA.Code 通过 `awa.nativeMain`（`dist/awa-go`）在独立进程中启动原生宿主，经 AwA.Code.Extensibility SDK 以扩展协议 v2 通信，不依赖 Node.js 扩展宿主或任何 npm 包。

- 平台包 `awacode.go-<版本>-<平台>.vsix` 内含原生宿主；通用包 `awacode.go-<版本>.vsix` 仅包含语法、语言配置、代码片段、设置、`gopls` 预设与 `awa-delve` 调试器声明等声明式内容。
- 功能：`gopls` LSP 预设、Go / go.mod 语法与 30 个代码片段、自动生成 Struct Tags、运行光标处测试（含子测试、基准与模糊测试）、go.mod / go.work 解析、12 个 Go 工具链命令（test / build / run / vet / mod tidy / gofmt 等）、`awa-delve` 调试配置与 launch.json 生成、只读 Go Doctor 诊断以及状态栏。
