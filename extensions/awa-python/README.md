# AwA Python & Pytest (`awacode.python`) v0.2.0

100% open-source MIT Python 3.12+, Pyright, Pytest & `debugpy` companion extension for **AwA.Code**, written in C# and compiled with NativeAOT.

## Native C# host

The extension runs as a NativeAOT executable that AwA.Code starts out of process (`awa.nativeMain` → `dist/awa-python`) and drives over extension protocol v2 through the [AwA.Code.Extensibility](https://github.com/AwAUI/AwA.Code/tree/main/src/AwA.Code.Extensibility) SDK. There is no Node.js extension host and no npm dependency.

- **Platform packages** (`awacode.python-<version>-<platform>.vsix`) ship the native host for `darwin-arm64`, `darwin-x64`, `linux-x64`, `linux-arm64`, `win32-x64` and `win32-arm64`.
- The **universal package** (`awacode.python-<version>.vsix`) carries only the declarative parts — the `pyright-langserver` preset, grammar, language configuration, snippets, settings, views and menus — for platforms without a native build.
- External tools (`python3`, `pytest`, `pyright-langserver`, `ruff`, `black`, ...) are resolved from absolute configured paths or `PATH` only, started without a shell, time-limited, and killed together with their child processes on timeout or cancellation.

## Highlights

- **LSP Preset (`pyright-langserver`)**: Pre-configured `contributes.awacode.languageServers` preset (`--stdio`) for `python` with workspace markers (`pyrightconfig.json`, `pyproject.toml`, `requirements.txt`, `.venv`).
- **Virtual Environment & Interpreter Manager**: Auto-discovers `.venv`, `venv`, `env`, `conda`, `pyenv`, `uv`, configured default interpreter, and system `python3`; persists the active selection in workspace state; updates the live Status Bar (`Python 3.x (.venv)`).
- **Environments & Dependencies TreeView (`Python 环境与依赖`)**: Displays discovered interpreters (highlighting the active interpreter with click-to-select) alongside parsed dependencies from `pyproject.toml` (PEP 621 & Poetry) and `requirements*.txt`.
- **Pytest / Unittest Test Explorer (`Python 测试资源管理器`)**: Activity Bar container (`Python 测试`, beaker icon) discovering `def test_*`, `async def test_*`, `class Test*`, `unittest.TestCase`, and `@pytest.mark.parametrize` with exact line numbers, pass/fail status icons, click-to-jump navigation, and failed-test re-runs.
- **Zero-Config `awa-debugpy` Debugger**: Debug configuration provider resolving the active interpreter path, current file / module / pytest launch templates, and remote attach.
- **Pure Python Refactorings & Scaffolding**:
  - `Organize Python Imports` — PEP 8 / isort grouping (`__future__`, stdlib, third-party, local/relative), deduplication, and multi-line import merging.
  - `Add Type Annotations Stub` — infers default parameter types and return annotations for Python functions.
  - `Generate pyproject.toml` — PEP 621 template with `[tool.pytest.ini_options]`, `[tool.pyright]`, and `[tool.ruff]`.
- **Python 3.12+ Grammar + 30 Snippets**: Supports `match`/`case`, PEP 695 `type` aliases & generic `[T]` syntax, f-strings, async/await, decorators, and type annotations.
- **Read-Only Python Doctor**: Checks `python3`, active venv, `pyright-langserver`, `debugpy`, `pytest`, `ruff`, and `black` without modifying user environments.
- **Capability-Guarded UI**: Output channel, status bar, tree views and debug provider are each guarded, so every command still returns a result on hosts that do not offer them.

## Development

```sh
dotnet test native/tests/AwaPython.Native.Tests.csproj    # unit + protocol-level host tests
node --no-warnings tools/build-native.mjs --extension awa-python   # publish NativeAOT + pack the platform VSIX (run from the repository root)
```

`awa.nativeMain.dev` lets AwA.Code run the host from source (`dotnet run --project native/AwaPython.Native.csproj`) when the extension is loaded in development mode. The AwA.Code.Extensibility SDK is referenced from an AwA.Code checkout next to this repository (override with `-p:AwaCodeRoot=...`).
