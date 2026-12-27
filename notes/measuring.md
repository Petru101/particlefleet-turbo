# Measuring speed

Read before profiling a map or claiming that a change is faster.

## Which tool
- **`[SelfTest] Trial = true`** (`Trial.cs`, `tools/trial.py`): the one to trust for "does this fast path help". Every
  tick of a run each listed fast path is switched on or off at random, and a least-squares fit gives what each saves, with a
  95% range. One 450-tick run (~70 s) measures all of them under the same load, at the same moments of the map. Give a new
  fast path a flag in `Trial.cs` (and its name in `Names`, `All`, `Set`) while testing it. Use it with `Order = on`,
  `SectionTiming = false` and `VerifyFastPaths = false`. If the range includes zero, the gain isn't proven.
- **`SectionTiming`**: finds where to look. Each mark costs ~0.5 us, so on #2013 (~18,000 marks a frame) it adds ~9 ms and
  overstates particles. Marks are flat: code after the last mark in an instrumented method is charged to that mark
  (`LatheWeapon.FireAtStruc` showed 11.8 ms; it takes 0.4).
- **`TimedMethods`**: start to return. Its hooks run outermost (`Priority.First`/`Last`); with default priority, a fast
  path whose prefix returns false ran before the timer started and read as ~0 ms.
- **Two DLLs, one run each**: only when the machine is quiet. With a VM and the real game running, the same build varied by
  8-25% between runs, more than most gains.

## #2013 save-1, 450 ticks, Trial
| fast path | game update | 95% range |
|---|---|---|
| omni target checks (`latheunits`) | -3.8 ms | -5.4 .. -2.4 |
| lightning | -3.6 ms | -5.1 .. -1.8 |
| built structure counts | -2.0 ms | -3.6 .. -0.4 |
| plasma decay | -1.9 ms | -3.6 .. -0.2 |
The machine was busy (VM, the real game). Correctness: 170 ticks off vs on, saves identical; 100k block searches, 239k
skipped plasma quads, 24k omni skips, 0 mismatches.
The 0.8.0 release zip, 150 ticks off vs on: saves identical on #2013, #1163, #1276 and #1969; 0 mismatches in the last three.
