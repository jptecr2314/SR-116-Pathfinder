# SR-116 Pathfinder 0.5.2

Experimental **single-player** reconnaissance missile for Nuclear Option. A Pathfinder carries a native Eyeball Mk.II sensor, releases it on a lofted trajectory, then turns toward the coordinates captured at launch. The sensor starts its motor on release and later descends beneath a native parachute, sharing detections through the faction datalink.

**Developed with AI assistance.** See [AI_ASSISTANCE.md](AI_ASSISTANCE.md) for the disclosure and [QA.md](QA.md) for verified scope.

## Install

Requires **Nuclear Option 0.34.6**, **BepInEx 5** and **Blueprinter 2.1.1 or newer**, installed separately.

1. Close the game. Download `SR-116-Pathfinder-0.5.2.zip` from Releases; GitHub's automatic source ZIP is not the playable package.
2. Extract its `BepInEx` directory into the game directory. The final folder must be `BepInEx/plugins/JPStagedReconPrototype/`.
3. Keep `StagedReconPrototype.dll` and `SR-116 Pathfinder Content_0.5.0.nobp` together in that folder. The content bundle intentionally keeps version 0.5.0; the behavior plugin is 0.5.2.
4. If upgrading, replace the existing plugin rather than creating a second copy. Keep backups outside `BepInEx/plugins`. Restart the game to load the revision.

## Use

In single-player, choose **SR-116 Pathfinder** in a loadout station that accepts the native **ARAD-116**, select a unit target, then use the normal **Fire Weapon** command. No prototype hotkey is required. Native single/double/internal racks retain their ammunition and launch sequence. Compatible ARAD mounts from other mods are discovered automatically; every third-party bay fit has not been verified.

The target's position is captured as a **fixed coordinate at launch**. The weapon does not continue chasing a moving unit or accept arbitrary map-point designation. It flares before opening its fairing, releases the same carried sensor with its motor running, and then attacks the captured coordinate using the native warhead. The released sensor has a finite 240-second lifetime and retains native damage.

## This version

- Preserves the coordinate-guidance corrections from 0.5.1: marked carriers ignore native ARM radar acquisition and stale proxy-fuse targets; normal ARAD missiles keep native behavior.
- Pathfinder radar signature is **1.5 times the native ARAD donor** (observed 0.03 versus 0.02 in game units). The native ARAD and detached Eyeball are unchanged. This does not mean 50% extra detection range.
- Preserves native weapon firing, smooth sensor attitude changes, opening/discarded fairing, late-loaded rack compatibility, parachute and datalink.

## Validation and limits

Private offline game tests verified launch, sensor release, parachute, datalink and coordinate strikes. The 0.5.1 guidance baseline detonated within its unchanged 30 m criterion in three surface cases: 22.60 m, 29.58 m and 18.34 m. A full baseline run fired two Medusa rounds through the normal weapon station, released two sensors and detected two new targets.

The **0.5.2 tested binary is retained unchanged**. Its focused test checked live radar-signature values before/after release and under parachute, including repeated registration without compounding. The complete 0.5.1 flight suite was not repeated for that scalar change. Current publication checks cover file identity, compiled-source equivalence, package integrity and dependencies; they are not a new flight test.

**Multiplayer is unsupported.** Maximum range, the complete terrain/wind/moving-target envelope, all third-party compartments and every mod combination remain unvalidated. Deliberate fixture-aircraft teardown produced native cleanup exceptions in the earlier tests. Do not treat this experimental release as a complete combat-envelope acceptance.

## Source

The repository includes the behavior source, private regression fixture and Blueprinter authoring recipe. Game/Unity assemblies, the Blueprinter installation and native extracted assets are not included. `build.ps1` needs a local compatible game installation and an existing C# compiler. The historical build was not deterministic; rebuilding is checked for equivalent IL, rather than promised to match the original DLL byte for byte. See `QA.md` and `authoring/README.md`.
