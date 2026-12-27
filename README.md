# QuakeSpasm Launcher

Avalonia launcher for a [Quakespasm VR](https://github.com/ObeseCatLord/Quakespasm-VR) game folder, with a built-in updater. Publish it into the game directory, beside the engine executables.

## What It Replaces

- Per-mod launch scripts such as `launch_rogue.sh`, `launch_dopa.bat`, and similar.
- Local join/host scripts through the launch mode selector.
- Linux and Windows update scripts through the built-in Updates section.

## Features

- Detects engines beside the game files: `quakespasm-openvr`, `quakespasm-openvr.bin`, `quakespasm-openvr.exe`, and `quakespasm.exe`. On Linux ARM64 it prefers a native `linux-arm64` package and does not offer known x86 engine payloads.
- Detects mod folders and symlinked mod folders, including `id1`, mission packs, and custom mods, both beside `id1` and in a `mods` folder. A mod moved into `mods` is updated there.
- Supports singleplayer, join multiplayer, host listen server, and host dedicated server modes.
- Provides an editable saved-server dropdown for multiplayer addresses, with save and delete controls.
- Provides one `Run update` action with the update URL and log in the Updates section. There is no built-in update server or default multiplayer server: set the update URL (an HTTPS folder holding a manifest, see below) and add your own servers.
- Checks the update URL on opening, every five minutes, and after changing the game folder or update URL. The bottom status reports available QuakeSpasm VR files, mods, and other files, with paths listed in Updates. Checks fetch only the manifest and compare local SHA-256 hashes and completed extraction markers; they do not download or install payloads. Network failures are displayed separately from an up-to-date result.
- Supports custom cvars and commands in the custom args box.
- Creates a default-on global `quake.cfg` beside the launcher and loads it with `-postcfg`.
- Shows the full generated command at the bottom.
- Parses edits to known command flags back into the GUI while preserving unknown custom tokens.
- Runs updates from `manifest.tsv` or `manifest.sha256`, with SHA-256 verification and safe zip extraction.
- Published builds include `QuakeSpasmLauncher.UpdateHelper`, which runs from a temporary copy so Linux and Windows launcher files can be replaced during an update.

## Global Config

The `Global cfg` toggle is enabled by default. When enabled, the launcher writes `quake.cfg` beside the launcher executable and adds `-postcfg <path-to-quake.cfg> -writepostcfg` to the generated command.

That file is the cross-mod profile used in place of each mod's `config.cfg` for persisted bindings and archived cvars. The launcher loads it with `-postcfg` and enables engine-side writes with `-writepostcfg`, so Quake saves changes directly to the global file on shutdown and before an in-process mod switch. A mod's `config.cfg` is only used to create the global file the first time; after that a newer one never replaces it. The launcher forces `r_oldwater "0"` in the profile to keep the fixed water renderer active across mod switches. It includes the previous `id1/autoexec.cfg` VR binds:

```cfg
bind "VR_RIGHT_STICK_UP" "+vr_weaponmenu"
bind "VR_RIGHT_STICK_DOWN" "vr_turn180"
```

When a player name is set in the launcher, the generated postcfg also emits Quake's `name` command. Because this is loaded through `-postcfg`, `autoexec.cfg` is no longer required for those launcher-managed defaults.

## Development

Restore and run the GUI project:

```bash
dotnet restore src/QuakeSpasmLauncher/QuakeSpasmLauncher.csproj
dotnet run --project src/QuakeSpasmLauncher/QuakeSpasmLauncher.csproj
```

Run the package-free core tests:

```bash
dotnet run --project tests/QuakeSpasmLauncher.Core.Tests/QuakeSpasmLauncher.Core.Tests.csproj --ignore-failed-sources
```

## Publish

Publishing the GUI also publishes the update helper into the same output folder. Runtime-specific publishes are single-file and self-contained, so the launcher can live directly in the game directory beside the Quake executables.

Linux:

```bash
dotnet publish src/QuakeSpasmLauncher/QuakeSpasmLauncher.csproj -c Release -r linux-x64 -o publish-linux-x64
```

Linux ARM64 (Steam Frame):

```bash
dotnet publish src/QuakeSpasmLauncher/QuakeSpasmLauncher.csproj -c Release -r linux-arm64 -o publish-linux-arm64
```

Windows:

```bash
dotnet publish src/QuakeSpasmLauncher/QuakeSpasmLauncher.csproj -c Release -r win-x64 -o publish-win-x64
```

## Update server format

The update URL is a folder served over HTTPS. It holds `manifest.tsv` (or, as a fallback, `manifest.sha256`) and the files it lists. Each `manifest.tsv` row is tab-separated:

```text
<sha256> [tab] file|extract [tab] <source path> [tab] <destination path, optional> [tab] <runtimes, optional>
```

`file` rows are copied to the destination path (the source path when left out) inside the game folder. `extract` rows are zip archives extracted into the destination folder, for example `<sha256>  extract  mods/<mod>.zip  <mod>`, with the zip holding the mod folder's contents. Every file is verified against its SHA-256 before it is installed.

`manifest.tsv` accepts an optional fifth, comma-separated target-runtime column. To publish ARM-specific records without breaking older launchers, prefix the whole five-column row with `#qsvr-runtime-v1` and a tab. Older launchers skip that row as a comment; this launcher removes the prefix and evaluates it normally.

```text
#qsvr-runtime-v1 [tab] <sha256> [tab] file [tab] linux-arm64/quakespasm-openvr [tab] quakespasm-openvr [tab] linux-arm64
#qsvr-runtime-v1 [tab] <sha256> [tab] file [tab] linux-arm64/QuakeSpasmLauncher [tab] QuakeSpasmLauncher [tab] linux-arm64
```

Entries with no fifth column remain cross-platform. For safety, a Linux ARM64 launcher skips legacy unqualified engine and launcher executable entries, shipped native runtime libraries (`libopenvr_api.so`, `libjsoncpp.so*`, and `libphonon.so*`), and Windows `.dll`/`.exe` files, so an existing x86-64 update folder cannot replace native ARM64 binaries. A `manifest.sha256` fallback also has no runtime metadata, so it likewise cannot update those ARM64-native files; use `manifest.tsv` with `linux-arm64` entries to update them.

The GUI project needs Avalonia packages from NuGet. The core library and tests do not need Avalonia packages.

## License

MIT. See `LICENSE`.
