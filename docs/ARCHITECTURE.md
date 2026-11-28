# Tactical Pursuit - architecture

## Problem

In vanilla GTA V the police know where the player is at all times while he has stars. The wanted
system keeps a radius around the player's *true* position, blips follow him everywhere, and losing the
cops is mostly a matter of waiting out a timer. There is no investigation, no description, no witness.

Tactical Pursuit replaces that omniscience with an information model. The police know only what an officer
saw or heard, what a camera filmed, what a witness phoned in and what a car description says. When that
knowledge runs out they search *where they believe you are*, not where you are.

The mod is one `GTA.Script` (`TacticalPursuit.PursuitScript`) split over partial-class files, plus a pure
rules class with no GTA types so it can be unit tested outside the game.

## Files

| File | Role |
|------|------|
| `src/PursuitRules.cs` | Pure rules: sight range, suspicion gain, search area, unit counts per star, colour groups, vehicle/outfit matching, K9 scent rules, witness odds. No GTA types. |
| `src/PursuitScript.cs` | Config, main loop, perception (who sees the player), noise, the phase state machine, helpers. |
| `src/PursuitUnits.cs` | Units the mod spawns and drives: patrols, roadblocks with spike strips, K9 teams. |
| `src/PursuitIntel.cs` | What the police know: description (BOLO), scent trail, stolen-car reports, witnesses. |
| `src/PursuitSurveillance.cs` | CCTV, plate readers, abandoned-car discovery, blood trail, search helicopter, look-alike stops. |
| `src/PursuitHud.cs` | Small status block under the wanted stars. |
| `src/PursuitShare.cs` | AppDomain interop (publish phase and last known position, read Living Interiors data). |
| `tests/PursuitTests.cs` | Test bench for `PursuitRules` (63 checks). |

## Main loop

`OnTick` runs every frame but does real work on two timers:

- Fast, every 200 ms: `Perceive` (who can see the player) and `Noises` (who can hear him).
- Slow, every 500 ms: `Brain` (phase transitions), `UpdateUnits`, `Intel`, `Share`.

The HUD is drawn every frame. Everything is wrapped in one try/catch that logs and backs the slow timer off
for 2 s rather than letting an exception kill the script.

### Phases

`Phase { Idle, Contact, Lost, Search }`:

1. **Idle** - no stars. If a description or a reported-stolen car is still live, spotting it can re-start
   the chase (`StartFromRecognition`).
2. **Contact** - at least one officer currently identifies the player. The last known position (`lkp`) is
   refreshed every time somebody sees him, and the description is updated (`Describe`).
3. **Lost** - nobody has seen him for `LoseContactMs` (6 s). The game's own police are told to ignore the
   player (`SetPoliceIgnorePlayer`) and the wanted radius is re-centred on `lkp` every tick.
4. **Search** - 8 s after losing contact (`LostToSearchMs`) the mod plans units: patrols, roadblocks, a
   K9 team if the suspect fled on foot. The search ends after `SearchSeconds(stars)` (90 s at 1 star up to
   420 s at 5), scaled by `DurationMultiplier` and extended by every new lead (`searchBonusMs`).

Any recognition in Lost or Search goes back to Contact (`Reacquire`), which re-engages the mod's units and
tells the game's police where the player is. A called-off search clears the stars and keeps the
description for `DescriptionMinutes`.

## Perception

For every cop within 260 m that is not an ally, `Perceive` computes a sight range with `SightRange`:
night, headlights, flashlight, fog, rain, crouching, a parked dark car, a helicopter's thermal camera. It
then checks the officer's field of view (`HalfCone`, wider when on alert) and a line-of-sight raycast
(`HAS_ENTITY_CLEAR_LOS_TO_ENTITY`), and accumulates a per-officer suspicion value with `Gain`: close and
centred is nearly instant, the edge of vision takes seconds, movement and sprinting draw the eye. At 1.0
the officer has "seen" the player. Suspicion decays at 0.3 per second.

Why a gradual value and not a binary cone test: a binary test makes escape a coin flip at the edge of
range. The value is also what the HUD shows ("Spotted %"), so the player can learn the rules.

Budget: at most 18 officers get a line-of-sight test per scan, and stale suspicion entries are dropped.

Inside a lit interior, night and weather stop hiding the player (`Indoors`), and a crowd measured by Living
Interiors cuts the range by up to 55 % (`CrowdFactor`).

Sound (`Noises`) only runs while hiding: a gunshot carries 140 m, a suppressed shot 25 m, an alarm 60 m.
A sound gives an *area* (`Blur` with a 10-25 m error), not a position.

Shooting or hitting an officer always gives the player away.

## Units

Spawned by `SpawnUnit` on hidden road points around the search ring (`HiddenRoadPoint`, `RoadblockSpot`):
never in view of the player and never within 90-110 m of him.

- **Patrol**: two officers in a car. They drive to a sector point (`SectorPoint`, 70 % biased along the
  escape direction), get out, and sweep four waypoints on foot with weapon lights up, pausing at each.
- **Roadblock**: a parked car with two officers aiming down the road and, from 3 stars, a stinger strip
  (`p_ld_stinger_s`) 12 m ahead. A car crossing the strip at more than 3 m/s gets four tyres burst.
