using UnityEngine;

namespace Spellmite
{
    // The shader evaluates the same field on interpolated positions in AshDissolve.hlsl.
    internal static class AshDissolveField
    {
        internal static float Threshold(Vector3 position, Vector3 direction, float offset)
        {
            float grain = Perlin(position * 11f) * 0.68f + Perlin(position * 39f) * 0.32f;
            float height = Mathf.Clamp01(Vector3.Dot(position, direction) + offset);
            return 0.015f + height * 0.75f + Mathf.Clamp01(grain * 0.65f + 0.5f) * 0.22f;
        }

        internal static float Displacement(float threshold, float progress, float width)
        {
            float edge = Mathf.Clamp01(1f - Mathf.Abs(threshold - progress) / width);
            return edge * edge;
        }

        private static float Perlin(Vector3 p)
        {
            var cell = Vector3Int.FloorToInt(p);
            var f = p - (Vector3)cell;
            float tx = Fade(f.x);
            float ty = Fade(f.y);
            float tz = Fade(f.z);
            float x00 = BlendX(cell, f, 0, 0, tx);
            float x10 = BlendX(cell, f, 1, 0, tx);
            float x01 = BlendX(cell, f, 0, 1, tx);
            float x11 = BlendX(cell, f, 1, 1, tx);
            return Mathf.LerpUnclamped(Mathf.LerpUnclamped(x00, x10, ty), Mathf.LerpUnclamped(x01, x11, ty), tz);
        }

        private static float BlendX(Vector3Int cell, Vector3 f, int y, int z, float t)
        {
            int x = cell.x;
            return Mathf.LerpUnclamped(
                Gradient(x, cell.y + y, cell.z + z, f.x, f.y - y, f.z - z),
                Gradient(x + 1, cell.y + y, cell.z + z, f.x - 1f, f.y - y, f.z - z), t);
        }

        private static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        private static float Gradient(int x, int y, int z, float dx, float dy, float dz)
        {
            int hash = (103 * x + 113 * y + 137 * z) % 289;
            if (hash < 0) hash += 289;
            hash = ((34 * hash + 1) * hash % 289) & 15;
            float u = hash < 8 ? dx : dy;
            float v = hash < 4 ? dy : (hash == 12 || hash == 14 ? dx : dz);
            return ((hash & 1) == 0 ? u : -u) + ((hash & 2) == 0 ? v : -v);
        }
    }
}
