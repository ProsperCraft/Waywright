# Waywright – NPC Pathfinding Library

A server-side library for [Vintage Story](https://www.vintagestory.at/) that makes NPCs from any mod find their way: up path stairs and slopes, through doors and gates, up ladders, over bridges and around each other. Clients do not need it.

## What it fixes

The game's own search works in whole blocks. Real floors are not whole blocks:

- A stone path is 15/16 of a block high. From a path up to a full block is a step of 1.0625, just above the 1.01 an NPC can climb, but the game counts it as 1, so NPCs walk into the ledge and stay there.
- From one path block up to the next is a step of exactly 1. That is walkable, but the game refuses it, along with path stairs.
- Closed doors, gates and trapdoors are walls, ladders do not exist, and when no route is found the NPC walks straight at its target.

Waywright moves the NPC's real collision box over the real collision boxes of the blocks, so what it plans is what the body can do.

| Same NPCs, same places | Game's pathfinding | Waywright |
| --- | --- | --- |
| 300 NPCs in a small town of closed houses, 40 s | 266 of 2276 trips | 895 of 895 trips |
| CPU of that server | 136% of one core | 90% of one core |
| of which searching for routes | 45% | 6.5% |
| Longest tick | 250 ms | 48 ms |
| Three real Hearth & Hold villages, times a villager got stuck | 106 | 41, all at one gateway blocked by a ruin (0 in a later run with the ruin removed) |
| 100 wanderers on real ground around those villages, trips that arrived | 1651 of 2953 | 1344 of 1417 |

Measured on a dedicated 1.22.8 test server without players; the villages ran with a copy of a live world and its 194 other mods. The game's trip count is higher because a failed trip ends quickly. Run `verify.sh` to repeat it.

## What NPCs do with it

- Walk stairs, slabs, slopes, snow and ledges by their exact height. Where a ceiling is only just too low, such as over a steep underground stairway, they duck.
- Open only the doors and gates their route goes through, and close them behind them. Locked doors stay locked. Doors in a land claim stay shut unless the claim lets everyone use things or the profile says otherwise.
- Climb ladders, also through trapdoors, which they close again. Swim when there is no dry way, but not up a waterfall. Keep to roads when that costs little, and stay away from lava, fire and deadly drops.
- Reach someone who stands on the very edge of a block, half over the drop beside it.
- Never jump gaps, so a two block moat keeps NPCs out like it does animals. Companions with a player body do jump up to two blocks, as players can, when there is no short way around. `Leap` in their profile turns it off.
- Step aside for each other, look for another way when blocked, and avoid that spot for a while.
- Get out when a mod has put them somewhere they cannot fit, such as a seat under a low roof.
- Walk to the nearest reachable place when the goal itself cannot be reached, then report being stuck as usual.

Searches run on a background thread, and unusually long ones pause for the others, so that nobody waits behind them. The ground is remembered between searches and only looked at again where a block has changed, so a busy village costs very little.

## For players and server owners

Put the zip in the server's `Mods` folder. Hearth & Hold villagers and Holdfast workers use it without any change to those mods. Animals and other creatures keep the game's pathfinding.

`ModConfig/waywright.json` lists who uses it. `Doors` is `Never`, `Unclaimed` or `Any`.

- `/waywright status` shows how many NPCs use it and what it costs.
- `/waywright show` highlights the route of the nearest NPC.

## For mod authors

**No code.** If your NPC has the `taskai` behaviour, add this to its entity JSON. Your tasks keep calling `pathTraverser` as before.

```json
"attributes": { "waywright": { "doors": "Unclaimed" } }
```

Without it, creatures with `"aiCreatureType": "Humanoid"` still get the better routes but never open doors, because monsters can be humanoid too.

**From code.** Reference `Waywright.dll`, and add `"waywright": "0.3.3"` to the dependencies in your modinfo.

```csharp
var ways = api.ModLoader.GetModSystem<WaywrightSystem>();

// Rules for your NPCs. Call in StartServerSide.
ways.Register(new NavProfile { Match = "mymod:worker-*", Doors = DoorPolicy.Any, MaxFall = 2 });

// Make places more or less attractive. Called from background threads.
ways.AddCost(pos => IsStreet(pos) ? -0.2f : 0);

// Is there a way, and how long is it?
Route route = ways.FindRouteNow(npc, goal);
if (route.Status == RouteStatus.Complete) { }
// route.Reason says why not. route.Shut means a locked or claimed door was in the way.

// Which of these is reached soonest? One search for all of them, on a background thread.
NavJob job = ways.FindNearest(npc, beds);
if (job.Done && job.Route.Goal >= 0) { Vec3d bed = beds[job.Route.Goal]; }

// Is there a way between two places for a body of this shape? Nobody has to be there.
NavJob trip = ways.FindRoute(from, to, new NavAgent { HalfWidth = 0.3, Height = 1.75, Step = 1.01 });

// Creatures you steer yourself: tick this and move as it says.
Navigator nav = ways.NavigatorFor(npc);
nav.Start(goal, arriveWithin: 1);
if (nav.Tick(out Steering s) == NavStatus.Walking) { }

// Companions with a player body: this presses the keys. Call it before CalcMovementVectors and SimPhysics.
PlayerDriver driver = ways.DriverFor(entityPlayer);
driver.Nav.Start(goal);
NavStatus status = driver.Drive();
// In the middle of a jump over a gap (driver.Leaping), keep calling Drive, whatever else has come up.
```

A goal vector is kept by reference: move it and the route follows.

## How it is built

- [`src/Core`](src/Core) is the planner and has no reference to the game. [`BodySim`](src/Core/BodySim.cs) decides what a body can do, [`Planner`](src/Core/Planner.cs) searches, [`Follower`](src/Core/Follower.cs) keeps to the route.
- [`src/Game`](src/Game) connects it. [`Navigator`](src/Game/Navigator.cs) runs a trip, [`SmartTraverser`](src/Game/SmartTraverser.cs) stands in for the game's `WaypointsTraverser`, and one Harmony patch on `EntityBehaviorTaskAI.Initialize` puts it there.
- [`tests`](tests) checks the planner. [`lab`](lab) builds obstacle courses on a throwaway server and walks real NPCs through them.
- [`recorder`](recorder) is a separate mod for testing. Where people walk, there is a way: it asks Waywright for the same trips and writes down where the answer differs, without names. It only runs until the time in its settings.

## Build

```bash
export VINTAGE_STORY="/path/to/vintagestory"
./package.sh
```

## Limits

- Tested on Vintage Story 1.22.8.
- Crude doors stay shut to NPCs, because using one can break it.
- Boats and elevators are not used.
- Long trips are planned in stages. An NPC can walk into a very deep dead end first; it then looks further and finds the way round.
- A place nobody could reach is searched for with less effort for a minute, and for up to four minutes when that happens again.

## Licence

[MIT](LICENSE). Any mod may use it.

**For the Vintage Story developers**: Anego Studios and the original game authors may [reuse any of our own code in the game](UPSTREAM-PERMISSION.md), including in commercial releases.

Made by ProsperCraft with AI assistance.
