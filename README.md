<p align="center"><img src="docs/media/banner.png" alt="Tactical Pursuit - Police must see or hear you: lose them and they search where they think you are." width="100%"></p>

<p align="center">
  <a href="https://github.com/martzloffeyden-hub/GTA-TACTICAL-PURSUIT/releases/latest"><img alt="download" src="https://img.shields.io/badge/download-v1.0.0-FFC24D?style=for-the-badge&labelColor=0B1220"></a>
  <a href="#status"><img alt="status" src="https://img.shields.io/badge/status-field--tested-7CFFB2?style=for-the-badge&labelColor=0B1220"></a>
  <img alt="tests" src="https://img.shields.io/badge/tests-63%20checks-7CFFB2?style=for-the-badge&labelColor=0B1220">
  <img alt="warnings" src="https://img.shields.io/badge/warnings-0-7CFFB2?style=for-the-badge&labelColor=0B1220">
  <img alt="GTA V" src="https://img.shields.io/badge/GTA%20V-Legacy-E8F1FF?style=for-the-badge&labelColor=0B1220">
  <a href="#compatibility"><img alt="Enhanced" src="https://img.shields.io/badge/Enhanced-not%20yet-5A6478?style=for-the-badge&labelColor=0B1220"></a>
  <a href="LICENSE"><img alt="license" src="https://img.shields.io/badge/license-MIT-E8F1FF?style=for-the-badge&labelColor=0B1220"></a>
</p>

<p align="center">
  <a href="https://github.com/martzloffeyden-hub/GTA-TACTICAL-PURSUIT/releases/latest"><b>Download</b></a> &nbsp;·&nbsp; <a href="#install">Install</a> &nbsp;·&nbsp; <a href="#configuration">Configuration</a> &nbsp;·&nbsp; <a href="docs/ARCHITECTURE.md">Architecture</a> &nbsp;·&nbsp; <a href="https://github.com/martzloffeyden-hub/LOS-SANTOS-ATELIER">Law & order mods in Los Santos Atelier</a>
</p>

---

**Tactical Pursuit** · The police stop knowing where you are by magic. Officers have to see you (field of view, distance, night, headlights, fog, crouching) or hear you, and once contact is lost they search around your last known position with patrols, spike-strip roadblocks and K9 teams. They build a description of your car and clothes from officers, cameras and witnesses, so changing cars or outfits unseen lets you disappear.

## Highlights

- Per-officer sight model: range, field of view, line of sight, night, headlights, flashlight, fog, rain, crouching
- Lost-contact search ring with foot patrols sweeping alleys, roadblocks with stinger strips and K9 teams on your scent trail
- Description of your car (model, colour, plate) and outfit that outlives the chase for a configurable number of minutes
- Leads from CCTV footage, patrol plate readers, 911 witnesses, stolen-car reports, blood trails and abandoned cars
- Night search helicopter with searchlight from 3 stars, plus patrols that pull over look-alike cars
- Cop blips hidden on the minimap and a small HUD block showing phase, search zone, units and a Spotted % meter

## Status

> [!NOTE]
> **Field-tested.** Played in the project owner's game (GTA V Legacy) across several sessions. The game-folder log TacticalPursuit.log has 658 lines over 2 days (2026-11-14 and 2026-11-15) and 4 script loads. It records 36 chase or search starts, 35 spawned units, 24 theft reports, 16 CCTV recordings, 29 re-acquisitions, 110 recognitions, witness and K9 events, with no errors or exceptions. The DLL is currently parked in the disabled-scripts folder, not in the active scripts folder.

## Install

**1. Script-mod basics** (GTA V Legacy, story mode):

