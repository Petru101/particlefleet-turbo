using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ParticleFleetTurbo
{
    /// <summary>
    /// Lightning effects (12 bolts around every stunner, redrawn each tick). The engine works out each segment's
    /// corners with nine sine/cosine/arctangent calls; the same corners come from the segment's direction. It also never
    /// clears its "changed" flag, so every effect that ever drew a bolt rebuilds its mesh every frame, even while
    /// paused, making ~5 KB of garbage each time. Now a mesh is rebuilt only after a change, and only its corner
    /// positions are sent when the number of segments is the same (texture coordinates and triangles depend only on that).
    /// Random numbers are drawn in the engine's order, since some units share the generator.
    /// </summary>
    internal static class LightningPatches
    {
        /// <summary>Developer check: segments compared with the engine's formula and the largest corner difference (game units).</summary>
        public static long Calls;
        public static float MaxError;

        private static readonly AccessTools.FieldRef<Lightning, List<Vector3>> Vertices = AccessTools.FieldRefAccess<Lightning, List<Vector3>>("vertices");
        private static readonly AccessTools.FieldRef<Lightning, List<Vector2>> Uvs = AccessTools.FieldRefAccess<Lightning, List<Vector2>>("uvs");
        private static readonly AccessTools.FieldRef<Lightning, List<int>> Triangles = AccessTools.FieldRefAccess<Lightning, List<int>>("triangles");
        private static readonly AccessTools.FieldRef<Lightning, bool> Dirty = AccessTools.FieldRefAccess<Lightning, bool>("dirty");
        private static readonly AccessTools.FieldRef<Lightning, Mesh> Lmesh = AccessTools.FieldRefAccess<Lightning, Mesh>("lmesh");
        private static readonly AccessTools.FieldRef<Lightning, MeshFilter> Filter = AccessTools.FieldRefAccess<Lightning, MeshFilter>("meshFilter");

        private static List<Vector3> vertices;
        private static List<Vector2> uvs;
        private static List<int> triangles;
        private static float width, lastX, lastY;

        [HarmonyPatch(typeof(Lightning), nameof(Lightning.DrawBolt))]
        internal static class DrawBoltPatch
        {
            private static bool Prefix(Lightning __instance, float sx, float sy, float tx, float ty)
            {
                if (!Turbo.Enabled || !Trial.Lightning)
                    return true;
                vertices = Vertices(__instance);
                uvs = Uvs(__instance);
                triangles = Triangles(__instance);
                width = __instance.LINEWIDTH;
                lastX = sx;
                lastY = sy;
                Split(sx, sy, tx, ty, __instance.DISPLACEMENT);
                Dirty(__instance) = true;
                return false;
            }
        }

        // Lightning.CreateBolt, drawing each piece as it is found instead of listing the points first.
        private static void Split(float sx, float sy, float tx, float ty, float displacement)
        {
            if (displacement < 2f)
            {
                Segment(lastX, lastY, tx, ty);
                lastX = tx;
                lastY = ty;
                return;
            }
            float mx = sx + (tx - sx) / 2f;
            float my = sy + (ty - sy) / 2f;
            mx += (Random.value - 0.5f) * displacement;
            my += (Random.value - 0.5f) * displacement;
            Split(sx, sy, mx, my, displacement / 2f);
            Split(mx, my, tx, ty, displacement / 2f);
        }

        private static void Segment(float fx, float fy, float lx, float ly)
        {
            float x = lx - fx, y = ly - fy;
            float length = (float)System.Math.Sqrt(x * x + y * y);
            // cos/sin of (direction - 90 degrees), times the width; a zero-length piece points right, like Atan2(0, 0).
            float ox = length > 0f ? y / length * width : 0f;
            float oy = length > 0f ? -x / length * width : -width;
            int n = vertices.Count;
            vertices.Add(new Vector3(fx + ox, fy + oy, 0f));
            vertices.Add(new Vector3(lx + ox, ly + oy, 0f));
            vertices.Add(new Vector3(lx - ox, ly - oy, 0f));
            vertices.Add(new Vector3(fx - ox, fy - oy, 0f));
            uvs.Add(new Vector2(0f, 0f));
            uvs.Add(new Vector2(1f, 0f));
            uvs.Add(new Vector2(1f, 1f));
            uvs.Add(new Vector2(0f, 1f));
            triangles.Add(n);
            triangles.Add(n + 2);
            triangles.Add(n + 1);
            triangles.Add(n + 2);
            triangles.Add(n);
            triangles.Add(n + 3);
            if (SpaceModuleTargetPatch.Verify)
            {
                float angle = Mathf.Atan2(y, x);
                float ex = Mathf.Cos(angle - Mathf.PI / 2f) * width, ey = Mathf.Sin(angle - Mathf.PI / 2f) * width;
                Calls++;
                MaxError = Mathf.Max(MaxError, Mathf.Max(Mathf.Abs(ex - ox), Mathf.Abs(ey - oy)));
            }
        }

        [HarmonyPatch(typeof(Lightning), "Update")]
        internal static class UpdatePatch
        {
            private static bool Prefix(Lightning __instance)
            {
                if (!Turbo.Enabled || !Trial.Lightning)
                    return true;
                if (!Dirty(__instance))
                    return false;
                Dirty(__instance) = false;
                Mesh mesh = Lmesh(__instance);
                List<Vector3> v = Vertices(__instance);
                if (v.Count > 0 && mesh.vertexCount == v.Count)
                {
                    mesh.SetVertices(v);
                    mesh.RecalculateBounds();
                    return false;
                }
                mesh.Clear();
                mesh.vertices = v.ToArray();
                mesh.triangles = Triangles(__instance).ToArray();
                mesh.uv = Uvs(__instance).ToArray();
                Filter(__instance).mesh = mesh;
                return false;
            }
        }
    }
}
