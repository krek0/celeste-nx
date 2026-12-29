# What makes it fast

Measured on a console in the hands, at its usual 1020 MHz, with the 52 mods of Strawberry Jam.

| | First version | Now |
|---|---|---|
| Title, counted from the first mod | 156 s | 24 s (30 s from the launch) |
| Beginner lobby, loading | 39 s | 7 s |
| Expert lobby, loading | | 3.9 s |
| Beginner lobby | 7 frames per second | 60 |
| Expert lobby | | 46, and 60 with the automatic speed |
| Hydro, the heaviest room | 10 | 45, and 60 with the automatic speed |

## What pays

**Files compiled ahead of time.** crossgen2 with a code generator that knows the console (`LIBNX_AOT_POLLS`: long loops let the garbage collector
stop them). The game and FNA are compiled without inlining, or a hook on a small method would be missed by its callers. Mods are
not prepared: Everest rewrites each new one once, on the console, in 0.6 s on average. The first start with 52 new mods takes 1 min 10, the next ones about 30 s from launch (24 s from the first mod).
It was 3 min 36: for each mod, Everest made the same assembly of rules again (now made once, only its number changes) and wrote the result in
thousands of small pieces (now in one). The files of the game are the same bytes on every computer (`app/Stable.cs`): an update that does not
change Everest keeps this work.

**The SD card.** Everest opened the ZIP of 27,797 files again for each library it could not find. Archives stay open and shared, small reads
are grouped (`host/bootcache.c`), logs are written in the background, sizes of images are remembered (`StartupIndex`).
Two threads read the files of the last start before the game asks for them. Archives over 24 MB were left out: the game read them itself, in 1,800 places on the first start with Secret Santa 2024.
Those places are now in the list too (`boot-list.txt`, lines with a `+`): 200 pieces, 37 MB, read ahead, and 15 to 46 places left for the game. A file whose size is known is opened on the card only when it is read (300 of them).
On a card that answers normally the title comes after 21.4 to 21.6 s instead of 22 to 23. It is meant for the starts where each access takes 70 ms instead of 5 (41 to 50 s, about one in five): 320 accesses
of the main thread took 27 s there. None of these has come since, so that gain is not measured. `tests/files` plays it with files that changed between two starts.

**One lock for each file, not one for all of them.** The runtime has no read at a place on this console: it moves the position of the file, reads, and puts it back. One lock covered this for every file,
so the threads that open images waited for each other, and the main thread waited for them to move in a small file or to write a line of the log: 9 s in 200 s of play, up to 1.8 s in one go.
Each file has its own lock now (`pal_io_libnx.h`), and a read at a place needs none (`HostReadAt`). In Secret Santa 2026 the slowest map, 3-Storm, loads in 2.6 s instead of 10.9, and its first room has 49
frames per second instead of 11. `tests/files` reads the same files from four threads at once.

**Other cores.** Rooms, texts, sounds and images are read in parallel (`MapReader`, `SwitchTextures`), the graphics driver runs on its own thread
(`patches/mesa.patch`), and it is that thread that computes the corners of the pictures (`host/sprites.c`).

**Memory.** The images of the mods are opened when they are first drawn. Everest leaves that off (`LazyLoading`), and a new installation with a large collab then
ran out of memory while it loaded. It is always on here, whatever the settings say.
Some maps then name all their images to load them ahead: 994 MB for one map of the Crossover Collab. Only the small ones that fit are loaded ahead (`SwitchTextures`), the others when they are first
drawn. When little is left, the images of the other maps go, then those that were not drawn for ten seconds.
The allocator of the system puts large and small pieces side by side. After six maps of the Crossover Collab, 491 MB were free in 180,000 pieces and the largest had 12.6 MB: images were left out,
and once a thread did not get its stack, which stopped the game. Pieces of 1 MB and more now have their own zone, at the other end of the memory (`host/memory.c`). The same reservations played again:
221 refused before, none after, with the same memory. What is left is also known at once: counting it went through every free piece, 25 ms before each new image, 11 s in ten maps.
`tests/memory` checks the zone with four threads.
Every backdrop of a map is visible until its first update, and the first picture comes before: all of them are loaded, for a picture that is black. One map of Secret Santa 2026 has 360 of them, 301 MB,
and the driver of the graphics chip was refused a buffer, which it does not check: the game stopped. When they do not fit, those of the other rooms now wait until they are seen (`SwitchTextures.FirstPicture`).
Without room for the next image, whatever is not on the screen goes, however recent it is. The buffers of the chip may take the 32 MB that images are refused (`host/gpumemory.c`).

