Plans for `console.py measure`, played by `src/SwitchPilot`. A line is a map, seconds, a room (`-` for the first) and options:
`die`, `profile`, `hooks`, `compare=OPTION`, `clocks=PROCESSOR/GRAPHICS/MEMORY,...` in MHz. `menu`, `garbage`, `heap`, `draws` and
`load` on their own line measure something else during the whole game. See `PilotModule.cs`.

`heavy` is the usual one. `all-1` to `all-6` visit every map of Strawberry Jam. Another set of mods needs its own plans.
`play` runs, jumps, dashes and climbs in the five lobbies and in a few maps, with the real buttons (`--timer 420`): `play MAP ROOM ROOMS SECONDS`, and `mortal` at the end to die there six times.
`journey` goes through the menus, a lobby and a map as a player does, and lists every picture that comes late (`--timer 260`).
