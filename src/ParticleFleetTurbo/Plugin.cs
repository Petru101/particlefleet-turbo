using System.Collections.Generic;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace ParticleFleetTurbo
{
    [BepInPlugin("petru.particlefleet.turbo", "Particle Fleet Turbo", "0.8.0")]
    public class Plugin : BaseUnityPlugin
    {
        private ConfigEntry<bool> turboEnabled;
        private ConfigEntry<KeyboardShortcut> turboKey;
        private ConfigEntry<bool> profilerEnabled;
        private ConfigEntry<bool> statementTiming;
        private ConfigEntry<bool> sectionTiming;
        private ConfigEntry<bool> allocTracking;
        private ConfigEntry<float> slowUpdateMs;
        private ConfigEntry<string> sectionMethods;
        private ConfigEntry<string> timedMethods;
        private ConfigEntry<int> meshUpdateInterval;
        private ConfigEntry<KeyboardShortcut> selfTestKey;
        private ConfigEntry<int> selfTestTicks;
        private ConfigEntry<bool> selfTestBrokenCacheRun;
        private ConfigEntry<string> selfTestOrder;
        private ConfigEntry<bool> verifyFastPaths;
        private ConfigEntry<bool> skipDialogue;
        internal static BepInEx.Logging.ManualLogSource Log;
        private ConfigEntry<bool> showRangeCircles;
        private ConfigEntry<int> collectPickupsAtTick;
        private ConfigEntry<int> fakePickupEveryTicks;
        private ConfigEntry<bool> trial;
        private ConfigEntry<string> autoRunSave;
        private ConfigEntry<string> dataDir;
        private bool autoRunStarted;
        private ConfigEntry<KeyboardShortcut> overlayKey;
        private ConfigEntry<float> reportSeconds;

        private bool showOverlay;
        private float nextReport;
        private string overlayText = "";

        private void Awake()
        {
            turboEnabled = Config.Bind("Turbo", "Enabled", true, "Enable the engine optimizations for map scripts.");
            turboKey = Config.Bind("Turbo", "ToggleKey", new KeyboardShortcut(KeyCode.F10), "Toggle the optimizations in-game (for A/B comparison).");
            selfTestKey = Config.Bind("SelfTest", "Key", KeyboardShortcut.Empty, "Developer tool (e.g. F11): replay the current mission with Turbo off/off/on and save each result for comparison.");
            selfTestTicks = Config.Bind("SelfTest", "Ticks", 300, "Game ticks per self-test run.");
            selfTestBrokenCacheRun = Config.Bind("SelfTest", "BrokenCacheRun", false,
                "Add a run with cache invalidation disabled; its save should differ, proving the test can catch stale results.");
            selfTestOrder = Config.Bind("SelfTest", "Order", "off,off,on", "Turbo state of each self-test run, in order (off vs off shows the game's own run-to-run variation).");
            verifyFastPaths = Config.Bind("SelfTest", "VerifyFastPaths", false, "Developer tool: also run the engine's own code next to each fast path and count calls where the results differ (slow).");
            showRangeCircles = Config.Bind("SelfTest", "ShowRangeCircles", false, "Developer tool: keep every ship's range circles visible during self-test runs, as if selected (hidden circles aren't rebuilt).");
            collectPickupsAtTick = Config.Bind("SelfTest", "CollectPickupsAtTick", 0, "Developer tool: at this tick of each self-test run, collect every pickup on the map (0 = never).");
            trial = Config.Bind("SelfTest", "Trial", false, "Developer tool: turn the fast paths in Trial.cs on and off at random every tick; tools/trial.py reads the run's frame log.");
            fakePickupEveryTicks = Config.Bind("SelfTest", "FakePickupEveryTicks", 0, "Developer tool: every this many ticks of a self-test run, do what collecting a pickup does: dialogue, effect, sound, event (0 = never).");
            autoRunSave = Config.Bind("SelfTest", "AutoRunSave", "",
                "Developer tool: path of a save to self-test automatically from the main menu; the game quits when done.");
            dataDir = Config.Bind("SelfTest", "DataDir", "",
                "Developer tool: use this folder instead of Documents/My Games/particlefleet, so test runs don't touch real (cloud-synced) data.");
            profilerEnabled = Config.Bind("Profiler", "Enabled", false, "Always measure time spent in PRPL scripts and log a report periodically (it is also on while the overlay is shown).");
            statementTiming = Config.Bind("Profiler", "StatementTiming", false, "Also time each PRPL command type (adds overhead to cheap commands).");
            sectionTiming = Config.Bind("Profiler", "SectionTiming", false, "Also split the engine's own per-frame time into sections (read at startup).");
            sectionMethods = Config.Bind("Profiler", "SectionMethods",
                "GameSpace.GameUpdate, SpaceModule.GameUpdate, Module.GameUpdate, CommandModule.GameUpdate, Land.UpdateSubmeshes",
                "Methods (Type.Method, comma-separated) whose calls SectionTiming splits; every mark adds a little time, so fine-grained lists overstate small, frequent calls.");
            slowUpdateMs = Config.Bind("Profiler", "SlowUpdateMs", 80f, "With SectionTiming: list the sections behind each game update slower than this (read at startup).");
            allocTracking = Config.Bind("Profiler", "AllocTracking", false, "With SectionTiming: also charge managed heap growth to the sections (read at startup).");
            timedMethods = Config.Bind("Profiler", "TimedMethods", "",
                "Methods (Type.Method, comma-separated) to time from start to return in the profiler report (read at startup).");
            skipDialogue = Config.Bind("Gameplay", "SkipDialogue", false,
                "Close map dialogue boxes as soon as they open, as if you pressed their Skip button. Fading one-line messages still show.");
            meshUpdateInterval = Config.Bind("Turbo", "MeshUpdateInterval", 6,
                "Redraw a changed land or plasma chunk only every this many frames, chunks taking turns (1 = every frame, like the game). Saves a lot on maps with spreading mire; only the picture can lag, by up to this many frames minus one.");
            overlayKey = Config.Bind("Profiler", "OverlayKey", new KeyboardShortcut(KeyCode.F9), "Toggle the on-screen profiler overlay.");
            reportSeconds = Config.Bind("Profiler", "ReportSeconds", 10f, "Seconds between profiler reports in the BepInEx log.");
        }

        // Patching touches Assembly-CSharp; doing it from Awake loads that assembly while Unity 5.3 is
        // still registering scripts, which leaves every UI MonoBehaviour "missing" (black screen).
        /// <summary>"Type.Method", or "Type.Method()" for the parameterless overload of an overloaded method.</summary>
        private static System.Reflection.MethodInfo FindMethod(string name)
        {
            string[] parts = name.Trim().Split('.');
            if (parts.Length != 2)
                return null;
            var type = AccessTools.TypeByName(parts[0]);
            return parts[1].EndsWith("()")
                ? AccessTools.Method(type, parts[1].Substring(0, parts[1].Length - 2), System.Type.EmptyTypes)
                : AccessTools.Method(type, parts[1]);
        }

        private void Start()
        {
            Log = Logger;
            Profiler.Enabled = profilerEnabled.Value;
            Profiler.StatementTiming = statementTiming.Value;
            Turbo.Set(turboEnabled.Value);
            SelfTest.Order = selfTestOrder.Value;
            SpaceModuleTargetPatch.Verify = verifyFastPaths.Value;
            CircleOverlapPatch.Verify = verifyFastPaths.Value;
            HullTextureCachePatch.Verify = verifyFastPaths.Value;
            SelfTest.ShowRangeCircles = showRangeCircles.Value;
            SelfTest.CollectPickupsAtTick = collectPickupsAtTick.Value;
            Trial.Running = trial.Value;
            SelfTest.FakePickupEveryTicks = fakePickupEveryTicks.Value;
            SkipDialoguePatch.Enabled = skipDialogue.Value;
            var harmony = new Harmony("petru.particlefleet.turbo");
            harmony.PatchAll(typeof(Plugin).Assembly);
            MeshUploads.Interval = System.Math.Max(1, meshUpdateInterval.Value);
            if (sectionTiming.Value)
            {
                Sections.Enabled = true;
                Sections.TrackAllocs = allocTracking.Value;
                Sections.SlowFrameMs = slowUpdateMs.Value;
                MeshUploads.Timing = true;
                foreach (string name in sectionMethods.Value.Split(','))
                {
                    var method = FindMethod(name);
                    if (method != null)
                        Sections.Instrument(harmony, method);
                    else
                        Logger.LogWarning("SectionMethods: no method " + name);
                }
            }
            foreach (string name in timedMethods.Value.Split(','))
            {
                if (name.Trim() == "")
                    continue;
                var method = FindMethod(name);
                if (method != null)
                    MethodTimer.Time(harmony, method);
                else
                    Logger.LogWarning("TimedMethods: no method " + name);
            }
            if (dataDir.Value != "")
            {
                DataDirRedirect.Dir = dataDir.Value.TrimEnd('/', '\\') + "/";
                harmony.Patch(AccessTools.Method(typeof(FileManager), nameof(FileManager.GetPlatformBaseDir)),
                    prefix: new HarmonyMethod(typeof(DataDirRedirect), nameof(DataDirRedirect.Prefix)));
                Logger.LogInfo("Game data folder redirected to " + DataDirRedirect.Dir);
            }
            Logger.LogInfo("Particle Fleet Turbo patches applied");
        }

        private void Update()
        {
            if (overlayKey.Value.IsDown())
            {
                showOverlay = !showOverlay;
                Profiler.Enabled = profilerEnabled.Value || showOverlay;
                Profiler.Reset();
                overlayText = "Measuring...";
            }
            if (!autoRunStarted && autoRunSave.Value != "" && Time.realtimeSinceStartup > 10f && FindObjectOfType<MainMenu>() != null)
            {
                autoRunStarted = true;
                Logger.LogInfo("Auto-run self-test of " + autoRunSave.Value);
                SelfTest.StartFromFile(Logger, System.IO.Path.Combine(Paths.BepInExRootPath, "turbo-selftest"), selfTestTicks.Value,
                    selfTestBrokenCacheRun.Value, autoRunSave.Value);
            }
            if (autoRunStarted && SelfTest.Finished)
            {
                Logger.LogInfo("Auto-run finished, quitting");
                Application.Quit();
            }
            if (selfTestKey.Value.IsDown())
                SelfTest.Start(Logger, System.IO.Path.Combine(Paths.BepInExRootPath, "turbo-selftest"), selfTestTicks.Value, selfTestBrokenCacheRun.Value);
            if (turboKey.Value.IsDown() && !SelfTest.Busy)
            {
                Turbo.Set(!Turbo.Enabled);
                Profiler.Reset();
                nextReport = Time.realtimeSinceStartup + reportSeconds.Value;
                overlayText = "Turbo " + (Turbo.Enabled ? "ON" : "OFF") + " - measuring...";
                Logger.LogInfo(overlayText);
            }

            if (!Profiler.Enabled || SelfTest.Busy || Time.realtimeSinceStartup < nextReport)
                return;
            nextReport = Time.realtimeSinceStartup + reportSeconds.Value;
            if (Profiler.Frames == 0)
                return;
            overlayText = "Turbo " + (Turbo.Enabled ? "ON" : "OFF") + " | " + Profiler.Report(12, 20);
            Logger.LogInfo("Profiler report\n" + overlayText);
            Profiler.Reset();
        }

        private void OnGUI()
        {
            if (!showOverlay)
                return;
            GUI.Box(new Rect(10, 10, 620, 560), "");
            GUI.Label(new Rect(20, 15, 600, 550), overlayText);
        }
    }

    [HarmonyPatch(typeof(CrplCore), nameof(CrplCore.GameUpdate))]
    internal static class CrplCoreGameUpdatePatch
    {
        private static void Prefix() => Profiler.CoreBegin();
        private static void Finalizer(CrplCore __instance) => Profiler.CoreEnd(__instance);
    }

    [HarmonyPatch(typeof(GameSpace), "Update")]
    internal static class GameSpaceUpdatePatch
    {
        private static void Prefix()
        {
            Profiler.UpdateBegin();
            Sections.Begin();
            MeshUploads.InFrameRefresh = Turbo.Enabled;
        }

        private static void Postfix(GameSpace __instance)
        {
            MeshUploads.InFrameRefresh = false;
            Sections.End();
            Profiler.UpdateEnd(Time.unscaledDeltaTime);
            SelfTest.AfterGameUpdate(__instance);
            HullTextureCachePatch.PrewarmSpawners(__instance, Plugin.Log);
        }

        private static void Finalizer() => MeshUploads.InFrameRefresh = false;
    }

    [HarmonyPatch(typeof(CrplCore), "ProcessCommands")]
    internal static class ProcessCommandsPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var statementField = AccessTools.Field(typeof(CrplCore.Command), nameof(CrplCore.Command.statement));
            var onStatement = AccessTools.Method(typeof(Profiler), nameof(Profiler.OnStatement));
            bool patched = false;
            foreach (var instruction in instructions)
            {
                yield return instruction;
                if (!patched && instruction.LoadsField(statementField))
                {
                    yield return new CodeInstruction(OpCodes.Dup);
                    yield return new CodeInstruction(OpCodes.Call, onStatement);
                    patched = true;
                }
            }
        }
    }

    internal static class DataDirRedirect
    {
        public static string Dir;

        public static bool Prefix(ref string __result)
        {
            __result = Dir;
            return false;
        }
    }
}