**Sounds of the mods.** Everest unpacks them once on the card: two and a half minutes for the 1.5 GB of Secret Santa 2026, and the same room a second time. They are now read
inside the archives (`host/packed.c`, `SwitchBanks`). FMOD opens `Mods/a.zip/Audio/b.bank` like any file. Unpacking only goes forward, so a place to start again from is kept
every 4 MB of a bank as it is read. A bank that this code does not understand is still copied, in pieces of 4 MB in a file made at its size: a write that makes a file longer takes up to 20 ms, large or small.

**Files that stay open.** The runtime never closes a program, Everest keeps the archive and the programs of each mod open, and the console refuses to create a file when about 494 are open.
With 136 mods nothing could be saved any more, and half of the mods did not load. Past 320, the files that were used least recently are closed on the card and opened again when they are read (`host/bootcache.c`).
The content that these files kept in memory since the start goes at the same time: 142 to 341 MB. `tests/files` plays it with 900 files, four threads and a card that refuses like the real one.

**Images that every map draws.** A mod of Secret Santa 2024 draws a PNG of 2.2 MB in all of them, and CollabUtils2 unloads the images of a map when the next one is created: 325 to 420 ms of stop, 0.4 s after the map
appeared, in 14 of the first 17 maps. Maps that were visited have their list; the others now get what the last new maps asked for (`SwitchTextures.Common`, file `common.txt`). An image of the map before that the next one
is known to draw is put aside when it is unloaded, and given back at its first drawing (`SwitchTextures.Keep`): from the third new map on, no stop in four maps out of four, and 421 to 141 ms in the fifth. For the mods it is unloaded all the same.

**A picture inside another.** Everest copies one picture of an atlas by reading the whole atlas: 64 MB in one piece, which is refused when the memory is nearly full, and then the map does not open.
Only the part that is asked for is read (`ContentExtensions`, `OPENGL_GetTextureData2D`).

**Videos.** The game asks for a picture of a video when it has to show it, and waits while it is decoded: 22 frames per second in a room with a video of 1280x720. The next two are now made
on the other cores (`host/video.c`). Four maps of Secret Santa 2026: 56 then 60 frames per second, 57 then 60, 38 then 49, 22 then 59. `tests/run.py video=FOLDER` compares pictures, sound and end with the plain library.

**Startup and map loading fast paths.** Measured on Switch with Strawberry Jam (52 mods, 159 maps, 3,522 rooms, 549,431 entities): warm boot from the first mod to the title dropped from 27.2 s to 23.7 s (`DONE LOADING`: 15.6 s to 13.2 s; `GFX LOAD`: 2.80 s to 1.99 s; `DIALOG LOAD`: 3.44 s to 2.36 s; `LEVELS LOAD`: 8.68 s to 6.44 s; `Hooks applied`: 2.15 s to 1.71 s; boot GC pauses: 3.7 s to 2.7 s; boot allocations: 2,013 MB to 1,777 MB), and first-entry `4-Expert` loading dropped from 4.4 s to 3.9 s (`Extended Variant Mode` hook registration from 691 ms to 475 ms).
- `Everest.Content.TryAdd` and `TryGet<T>` (`patches/everest.patch`): replaced O(M) `Children.IndexOf(null)` linear scans on newly added directory entries with O(1) append, eliminated per-entry `Split`/extension allocations with span checks, added a lock-free `.meta` base-path index for `ModAsset.TryGetMeta`/`GetSharedMeta` (skipping 44,109 missing `.meta` lookups during `GFX LOAD`), and added a zero-allocation fast path in `TryGet<T>` for normalized paths.
- `Everest.Loader` and `Everest.cs`: pre-opens mod `.zip` archives and reads `everest.yaml`/`.everestignore` on worker threads in `LoadAuto` while preserving exact alphabetical load order (`55/55` hits, `0 ms` wait); resolves `GetHookOwner` directly from `DetourInfo.Entry`/`ILHookInfo.ManipulatorMethod` instead of unwinding `new StackTrace()` on 2,000+ hooks, and defers `_DetourLog` formatting until `LogDetours` is called; guards `ProcessAssembly` attribute queries with `IsClass` + `IsDefined(..., false)` and replaces reflection `ConstructorInfo.Invoke` / `MethodInfo.Invoke` in `EntityLoaders` with lazily compiled `DynamicMethod` factories.
- `MapDataFixup`, `CoreMapDataProcessor`, `AreaData`, `BinaryPacker`, `LevelData`, `SwitchValues`, `MapData`: fixed `MapDataFixup` indexing (which was previously disabled on every map because `CoreMapDataProcessor` overrides `Run`), added per-room `RunEntities` dispatch (`fixup` dropped from >1.74 s to 0.65 s), made `AreaData.Load` deduplication and mode merging O(N) with cached `ParseName` tuples, skipped redundant `ToLowerInvariant()` + second dictionary lookups on lowercase misses in `BinaryPacker.Element`, checked `StrawberryRegistry.TrackableContains(name)` before `AttrBool("moon")`, added a 1,024-entry lock-free `[ThreadStatic]` direct-mapped cache + flat array comparison in `SwitchValues.Share`, a 256-entry reference cache for `LevelData.Intern`, direct numeric unboxing in `CreateEntityData`, and LPT (longest-processing-time-first) room scheduling in `MapData.BuildLevels` (Graham, *SIAM J. Appl. Math.* 1969).
- `StartupIndex`, `MapReader`, `HotMethods`: replaced `FieldInfo.GetValue`/`SetValue` reflection in `StartupIndex.Preload` (44,109 calls) with compiled `DynamicMethod` accessors and a thread-local archive cache; lowered `MapReader` lookahead buffer to 12 MB with `ArrayPool<byte>` / zero-copy `MemoryStream` reads; paused `HotMethods` background JIT and deferred its SD card writes during `LevelLoader` so map transitions do not stall on SD writes. `tests/hooks` (`LoadingFastPathsTest`) and `tests/dictionary` verify all fast paths on PC.

