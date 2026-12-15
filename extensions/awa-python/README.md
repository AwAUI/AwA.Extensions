# AwA Python & Pytest (`awacode.python`) v0.1.0

100% open-source MIT Python 3.12+, Pyright, Pytest & `debugpy` companion extension for **AwA.Code** and **Visual Studio Code**, built with zero external runtime npm dependencies.

## Highlights

- **LSP Preset (`pyright-langserver`)**: Pre-configured `contributes.awacode.languageServers` preset (`--stdio`) for `python` with workspace markers (`pyrightconfig.json`, `pyproject.toml`, `requirements.txt`, `.venv`).
- **Virtual Environment & Interpreter Manager**: Auto-discovers `.venv`, `venv`, `env`, `conda`, `pyenv`, `uv`, configured default interpreter, and system `python3`; persists active selection in `workspaceState`; updates live Status Bar (`Python 3.x (.venv)`).
- **Environments & Dependencies TreeView (`Python 环境与依赖`)**: Displays discovered interpreters (highlighting the active interpreter with click-to-select) alongside parsed dependencies from `pyproject.toml` (PEP 621 & Poetry) and `requirements*.txt`.
- **Pytest / Unittest Test Explorer (`Python 测试资源管理器`)**: Activity Bar container (`Python 测试`, beaker icon) discovering `def test_*`, `async def test_*`, `class Test*`, `unittest.TestCase`, and `@pytest.mark.parametrize` with exact line numbers, pass/fail status icons, click-to-jump navigation, and failed-test re-runs.
- **Zero-Config `awa-debugpy` Debugger**: `DebugConfigurationProvider` resolving active interpreter path, current file / module / pytest launch templates, and remote attach.
- **Pure Python Refactorings & Scaffolding**:
  - `Organize Python Imports` — PEP 8 / isort grouping (`__future__`, stdlib, third-party, local/relative), deduplication, and multi-line import merging.
  - `Add Type Annotations Stub` — infers default parameter types and return annotations for Python functions.
  - `Generate pyproject.toml` — PEP 621 template with `[tool.pytest.ini_options]`, `[tool.pyright]`, and `[tool.ruff]`.
- **Python 3.12+ Grammar + 30 Snippets**: Supports `match`/`case`, PEP 695 `type` aliases & generic `[T]` syntax, f-strings, async/await, decorators, and type annotations.
- **Read-Only Python Doctor**: Checks `python3`, active venv, `pyright-langserver`, `debugpy`, `pytest`, `ruff`, and `black` without modifying user environments.
- **Dual-Host Safe**: Gracefully guards optional VS Code UI/TreeView/StatusBar/Debug RPCs so it works cleanly in both AwA.Code and Visual Studio Code.
