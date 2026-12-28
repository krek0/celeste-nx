# Celeste NX development

New here: read `local/REPRISE.md` first (what the user wants, the commands, what is left to do). Then README.md and docs/BUILDING.md before changing the build, docs/PERFORMANCE.md before optimizing anything.

- Mods load from `Mods/` as they are. Work for as many Everest mods as possible: gains go in the engine, never in one mod. Keep what mods can see: the methods of Everest and of the game that they hook, and their order.
- The supported game is version 1.4.0.0 (FNA) with FMOD 1.10.14. The runtime is .NET 10 CoreCLR.
- Never commit files of the game, FMOD, Nintendo or anything decompiled, nor keys. Keep the notices of the other projects.
- Everything generated is in `artifacts/`, everything private in `local/`. Both are ignored by Git.
- A shortcut in the engine comes with a check in `tests/`, and with a measurement on the console before it stays. What does not pay is removed and written in docs/PERFORMANCE.md.
- A check on the PC proves nothing about the console: say which one was done.
- The console: only the folders `switch/celeste-nx` and `switch/celeste-nx-manager`, saves copied before each installation, save slots 1 and 2 never touched, and speeds never above Nintendo's own.
- Documentation says what is true now. Journals of the work stay in `local/`.
