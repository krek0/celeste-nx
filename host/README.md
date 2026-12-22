# The program of the console

`celeste-nx.nro` holds the .NET runtime, the native libraries and what is in this folder. It starts `Celeste.dll` from
`/switch/celeste-nx`, which is also where the content, the saves and the mods are.

| | |
|---|---|
| `imports.c` | starts everything: folders, settings of .NET, the names that C# asks for |
| `loading.c`, `music.c` | the loading screen: `loading.bin` and `loading-music.raw`, made by the application |
| `bootcache.c` | every file of the card goes through it: groups the small reads, reads the files of the last start ahead, closes the idle ones past 320 |
| `packed.c` | reads the sound banks of the mods inside their archives |
| `shaders.c` | keeps on the card what the graphics driver made of each effect (`shaders.idx`, `shaders.bin`) |
| `video.c` | the videos (Ogg Theora) of FNA and of the mods |
| `clocks.c` | speeds of the console, within Nintendo's own |
| `network.c` | starts the network of the console when .NET first asks for a socket or a name |
| `tls.c` | connections with `https`, for `System.Net.Security` (`SslStreamPal.Libnx.cs`), with mbed TLS and the certificates that `build.py` puts in the program |
| `sprites.c`, `gpumemory.c`, `memory.c`, `ahead.c`, `fastmath.c` | faster native code: see [PERFORMANCE.md](../docs/PERFORMANCE.md) |
| `unattended.c` | starts again when Everest asks for it, and measurements: nothing without the files that `tools/console` sends |
| `build.py` | compiles and links it all, called by the `host` stage of the build |

C# finds these functions with `[DllImport("__Internal")]`. A name must also be in the list of `imports.c`.

`imports.c` also answers for the libraries that are inside the program, whatever the mod calls them (`SDL2`, `SDL2.dll`, `libSDL2-2.0.so.0`). For any other one, the mod gets the
`DllNotFoundException` of a computer that does not have it, and `log.txt` names both. `tests/natives` lists every native function that the game and a folder of mods ask for.

## Files next to the game

- `dotnet-env.txt`: settings for measurements, one `NAME=VALUE` per line, with names that start with `DOTNET_`, `CELESTE64_` or `FNA3D_`. Normally empty or absent.
- `host-stdout.txt`, `host-stderr.txt`, `host-probe.txt`, `log.txt`, `errorLog.txt`: what to read when something fails.
  `CELESTE64_TRACE_FILES=1` adds each file that .NET opens, and is slow. `CELESTE64_MESA_STATS=1` adds the work of the graphics driver.
  `CELESTE64_SHADER_CHECK=1` translates each effect that was kept once more, and says whether both are the same.
- `loading-times.txt`, `boot-list.txt`, `shaders.idx`, `shaders.bin`, `Mods/Cache`: remembered from the last start. They can be deleted.

## Limits

- It needs all the memory of an application: 1536 MB for C#, the rest for the graphics and the sound. The album does not have it.
- The music of the loading screen and FAudio use the same output, which has one user at a time: FAudio stays silent until that music ends (`SDL_switchaudio.c`).
- The sound uses the Android library of FMOD, through the loader of `native/fmod`. It never leaves memory before the end.
- `https` is TLS 1.2, for clients only. .NET has no certificates here: a mod that wants to see the one of a site gets `null`, and what is wrong with it. IPv4 only.
- No other native library can be loaded (SDL2, FNA3D, FAudio, Lua, Theorafile and FMOD are inside), no other program started, and there is no shared memory.