**The garbage collector.** Server mode with three heaps, regions of 1 MB: with larger ones, a full collection stopped the game for more than a second.
`GentleCollect` chooses when: behind a loading screen, not just after it. Dictionaries with the same content share it (277 MB less at the title).
.NET measured how full its memory was by the highest place ever used, not by what is used: after a large map it saw 97 % with a third of it free, and a small
collection at a death could become a full one that stops the game for 0.5 s. It now counts what is really taken (`patches/coreclr.patch`).

**Doing nothing for what does nothing.** Lists of the objects that have something to do (`BusyEntities`, including `SkinModHelperPlus` compatibility via `LegacyHook.HookAssemblies`), far triggers and colliders skipped before any test
(`TriggerCheck`), pictures out of the screen dropped before any computation (FNA), blocks that did not change left alone (`Untouched`).
Each of these looks at the hooks of the mods and turns itself off when one of them needs the plain code.
- **2D uniform spatial grid (Compressed Sparse Row)** in `TriggerCheck` (Teschner et al., *VMV* 2003; Ericson, *Real-Time Collision Detection*, ch. 7, 2004): reduces O(N) per-update scans of up to 1,666 triggers (1.12 ms/update on Expert lobby) and 1,726 `PlayerCollider` components (0.58 ms/update on Hydro) to O(1) 128x128 px cell lookups (-86 % trigger checks, -90 % `PlayerCollider` checks), preserving exact list order and multi-round re-evaluation when a callback moves the player. `tests/hooks` checks randomized static and moving triggers and colliders against brute force.
- **View-frustum CPU culling** (Clark, *CACM* 1976): `BusyEntities` and `ComponentList.Render` skip off-screen `Decal`, pure `Image`/`Sprite` entities, `Spikes` (0.95 ms/frame on Hydro for 1,312 spikes), `HangingLamp` (0.66 ms/frame on Expert lobby), and `Image`/`Sprite` components using `SpriteBatch.TryGetViewBoundsEXT`; `LightingCull` filters `LightOcclude`/`EffectCutout` against the dirty-light union AABB and culls off-screen `BloomPoint`s; `CullHelper.IsRectangleVisible` caches camera bounds; `ReflectionTentacles` checks visibility before returning cached vertices and culls individual off-screen tentacles inside `UpdateVertices` (1.30 ms/frame on Hydro); `OffscreenEntities.cs` skips `DustEdges.BeforeRender` when no `DustEdge` is in view, skips idle off-screen `FloatingDebris.Update`, and skips off-screen `WallBooster` visual sprite updates while keeping `idleSfx`. `tests/hooks` checks randomized camera/entity bounds (`CullHelperCacheTest`, `OffscreenEntitiesTest`).
- **64-bit type-hierarchy Bloom filter** on `ComponentList.Get<T>()` (Bloom, *CACM* 1970) in `TypeLookup.cs` / `ComponentList.cs`: rejects negative `Get<T>()` lookups in O(1) without scanning the component list.
- Together (measured on Switch locked at 1020/307/1331 MHz with Strawberry Jam + SkinModHelperPlus): `4-Expert lobby1` went from 21.8 fps (935/1000 late) to 35.5 fps avg (steady 43.6-45.8 fps, 500/1000 late), and `f3_01-Hydro` from 31.5 fps (min 23, max frame 81 ms, 819/1000 late) to 44.9 fps avg (min 38, peaks 48.4 fps, 323/1000 late). With adaptive clocks (`FasterInHeavyRooms: true`), `f3_01-Hydro` holds 59.9-60.0 fps even at 1428/307/1600 MHz (13.6-14.4 ms total CPU at 1581 MHz, 0/901 late), and `4-Expert lobby1` reaches 59.2-60.5 fps steady (avg 55.5-55.9 fps, max frame 52-84 ms vs 92 ms before).

