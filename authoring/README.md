# Blueprinter content recipe

The shipped 0.5.0 `.nobp` bundle is intentionally reused by runtime 0.5.2. Do not rebuild it merely to change the behavior version.

The included editor builder documents the original Unity 2022.3.62f2 / Blueprinter 2.1.1 export: native placeholder donors are resolved from the user's local Blueprinter `_donotship` tree, authored bay meshes/materials are generated from the Geometry recipe, four native ARAD racks receive authored visuals and distinct Pathfinder definition/WeaponInfo identity. The builder calls Blueprinter's `ModBuilder` to preserve native-reference handling.

`prepare_geometry.workspace.py` is the historical geometry-extraction recipe for the parent workspace. It requires adapting the source/project roots when used outside that workspace; it is not an automatic bootstrap for a fresh Unity project. Supply a correctly synchronized local Blueprinter authoring project and place generated Geometry code in the authoring asmdef before calling `PathfinderAuthoring.BuildPathfinder.Run`. `JP_PATHFINDER_OUTPUT` must be an absolute output directory. Do not redistribute the `_donotship` tree, native extracted assets or generated Library.

A fresh end-to-end content rebuild is not part of this publication's acceptance. The release uses the exact previously tested content bundle.
