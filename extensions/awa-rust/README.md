# AwA Rust (`awacode.rust`) v0.2.0

100% open-source MIT Rust 2021/2024, `rust-analyzer`, Cargo, Clippy, `rustfmt` & LLDB companion extension for **AwA.Code**. The extension logic is written in C# and compiled with NativeAOT: AwA.Code starts it as a native extension host (`awa.nativeMain`, protocol v2) — there is no Node.js entry point.

## Highlights

- **LSP Preset (`rust-analyzer`)**: Pre-configured `contributes.awacode.languageServers` preset (`rust-analyzer`) for `rust` with root markers (`Cargo.toml`, `Cargo.lock`, `rust-project.json`, `rust-toolchain.toml`).
- **Rust 2021/2024 & TOML Grammars + Lifetime-Safe Language Config**:
  - Highlights Rust 2021/2024 keywords (`async`, `await`, `impl`, `trait`, `match`, `dyn`, `gen`), lifetimes (`'a`, `'static`), attributes (`#[...]`, `#![...]`), raw strings (`r#"..."#`), C-strings (`c"..."`), and macros (`println!`).
  - Lifetime-aware `language-configuration.json` intentionally does NOT auto-close single quotes (`'`) so typing `&'a str` or `'static` never inserts stray closing quotes.
- **30 Idiomatic Rust Snippets**: `fn`, `pubfn`, `afn`, `struct`, `enum`, `impl`, `implfor`, `trait`, `match`, `iflet`, `letelse`, `test`, `atest`, `modtest`, `derive`, `main`, `tokio`, `result`, `option`, `cfg`, `display`, `from`, `serde`, etc.
- **Cargo.toml Workspace & Crate Parser**: Native C# parser for `[package]`, `[workspace]` members, `[dependencies]`, `[dev-dependencies]`, `[build-dependencies]`, `[features]`, `[[bin]]`, and editions.
- **Rust AST-Lite Refactorings & Test Runner**:
  - `Derive Common Traits` — locates the `struct` or `enum` at cursor and cleanly inserts or merges `#[derive(Debug, Clone, PartialEq, Eq)]` without duplicating existing traits.
  - `Run Test at Cursor` — discovers `#[test]`, `#[tokio::test]`, `#[async_std::test]`, and nested `mod tests` paths to run `cargo test <full_path> -- --exact --nocapture`.
  - `Expand Macro Hint` — analyzes macro/derive invocations at cursor and prints actionable `cargo expand` and `rust-analyzer` expansion hints.
- **12 Cargo & Rust Commands**: `check`, `build`, `testAll`, `testAtCursor`, `clippy`, `fmt`, `run`, `inspectCrate`, `deriveCommon`, `expandMacroHint`, `generateLaunchJson`, and read-only `doctor`. Output goes to the **AwA Rust** output channel.
- **Zero-Config `awa-lldb` Debugger**: Debugger schema, snippets, debug configuration provider, and `.vscode/launch.json` generator for LLDB / CodeLLDB.
- **Read-Only Rust Doctor**: Detects `rustc`, `cargo`, `rust-analyzer`, `rustfmt`, `cargo-clippy`, and `lldb`/`codelldb` without mutating user toolchains.
- **Status Bar**: `Rust 2021 (crate)` opens the crate summary; `Rust Doctor ✓ / ⚠ / ⊗` runs the doctor.

## Tool detection & security

- Tools are looked up in this order: the configured absolute path (`awacode.rust.cargoPath`, `awacode.rust.rustcPath`, `awacode.rust.rustAnalyzer.path`), absolute `PATH` entries, `$CARGO_HOME/bin`, `~/.cargo/bin`, then `~/.awacode/tools/<tool>/`. Relative paths are never resolved against the working directory.
- `cargo` and `rustfmt` run directly (never through a shell) with a 90 s timeout; the whole process tree is killed on timeout or cancellation, and captured output is bounded.

## Platform packages

The catalog lists a universal package (grammars, language configuration, snippets, settings, debugger schema) plus platform packages (`awacode.rust-<version>-<platform>.vsix`) that carry the NativeAOT executable `dist/awa-rust`. Build one for the current machine with `node tools/build-native.mjs --extension awa-rust`.

## Development

```sh
dotnet build extensions/awa-rust/native/AwaRust.Native.csproj
dotnet test extensions/awa-rust/native/tests/AwaRust.Native.Tests.csproj
node --no-warnings --test extensions/awa-rust/test/*.test.mjs
```

The native project references `AwA.Code.Extensibility` from an AwA.Code checkout next to this repository (override with `-p:AwaCodeRoot=...`). In a development AwA.Code build, `awa.nativeMain.dev` runs the host with `dotnet run`.