- **K9**: a handler and a shepherd. The dog follows the player's breadcrumb trail (`TrailTick`, one crumb
  every 1.5 s) from where he was last seen, and smells him within 22 m if the trail is fresh (`DogSmells`).

An officer who notices the player but cannot identify him walks up for a closer look (`ConsiderCheck`):
either a recognition, or the officer moves on and is not re-checked for 90 s.

Units are capped by `MaxPatrols`, `MaxRoadblocks` and `MaxDogTeams` because spawning is the expensive part
on integrated graphics. When the search ends the units get back in their cars and drive off; they are
deleted only when off screen and far away. A script abort deletes what nobody can see.

## What the police know

`Description` (`bolo`) holds vehicle model, colour group, class, plate (only if read within 25 m), the
clothing slots (mask, torso, legs, shoes, undershirt, jacket, hat), whether the face was seen within 15 m,
and whether a mask was worn. Colours are mapped from GTA's 0-160 paint index to ten witness-style groups
(`ColorGroup`).

`Identify` decides whether a person or car fits: `VehicleMatch` scores model, colour and plate;
`RecognizeVehicle` accepts a good match at 70 m and a weaker one only at 25 m, so a resprayed car is
recognised only up close. On foot, `OutfitMatch` and `RecognizeOnFoot` use distance, night and mask.
Changing clothes or cars unseen makes the old description useless.

Other sources of leads, each feeding `lkp` with a deliberate error and extending the search:

- **Witnesses**: pedestrians who recognise the player, or see a gun or a mask, may phone after 12-25 s.
  Killing the witness first cancels the call.
- **Theft reports**: a carjacked car is reported after 20-45 s; a parked car one time in three after
  2-4 min. Driving a reported car is itself identifying.
- **CCTV**: the game's camera props are scanned within 26 m with a raycast. The footage is delivered
  20-40 s later with the car or outfit as it was at filming time.
- **Plate readers**: a patrol car within 30 m reads the plate of a flagged car with no officer looking.
- **Abandoned car**: an officer finding the described car empty switches the search to foot and calls a K9.
- **Blood trail**: below 35 % health on foot, the player leaves decals that officers and the dog follow.
- **Helicopter**: at night from 3 stars, if no other police helicopter is up, a `polmav` circles `lkp`.
- **Look-alike stops**: patrols pull over unrelated cars of the described colour and class.

## Game-engine facts relied on

- `Wanted.SetRadiusCenter` and `TimeHiddenEvasionStarted` can hold the game's search on a chosen point and
  stop it from clearing the stars by itself.
- `SET_POLICE_RADAR_BLIPS` hides cop blips from the minimap.
- Ped types 6 and 27 are police and SWAT. Friendly crews that share the player's relationship group (for
  example a backup mod) are skipped.
- Blaine County (`lkp.Y > 1000`) gets sheriff cars and peds.
- Stinger strips are an ordinary prop; the mod tests proximity itself and bursts the tyres with
  `SET_VEHICLE_TYRE_BURST`.
- During a mission (`Game.IsMissionActive`) everything is handed back so scripted police are not disturbed.

## Interop (AppDomain keys)

Published every 500 ms:

- `TacticalPursuit.Phase` (`int`): 0 Idle, 1 Contact, 2 Lost, 3 Search.
- `TacticalPursuit.Lkp` (`float[3]`): last known position X, Y, Z.

Read, with no hard reference to the other mod:

- `LivingInteriors.Tip` (`double[4]`: x, y, z, timestamp): a witness inside a building. Used only while
  Lost or Search, only if fresh (under 15 s), and it adds 15 s to the search.
- `LivingInteriors.Crowd` (`double[2]`: 0..1 density, timestamp): used if under 1.5 s old.

## Player safety

The police response to the player's crimes is deliberately lethal and this mod does not change that: its
officers carry real weapons and fight a recognised player. The only hazard the mod creates itself is the
stinger strip, which bursts tyres and deals no direct damage to the player.

## Test bench

`tests/PursuitTests.cs` compiles with `src/PursuitRules.cs` only and runs 63 checks. It proves that the
rules move in the right direction and stay in bounds: night, fog, rain, headlights, flashlight and
crouching change sight range as intended; suspicion is faster when close and when moving, and zero outside
the cone; face to face is under a second, the edge of vision takes several seconds; the search area grows
with time and is capped; unit counts follow the star level; spikes only from 3 stars; sector points stay
inside the area and lean along the escape direction; every paint index maps to a colour; vehicle and outfit
recognition thresholds; witness, theft and K9 rules (rain washes the scent); cardinal directions.
It does not test anything that calls the game.

## Limitations

- Everything that touches the game (units, raycasts, tasks) is verified only by play, not by tests.
- Sight uses one raycast to the player's body or vehicle, so partial cover is all-or-nothing.
- Colour recognition is limited to ten groups and the primary paint index only.
- Spawned units can fail to find a hidden road point; after six failures that unit is dropped.
- Written for ScriptHookVDotNet 3 on the Legacy build. The Enhanced build does not compile unchanged
  (`Ped.Create`, `Prop.Create` and `Vehicle.Create` are missing there).
- The shipped INI caps patrols and roadblocks at 2 (the code default is 3) to protect frame rate.