|  | Version |  |
|---|---|---|
| ScriptHookVDotNet 3 | 3.7.0 nightly (built against nightly.188) | [link](https://github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases) |
| Script Hook V | Legacy GTA V build |  |
| Living Interiors (same author) *(optional)* | any; optional, read through AppDomain keys |  |

**2. [Download Tactical Pursuit](https://github.com/martzloffeyden-hub/GTA-TACTICAL-PURSUIT/releases/latest)** (`GTA-TACTICAL-PURSUIT-v1.0.0.zip`), right-click the zip → *Properties* → *Unblock*, then copy its `scripts` folder into your GTA V folder. It adds:

```
scripts/TacticalPursuit.dll
scripts/TacticalPursuit.ini
```

**3. Play.** Load story mode: the mod starts on its own.

Uninstall: delete those files (or run `scripts\uninstall.ps1 -GameDir "<GTA V>"` from a clone, which moves them aside). Your existing `.ini` is never overwritten by `scripts\install.ps1`.

> [!WARNING]
> Single-player only. Never load script mods in GTA Online.

## How it works

PursuitScript runs a four-phase state machine (Idle, Contact, Lost, Search). Every 200 ms it raycasts from nearby non-allied cops to the player and accumulates a per-officer suspicion value from PursuitRules.SightRange and Gain; at 1.0 the player is seen and the last known position and description are refreshed. After 6 s unseen the phase becomes Lost: the game's own police are set to ignore the player and the wanted radius is re-centred on the last known position. After 8 more seconds the mod spawns patrols, roadblocks (with stinger strips from 3 stars) and K9 teams on hidden road points around a search ring that grows with time and estimated suspect speed, and drives them itself. Leads from sounds, witnesses, theft reports, CCTV, plate readers, blood and abandoned cars move the last known position and extend the search. Recognition by any officer, dog, camera lead or plate reader returns to Contact. The search is called off after 90 to 420 seconds depending on stars.

The full design (main loop, engine facts it relies on, decisions and their reasons) is in **[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)**.

## Works with the rest of the Atelier

Mods in [Los Santos Atelier](https://github.com/martzloffeyden-hub/LOS-SANTOS-ATELIER) never reference each other: they share values through `AppDomain.CurrentDomain.SetData/GetData`. Each one runs fine alone; together they react to each other.

|  | Key | Type / source | Meaning |
|---|---|---|---|
| publishes | `TacticalPursuit.Phase` | int | Pursuit phase: 0 Idle, 1 Contact, 2 Lost, 3 Search. |
| publishes | `TacticalPursuit.Lkp` | float[3] | Police last known position of the player (X, Y, Z). |
| reads | `LivingInteriors.Tip` | from Living Interiors | double[4] x, y, z, timestamp: a witness inside a building shows where the player went; used only while hiding and if under 15 s old. |
| reads | `LivingInteriors.Crowd` | from Living Interiors | double[2] crowd density 0..1 and timestamp around the player; reduces officers' sight range. |

**Player safety.** The police response to the player's crimes is deliberately lethal and unchanged: spawned officers carry weapons and fight a recognised player. The only hazard the mod creates itself is the stinger strip, which bursts tyres and deals no direct damage.

## Configuration

Everything lives in `scripts/TacticalPursuit.ini` (created by the zip, commented in English, never overwritten by the installer).

<details><summary>All 22 settings</summary>

| Key | Default | Meaning |
|---|---|---|
| `[General]` `Enabled` | `true` | Master switch for the whole mod. |
| `[General]` `Hud` | `true` | Small status block under the wanted stars plus the Spotted % meter. |
| `[General]` `RadioMessages` | `true` | Police radio messages in the notification feed. |
| `[General]` `HideCopBlips` | `true` | Hide police dots on the minimap. |
| `[Perception]` `VisionMultiplier` | `1.0` | Scales every officer's sight range (clamped 0.3 to 3). Higher means sharper police. |
| `[Search]` `DurationMultiplier` | `1.0` | Scales how long a search lasts (clamped 0.2 to 5); base is 90 s at 1 star to 420 s at 5. |
| `[Search]` `Roadblocks` | `true` | Allow the mod to place roadblocks. |
| `[Search]` `SpikeStrips` | `true` | Put stinger strips at roadblocks from 3 stars. |
| `[Search]` `K9` | `true` | Send K9 teams when the suspect fled on foot. |
| `[Search]` `MaxPatrols` | `2` | Cap on foot-search patrols added by the mod (0 to 6; code default 3). |
| `[Search]` `MaxRoadblocks` | `2` | Cap on roadblocks added by the mod (0 to 6; code default 3). |
| `[Search]` `MaxDogTeams` | `1` | Cap on K9 teams added by the mod (0 to 2). |
| `[Surveillance]` `SecurityCameras` | `true` | Security cameras film you; the police get the footage 20 to 40 s later. |
| `[Surveillance]` `PlateReaders` | `true` | Patrol cars within 30 m read the plate of a flagged car without an officer looking. |
| `[Surveillance]` `SearchHelicopter` | `true` | Night helicopter with searchlight from 3 stars if no other is flying. |
| `[Surveillance]` `LookAlikeStops` | `true` | Patrols pull over cars that resemble the described one. |
| `[Surveillance]` `BloodTrail` | `true` | When wounded on foot you leave blood drops that officers and the dog follow. |
| `[Intel]` `Witnesses` | `true` | Passers-by who recognise you may call 911. |
| `[Intel]` `StolenCarReports` | `true` | Stolen cars get reported (carjacking 20 to 45 s; parked car 2 to 4 min, one time in three). |
| `[Intel]` `DescriptionMinutes` | `8` | Minutes the description stays active after a search is called off (0 to 60). |
| `[Interiors]` `CrowdCover` | `true` | With Living Interiors, a dense crowd around you reduces officers' sight by up to 55 %. |
| `[Interiors]` `WitnessTips` | `true` | With Living Interiors, an inside witness who shows where you went re-centres the search. |

</details>

INI key names are kept from the original release so existing configurations keep working.

## Compatibility

|  |  |
|---|---|
| GTA V Legacy | supported (built and checked against game build 1.0.3889) |
| ScriptHookVDotNet | 3.7.0 nightly (built against nightly.188) |
| GTA V Enhanced | not yet: GTA.Ped.Create, GTA.Prop.Create, GTA.Vehicle.Create missing (compile probe against ScriptHookVDotNet Enhanced 3.9.0) |

Every PC owner of GTA V Enhanced also owns GTA V Legacy (Steam, Epic and Rockstar Launcher list both), which is where the script-mod ecosystem lives.

## Build from source

```powershell
.\scripts\build.ps1 -GameDir "C:\Path\To\Grand Theft Auto V"
.\scripts\install.ps1 -GameDir "C:\Path\To\Grand Theft Auto V"
```

The build uses the .NET Framework 4 compiler that ships with Windows, treats every warning as an error, runs the test benches, checks the script entry points by reflection and writes `build\BUILD_REPORT.txt` with SHA-256 hashes. The game folder is only read, for compile-time references. Add `-ShvdnEnhancedDir <folder>` to probe the API against ScriptHookVDotNet Enhanced.

**Test bench:** 63 automated checks in `tests/PursuitTests.cs` - Checks the pure rules in PursuitRules: sight range modifiers, suspicion speed, search area growth and caps, unit counts per star, colour mapping, vehicle and outfit recognition, witness, theft and K9 scent rules, cardinal directions. Nothing that calls the game is tested.

## Limitations

- Game-touching behaviour (spawned units, raycasts, tasks) is verified only by play, not by the test bench
- Visibility uses a single raycast to the body or vehicle, so partial cover counts as fully seen or fully hidden
- Colour recognition uses ten groups and only the primary paint colour
- Spawns can fail when no hidden road point is found; the unit is dropped after six attempts
- Does not compile against SHVDN Enhanced without changes to the entity-creation calls

## Roadmap

- Port entity creation to the Enhanced API so the Enhanced build compiles
- Use more than the primary paint colour in vehicle descriptions
- Partial-cover visibility instead of one all-or-nothing raycast
- Smarter fallback when no hidden road point is available for a spawn

## Credits

Concept, game design, rules and in-game testing by **[martzloffeyden-hub](https://github.com/martzloffeyden-hub)**. Code, test benches and documentation written with **[Claude](https://www.anthropic.com/claude)** (Anthropic) in Claude Code, as an AI pair-programmer. Decisions that shaped this mod:

- Decided that police are no longer omniscient: they need to see or hear the player, and the minimap shows no cop blips
- Required the mod to complement SixStarResponse rather than duplicate its units, roadblocks and K9, hence the unit caps
- Set unit caps and search limits with frame rate in mind on a laptop with integrated graphics
- Linked the mod to Living Interiors (crowd cover and witness tips) through shared AppDomain keys
- Left the police response to the player's own crimes lethal on purpose; only mod-created hazards spare the player

Part of **[Los Santos Atelier](https://github.com/martzloffeyden-hub/LOS-SANTOS-ATELIER)**, an ecosystem of GTA V mods built by one player and Claude.

## Legal

Tactical Pursuit is an independent, non-commercial fan project. It is not affiliated with or endorsed by Rockstar Games or Take-Two Interactive. *Grand Theft Auto* and *GTA V* are trademarks of Take-Two Interactive. This repository contains no game files; the mod uses the game you own at runtime. Code is released under the [MIT License](LICENSE).
