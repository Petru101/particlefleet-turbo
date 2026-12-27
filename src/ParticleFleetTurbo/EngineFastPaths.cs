using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ParticleFleetTurbo
{
    /// <summary>
    /// SpaceModule's beam target search, same result: the engine scans the cells within range ring by ring and keeps
    /// the first cell with the lowest key (distance² for enemy particles, distance² + 10000 for shootable plasma).
    /// Most ships find nothing, so this scans row by row in a tight loop instead and breaks ties by the cell's
    /// position in the engine's ring order. The cell checks are the engine's (pure) ones.
    /// </summary>
    [HarmonyPatch(typeof(SpaceModule), "FindNearestEnemy")]
    internal static class SpaceModuleTargetPatch
    {
        /// <summary>Developer check: also run the engine's search and count calls where the results differ.</summary>
        public static bool Verify;
        public static long Calls, Mismatches;

        [HarmonyReversePatch]
        [HarmonyPatch(typeof(SpaceModule), "FindNearestEnemy")]
        private static void Original(SpaceModule instance, Transform transform, int R, out int chosenX, out int chosenY) =>
            throw new System.NotImplementedException();

        private static bool Prefix(SpaceModule __instance, Transform transform, int R, out int chosenX, out int chosenY)
        {
            chosenX = -1;
            chosenY = -1;
            if (!Turbo.Enabled)
                return true;
            Find(__instance, transform, R, out chosenX, out chosenY);
            if (Verify)
            {
                Original(__instance, transform, R, out int x, out int y);
                Calls++;
                if (x != chosenX || y != chosenY)
                    Mismatches++;
            }
            return false;
        }

        private static void Find(SpaceModule module, Transform transform, int R, out int chosenX, out int chosenY)
        {
            chosenX = -1;
            chosenY = -1;
            int w = GameSpace.GRID_WIDTH;
            int h = GameSpace.GRID_HEIGHT;
            List<ParticleBase>[] grid = Particles.instance.particleGrid;
            int cx = (int)(transform.localPosition.x / (float)GameSpace.GRID_SIZE);
            int cy = (int)(transform.localPosition.y / (float)GameSpace.GRID_SIZE);
            int[] terrain = GameSpace.instance.plasma.terrainData;
            int[] decay = GameSpace.instance.plasma.terrainDecayData;
            bool enemy = module.enemy;
            SpaceModule.FIRE_MODE mode = module.commandModule.particleBeamsMode;
            bool checkParticles = mode == SpaceModule.FIRE_MODE.ON || mode == SpaceModule.FIRE_MODE.PARTICLES;
            bool checkPlasma = mode == SpaceModule.FIRE_MODE.ON || mode == SpaceModule.FIRE_MODE.PLASMA;
            if (!checkParticles && !checkPlasma)
                return;
            int r2 = R * R;
            int rmax = R - 1;
            int bestKey = int.MaxValue;
            int bestRank = int.MaxValue;
            int y0 = System.Math.Max(cy - rmax, 0);
            int y1 = System.Math.Min(cy + rmax, h - 1);
            for (int y = y0; y <= y1; y++)
            {
                int dy = y - cy;
                int rem = r2 - dy * dy;
                if (rem < 0)
                    continue;
                int dxMax = (int)System.Math.Sqrt(rem);
                while (dxMax * dxMax > rem)
                    dxMax--;
                while ((dxMax + 1) * (dxMax + 1) <= rem)
                    dxMax++;
                if (dxMax > rmax)
                    dxMax = rmax;
                int x0 = System.Math.Max(cx - dxMax, 0);
                int x1 = System.Math.Min(cx + dxMax, w - 1);
                int row = y * w;
                for (int x = x0; x <= x1; x++)
                {
                    int idx = row + x;
                    bool plasmaHit = false;
                    if (checkPlasma)
                    {
                        int t = terrain[idx];
                        plasmaHit = t != 0 && ((t <= 10 && enemy) || (t > 10 && !enemy) || decay[idx] > 0);
                    }
                    List<ParticleBase> list = null;
                    if (checkParticles)
                    {
                        list = grid[idx];
                        if (list.Count == 0)
                            list = null;
                    }
                    if (!plasmaHit && list == null)
                        continue;
                    int dx = x - cx;
                    if (dx == 0 && dy == 0)
                        continue;
                    int d = dx * dx + dy * dy;
                    int rank = Rank(dx, dy, R);
                    if (list != null && Better(d, rank, bestKey, bestRank) && ContainsEnemyParticles(list, !enemy))
                    {
                        bestKey = d;
                        bestRank = rank;
                        chosenX = x;
                        chosenY = y;
                    }
                    else if (plasmaHit && Better(d + 10000, rank, bestKey, bestRank))
                    {
                        bestKey = d + 10000;
                        bestRank = rank;
                        chosenX = x;
                        chosenY = y;
                    }
                }
            }
        }

        private static bool Better(int key, int rank, int bestKey, int bestRank) => key < bestKey || (key == bestKey && rank < bestRank);

        // Position in the engine's scan: ring i = max(|dx|, |dy|); within a ring first the top/bottom rows (corners
        // included) by x, top before bottom, then the side columns by y, left before right.
        private static int Rank(int dx, int dy, int R)
        {
            int ax = dx < 0 ? -dx : dx;
            int ay = dy < 0 ? -dy : dy;
            int i = ax > ay ? ax : ay;
            int phase, pos, side;
            if (ay == i)
            {
                phase = 0;
                pos = dx + i;
                side = dy < 0 ? 0 : 1;
            }
            else
            {
                phase = 1;
                pos = dy + i;
                side = dx < 0 ? 0 : 1;
            }
            return ((i * 2 + phase) * (2 * R + 1) + pos) * 2 + side;
        }

        // SpaceModule.ContainsEnemyParticles with untargeted: false.
        private static bool ContainsEnemyParticles(List<ParticleBase> particles, bool lookForEnemy)
        {
            if (particles.Count == 1)
            {
                Particle particle = particles[0] as Particle;
                return particle.enemy == lookForEnemy && particle.slowedCount == 0 && particle.IsMoving(0.1f);
            }
            foreach (Particle particle in particles)
            {
                if (particle.enemy == lookForEnemy && particle.slowedCount == 0 && particle.IsMoving(0.1f))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Struc.GetNearestStruc and Land.GetNearestCoveredLand walk every 3x3 block in range (841 at the omni shot range)
    /// and every cell of the occupied ones, and keep the first nearest cell in walk order. This goes through the blocks
    /// in rings from the start outwards and stops once a ring can't hold anything nearer, breaking ties by the engine's
    /// walk order (<see cref="NearestCell"/>). On map #2013 a side has 177,000 unbuilt structure cells, so every block
    /// in range is occupied and the nearest one is next to the omni.
    /// </summary>
    internal static class BlockSearchPatches
    {
        public static long Calls, Mismatches;

        /// <summary>
        /// Nearest cell in range whose value lies in [min, max] and that nothing targets yet, or -1, -1.
        /// <paramref name="blocks"/> is zero for 3x3 blocks without any such cell.
        /// </summary>
        private static void NearestCell(int[] cells, int[] blocks, HashSet<object>[] targeting, int min, int max,
            int startX, int startY, int R, out int X, out int Y)
        {
            X = Y = -1;
            int size = GameSpace.LARGEGRID_CELLSIZE;
            int n = R / size, bx = startX / size, by = startY / size;
            int bw = GameSpace.LARGEGRID_WIDTH, bh = GameSpace.LARGEGRID_HEIGHT;
            int w = GameSpace.GRID_WIDTH, h = GameSpace.GRID_HEIGHT;
            int limit = R * R, best = int.MaxValue, bestRank = 0;
            for (int ring = 0; ring <= n; ring++)
            {
                // Closest any cell of this ring can be: the start sits up to size - 1 cells into its own block.
                int gap = ring * size - (size - 1);
                if (gap > 0 && gap * gap > best)
                    break;
                for (int j = -ring; j <= ring; j++)
                {
                    int ly = by + j;
                    if (ly < 0 || ly >= bh)
                        continue;
                    int step = j == -ring || j == ring || ring == 0 ? 1 : 2 * ring;
                    for (int i = -ring; i <= ring; i += step)
                    {
                        int lx = bx + i;
                        if (lx < 0 || lx >= bw || blocks[lx + ly * bw] == 0)
                            continue;
                        for (int cy = 0; cy < size; cy++)
                        {
                            int y = ly * size + cy;
                            if (y >= h)
                                break;
                            int dy = y - startY;
                            for (int cx = 0; cx < size; cx++)
                            {
                                int x = lx * size + cx;
                                if (x >= w)
                                    break;
                                int dx = x - startX;
                                int d = dx * dx + dy * dy;
                                if (d > limit || d > best)
                                    continue;
                                int value = cells[x + y * w];
                                if (value < min || value > max)
                                    continue;
                                int rank = ((lx + ly * bw) * size + cy) * size + cx;
                                if (d == best && rank > bestRank)
                                    continue;
                                HashSet<object> targets = targeting[x + y * w];
                                if (targets != null && targets.Count != 0)
                                    continue;
                                best = d;
                                bestRank = rank;
                                X = x;
                                Y = y;
                            }
                        }
                    }
                }
            }
        }

        [HarmonyPatch(typeof(Struc), nameof(Struc.GetNearestStruc))]
        internal static class StrucPatch
        {
            [HarmonyReversePatch]
            [HarmonyPatch(typeof(Struc), nameof(Struc.GetNearestStruc))]
            private static void Original(Struc instance, int startX, int startY, int R, bool built, out int X, out int Y) =>
                throw new System.NotImplementedException();

            private static bool Prefix(Struc __instance, int startX, int startY, int R, bool built, out int X, out int Y)
            {
                X = Y = -1;
                if (!Turbo.Enabled)
                    return true;
                NearestCell(__instance.strucData, built && Trial.BuiltBlocks ? BuiltBlocks.For(__instance) : __instance.strucBuiltLargeData, __instance.targetingStruc,
                    built ? 1001 : 1, built ? int.MaxValue : 1000, startX, startY, R, out X, out Y);
                if (SpaceModuleTargetPatch.Verify)
                {
                    Original(__instance, startX, startY, R, built, out int ox, out int oy);
                    Calls++;
                    if (ox != X || oy != Y)
                        Mismatches++;
                }
                return false;
            }
        }

        /// <summary>
        /// Built cells per 3x3 block for each side. The engine's own block counts include unbuilt cells, so a search for
        /// built ones went through every cell of an unbuilt area. Only Struc writes its cells: SetStruc one at a time
        /// (followed here), the rest wholesale (counted again).
        /// </summary>
        private class BuiltBlocks
        {
            private static readonly BuiltBlocks Red = new BuiltBlocks(), Blue = new BuiltBlocks();

            private int[] cells, counts;

            private static int Block(int x, int y) => x / GameSpace.LARGEGRID_CELLSIZE + y / GameSpace.LARGEGRID_CELLSIZE * GameSpace.LARGEGRID_WIDTH;

            public static int[] For(Struc struc)
            {
                BuiltBlocks b = struc.red ? Red : Blue;
                if (b.cells != struc.strucData)
                {
                    b.cells = struc.strucData;
                    b.counts = new int[GameSpace.LARGEGRID_WIDTH * GameSpace.LARGEGRID_HEIGHT];
                    for (int i = 0; i < b.cells.Length; i++)
                    {
                        if (b.cells[i] > 1000)
                            b.counts[Block(i % GameSpace.GRID_WIDTH, i / GameSpace.GRID_WIDTH)]++;
                    }
                }
                return b.counts;
            }

            [HarmonyPatch(typeof(Struc), nameof(Struc.SetStruc))]
            internal static class SetStrucPatch
            {
                private static void Prefix(Struc __instance, int cellX, int cellY, out bool __state) => __state = __instance.GetStruc(cellX, cellY) > 1000;

                private static void Postfix(Struc __instance, int cellX, int cellY, bool __state)
                {
                    BuiltBlocks b = __instance.red ? Red : Blue;
                    bool built = __instance.GetStruc(cellX, cellY) > 1000;
                    if (built != __state && b.cells == __instance.strucData)
                        b.counts[Block(cellX, cellY)] += built ? 1 : -1;
                }
            }

            [HarmonyPatch(typeof(Struc), nameof(Struc.SetStrucData))]
            internal static class SetStrucDataPatch
            {
                private static void Postfix(Struc __instance) => (__instance.red ? Red : Blue).cells = null;
            }

            [HarmonyPatch(typeof(Struc), nameof(Struc.ClearBuiltStruc))]
            internal static class ClearBuiltStrucPatch
            {
                private static void Postfix(Struc __instance) => (__instance.red ? Red : Blue).cells = null;
            }
        }

        [HarmonyPatch(typeof(Land), nameof(Land.GetNearestCoveredLand))]
        internal static class CoveredLandPatch
        {
            [HarmonyReversePatch]
            [HarmonyPatch(typeof(Land), nameof(Land.GetNearestCoveredLand))]
            private static void Original(Land instance, bool enemy, int startX, int startY, int R, int baseLand, out int X, out int Y) =>
                throw new System.NotImplementedException();

            private static bool Prefix(Land __instance, bool enemy, int startX, int startY, int R, int baseLand, out int X, out int Y)
            {
                X = Y = -1;
                if (!Turbo.Enabled)
                    return true;
                NearestCell(__instance.landCoveredData, enemy ? __instance.landCoveredBlueLargeData : __instance.landCoveredRedLargeData,
                    __instance.targetingLand, enemy ? int.MinValue : 1, enemy ? -1 : int.MaxValue, startX, startY, R, out X, out Y);
                if (SpaceModuleTargetPatch.Verify)
                {
                    Original(__instance, enemy, startX, startY, R, baseLand, out int ox, out int oy);
                    Calls++;
                    if (ox != X || oy != Y)
                        Mismatches++;
                }
                return false;
            }
        }
    }

    /// <summary>
    /// LatheWeapon.FireAtUnit asks Unity for both positions (eight native calls) for every enemy lathe target on the
    /// map. Same distance check with each position read once; the engine's method runs only when something is in range
    /// (otherwise it returns false without doing anything).
    /// </summary>
    [HarmonyPatch(typeof(LatheWeapon), "FireAtUnit")]
    internal static class LatheUnitPatch
    {
        public static long Skipped, Mismatches;

        private static bool Prefix(LatheWeapon __instance, ref bool __state)
        {
            __state = false;
            if (!Turbo.Enabled || !Trial.LatheUnits || AnyInRange(__instance))
                return true;
            Skipped++;
            __state = true;
            return SpaceModuleTargetPatch.Verify;
        }

        private static void Postfix(bool __result, bool __state)
        {
            if (__state && __result)
                Mismatches++;
        }

        private static bool AnyInRange(LatheWeapon lathe)
        {
            float range = lathe.FIRE_DIST_CELL * GameSpace.GRID_SIZE;
            float range2 = range * range;
            Vector3 from = lathe.transform.position;
            bool enemy = lathe.enemy;
            foreach (UnitManager target in GameSpace.instance.latheTargets)
            {
                if (target.enemy == enemy)
                    continue;
                Vector3 to = target.transform.position;
                float dx = from.x - to.x, dy = from.y - to.y;
                if (dx * dx + dy * dy <= range2)
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// LatheWeapon.FireAtLandUnit scans every cell in lathe range (~1250) through Unity null checks and GetCovered calls
    /// looking for a friendly land unit under construction; usually there is none. A tight pre-scan of the cheap,
    /// side-effect-free part of its condition skips the engine's scan when no cell can pass it (it would return false
    /// without doing anything).
    /// </summary>
    [HarmonyPatch(typeof(LatheWeapon), "FireAtLandUnit")]
    internal static class LatheLandUnitPatch
    {
        public static long Skipped, Mismatches;

        private static readonly AccessTools.FieldRef<LatheWeapon, float> Ammo = AccessTools.FieldRefAccess<LatheWeapon, float>("ammo");

        private static bool Prefix(LatheWeapon __instance, ref bool __state)
        {
            __state = false;
            if (!Turbo.Enabled)
                return true;
            float ammo = Ammo(__instance);
            if (!(ammo >= __instance.BUILD_RATE && (double)ammo >= 0.15) || AnyCandidate(__instance))
                return true;
            Skipped++;
            __state = true;
            return SpaceModuleTargetPatch.Verify;
        }

        private static void Postfix(bool __result, bool __state)
        {
            if (__state && __result)
                Mismatches++;
        }

        private static bool AnyCandidate(LatheWeapon lathe)
        {
            LandUnitManager[] units = Land.instance.landUnits;
            int[] covered = Land.instance.landCoveredData;
            int w = GameSpace.GRID_WIDTH, h = GameSpace.GRID_HEIGHT;
            int cx = lathe.cellX, cy = lathe.cellY;
            int r = lathe.FIRE_DIST_CELL, r2 = r * r;
            bool enemy = lathe.enemy;
            // Usually no land unit on the whole map is under construction.
            bool any = false;
            foreach (LandUnitManager unit in GameSpace.instance.landUnits)
            {
                if (unit.isBuilding && unit.enemy == enemy && unit.latheCanBuild)
                {
                    any = true;
                    break;
                }
            }
            if (!any && Trial.LatheUnits)
                return false;
            int y0 = System.Math.Max(cy - r, 0), y1 = System.Math.Min(cy + r, h - 1);
            int x0 = System.Math.Max(cx - r, 0), x1 = System.Math.Min(cx + r, w - 1);
            for (int y = y0; y <= y1; y++)
            {
                int dy = y - cy;
                int row = y * w;
                for (int x = x0; x <= x1; x++)
                {
                    LandUnitManager unit = units[row + x];
                    if ((object)unit == null)
                        continue;
                    int dx = x - cx;
                    if (dx * dx + dy * dy > r2)
                        continue;
                    int c = covered[row + x];
                    if (unit != null && enemy == unit.enemy && unit.isBuilding && unit.latheCanBuild && ((enemy && c >= 0) || (!enemy && c <= 0)))
                        return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Land submeshes re-upload all four vertex arrays (~2 MB) whenever any quad was written, though mire spreading
    /// only changes colors. Track which arrays a write actually changed and upload only those.
    /// </summary>
    internal static class LandSubmeshUploads
    {
        private class Changed
        {
            public bool Vs, Uv, Uv1, Colors;
            public readonly int Phase = MeshUploads.NextPhase++;
        }

        public struct Quad
        {
            public Vector3 V0, V1, V2, V3;
            public Vector2 U0, U1, U2, U3;
            public Color32 C0, C1, C2, C3;
        }

        private static readonly AccessTools.FieldRef<LandSubmesh, Vector3[]> Vs = AccessTools.FieldRefAccess<LandSubmesh, Vector3[]>("vs");
        private static readonly AccessTools.FieldRef<LandSubmesh, Vector2[]> Uv = AccessTools.FieldRefAccess<LandSubmesh, Vector2[]>("uv");
        private static readonly AccessTools.FieldRef<LandSubmesh, Vector2[]> Uv1 = AccessTools.FieldRefAccess<LandSubmesh, Vector2[]>("uv1");
        private static readonly AccessTools.FieldRef<LandSubmesh, Color32[]> Colors = AccessTools.FieldRefAccess<LandSubmesh, Color32[]>("colors");
        private static readonly AccessTools.FieldRef<LandSubmesh, Mesh> Lmesh = AccessTools.FieldRefAccess<LandSubmesh, Mesh>("lmesh");

        private static readonly Dictionary<int, Changed> ChangedBySubmesh = new Dictionary<int, Changed>();

        private static Changed For(LandSubmesh submesh)
        {
            int id = submesh.GetInstanceID();
            if (!ChangedBySubmesh.TryGetValue(id, out Changed changed))
                ChangedBySubmesh[id] = changed = new Changed();
            return changed;
        }

        private static bool Same(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;
        private static bool Same(Vector2 a, Vector2 b) => a.x == b.x && a.y == b.y;
        private static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

        [HarmonyPatch(typeof(LandSubmesh), nameof(LandSubmesh.SetQuadNEW))]
        internal static class SetQuadPatch
        {
            private static void Prefix(LandSubmesh __instance, int i, int j, out Quad __state)
            {
                int n = (i + j * 126) * 4;
                Vector3[] vs = Vs(__instance);
                Vector2[] uv = Uv(__instance);
                Color32[] colors = Colors(__instance);
                __state = new Quad
                {
                    V0 = vs[n], V1 = vs[n + 1], V2 = vs[n + 2], V3 = vs[n + 3],
                    U0 = uv[n], U1 = uv[n + 1], U2 = uv[n + 2], U3 = uv[n + 3],
                    C0 = colors[n], C1 = colors[n + 1], C2 = colors[n + 2], C3 = colors[n + 3],
                };
            }

            private static void Postfix(LandSubmesh __instance, int i, int j, Quad __state)
            {
                int n = (i + j * 126) * 4;
                Vector3[] vs = Vs(__instance);
                Vector2[] uv = Uv(__instance);
                Color32[] colors = Colors(__instance);
                Changed changed = For(__instance);
                if (!(Same(__state.V0, vs[n]) && Same(__state.V1, vs[n + 1]) && Same(__state.V2, vs[n + 2]) && Same(__state.V3, vs[n + 3])))
                    changed.Vs = true;
                if (!(Same(__state.U0, uv[n]) && Same(__state.U1, uv[n + 1]) && Same(__state.U2, uv[n + 2]) && Same(__state.U3, uv[n + 3])))
                    changed.Uv = true;
                if (!(Same(__state.C0, colors[n]) && Same(__state.C1, colors[n + 1]) && Same(__state.C2, colors[n + 2]) && Same(__state.C3, colors[n + 3])))
                    changed.Colors = true;
            }
        }

        [HarmonyPatch(typeof(LandSubmesh), nameof(LandSubmesh.UpdateNormalTexture))]
        internal static class NormalTexturePatch
        {
            private static void Prefix(LandSubmesh __instance, int x, int y, out Quad __state)
            {
                int n = (x + y * 126) * 4;
                Vector2[] uv1 = Uv1(__instance);
                __state = new Quad { U0 = uv1[n], U1 = uv1[n + 1], U2 = uv1[n + 2], U3 = uv1[n + 3] };
            }

            private static void Postfix(LandSubmesh __instance, int x, int y, Quad __state)
            {
                int n = (x + y * 126) * 4;
                Vector2[] uv1 = Uv1(__instance);
                if (!(Same(__state.U0, uv1[n]) && Same(__state.U1, uv1[n + 1]) && Same(__state.U2, uv1[n + 2]) && Same(__state.U3, uv1[n + 3])))
                    For(__instance).Uv1 = true;
            }
        }

        [HarmonyPatch(typeof(LandSubmesh), nameof(LandSubmesh.UpdateMesh))]
        internal static class UpdateMeshPatch
        {
            private static bool Prefix(LandSubmesh __instance)
            {
                Changed changed = For(__instance);
                if (!Turbo.Enabled || !__instance.dirty)
                {
                    changed.Vs = changed.Uv = changed.Uv1 = changed.Colors = false;
                    return true;
                }
                if (!MeshUploads.Due(changed.Phase))
                    return false;
                Mesh mesh = Lmesh(__instance);
                long t = MeshUploads.Begin();
                if (changed.Vs)
                    mesh.vertices = Vs(__instance);
                t = MeshUploads.End(0, changed.Vs, t);
                if (changed.Uv)
                    mesh.uv = Uv(__instance);
                t = MeshUploads.End(1, changed.Uv, t);
                if (changed.Uv1)
                    mesh.uv2 = Uv1(__instance);
                t = MeshUploads.End(2, changed.Uv1, t);
                if (changed.Colors)
                    mesh.colors32 = Colors(__instance);
                MeshUploads.End(3, changed.Colors, t);
                changed.Vs = changed.Uv = changed.Uv1 = changed.Colors = false;
                __instance.dirty = false;
                return false;
            }
        }
    }

    /// <summary>
    /// Every write of a land or plasma mesh channel costs ~1.7 ms in Unity 5.3 whatever the channel (it rebuilds the
    /// whole 63504-vertex buffer), and spreading mire changes uv, uv2 and colours of several chunks every frame. During
    /// the per-frame mesh refresh, each chunk may upload only on its own turn, one frame in every
    /// <see cref="Interval"/> (turns are staggered across chunks so the work is spread evenly: bunching it into one
    /// frame would cost a whole tick at the 30 fps cap). Changes in between accumulate and go out together. Only
    /// the picture can lag (by Interval - 1 frames); game state is untouched. Other refreshes (loading, editor)
    /// still upload at once.
    /// </summary>
    internal static class MeshUploads
    {
        public static int Interval = 6;
        public static bool InFrameRefresh;
        public static int NextPhase;
        public static bool Timing;

        private static readonly string[] Labels = { "land vertices", "land uv", "land uv2", "land colors", "plasma vertices", "plasma colors" };
        private static readonly long[] Ticks = new long[Labels.Length];
        private static readonly long[] Counts = new long[Labels.Length];

        public static bool Due(int phase) => !InFrameRefresh || (Time.frameCount + phase) % Interval == 0;

        public static long Begin() => Timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        public static long End(int slot, bool uploaded, long start)
        {
            if (!Timing)
                return 0;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (uploaded)
            {
                Ticks[slot] += now - start;
                Counts[slot]++;
            }
            return now;
        }

        public static string Report(int frames)
        {
            var sb = new System.Text.StringBuilder("Mesh uploads (ms/frame, uploads/frame):\n");
            for (int i = 0; i < Labels.Length; i++)
                sb.AppendFormat("  {0,8:F3}  {1,6:F2}  {2}\n", Ticks[i] * 1000.0 / System.Diagnostics.Stopwatch.Frequency / frames, Counts[i] / (double)frames, Labels[i]);
            return sb.ToString();
        }

        public static void Reset()
        {
            System.Array.Clear(Ticks, 0, Ticks.Length);
            System.Array.Clear(Counts, 0, Counts.Length);
        }
    }

    /// <summary>
    /// Plasma submeshes re-upload vertices and colors whenever a quad was written, though most writes store what was
    /// already there. Track which arrays a write actually changed and upload only those.
    /// </summary>
    internal static class PlasmaSubmeshUploads
    {
        private class Changed
        {
            public bool Vs, Colors;
            public readonly int Phase = MeshUploads.NextPhase++;
        }

        private static readonly AccessTools.FieldRef<PlasmaSubmesh, Vector3[]> Vs = AccessTools.FieldRefAccess<PlasmaSubmesh, Vector3[]>("vs");
        private static readonly AccessTools.FieldRef<PlasmaSubmesh, Color32[]> Colors = AccessTools.FieldRefAccess<PlasmaSubmesh, Color32[]>("colors");
        private static readonly AccessTools.FieldRef<PlasmaSubmesh, Mesh> Lmesh = AccessTools.FieldRefAccess<PlasmaSubmesh, Mesh>("lmesh");

        private static readonly Dictionary<int, Changed> ChangedBySubmesh = new Dictionary<int, Changed>();

        private static Changed For(PlasmaSubmesh submesh)
        {
            int id = submesh.GetInstanceID();
            if (!ChangedBySubmesh.TryGetValue(id, out Changed changed))
                ChangedBySubmesh[id] = changed = new Changed();
            return changed;
        }

        private static void Before(PlasmaSubmesh submesh, int i, int j, out LandSubmeshUploads.Quad state)
        {
            int n = (i + j * 126) * 4;
            Vector3[] vs = Vs(submesh);
            Color32[] colors = Colors(submesh);
            state = new LandSubmeshUploads.Quad
            {
                V0 = vs[n], V1 = vs[n + 1], V2 = vs[n + 2], V3 = vs[n + 3],
                C0 = colors[n], C1 = colors[n + 1], C2 = colors[n + 2], C3 = colors[n + 3],
            };
        }

        private static void After(PlasmaSubmesh submesh, int i, int j, LandSubmeshUploads.Quad state)
        {
            int n = (i + j * 126) * 4;
            Vector3[] vs = Vs(submesh);
            Color32[] colors = Colors(submesh);
            Changed changed = For(submesh);
            if (!(Same(state.V0, vs[n]) && Same(state.V1, vs[n + 1]) && Same(state.V2, vs[n + 2]) && Same(state.V3, vs[n + 3])))
                changed.Vs = true;
            if (!(Same(state.C0, colors[n]) && Same(state.C1, colors[n + 1]) && Same(state.C2, colors[n + 2]) && Same(state.C3, colors[n + 3])))
                changed.Colors = true;
        }

        /// <summary>Developer check: writes the quad and says whether that changed it.</summary>
        public static bool WouldChange(PlasmaSubmesh submesh, int i, int j, int terrain, int decay)
        {
            Changed changed = For(submesh);
            bool vs = changed.Vs, colors = changed.Colors;
            changed.Vs = changed.Colors = false;
            submesh.SetQuadNEW(i, j, terrain, decay);
            bool any = changed.Vs || changed.Colors;
            changed.Vs |= vs;
            changed.Colors |= colors;
            return any;
        }

        private static bool Same(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;
        private static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

        [HarmonyPatch(typeof(PlasmaSubmesh), nameof(PlasmaSubmesh.SetQuadNEW))]
        internal static class SetQuadNewPatch
        {
            private static void Prefix(PlasmaSubmesh __instance, int i, int j, out LandSubmeshUploads.Quad __state) => Before(__instance, i, j, out __state);
            private static void Postfix(PlasmaSubmesh __instance, int i, int j, LandSubmeshUploads.Quad __state) => After(__instance, i, j, __state);
        }

        [HarmonyPatch(typeof(PlasmaSubmesh), nameof(PlasmaSubmesh.SetQuad))]
        internal static class SetQuadPatch
        {
            private static void Prefix(PlasmaSubmesh __instance, int i, int j, out LandSubmeshUploads.Quad __state) => Before(__instance, i, j, out __state);
            private static void Postfix(PlasmaSubmesh __instance, int i, int j, LandSubmeshUploads.Quad __state) => After(__instance, i, j, __state);
        }

        [HarmonyPatch(typeof(PlasmaSubmesh), nameof(PlasmaSubmesh.UpdateMesh))]
        internal static class UpdateMeshPatch
        {
            private static bool Prefix(PlasmaSubmesh __instance)
            {
                Changed changed = For(__instance);
                if (!Turbo.Enabled || !__instance.dirty)
                {
                    changed.Vs = changed.Colors = false;
                    return true;
                }
                if (!MeshUploads.Due(changed.Phase))
                    return false;
                Mesh mesh = Lmesh(__instance);
                long t = MeshUploads.Begin();
                if (changed.Vs)
                    mesh.vertices = Vs(__instance);
                t = MeshUploads.End(4, changed.Vs, t);
                if (changed.Colors)
                    mesh.colors32 = Colors(__instance);
                MeshUploads.End(5, changed.Colors, t);
                changed.Vs = changed.Colors = false;
                __instance.dirty = false;
                return false;
            }
        }
    }

    /// <summary>
    /// Enemy particles in plasma add 1 to their cell's decay every tick, and each time the engine writes the cell's quad
    /// again (1400 a frame on map #2013). The quad depends only on the plasma type and on whether the decay reached its
    /// limit, so below or above the limit only the number is stored.
    /// </summary>
    [HarmonyPatch(typeof(Plasma), nameof(Plasma.SetTerrainDecay))]
    internal static class PlasmaDecayPatch
    {
        public static long Skipped, Mismatches;

        private static readonly AccessTools.FieldRef<Plasma, PlasmaSubmesh[]> Submeshes = AccessTools.FieldRefAccess<Plasma, PlasmaSubmesh[]>("submeshes");

        private static bool Prefix(Plasma __instance, int cellX, int cellY, int td)
        {
            if (!Turbo.Enabled || !Trial.PlasmaDecay || cellX < 0 || cellY < 0 || cellX >= GameSpace.GRID_WIDTH || cellY >= GameSpace.GRID_HEIGHT)
                return true;
            int cell = cellX + cellY * GameSpace.GRID_WIDTH;
            int old = __instance.terrainDecayData[cell];
            int limit = __instance.terrainData[cell] > 10 ? __instance.RED_DECAY_MAX : __instance.BLUE_DECAY_MAX;
            if (old >= limit != td >= limit)
                return true;
            __instance.terrainDecayData[cell] = td;
            if (SpaceModuleTargetPatch.Verify)
            {
                Skipped++;
                if (PlasmaSubmeshUploads.WouldChange(Submeshes(__instance)[cellX / 126 + cellY / 126 * 4], cellX % 126, cellY % 126, __instance.terrainData[cell], td))
                    Mismatches++;
            }
            return false;
        }
    }
}
