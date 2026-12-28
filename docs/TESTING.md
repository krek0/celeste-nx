# Testing

## On the PC

```sh
python3 tests/run.py                  # all of them, or: hooks, pilot, corners, batches, targets, soft, dictionary, speeds, memory, files, shaders, natives, crypto, water, saves
python3 tests/run.py mods=FOLDER      # after a change of MonoMod or of the relinker, with a folder of mods
python3 tests/run.py split=FOLDER     # after a change of the effects drawn in two parts, with a folder of mods
python3 tests/run.py files=FOLDER     # after a change of host/bootcache.c or host/packed.c, with a folder of mods that have sounds
python3 tests/run.py video=FOLDER     # after a change of host/video.c, with a folder of mods that have videos
python3 tests/run.py shapes=FOLDER    # after a change of a method of the game or of Everest, with a folder of mods that change methods
python3 tests/run.py natives=FOLDER   # with a new pack: the native functions that its mods ask for, and those that are missing
```

They use the files of the last build and take about two minutes. `targets`, `soft` and `split` draw with the graphics chip of the PC (OpenGL, off screen). They compare the shortcuts of this port with the plain code of the game, of FNA
and of .NET on random cases. They say nothing about the console. `split` also draws 64 pictures in a row of every effect that moves, seen from a camera that moves, and once badly on purpose: that one has to be refused.
`soft` does the same for the targets held smaller. Do not run a check during a build: it replaces the files they use.

## On the console

Write its address in `local/console.txt` and open sphaira, with its FTP server on. Then:

```sh
python3 tools/console/console.py install --pilot     # the last build; the saves are copied first
python3 tools/console/console.py measure NAME        # the heavy rooms; or --plan tools/console/plans/all-1.txt
python3 tools/console/console.py review NAME
python3 tools/console/console.py clean --yes
```

`SwitchPilot` plays the plan in the debug slot, so that the saves are never touched. The game stops by itself at the end and starts sphaira again.
It does nothing when there is no plan.

After a change that can be seen in the menus, use a plan with the line `journey LOBBY MAP`: the longest pictures of each step, from the title to a map and back.

To see where the time goes: `measure NAME --sample 5`, then `profile NAME FROM TO`.
To compare with and without a shortcut in the same version: `measure NAME --env FNA3D_SPLIT_REUSE=0` (names that start with `DOTNET_`, `CELESTE64_` or `FNA3D_`; the others are ignored).
Look for the line `HOST setting` in `host-stdout.txt` of the measure: without it, both sides are the same.

More words for a plan, each on its own line:

- `play MAP ROOM ROOMS SECONDS`: somebody plays. `-` is the first room. A room is named by the start of its name, or with `_` for the spaces.
- Use `play MAP ROOM 1 SECONDS stay` to spend longer in a room near a door. The pilot turns back near the edges with the usual controls. Check the duration in the result as a transition can still end the run.
- `gpu`: what each draw costs the graphics chip, in the rooms of the `play` lines. It waits for the chip after each one: the frame rates of such a run mean nothing.
- `dock`: the game believes that the console is put in its dock, then taken out of it.
- `targets`: always the same drawings into render targets, read back, and what a full drawing costs at each speed. Two builds, or two settings, have to give the same numbers.
- `MAP SECONDS ROOM clocks=CPU/GPU/RAM,...`: the same room at each of these speeds (0 is the usual one), and what the battery gives when the console is unplugged.
- `look`: nobody moves in the rooms of the `play` lines, and three pictures of each are kept in the measure (`pilot-N-1280x720.rgba`), to compare two settings by eye.
- `platform`: the functions of .NET, of FAudio and of the system that mods use on Linux and Windows, one by one. Each has to answer, or give an error that a mod can catch.
- `network`: with a console that is connected. Real sites, four with a certificate that must be refused, and the smallest mod that has an update, which is really updated.
  Then a finger that slides on the screen, and the keyboard of the console with two letters. Nobody has to touch it: the console is told that somebody does (`HostPretend`).

Settings to compare with the plain way, with `--env NAME=VALUE`: `FNA3D_WHOLE_TARGETS=1` draws the margins that nobody sees and holds no target smaller, `FNA3D_WHOLE_EFFECTS=1` cuts no effect, `FNA3D_EVERY_COPY=1` does every copy.

## Good to know

- A room measured with a player who does not move says little: it can be at 60 there, and at 40 for somebody who runs. Use the `play` plan.
- The same for a death: `Die(Vector2.Zero)` skips what a real one shows, and a lobby has ten times the objects of a room. Use `mortal` at the end of a `play` line.
- The first start after an installation is slow: the SD card is still busy. Do not measure it.
- About one start in five takes twice as long, because each access to the card takes 70 ms instead of 5 during the whole start. Why the card does that is not known; writing less and reading ahead make it cost less (`host/bootcache.c`).
- The start after a change of the engine takes about 50 s with 100 mods: Everest prepares them again, once.
- The pilot looks for a gap in the tiles on both sides of a door. A moving block or a mod can still block it. `STUCK IN A WALL by this test` flags a long arrival where Everest may have restarted the room after 5 s. Check the log for a second load and run the room directly.
- The `play` rate counts the pictures shown during each step. An update that finishes loading a room before the next picture belongs to the loading time. Reports include the last gap up to the end of the step and a line per full second of play. A player can walk out early, so check the duration too.
- To measure a map that nobody visited, remove its list of images and the one of CollabUtils2 in `Mods/Cache`: with either of them it is ready ahead.
- The two measurements of the same room differ by 1 frame per second or less, once 10 s have passed. Before, the code is still being compiled.
- The times of the samples can be a few seconds ahead of those of the result.
- The console shows no use of the battery when it is plugged in.
- A frame rate under 60 with a processor that waits is the graphics chip: use `gpu`. A faster processor changes nothing there, and the automatic speed rightly does nothing.
- After a real crash the console does not come back by itself. The last lines of the log are missing: the names of the functions come from `/atmosphere/crash_reports` and `artifacts/build/host/celeste-nx.elf` of the same build.
- Load a map twice in a row, and start again with an empty `Saves`: each has shown a crash that nothing else did.
- Never stop a thread of the game without the lock of `libnx_threads.c`: the runtime aborts.
