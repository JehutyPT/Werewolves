# .NET verification

[global.json](../../global.json) selects the newest installed stable patch in
the .NET 10.0.3xx band, starting at 10.0.300. CI and package publishing use
the same file. Run `dotnet --version` from the repository root or a project
directory to check which SDK the CLI selected.

If the SDK cannot be found, check `command -v dotnet` and `dotnet --list-sdks`.
Separate installations can expose different SDKs. Install a stable 10.0.3xx
SDK if needed, then put its directory first on `PATH`. For example, on macOS
with the SDK installed under `/usr/local/share/dotnet`, run

```sh
export DOTNET_ROOT=/usr/local/share/dotnet
export PATH="$DOTNET_ROOT:$PATH"
dotnet --version
```

[Directory.Build.props](../../Directory.Build.props) promotes three compiler
warnings to errors. Isolated .NET 10.0.300 builds with the repository settings
rejected a possible null dereference (CS8602), a call left unawaited (CS4014)
and unreachable code (CS0162). A clean example and an unused local (CS0219)
still built. SDK analyzers, project nullable settings and NuGet audit remain
in effect.

## What CI verifies

The required `build-and-test` check runs on Ubuntu for pull requests to
`main` and pushes to `main`. It runs `docs/agents/scripts/verify.sh` with
the proposal base, including the [Git and XML checks](hooks.md) and both
managed test suites. Pull requests also build the WebAssembly client in
Release mode. A successful main push publishes the web client through
the [private preview workflow](../../deploy/updates.md).

For changes to the native host, build locally on a Mac with the matching
MAUI workload and Xcode. For example, to check Mac Catalyst, run

```sh
dotnet build Werewolves.Client/Werewolves.UI.MobileClient.csproj -f net10.0-maccatalyst
```

GitHub CI does not build the native targets. Follow the
[device checklist](../../Werewolves.Client/docs/native-device-qa-checklist.md)
for platform behavior and installation.

## Formatting baseline

On an isolated copy of all 513 tracked C# files and `.editorconfig` at
`dd81db0`, SDK 10.0.300's `dotnet format whitespace . --folder --verify-no-changes`
reported differences in 473 files. Trying tab indentation still flagged 218.
The check left the source unchanged. Full-file formatting would obscure
unrelated edits. Review additional diagnostics individually before enforcing
them, especially size or complexity rules where [listener order](../adr/0003-hook-listener-ordering-stays-centralized.md)
and [phase navigation](../adr/0004-phase-navigation-stays-centralized.md)
intentionally stay together.
