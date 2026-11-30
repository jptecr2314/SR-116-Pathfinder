# SR-116 Pathfinder 0.5.2

First GitHub prerelease of the tested single-player reconnaissance carrier.

**Developed with AI assistance:** C# behavior, authoring tools, documentation and verification. The project owner directs the design and approves publication. See `AI_ASSISTANCE.md` and `QA.md` in the package/repository.

- Native loadout and firing on ARAD-compatible stations, including discovered compatible mounts from other mods.
- Lofted Eyeball Mk.II release with motor ignition, smooth attitude transitions, native parachute and faction datalink.
- After sensor release, the carrier attacks the fixed coordinates captured at launch; stale ARM radar acquisition and proxy-fuse state are suppressed only for marked carriers.
- Pathfinder RCS is 1.5 times the native ARAD donor; ARAD and detached Eyeball remain unchanged.

Install the **complete `SR-116-Pathfinder-0.5.2.zip`**, including the intentionally unchanged **0.5.0 `.nobp` content bundle**. Requires Nuclear Option **0.34.6**, BepInEx **5**, and Blueprinter **2.1.1+**, installed separately. See README for folder layout and controls. Do not install the source archive as the mod.

Published DLL is the previously tested 0.5.2 binary. Guidance tests are inherited from 0.5.1; 0.5.2 checked the signature change through launch, separation and parachute. **Experimental, single-player only; multiplayer is unsupported.** Full terrain/wind/range and all third-party mod combinations remain unvalidated.
