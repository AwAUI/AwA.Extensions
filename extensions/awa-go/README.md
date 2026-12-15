# AwA Go (`awacode.go`) v0.1.0

100% open-source MIT Go, `gopls`, Delve (`dlv`), and Go Module companion extension for **AwA.Code** and **Visual Studio Code**, built with zero external runtime npm dependencies.

## Highlights

- **LSP Preset (`gopls`)**: Pre-configured `contributes.awacode.languageServers` preset (`gopls serve`) for `go` and `gomod` with root markers (`go.work`, `go.mod`, `go.sum`).
- **Languages, Grammars & 30 Snippets**: Go (`source.go`), `go.mod` / `go.work` (`go.mod`), and `go.sum` language definitions, TextMate grammars covering Go 1.22+ generics, compiler directives (`//go:build`, `//go:embed`), struct tags, and 30 idiomatic Go snippets (`func`, `meth`, `iferr`, `errw`, `struct`, `iface`, `test`, `tbench`, `ttable`, `goroutine`, `select`, `defer`, `http`, `main`, `ctx`, etc.).
- **Go AST-Lite Refactoring & Cursor Test Runner**:
  - `Add Struct Tags` — automatically parses Go structs and adds idiomatic `` `json:"snake_case"` `` (or custom tag/case style) tags to untagged exported fields while preserving existing tags and trailing comments.
  - `Run Test at Cursor` — locates the enclosing `func TestXxx(t *testing.T)` (including `t.Run("subtest", ...)` subtests and `BenchmarkXxx` / `FuzzXxx`) and executes targeted `go test -run`.
- **Module & Workspace Inspection**: Pure TypeScript `go.mod` and `go.work` parser inspecting `module`, `go` version, `toolchain`, direct/indirect `require`, `replace`, and `exclude` directives.
- **Full Go Toolchain Commands (12 Commands)**: `testAll`, `testPackage`, `testAtCursor`, `build`, `run`, `vet`, `modTidy`, `formatFile`, `addStructTags`, `inspectModule`, `generateLaunchJson`, and read-only `doctor`.
- **Zero-Config `awa-delve` Debugger**: Debugger schema, snippets, `DebugConfigurationProvider`, and `.vscode/launch.json` generator for Delve (`dlv`).
- **Read-Only Go Doctor**: Detects `go`, `gopls`, `dlv`, `staticcheck`, `golangci-lint`, and `gofmt` across `PATH`, `GOBIN`, `GOPATH/bin`, and `~/.awacode/tools` without mutating user environments.
- **Dual-Host Safe**: Gracefully guards optional UI/StatusBar/Debug/OutputChannel RPCs so it works cleanly in both AwA.Code and Visual Studio Code.
