# Maps looked at

What was slow on each and what is left (ms per frame; the budget is 33). #1402 is in CLAUDE.md, under Why.

Map #1494 (no scripts, 16 player ships with 230 particle-beam "space" modules, spreading mire) was engine-bound:
`SpaceModule.FindNearestEnemy` (every module scans ~2800 cells every tick) and full land-mesh re-uploads.

Map #1163 (~180 land omnis with lathes, spreading mire) felt like "a second lost every 10 s": not freezes but most
frames 34-50 ms. Cost was the omnis' per-tick target searches, which almost always find nothing.

Map #955 (mire spreading everywhere) ran at ~60% speed: land/plasma mesh writes, ~1.7 ms each in Unity 5.3
(see notes/mesh-uploads.md).

Map #1276 (16 big ships, ~1100 modules, 134 land omnis, 2500 particles) has no single hot spot: 92-106 ms off,
55 ms with 0.4.0, ~47 ms now. Left: lathe beam drawing (`LatheLineManager.SetPositions` restarts two particle
systems every call, 2.6 ms; skipping that would change the look), land redraws, hull updates, particles.

Map #504 (24 ships, 108 land omnis, 5000 particles + 8200 bonds) is 51 ms with 0.5.0 (72 off) and nothing
safe is left that pays: particle physics (~11 ms) is bound by scattered memory reads, not code (see Tried and dropped).

Map #1990 (ships, otherwise near full speed) "kept doing tiny freezes": garbage collections, ~40 ms every 6 s, driven by
533 KB of garbage per frame. Near the 33 ms budget a GC pause is a visible hitch even though the average looks fine.

Map #1969 (a won save, kept playing, 231 land omnis: the player raised the omni limit with Ferret) is 66 ms off, ~40 ms on
headless (48-60 ms in real play, more of it drawing). Left: omni beam restarts (~4 ms, native Play), shell spawning
(~4 ms, Instantiate), struc building; the structure searches themselves are 0.2 ms.

Map #743 froze 150-680 ms several times every 10 s: each ship spawner spawn painted the new ship's bump texture pixel by
pixel (`ShipPlan.GetBaseHeightTexture`, 100-500 ms for its big custom hulls). See `ShipFastPaths.cs` below.

Map #343 (79 ships, ~1100 modules, 2500 particles) is 94 ms off, 58-65 ms on, spread out: particles ~8 ms, module
placement ~3, energy mines 3.3 (pack path search 1.4), omnis 3, hulls 2.6; ~16 ms per frame is Unity drawing (MonoBehaviour
Update/LateUpdate scripts total only ~3 ms).

Map #2013 (166 friendly omnis, 128 stunners, 6000 particles, 177k unbuilt enemy structure cells, much plasma) runs at
9-13 fps in real play with 0.7.0 (updates up to 87 ms). Four fast paths take ~11 ms off a ~69 ms update
(old DLL vs new, save-1, 3 alternating runs of 300 ticks each: frame 73 → 59 ms, update 57 → 45, new faster in every
pair). Real play on the new build still drops to 9-12 fps in the heaviest stretches; different play, so its log
can't show the gain. While paused: 4 GCs in ~22 min. Left:
particles (the largest part), lathe beam restarts (3 ms), land redraws, hulls, ~20 ms of Unity drawing.