**Hooks.** MonoMod applies the hooks of all the mods on a method at once instead of each time one is added (`LoadGroup`, `GroupedHooks`), and calls are direct.
With 136 mods, most of the time to enter a map was still there. There are now four such moments: the start of the loading, just before the first room is made, its end, and the exit of a map (including `LevelExit.Begin` and `OverworldLoader` construction, which cut the menu-return freeze on Secret Santa 2024 from 1.72-1.75 s to 0.95 s).
What only runs once somebody plays, the update of the player first, waits for the last of them. `tests/hooks` adds and removes hooks at random in these groups.
Mods take their hooks off when a map is left and put the same ones back in the next. When the code that comes out is exactly the one of a method that was made before, that method is used again
(`DetourManager.Kept.cs`): the same instructions, and the same functions on the same objects. Six are kept for each method, and only the last one of those that differ by the objects they hold.
Back in a lobby of Secret Santa 2024, 9 methods of 12 are known: 16 ms instead of 114. A map that is entered for the first time gains nothing.
The compiler of .NET went through the list of the jumps to a block again for each one it moved: with a method of 4,000 blocks that so many mods have changed, a quarter of its time.
It starts again from the last place (`fgflow.cpp`, in `patches/coreclr.patch`), and the 199 files compiled ahead are the same, byte for byte.
The descriptions of the sprites of all the mods are put together once, not for each map (`SpriteBank`): 0.5 s.
`Atlas.GetAtlasSubtexturesAt` also keeps an 8-entry lock-free cache for repeated frame lookups (`ResetCaches` and `Ingest` invalidate it): when a mod repeats the same frame many times in `Sprites.xml` (such as `9*999999` in Breeze Contest), loading drops from 15.6, 15.2 and 12.6 s to 8.0, 8.2 and 5.4 s. `tests/hooks` checks 550,000 lookups and invalidation after `ResetCaches`.

**Water.** The surface of a lake works out the height of every point of the room, and goes through every ripple for each: half of the main thread in a room with a lake of 4,000 pixels. The points
that the camera does not see are left out, and so are the ripples too far to count. `tests/water` compares what is on the screen, and every height that a mod asks for, with the plain game.

**What the driver makes of the effects.** The driver of the graphics chip turned each effect of the game and of the mods into code of the chip again at each start, the first time it was used: 0.1 to 0.2 s in the
first picture of a map. The result is now kept on the card (`host/shaders.c`, `shaders.idx` and `shaders.bin` in the folder of the game) and read back: 30 effects in 2 ms. A new version of the driver starts a new file,
and a damaged line is made again. `tests/shaders` plays it with damaged bytes, cut files, a full card and lost power; on the console, `CELESTE64_SHADER_CHECK=1` makes each one again and compares.

**Saving.** Each save wrote two files for each mod, 130 with these mods, 50 ms each, and the game waits for them before it leaves a map. A file that already holds the same is left alone (`SwitchSaves.Same`).

**Mountains of mods.** The images of a mountain (3 of them, 18 MB once decoded) were opened when it was first drawn: the menu stopped for 0.6 to 0.8 s at each new lobby.
They are now opened on the other cores from the start of the fade to black that Everest already does between two mountains (`SwitchMountain`): longest picture 35 ms, and the new mountain is there 0.3 to 0.4 s earlier.

