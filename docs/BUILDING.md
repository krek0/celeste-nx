# Building

Linux x86-64 with Docker, Git and Python 3.12. The rest is in the container, from images pinned by their hash. About 25 GB of disk.

```sh
python3 build.py --fmod-android fmodstudioapi11014android.tar.gz --game celeste
```

It gives:

- `artifacts/build/CelesteNX-x86_64.AppImage`: the application, with the engine (and bundled unmodified FMOD 1.10.14 runtime `.so` libraries) in it. It holds nothing of the game. `artifacts/build/celeste-nx` is the same, as a folder.
- `artifacts/build/sd`: the files for the SD card, made by this application from this game.

The first build compiles .NET, its libraries and ICU: it is long. The next ones only do again what changed.

## Stages

`--until STAGE` stops early, `--redo STAGE` forgets that one was done. Each keeps a hash of what it read and gave in `artifacts/build/stages.json`.

| Stage | |
|---|---|
| `runtime` | .NET 10 for the console, its libraries, and the code generator that prepares files for it on a PC |
| `fna`, `everest` | FNA; Everest and its installer |
| `sdl`, `fna3d`, `mesa`, `lua` | the native libraries |
| `fmod` | the loader for the Android library of FMOD |
| `host` | the program of the console |
| `app` | the application |
| `engine` | what goes with it: Everest, the runtime ready for the console, the compiler, the program, and the FMOD runtime `.so` files |
| `game` | the game patched by Everest, to compile the mod against it |
| `mod` | the built-in mod, and the one that drives the measurements |
| `sd` | the files for the card |
| `package` | the AppImage |

## Changing the sources of another project

`sources.lock.json` names the exact commit of each project and `patches/` holds our changes, one file for each. `eng/sources.py` puts
the sources in `artifacts/build/sources`, with our changes as one commit.

Edit the files there. The next build writes the changes to `patches/`. If a patch changed instead, for example after a `git pull`,
the sources follow it. If both changed, the build stops and says so. Use `python3 -B eng/sources.py artifacts/build/sources --check` in the
builder to check an existing set of sources. A change of revision requires a fresh checkout. The build checks the base commit before syncing edits.

## Taking a new version of Everest

First build any pending edits into the patches. Move `artifacts/build/sources/Everest` aside, including its copy of MonoMod.
Change the revision in `sources.lock.json` and check whether Everest moved MonoMod. Keep the port of MonoMod in sync with that revision.
Build with `--until everest`. A patch that needs work stops the build and the message points to the conflict. Update `VersionString` in
`artifacts/build/sources/Everest/Celeste.Mod.mm/Mod/Everest/Everest.cs`. Build the card, run the checks in [TESTING.md](TESTING.md)
and verify the version and the loaded modules in a console log.

## Rules

- `patches/`, `host/` and `src/` hold original work only. Never commit files of the game, FMOD, Nintendo, or anything decompiled.
- The game is version 1.4.0.0, FNA kind, with FMOD 1.10.14. Neither FMOD 1.10.20 nor FMOD 2 can replace it.
- The runtime, its base library and the prepared files go together: a file prepared for another build is refused or, worse, wrong.
- Everest's methods that mods often hook keep their shape. A shortcut must see the hooks of others and step aside.
