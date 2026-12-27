namespace ParticleFleetTurbo
{
    /// <summary>
    /// Developer tool (<c>[SelfTest] Trial</c>): turns each fast path listed here on or off at random every tick of a run,
    /// and logs which were on next to each frame's times. tools/trial.py works out what each one saves. Unlike runs with
    /// different DLLs, both sides see the same moments of the map and the same load on the machine, and unlike
    /// SectionTiming it adds no timestamps (~0.5 us each, which inflates code called thousands of times a frame).
    /// A new fast path under test gets a flag here; all are on outside a trial.
    /// </summary>
    internal static class Trial
    {
        public static bool Running;
        public static bool Lightning = true, BuiltBlocks = true, LatheUnits = true, PlasmaDecay = true;
        public const string Names = "lightning,builtblocks,latheunits,plasmadecay";
        public const int All = 15;
        public static int Mask = All;

        private static readonly System.Random Random = new System.Random(1);

        public static void Next()
        {
            if (Running)
                Set(Random.Next(All + 1));
        }

        public static void Set(int mask)
        {
            Mask = mask;
            Lightning = (mask & 1) != 0;
            BuiltBlocks = (mask & 2) != 0;
            LatheUnits = (mask & 4) != 0;
            PlasmaDecay = (mask & 8) != 0;
        }
    }
}