**Every stop on the way of a player.** An average hides a stop of half a second in a menu. The `journey` step of `SwitchPilot` goes from the title to a map and back
as a player does, and lists each picture that took more than 25 ms. What it showed, all in the engine:
- Large images (the font, the save slots, the journal) were sent to the graphics chip in one go, 5 ms per MB: now by strips of 1 MB per picture (`SwitchStrips`), and the images of the menus are opened behind the loading screen.
- Opening a save: the files of the mods are read while the player chooses (`SwitchSaves`). The first save in a map compiled 0.3 s of code: everything is written once in the menus, in memory, and thrown away.
- Each new thread wrote a line in the log and waited for the SD card, up to 0.3 s: the lines stay in memory and are written four times a second, also when the game stops by itself.
  A card that has just received a lot (mods, a long measurement) takes up to half a second for each small write, for a minute, and all that is read waits behind it: the title came after 43 to 50 s instead of 22.
  The slower a write was, the longer the next lines now wait, 5 s at most (`LogWriter`, `log_thread` in `host/bootcache.c`).
- On a television, a page of options over the mountain was a little too much for the graphics chip: the mountain is drawn every other picture there (`MountainPace`).
- Threads that open images took the archive of a mod again and again before the game itself, which only needed a small file: the game goes first (`SynchronizedZipEntryStream`).

**Known methods.** The methods that were used the most in the last game are fully compiled in the menus (`HotMethods`): a lobby starts at 41 frames per second instead of 28.
The ones called for the first time wait too: the first death needs several hundred of them at once. They are noted while playing and prepared in the menus of
the next launch, in 1.4 s. In a small room the stop at the first death went from 129 to 54 to 60 ms, and the first map loads in 1.2 s instead of 2.1.
What the mods added to the game is prepared too, even if it was never called (`HookedMethods`): 4,500 methods in 5 s, in the menus, after the ones that were noted. Without it a
first jump or dash stops the game several times for 40 to 75 ms, the first time a mod is used.
Code just compiled was also looked up in long lists each time it was made visible to the processor: 1.5 s over a session of a few maps, 0.3 s with a table.

**After a death.** The curtain closes for half a second, then the game throws the room away and makes it again on a black screen. That is nothing in a room of the
game, but a lobby has 2,000 to 3,400 objects: the screen stayed black for 0.7 to 1.6 s. Now the work starts while the curtain closes (`RoomRestart`): the curtain and
what is left of the player go on moving over a still picture of the room, one picture between two objects when it is due, and the room is ready about when the
curtain is closed. Only `Level.Reload` behind a curtain is concerned, in rooms that take more than 70 ms. The work itself is shorter too:
- Strawberry Jam looks for its credits in the list of new objects, again for each new object of a lobby: 0.13 to 0.64 s. `OfType<T>().FirstOrDefault()` now looks up
  each type once instead of each object (`System.Linq`).
- `ToLower`, `ToUpper` and the comparison of names do not use the tables of Unicode for plain letters (`System.Private.CoreLib`).
- The name of a decal goes through its regular expression once, not at each restart (`DecalNames`).
- The list of all types of all mods is made once (`FakeAssembly.GetTypes`).

**The graphics chip.** In the hands it has 307 MHz, and some mods ask it for a lot. Measured with the 75 mods of the Crossover Collab, without a higher speed:
- FNA said that the picture was a window, and DBBHelper then worked in 1922x1082 for a screen of 1280x720. The game now has the size of the screen in the hands and in the dock, and says so.
- Going from one picture to another copies the whole of it, five or six times for each one shown, often from a picture that nothing changed or into one that is thrown away. `TargetContents` (FNA) knows
  what each picture holds and skips the copies that change nothing. `tests/targets` compares random drawing with and without it.
- DBBHelper draws in pictures of 1602x902 and shows 1280x720 of them: a third of each is never seen. `TargetContents` also notes which part of a target was read after each drawing, and draws only that part
  the next time. It starts after the same need was seen for 30 pictures, keeps two counts for the mods that swap two targets, and goes back to the whole target as soon as more is read.
- The texts and the interface are drawn in two pictures of 1922x1082, nearly empty, and both were copied to the whole screen in every map. `TargetContents` notes where something was drawn since a large
  target was cleared, and stops the copy around that part. An empty one is not copied. This also applies to batches of sparse render-target layers drawn in one `SpriteBatch` (`SpriteBatch.DrawLayer`), each clipped to its drawn part: `bosssauce intro1` (Secret Santa 2024, 13 stacked 720p text layers) went from 51.9 frames per second (132 late frames at 460/1600 MHz) to 60.0 (0 of 961 late, at 307/1331 MHz). `tests/targets` checks 80 mixed batches with user scissors and empty layers against the plain draw.
