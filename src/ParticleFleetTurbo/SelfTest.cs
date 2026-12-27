using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Logging;

namespace ParticleFleetTurbo
{
    /// <summary>
    /// Determinism check: snapshots the current mission, then replays it from the snapshot for a fixed number of
    /// ticks with Turbo off, off again (to measure the game's own run-to-run variation) and on, saving each result.
    /// tools/compare_saves.py diffs the saves.
    /// </summary>
    internal static class SelfTest
    {
        private enum State { Idle, Loading, Running }

        private static ManualLogSource log;
        private static string dir;
        private static int ticks;
        private static bool turboAfter;
        private static bool profilerAfter;

        private static State state = State.Idle;
        private struct Run
        {
            public bool Turbo;
            public bool BrokenCache;
        }

        private static readonly Queue<Run> Runs = new Queue<Run>();
        private static int runIndex;
        private static GameSpace previousInstance;
        private static int startCount;
        private static GameSpace.CATEGORY category;
        private static int heapID;

        /// <summary>Set when the test finishes; used by the auto-run mode to quit the game.</summary>
        public static bool Finished;

        public static bool Busy => state != State.Idle;

        public static void Start(ManualLogSource logger, string outputDir, int tickCount, bool brokenCacheRun)
        {
            GameSpace game = GameSpace.instance;
            if (Busy || game == null || GameSpace.editMode)
            {
                logger.LogWarning("Self-test needs a running (non-editor) mission and no test in progress.");
                return;
            }
            Prepare(logger, outputDir, tickCount);
            game.paused = true;
            SaveGameManager.SaveMission(SnapshotPath, includeGUID: true);
            log.LogInfo($"Self-test: snapshot at tick {game.updateCount} -> {SnapshotPath}");
            category = GameSpace.launchCategory;
            heapID = GameSpace.heapID;
            Begin(brokenCacheRun);
        }

        /// <summary>Runs the test from a save file (used by auto-run, e.g. from the main menu).</summary>
        public static void StartFromFile(ManualLogSource logger, string outputDir, int tickCount, bool brokenCacheRun, string savePath)
        {
            if (Busy)
                return;
            Prepare(logger, outputDir, tickCount);
            File.Copy(savePath, SnapshotPath, overwrite: true);
            log.LogInfo($"Self-test: snapshot from {savePath}");
            category = GameSpace.CATEGORY.NONE;
            heapID = -1;
            Begin(brokenCacheRun);
        }

        private static void Prepare(ManualLogSource logger, string outputDir, int tickCount)
        {
            log = logger;
            dir = outputDir;
            ticks = tickCount;
            turboAfter = Turbo.Enabled;
            profilerAfter = Profiler.Enabled;
            Profiler.Enabled = true;
            Finished = false;
            Directory.CreateDirectory(dir);
            File.Delete(Path.Combine(dir, "results.txt"));
        }

        /// <summary>Turbo state of each run, e.g. "off,off,on".</summary>
        public static string Order = "off,off,on";
        public static bool ShowRangeCircles;
        /// <summary>Developer tool: at this tick of each run, collect every pickup on the map (0 = never).</summary>
        public static int CollectPickupsAtTick;
        /// <summary>Developer tool: every this many ticks, do what collecting a pickup does (dialogue, effect, sound, event).</summary>
        public static int FakePickupEveryTicks;
        private static int fakePickups;

        private static void Begin(bool brokenCacheRun)
        {
            Runs.Clear();
            foreach (string run in Order.Split(','))
                Runs.Enqueue(new Run { Turbo = run.Trim() == "on" });
            // Sanity check of the test itself: with cache invalidation disabled the saves should differ.
            if (brokenCacheRun)
                Runs.Enqueue(new Run { Turbo = true, BrokenCache = true });
            runIndex = 0;
            NextRun();
        }

        private static void CollectPickups()
        {
            int n = 0;
            foreach (var type in new[] { typeof(ShipPickup), typeof(InfoPickup), typeof(OmniPickup), typeof(AmpGem), typeof(Pickup) })
            {
                var collected = HarmonyLib.AccessTools.Method(type, "Collected");
                foreach (UnityEngine.Object unit in UnityEngine.Object.FindObjectsOfType(type))
                {
                    log.LogInfo($"Self-test: collecting {type.Name} {unit.name}");
                    collected.Invoke(unit, null);
                    n++;
                }
            }
            log.LogInfo($"Self-test: collected {n} pickups");
        }

        private static void FakePickup(GameSpace game)
        {
            var names = new System.Collections.Generic.List<string>();
            foreach (string name in game.conversationsManager.GetConversations().Keys)
                if (name != "MISSION_START" && name != "MISSION_END")
                    names.Add(name);
            var pos = new UnityEngine.Vector3(GameSpace.GAMESPACE_WIDTH / 2f, GameSpace.GAMESPACE_HEIGHT / 2f, 0f);
            if (names.Count > 0)
                game.conversationsManager.ShowConversation(names[fakePickups % names.Count], singleMode: false, 2f, 8f);
            game.TKpickupObjectPool.GetObject(pos);
            AudioController.Play("Pickup");
            GameEventManager.instance.AddEventAtPixel(GameEventManager.EVENT_TYPE.GOOD, "TEST PICKUP " + fakePickups, pos);
            if (++fakePickups % 100 == 0)
                log.LogInfo($"Self-test: {fakePickups} fake pickups");
        }

