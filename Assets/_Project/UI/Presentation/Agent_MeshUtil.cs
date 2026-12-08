using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Cleanup Item 15: Shared zero-boilerplate pitch quad &amp; rectangle mesh utilities,
    /// eliminating duplicated quad builders across RadianceGI, PitchControlGPU, TurfSimGPU,
    /// and AtmosphericVFX.
    /// </summary>
    public static class Agent_MeshUtil
    {
        static readonly Vector2[] UnitUvs =
        {
            new Vector2(0f, 0f),
            new Vector2(1f, 0f),
            new Vector2(1f, 1f),
            new Vector2(0f, 1f),
        };

        static readonly int[] QuadTris = { 0, 2, 1, 0, 3, 2 };

        public static void UpdatePitchQuad(Mesh mesh, Vector2 halfExtents, float pad = 0f)
        {
            if (mesh == null) return;
            float w = halfExtents.x + pad;
            float h = halfExtents.y + pad;
            mesh.Clear();
            mesh.vertices = new[]
            {
                new Vector3(-w, -h, 0f),
                new Vector3(w, -h, 0f),
                new Vector3(w, h, 0f),
                new Vector3(-w, h, 0f),
            };
            mesh.uv = UnitUvs;
            mesh.triangles = QuadTris;
            mesh.RecalculateBounds();
        }

        public static Mesh BuildUnitQuad(string meshName)
        {
            var mesh = new Mesh { name = meshName };
            UpdatePitchQuad(mesh, new Vector2(0.5f, 0.5f));
            return mesh;
        }

        public static void WriteRect(Vector3[] verts, Vector2[] uvs, int offset, float cx, float cy, float w, float h)
        {
            float hw = w * 0.5f;
            float hh = h * 0.5f;
            verts[offset + 0] = new Vector3(cx - hw, cy - hh, 0f);
            verts[offset + 1] = new Vector3(cx + hw, cy - hh, 0f);
            verts[offset + 2] = new Vector3(cx + hw, cy + hh, 0f);
            verts[offset + 3] = new Vector3(cx - hw, cy + hh, 0f);
            uvs[offset + 0] = UnitUvs[0];
            uvs[offset + 1] = UnitUvs[1];
            uvs[offset + 2] = UnitUvs[2];
            uvs[offset + 3] = UnitUvs[3];
        }
    }
}
