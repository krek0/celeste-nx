# FMOD 1.10.14 on the console

There is no FMOD for homebrew. The player gives the Android library, which has the same processor. `prepare.py` checks its hash and takes
the two `.so` files and the headers. They stay in `artifacts/` and never enter Git, the engine or the program.

- `so_util.c`, from [hl2_nx](https://github.com/NaGaa95/hl2_nx) (MIT), loads the libraries.
- `android.c` and `jni.c` give them the few functions of Android that they ask for. A missing one stops the game with its name.
- `runtime.c` connects the names that the game uses, and sets the output when a system is created.
- `output.c` is that output, for version 3 of the interface of FMOD: its mixer thread fills four buffers of 512 stereo frames at 48 kHz for `audout`.
  A buffer stays ours until the console gives it back. Only one system can have the device.

Threads made here have the thread storage that Android code expects, and 1.5 MB of stack because FMOD calls C# from them.
FMOD 1.10.20 and FMOD 2 cannot replace this version. There is no network, so no live update.
