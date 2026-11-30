# Validation scope

## Runtime identity

- Plugin: `jp.staged-recon.prototype`, version 0.5.2; package ID `JPStagedReconPrototype`.
- DLL SHA256: `f367b490d156befe27fbbb303768d6252d41d965e4a77d1be7538734d66384b6`.
- Blueprinter content version 0.5.0, SHA256: `7df0121217dc076eb2121ff3eb52ac565d3f6e098f1e16ae57a9a6a788a91566`.
- Target game 0.34.6, BepInEx 5, Blueprinter 2.1.1+.

## Historical private game evidence

0.5.1 regression run: native ARAD positive control acquired radar normally; marked Pathfinder cleared stale target/fuse state. Surface-target detonation errors were 22.60, 29.58 and 18.34 m, within the unchanged 30 m criterion. Full run: Medusa two-shot loadout, two distinct carriers/sensor releases, compatible late-loaded custom rack, native parachute and two new datalink contacts. Visual-rate observation used a 50 ms window.

0.5.2 focused run: ARAD definition/live RCS 0.02; Pathfinder definition/live/after separation/repeated registration 0.03; Eyeball stowed/separated/under parachute 0.02. The donor and sensor were not modified. No radar detection-range measurement. Native signature result and selected baseline validation summaries are in `evidence/`; raw logs, event streams and installation receipts are excluded from this public source package.

## Publication checks

Check the existing tested DLL and bundle hashes, rebuild the checked-in behavior source and compare assembly IL/contracts with the tested DLL, inspect package paths/content/CRC, then verify GitHub asset digests and anonymous downloads. Source rebuilding is not a repeated flight test. The historical compiler invocation was nondeterministic; output bytes may differ while IL/contracts match.

## Unvalidated

No multiplayer acceptance or support; no full range/terrain/wind/moving-target envelope, broad mod-stack test or certification of every third-party compartment. Native cleanup exceptions during deliberate test-aircraft removal are documented; passing result files do not assert a completely error-free teardown. Native runtime identity/replication APIs alone do not establish network compatibility.