- Fog, clouds and water are computed by formulas of 700 to 1,700 operations for each pixel, for something soft. The effects of the mods are cut in two when they are first drawn (`FNA3D_SplitShader.c`):
  the part that reads no image is drawn in a smaller picture, and the rest, which reads the masks and the game itself, for every pixel. How much smaller, from 2 to 8 times, is chosen by computing both
  in places spread over the screen: the largest reduction that changes no color by more than 3 of 255, and the whole formula when there is none. The places move, and it is looked at again while the
  effect is drawn. `tests/split` does it for every effect of a folder of mods.
  - A fog drawn into a target of its own, then shown through its alpha of 0.15, is judged by what is left of the difference on the screen.
  - There are two places to cut: after everything that reads no image, or right after the last loop. The second keeps sharp edges at full size and is used when it allows a smaller picture.
  - Fine grain with sharp edges passes at no size. It is then drawn in a half or a third with a looser rule: edges stay where they are, single points of the grain differ. In the pack this is 3 rooms.
  - What moves is drawn in advance: a small picture for now, one for 2, 4 or 8 pictures later, and those between are a mix of the two. The settings of the effect tell how far between them it is.
    How far apart is chosen by looking, as above; a fog that moves fast is drawn each time. The small pictures have a tenth more on each side: a fog that covers a room is seen from a camera that moves,
    and what counts is that each point of the screen shows the same place, not that the corners are the same. On the console 63 to 69 % of the small pictures are saved.
    A10 QUARRY 32 to 41 frames per second, Collisionrefresh 36 to 46, nothing in suffering, where the fog is too fast.
  - The size is chosen without waiting for the chip: one try for each picture shown, its answer read three pictures later, a quarter in the meantime. Answers are read when a picture begins: the driver
    first finishes all that it was given, and in the middle of a picture that was 0.5 ms of the main thread. Waiting for them stopped the first pictures of A10 QUARRY for 0.74 s, now 0.4.
- An effect with a loop inside a loop, or whose loops turn a fixed number of times, was not understood and drawn whole. The northern lights of cloudsbelow (Secret Santa 2026) take 36,000 operations for each
  pixel, twice in each picture: 28 ms. They are now drawn in half the size, one picture out of 4, like the fogs.
- A mod with several layers of fog draws each one into a picture of its own, multiplies it by masks and adds them up: every step went over 1602x902 points for something that the fog itself had in 200x113.
  A target of at least 640x360 that is filled in the same way for 6 pictures in a row (same effects, textures, blending) is compared with itself at a quarter, a third and a half, in 5 places, with the
  same limit of 3 of 255, then kept at that size (`FNA3D_Driver_OpenGL_soft.h`). It is whole again before any other drawing, copy or read of its data, and it is looked at again every 8 pictures.
  The three heavy rooms of Brutal_Orchestra went from 41, 43 and 45 frames per second to 60, at 1020 MHz. Side by side, the user sees the difference "very slightly, when told": it is always on, without a
  setting. `tests/soft` compares 13 cases with the whole pictures, and refuses one done badly on purpose.
- A blur that reads the image at 10 to 60 places taken at random around each point (GrainyBlur of DBBHelper) is recognized by its form (`SplitShader_FewReads`). When it reaches one point at most, 4 reads
  give the exact mean of what it would read, and one random step gives the same grain: 7.0 ms, then 3.6. Any other radius, size or filter keeps the original.
  a_Tenebris 53 to 60 frames per second, a07 51 to 59. `tests/split` compares the mean and the strength of the grain.
- Other blur loops that sample the source image inside a loop (`DirectionalBlur`, `RadialBlur`, `BokehBlur`, `IrisBlur`, `TiltShiftBlur` and similar mod blurs, marked `readsImage` in `FNA3D_SplitShader.c`)
  are split the same way while keeping non-loop mask/source reads at full resolution. Before the small pass, `Split_DrawSmall` downscales `textures[0]` to the small picture size via `glBlitFramebuffer(..., GL_LINEAR)`
  so the loop stays cache-local on Tegra X1 (without downscaling the source, sampling a 5.8 MB 1602x902 texture at stride 3 thrashed L1/L2 and stayed at 17.06 ms), and linear-accumulation blur loops with at least
  16 iterations step by `ps_stride` (up to `min(scale, 3)`) in the small pass. On Secret Santa 2026 `2-Medium/tart`, `DirectionalBlur` dropped from 17.51 ms to 5.27 ms (`1/3 of 1602x902`), and GPU time from
  28.5 ms to 16.8-18.4 ms (including the 3.9 ms `bits & bolts` intro postcard + video). `tests/run.py split=../mods-santa2026` passes 1,848 OpenGL and 1,848 OpenGL ES pictures with 0 errors.