        private static string SnapshotPath => Path.Combine(dir, "snapshot.pf1");

        private static void NextRun()
        {
            if (Runs.Count == 0)
            {
                Turbo.Set(turboAfter);
                CoresWithVarCache.BreakInvalidation = false;
                Profiler.Enabled = profilerAfter;
                state = State.Idle;
                Finished = true;
                log.LogInfo($"Self-test finished: results in {dir}");
                return;
            }
            Run run = Runs.Dequeue();
            bool turbo = run.Turbo;
            runIndex++;
            Turbo.Set(turbo);
            CoresWithVarCache.BreakInvalidation = run.BrokenCache;
            previousInstance = GameSpace.instance;
            state = State.Loading;
            log.LogInfo($"Self-test run {runIndex}: Turbo {(turbo ? "ON" : "OFF")}{(run.BrokenCache ? " (cache invalidation disabled)" : "")}, loading snapshot");
            LoadingScreen.LoadGame(SnapshotPath, embeddedLoad: false, editMode: false, category, heapID);
        }

        /// <summary>Called after every GameSpace.Update.</summary>
        public static void AfterGameUpdate(GameSpace game)
        {
            switch (state)
            {
                case State.Loading:
                    if (game == previousInstance)
                        return;
                    // Loaded missions wait on the fleet/launch panel; press Launch the way the player would.
                    if (game.openingPanel != null && game.openingPanel.gameObject.activeSelf)
                    {
                        game.openingPanel.MainLaunchClicked();
                        return;
                    }
                    startCount = game.updateCount;
                    Profiler.Reset();
                    Profiler.FrameLog = new System.Text.StringBuilder();
                    game.SPEED_MULTIPLE = 1f;
                    game.paused = false;
                    // The engine's UnityEngine.Random is seeded from the clock at startup and some units use it.
                    UnityEngine.Random.seed = 1;
                    state = State.Running;
                    break;
                case State.Running:
                    Trial.Next();
                    // A save made after winning shows the results panel (paused) again; continue the way the player did.
                    MissionCompletePanel results = game.gameControls.missionCompletePanel;
                    if (results != null && results.gameObject.activeSelf)
                        results.KeepPlaying();
                    if (ShowRangeCircles)
                    {
                        foreach (CommandModule ship in game.commandModules)
                            ship.moduleRangeIndicators.Show();
                    }
                    if (CollectPickupsAtTick > 0 && game.updateCount - startCount == CollectPickupsAtTick)
                        CollectPickups();
                    if (FakePickupEveryTicks > 0 && game.updateCount > startCount && (game.updateCount - startCount) % FakePickupEveryTicks == 0)
                        FakePickup(game);
                    if (game.updateCount - startCount < ticks)
                        return;
                    Trial.Set(Trial.All);
                    game.paused = true;
                    string label = Turbo.Enabled ? (CoresWithVarCache.BreakInvalidation ? "on-brokencache" : "on") : "off";
                    string path = Path.Combine(dir, $"run{runIndex}-turbo-{label}.pf1");
                    SaveGameManager.SaveMission(path, includeGUID: true);
                    string timing = $"run {runIndex} Turbo {label}: real frame {Profiler.FrameMs:F1} ms, " +
                                    $"GameSpace.Update {Profiler.UpdateMs:F1} ms, scripts {Profiler.ScriptMs:F1} ms" +
                                    (SpaceModuleTargetPatch.Verify ? $", target search verified {SpaceModuleTargetPatch.Calls} calls, {SpaceModuleTargetPatch.Mismatches} mismatches" +
                                     $", block searches {BlockSearchPatches.Calls} calls, {BlockSearchPatches.Mismatches} mismatches" +
                                     $", lathe land unit skips {LatheLandUnitPatch.Skipped}, {LatheLandUnitPatch.Mismatches} mismatches" +
                                     $", lathe unit skips {LatheUnitPatch.Skipped}, {LatheUnitPatch.Mismatches} mismatches" +
                                     $", plasma quads skipped {PlasmaDecayPatch.Skipped}, {PlasmaDecayPatch.Mismatches} mismatches" +
                                     $", lightning segments {LightningPatches.Calls}, largest difference {LightningPatches.MaxError:G3}" +
                                     $", attraction fields {AttractionFieldPatch.Calls} calls, {AttractionFieldPatch.Mismatches} mismatches" +
                                     $", circle overlaps {CircleOverlapPatch.Calls} calls, {CircleOverlapPatch.Mismatches} mismatches" +
                                     $", hull textures {HullTextureCachePatch.Hits} reused, {HullTextureCachePatch.Misses} painted, {HullTextureCachePatch.Mismatches} mismatches" : "");
                    File.WriteAllText(Path.Combine(dir, $"run{runIndex}-frames.tsv"), Profiler.FrameLog.ToString());
                    Profiler.FrameLog = null;
                    var gcWatch = System.Diagnostics.Stopwatch.StartNew();
                    GC.Collect();
                    timing += $", forced GC {gcWatch.Elapsed.TotalMilliseconds:F0} ms";
                    File.AppendAllText(Path.Combine(dir, "results.txt"), timing + "\n" + Profiler.Report(12, 20) + "\n");
                    log.LogInfo($"Self-test {timing}; ran {game.updateCount - startCount} ticks -> {path}");
                    NextRun();
                    break;
            }
        }
    }
}
