# The application

One program with two faces: a window for players (`celeste-nx`), and a command line that `build.py` uses.
Both run the same code: `Maker.cs` lists the steps in order.

It comes with the engine (`artifacts/build/engine`), which holds nothing of the game nor of FMOD. The player gives both.
What depends on them is made on the player's computer: the game patched by Everest's own installer and compiled for the
console, the icon, the loading screen and its music.

`Game.cs` takes any copy of version 1.4.0.0 and reads that number in the game itself. Three were tried on the console: itch.io for Linux,
Steam for Linux, Steam for Windows. The last one is made for Microsoft's XNA, and Everest's installer turns it into one for FNA. The two of
Steam ask Steam for achievements and statistics: `src/Steamworks` answers in its place.

Mods are never prepared: the player copies them to `switch/celeste-pc/Mods`, as on a PC.