**Looking for an object by its type.** Mods ask for the first object of a type, or all of them, many times for each picture (`EntityList.FindFirst`, `FindAll`), and the game went through the whole room.
`EntityKinds` (Everest) keeps which types are there as long as the list does not change: 1 microsecond instead of 55 to 73 with 2,346 objects. It was 15 % of the main thread in pointside f03, which
went from 38 to 47 frames per second with this and the fog. `tests/hooks` compares it with the plain search.

**Large rooms, again.** pointside f03 has 2,346 objects, and its map 32,000. What was read again for each picture went from the memory each time.
- Half of the objects have nothing to draw (`BusyEntities`), but a component added to one of them made the whole list again, for each picture: 0.4 ms. Only what changed is looked at now.
- The interface is drawn by going through all the objects for the few that have its tag, two or three times: 0.4 ms. Their tags are kept, and a change of tag is seen at once. The lists by tag of the game cannot
  be used: an object that gets its tag before it joins the scene is not in them. `tests/hooks` compares 5,000 lists with the plain rule.
- The descriptions of the objects of a map (`EntityData`) are made side by side in memory: XaphanHelper reads all those of a map for each picture, 2.4 ms then 1.0 to 1.5.

**The speeds of the console, only where they are missing.** `RoomSpeed` measures and asks, `SpeedChooser` chooses the lowest speed that is enough.
The work of a picture has a part that follows the processor and one that does not. Two speeds in the same room give both, and the time at any other speed is then computed.
This is the model of Lo, Song and Suh (MICRO 2015), without their prediction of each job: here the next pictures are supposed to look like the last ones.
The work is the time when the processor really runs for the main thread (`CelesteRunningTime`): if it is long, a faster one helps. Before, the rule was to
give up when a higher speed did not make the pictures shorter. Somebody who runs is already in a heavier place by then: in the beginner lobby the game stayed at the
usual speed, at 35 to 50 frames per second, and it was 60 for somebody standing still. Running there for 25 seconds: 197 late pictures, then 22; 52 frames per second, then 59.5.

| Processor / memory, MHz | Expert lobby | | xlibiza | Hydro | |
|---|---|---|---|---|---|
| 1020 / 1331, usual | 46 fps | 2.50 W | 58 fps | 40 fps | 2.57 W |
| 1020 / 1600 | 51 | 2.51 | 60 | 46 | 2.73 |
| 1122 / 1600 | 57 | 2.56 | | 49 | 2.85 |
| 1224 / 1600 | 60 | 2.72 | 60 | 53 | 2.98 |
| 1326 / 1600 | 60 | 2.86 | | 56 | 2.88 |
| 1428 / 1600 | 60 | 2.89 | 60 | 58 | 3.13 |
| 1581 / 1600 | 60 | 3.09 | | 60 | 3.23 |

Watts: what the battery gives to the whole console, unplugged, screen dimmed, 10 seconds each, within 0.1 W or so.
A faster graphics chip (460 instead of 307) gives nothing and costs nothing that can be seen there: the processor is what is missing.

The rooms with fog are the other way round: the processor waits. The console says how busy the chip was (`CelesteChipLoad`), and `ChipChooser` goes up only then: 384, 460, then the memory at 1600.
It stops at the first step that is enough and comes back down in an easier room. The processor is then not asked for more than the chip can follow. All of these are speeds that Nintendo uses in the hands.

## What does not

Each was measured, then removed.

- `TieredPGO`: no gain, 5 to 7 s more at the start. `TC_CallCountThreshold`, larger young generations: nothing.
- .NET's own list of methods for the start (`MultiCoreJitProfile`): it stops at the first mod.
- Draws grouped across textures: 55 to 85 % fewer draws, about 1 frame per second. Kept, because it is there and checked; common pages of textures would not give more.
- A separate thread for all the drawing: the graphics part of the main thread is under 1 ms in the heavy rooms.
- Reading the components of the objects ahead: 1.2 to 1.5 ms slower. Reading ahead on another core: they are already in the shared cache.
- Memory pages of 4 KB, clearing memory with or without the cache: the same.
- Render targets compressed by the graphics chip, as deko3d can do: 0.95 ms instead of 1.03 for a full copy, and the driver then reads and writes some of them wrong. A full drawing is limited by the
  speed of the chip (0.91 ms at 307 MHz, 0.60 at 460), not by the memory (0.88 with the memory at 1600).
