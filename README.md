# Celeste NX

Celeste PC (1.4.0.0) with [Everest](https://github.com/EverestAPI/Everest) and PC mods, running at 60 FPS on a homebrew-enabled Nintendo Switch.

You need your own legal copy of Celeste for PC. Nothing in this repository contains game files, FMOD binaries, or Nintendo code.

> [!IMPORTANT]
> Almost all of the code in this port was written by AI, without a full human code audit. It has been tested and played on a real Nintendo Switch.
> The software is provided "as is", without warranty of any kind.

## Screenshots

| Strawberry Jam - Beginner Lobby (60 FPS) | Strawberry Jam - Grandmaster Lobby (60 FPS) |
| --- | --- |
| ![Strawberry Jam Beginner Lobby](docs/screenshots/game.jpg) | ![Strawberry Jam Grandmaster Lobby](docs/screenshots/game2.jpg) |

| Mod Details | Saves Manager (NX <-> Switch) |
| --- | --- |
| ![Mod Details](docs/screenshots/mod-details.jpg) | ![Saves Manager](docs/screenshots/saves.jpg) |

## Install

1. **Get Celeste 1.4.0.0 (PC)** from Steam or itch.io (Linux or Windows; unpack if it is a ZIP). Note: the Windows build has no loading-screen music.
2. **Run the installer** from [Releases](https://github.com/krek0/celeste-nx/releases):
   - Linux: `CelesteNX-x86_64.AppImage`
   - Windows: `CelesteNX-win-x64.exe` (standalone)
   - Select your Celeste folder (auto-detected when possible) and your Switch SD card (or an output folder).
   - Optionally check **Import PC saves** to copy `Saves/*.celeste` into `switch/celeste-nx/Saves/`.
   - Click **Build**. This creates both `switch/celeste-nx/` (**Celeste NX**) and `switch/celeste-nx-manager/` (**Celeste NX Manager**).
   - No separate FMOD download is needed: the unmodified FMOD 1.10.14 runtime libraries are bundled in the release installers with permission from Firelight Technologies.
3. **Launch on Switch**: open the Homebrew Menu in **title takeover mode** (hold `R` while launching a game, so it has full RAM, not from the Album) and start **Celeste NX** or **Celeste NX Manager**.

CLI equivalent:
```sh
celeste-nx build --game DIR --output DIR [--import-saves]
```

## Mods & Profiles

PC mods work as-is (`.zip` or folders) and can be added either on Switch via **Celeste NX Manager** or by copying them to your SD card:

| Folder on SD card | Role |
| --- | --- |
| `switch/celeste-nx/Mods/` | **Default profile**: 100% reserved for your mods (you can clear it safely at any time). |
| `switch/celeste-nx/Profiles/<name>/` | **Separate mod profiles** (e.g. `Profiles/Strawberry Jam/`): isolated mod sets so large collabs do not conflict or slow down each other. |
| `switch/celeste-nx/system/` | Internal runtime, Everest libraries, FMOD, caches, and the built-in `000-CelesteNX.zip` optimization mod (do not modify). |

- **Vanilla** runs with no user mods at all.
- `000-CelesteNX.zip` stays active automatically across all profiles.
- **Switching profiles**: choose a profile in **Celeste NX Manager**, or hold **`L`** (or tap the bottom bar) during the loading screen before mods load.
- **Saves** (`switch/celeste-nx/Saves/`) are shared across profiles, just like Everest on PC.

## Celeste NX Manager (on Switch)

Standalone homebrew (`celeste-nx-manager.nro`) installed alongside the game:

- **Your Mod Profiles**: create, switch, duplicate, clear, or delete profiles; enable, disable, or delete individual mods.
- **Mod Browser**: search and download mods directly from GameBanana / maddie480.ovh with categories, sorting, screenshots, descriptions, automatic dependencies, and multi-profile install.
- **Saves**: 2-column manager between **Celeste NX** and **Official Switch Celeste** (`01002B30028F6000`) to copy, move, backup, restore, or delete slots, with automatic backup before writing to official saves.
- **Updates**: update Celeste NX, the Manager, and Everest directly on Switch from GitHub Releases (with automatic backup/rollback and on-Switch ARM64 `crossgen2` AOT compilation when Everest changes).
- **Settings**: Dark / Light theme, music toggle, custom GitHub repo, and cache cleanup.

## Performance & Compatibility

- **60 FPS** on virtually all maps, including large collabs (tested across 385 maps, including heavy blur/fog rooms).
- **Boot time** (handheld): ~24 s from the first mod (~30 s from launch) with all 52 mods of Strawberry Jam (~21 s on Secret Santa 2024; ~1 min 10 on the very first boot of new mods).
- **Dynamic clocks**: in heavy rooms, clocks scale automatically within Nintendo's official limits (toggle in **Mod Options -> Celeste NX -> Faster console in heavy rooms**, alongside **Show FPS** and **Show CPU, RAM and GPU speed**).
- **Supported**: networking (including HTTPS), Switch on-screen keyboard for text prompts, and touchscreen as mouse.
- **Not supported**: mods that require a Windows `.exe` or their own native x86/Windows DLL.

## Build from Source

To build Celeste NX and the desktop installers yourself from this repository:

- **Host environment**: Linux x86-64 with **Docker**, **Git**, and **Python 3.12+** (~25 GB of free disk space).
- **Celeste 1.4.0.0 (PC)**: your own copy (Steam or itch.io, unpacked).
- **FMOD Studio API 1.10.14 for Android**: download `fmodstudioapi11014android.tar.gz` from [fmod.com](https://www.fmod.com/download) (free account). Other versions do not work. Required at build time for the FMOD SDK headers (used to compile `host/`) and to bundle the runtime `.so` libraries into the installer; neither the SDK nor the `.so` files are stored in Git.

```sh
python3 build.py --fmod-android fmodstudioapi11014android.tar.gz --game /path/to/Celeste
```

This produces `artifacts/build/CelesteNX-x86_64.AppImage` and `artifacts/build/sd/`. To also package the Switch OTA archive and standalone Windows `.exe`, run `python3 tools/make-release.py --windows`. See [docs/BUILDING.md](docs/BUILDING.md) for build stages and details.

## Repository

| Path | Description |
| --- | --- |
| `build.py`, `eng/`, `sources.lock.json`, `patches/` | Full reproducible build from pinned upstream sources ([docs/BUILDING.md](docs/BUILDING.md)) |
| `app/` | Desktop installer GUI & CLI (Linux AppImage and standalone Windows `.exe`) |
| `host/`, `native/` | Switch runtime host (`celeste-nx.nro`) and native libraries ([host/README.md](host/README.md)) |
| `manager/` | Standalone **Celeste NX Manager** homebrew (`celeste-nx-manager.nro`) |
| `src/CelesteNX` | Built-in Switch optimization, HUD, and update-notice mod (`000-CelesteNX.zip`) |
| `src/SwitchUpdater` | On-Switch Everest updater (`MiniInstaller` + managed `crossgen2` ARM64 AOT) |
| `tests/`, `tools/` | PC verification suite ([docs/TESTING.md](docs/TESTING.md)) and helper scripts |
| [docs/PERFORMANCE.md](docs/PERFORMANCE.md) | Optimization notes and benchmarks |

Based on [Celeste-Switch](https://github.com/pixelomer/Celeste-Switch) and its .NET runtime for Switch. Audio powered by **FMOD Studio** by **Firelight Technologies Pty Ltd**. Uses CoreCLR, Everest, MonoMod, FNA, FNA3D, SDL, Mesa, Lua, and libnx; see [THIRD_PARTY.md](THIRD_PARTY.md).
