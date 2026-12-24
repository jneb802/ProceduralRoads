# Checks before a release

The test suite says whether the mod does the right thing. It says nothing about how fast it is, how it looks or how it feels, and no test passes or fails on elapsed time. Those are checked here, in the game, on the build that will be released.

Copy this list into a comment on the release's pull request and fill it in. For every number write what you measured, not only a tick. Where something is off, say what a player would notice, where it is (x, z), and what the log says.

## Setup
- **Build:** commit, Release build, default settings unless a check says otherwise
- **Game and mods:** Valheim, BepInEx and Jotunn versions, other mods
- **PC:** processor and cores, memory, graphics; Windows, Mac or Linux
- **World:** name, seed, new or loaded, and which version saved it

## 1. Speed
Run this section on at least two PCs, one of them a laptop. Start each run with a cool, quiet PC and nothing else running, and do each twice. Use the same seeds for every release.

A **freeze** is the longest single frame: record the frame times with a tool such as PresentMon. Numbers marked **log** are in `BepInEx/LogOutput.log`.

**Limit from:** *measured* means the limit is a number reached in the game with some room on top. *Goal* is what we want; nobody has measured it yet, so write down your number: it becomes the next limit. Over a limit, find the reason before the release.

| | Do | Limit | Limit from | You measured |
|---|---|---|---|---|
| ☐ | Make a new world on a 16-core Windows PC. Time from the start of the road building until **Play now** lights up | 5 minutes | measured: 3 min 47 s, 4 islands | |
| ☐ | The same on a 16 GB MacBook Air with `StagedFirstLoadRadius = 0` (the starting island alone) | 6 minutes | measured: 5 min 4 s, 24 roads | |
| ☐ | The same on the MacBook with the default setting | 30 minutes | measured: 26 min, 5 islands | |
| ☐ | Watch that loading screen: longest freeze | 0.5 s | goal | |
| ☐ | Press **Cancel and return to menu** on it: time to the menu; the screen keeps moving | 5 s | goal | |
| ☐ | Load a world with roads to about 185 locations: time until the roads are ready (**log:** `[LOAD] roads loaded over frames in ... s`) | 14 s | measured: 10 to 11 s | |
| ☐ | The longest freeze of that load (**log:** same line, `at most ... ms of it in one`) | 0.5 s | measured: 0.4 s | |
| ☐ | Play while islands are built in the background: freeze as one is finished (**log:** `published: road network`) | 0.15 s | goal | |
| ☐ | Freeze as the **last** one is finished | 0.3 s | measured: 0.2 s | |
| ☐ | Count the game's pauses to clear memory over ten minutes of that: how many, how long | 15 a minute, 0.12 s each | measured: 12 a minute, 0.09 s each, 7 islands | |
| ☐ | Let the world save itself while islands are built: freeze (**log:** `[SAVE] Roads prepared for the save in ... ms` is our part) | 0.3 s | goal | |
| ☐ | Leave the world while islands are built: time from the click to the menu; the screen keeps moving | 5 s | goal | |
| ☐ | Freeze at that click, and as the leaving goes on (**log:** `the game waited ... ms`) | 0.1 s each | goal | |
| ☐ | `road_path` over about 200 m of nearly flat ground: time until it says "Road added" (**log:** `Manual road: searched in ... ms`) | 5 s | goal | |
| ☐ | Freeze as that road is added | 0.4 s | measured: about a third of a second | |
| ☐ | `road_undo last` on that road, in a build that has the command: freeze | 0.4 s | goal | |

## 2. A new world
- ☐ Watch the loading screen: it moves, says what it is doing, and its counts are right
- ☐ Press **Play now** once: you are in the world, and the normal frame rate comes back
- ☐ Look at the map: the islands around the start have roads; the rest get theirs in the background, the nearest to you first
- ☐ Walk along the shore of an island while it is built: `road_staged` goes on naming it, and it does not start over
- ☐ Quit in the middle and load again: the building goes on where it was

## 3. Loading worlds
- ☐ Load a world from the last release: its roads are all there, and nothing in the log says it could not be read
- ☐ Load a world without roads that has been played in: it asks once what to do with the explored land, and what players built or dug is left alone whatever the answer
- ☐ Leave while the roads load, twice, and come back: the same roads

## 4. Roads you can walk
Walk or ride one of each, end to end, with a cart where a cart should pass:
- ☐ a wooden bridge, a stone bridge and a Mistlands viaduct
- ☐ a wooden, a stone and a Mistlands staircase, up and down
- ☐ a ford
- ☐ the way from a road into a cave, a tower and a village
- ☐ a crossing of two roads

Nothing floats, nothing sticks through a deck, no step is too high, and a ship passes under a bridge over a ship's channel.

## 5. Admin roads and undo
- ☐ `road_connect`, `road_path` and `road_mark build` work with nobody else connected, and are refused with a reason otherwise
- ☐ Use one on a finished island while others are built: the building pauses, and goes on after the road. On an island still waiting it is refused
- ☐ Dig beside an older road, then build a road next to it: the digging is still there

With `road_undo` (only in a build that has the command):
- ☐ Undo that road: the digging is still there
- ☐ Dig on a new road itself: `road_undo last` is refused and says where, and `road_undo last force` does it
- ☐ Undo while the world saves, then load: no stray pieces

## 6. Playing together
- ☐ Join before the host pressed **Play now**: the server is full, and a line says why (the roads are still being built, or the host is not in the world yet). Join after it: you are in while islands are built, and see the same roads
- ☐ Both see the roads of an island appear when it is finished
- ☐ Add a road while the host is alone, then join: the road is there
- ☐ Undo a road (`road_undo` builds only): both see it go
- ☐ Join without the mod: you walk the same roads. Join with version 1.x: you are refused
- ☐ The same on a dedicated server

## 7. The log
- ☐ No errors from the mod, and every warning can be explained
- ☐ The pictures and coordinates of anything odd are in the comment