- Starting a collection at the beginning of a death: worse.
- One small picture of a fog kept for several pictures, without the mix: the steps can be seen in the pictures of the check, and it was drawn again at each move of the camera.
- Color grading in fewer steps: 0.3 ms at best. ColorShiftGlitch of the mods: half of it is a copy that has to be there.
- Link-time optimization and `-O3` for the native code: it is less than 9 % of the main thread.
- Parent-class bitmask in `CastHelpers.IsInstanceOfClass` (`MethodTableAuxiliaryData`): no gain on `the-zone` (47.1 to 50.5 fps vs 47.6 to 48.9; `IsInstanceOfClass` stayed at 2.3 ms per frame), because reading `AuxiliaryData` adds an extra pointer chase for short class chains.
- Inlining `VirtualMap<T>.orig_get_Item` into `patch_VirtualMap<T>.get_Item`: no measurable gain on `SecretSanta2024/1-Easy/skqw` loading (5.86 s vs 5.67-5.75 s), because `Autotiler.CheckTile` hooks and 2D segment division dominate.
- Selective AOT inlining (`DOTNET_JitNoInline=2` in CoreCLR crossgen2): 0.0 ms gain on Strawberry Jam `4-Expert` (21.7 vs 21.8 fps) and `f3_01-Hydro` (31.5 vs 31.5 fps) because hot game methods are re-JITed by MonoMod at runtime and ReadyToRun blocks cross-assembly CoreLib inlining without `--inputbubble`.
- 2D spatial grid on `Collide.First`/`All` for `Solid` and `JumpThru`: ~10 queries/update on ~210 solids (~0.015 ms saved), offset by per-frame sync and platform move hooks.
- Intrusive O(1) inline `DynamicData.For` slot on `Entity`/`Component`/`Scene`/`Session`: 94 % hit rate (13,824 inline vs 828 CWT hits in 10 s), but only ~23 calls/update (< 0.001 ms/update).
- Direct-mapped string-reference cache on `Session.GetFlag(string)` (using `.NET 10` `HashSet` `(_version, _count, _freeCount)`): 67 % hit rate (97,510 of 144,587 in 10 s), ~240 calls/update (< 0.005 ms/update).
- SoA `baseReach` + ARM64 NEON `Vector128<float>` decal culling in `BusyEntities.DrawnMost`: < 0.05 ms/frame, within run-to-run noise.
- Far-actor shortcut on `Solid.MoveHExact`/`MoveVExact`: verified on PC (1,000 randomized moves, 0 mismatches), but disabled in practice on Strawberry Jam because both `CommunalHelper` and `EeveeHelper` install IL hooks on `Solid.MoveHExact` and `Solid.MoveVExact`.
- AOT-precompiling the 7 managed `crossgen2` DLLs (`ILCompiler.*.dll`, `crossgen2.dll`) for on-Switch Everest updates: 0.0 s gain on Switch (`18.7 s` before and after on 3 cores) because compile time is dominated by native C++ `libclrjit`, while adding ~3.2 MB uncompressed to the engine. Removed.

## What is left

- Crossover Collab, 14 of its heaviest rooms, in the hands: 13 run at 59 to 60 frames per second once they have started, and pointside f03 at 58 to 60. Before all this the four slowest had 20 to 28.
  The 1380 rooms were not all played.
  - The first 2 seconds of A10 QUARRY have 25, then 40 to 43: the sizes of its four fogs are being chosen, once for each launch. pointside f03 takes 3 seconds, until the processor is at 1581 MHz.
  - pointside f03 waits for the processor, at 1581 MHz, and has nothing to spare. 1.0 to 1.5 ms of its 16 are one function of a mod (`CheckStatsFlagsController` of XaphanHelper), which this port does not touch.
- The expert lobby misses about 2 ms for each picture and Hydro 3 ms, at the usual speed.
- A death builds the whole room again: 40 ms in an ordinary one, 0.5 to 0.9 s in Hydro, 1.2 to 1.5 s in the expert lobby, at 1785 / 1600.
- Choosing a chapter stops for 0.4 to 0.7 s.
