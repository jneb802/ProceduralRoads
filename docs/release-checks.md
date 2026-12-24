# Checks before a release

The test suite says whether the mod does the right thing. It says nothing about how fast it is, how it looks, or how it feels, and no test may pass or fail on elapsed time. Those are checked here, in the game, on the build that will be released.

Copy this list into a comment on the release's pull request and fill it in. For every number write what you measured, not only a tick. Where something is off, say what a player would notice, where it is (x, z), and what the log says.

## Setup
- **Build:** commit, Release build, default settings unless a check says otherwise
- **Game and mods:** Valheim, BepInEx and Jotunn versions, other mods
- **PC:** processor and cores, memory, graphics; Windows, Mac or Linux
- **World:** name, seed, new or loaded, and which version saved it

Run section 1 on at least two PCs, one of them a laptop. Start each timed run with a cool, quiet PC and nothing else running, and do each twice.

## 1. Speed
Targets are for the PCs named. A result more than a quarter slower needs a reason before the release. A freeze is the longest frame, from a frame-time overlay. The log helps: `[LOAD] roads loaded over frames in ... s, at most ... ms of it in one`, `[SAVE] Roads prepared for the save in ... ms`, and on leaving `the game waited ... ms`.

| | Check | Target | Measured |
|---|---|---|---|
| ☐ | New world until **Play now** lights up, 16-core Windows PC | under 5 minutes | |
| ☐ | The same, 16 GB MacBook Air | under 6 minutes | |
| ☐ | Longest freeze on the loading screen while a new world's roads are built | under 0.5 seconds | |
| ☐ | **Cancel and return to menu** on that screen: from the click to the menu | a few seconds, and the screen keeps moving | |
| ☐ | World with 185 locations with roads: until the roads are ready | about 11 seconds | |
| ☐ | Longest single freeze while loading that world | under 0.5 seconds | |
| ☐ | Longest freeze when a background island is finished | under 0.15 seconds | |
| ☐ | Longest freeze when the **last** island is finished | under 0.3 seconds | |
| ☐ | Pauses for clearing memory while islands are built: how many a minute, how long each | no more, and no longer, than the last release | |
| ☐ | Memory the game uses while islands are built, at its highest | no more than the last release | |
| ☐ | Autosave while islands are built | no freeze you notice | |
| ☐ | Leaving the world while islands are built: from the click to the menu | a few seconds, and the screen keeps moving | |
| ☐ | Freeze at the click itself, and when the leaving then goes on ("the game waited" in the log) | under 0.1 seconds each | |
| ☐ | Planning an admin road of about 200 metres over nearly flat ground: until "Road added" | a few seconds | |
| ☐ | Adding that road to the world | no freeze over 0.35 seconds | |
| ☐ | Undoing that road (once undo is in: see section 5) | no freeze you notice | |

## 2. A new world
- ☐ The loading screen moves, says what it is doing, and its counts are right
- ☐ **Play now** puts you in the world at the first click, and the normal frame rate comes back
- ☐ The islands around the start have roads; the rest are built in the background, the nearest first
- ☐ Walking along the shore of an island while it is built does not start it over: `road_staged` goes on naming it, its seconds still counting up
- ☐ Quit in the middle and load again: the building goes on where it was

## 3. Loading worlds
- ☐ A world from the last release: its roads are all there and nothing in the log could not be read
- ☐ A world without roads that has been played in: it asks once what to do with the explored land, and what players built or dug is left alone whatever the answer
- ☐ Leaving while the roads load, twice, and coming back: the same roads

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
- ☐ While islands are built they work on a finished island: the building pauses and goes on after the road. On an island still waiting they are refused
- ☐ Dig beside an older road, then build a road next to it: the digging is still there

With `road_undo` (only in a build that has the command):
- ☐ Undo that road: the digging is still there
- ☐ Dig on a new road itself: `road_undo last` is refused and says where, and `road_undo last force` does it
- ☐ Undo while the world saves, then load: no stray pieces

## 6. Playing together
- ☐ Before **Play now** nobody can join (they are told the server is full); after it a second player joins while islands are built, and sees the same roads
- ☐ Both see the roads of an island appear when it is finished
- ☐ A road added while the host was alone is there for a player who joins after
- ☐ Both see a road go when it is undone (`road_undo` builds only)
- ☐ A player without the mod joins and walks the same roads; one with version 1.x is refused
- ☐ The same on a dedicated server

## 7. The log
- ☐ No errors from the mod, and every warning can be explained
- ☐ The pictures and coordinates of anything odd are in the comment
