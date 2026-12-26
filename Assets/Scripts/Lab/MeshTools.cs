using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SoraFlightLab.Lab
{
    /// Collects triangles: flat shaded one by one, or smooth when they come from Skin.
    public sealed class MeshBuilder
    {
        readonly List<Vector3> v = new List<Vector3>(); readonly List<int> t = new List<int>(); readonly List<Vector2Int> poles = new List<Vector2Int>();

        public void Tri(Vector3 a, Vector3 b, Vector3 c) { int i = v.Count; v.Add(a); v.Add(b); v.Add(c); t.Add(i); t.Add(i + 1); t.Add(i + 2); }
        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { Tri(a, b, c); Tri(a, c, d); }
        /// Both faces, for thin parts.
        public void Sheet(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { Quad(a, b, c, d); Quad(d, c, b, a); }

        public void Tube(Vector3 a, Vector3 b, float r, int n = 8)
        {
            Vector3 d = (b - a).normalized, x = Vector3.Cross(d, Mathf.Abs(d.y) < 0.9f ? Vector3.up : Vector3.right).normalized, y = Vector3.Cross(d, x);
            for (int i = 0; i < n; i++)
            {
                float p = 2 * Mathf.PI * i / n, q = 2 * Mathf.PI * (i + 1) / n;
                Vector3 u = (x * Mathf.Cos(p) + y * Mathf.Sin(p)) * r, w = (x * Mathf.Cos(q) + y * Mathf.Sin(q)) * r;
                Quad(a + u, b + u, b + w, a + w); Tri(a, a + u, a + w); Tri(b, b + w, b + u);
            }
        }

        /// A smooth skin through rows of equal length, each a ring when closed. The rows share their vertices, so the
        /// normals blend; an open row keeps its two ends sharp. It faces away from the middle of the rows.
        public void Skin(IReadOnlyList<Vector3[]> rows, bool closed)
        {
            int first = v.Count, n = rows[0].Length, wrap = closed ? n : n - 1; var mid = new Vector3[rows.Count];
            for (int k = 0; k < rows.Count; k++)
            {
                Vector3[] r = rows[k]; float size = 0; foreach (Vector3 p in r) mid[k] += p / n; foreach (Vector3 p in r) size = Mathf.Max(size, (p - mid[k]).sqrMagnitude);
                if (size < 1e-8f) poles.Add(new Vector2Int(v.Count, n)); v.AddRange(r);
            }
            float facing = 0;
            for (int k = 0; k + 1 < rows.Count; k++) for (int i = 0; i < wrap; i++)
            {
                Vector3 a = rows[k][i], b = rows[k][(i + 1) % n], c = rows[k + 1][(i + 1) % n], d = rows[k + 1][i]; facing += Vector3.Dot(Vector3.Cross(c - a, d - b), (a + b + c + d) / 4 - (mid[k] + mid[k + 1]) / 2);
            }
            for (int k = 0; k + 1 < rows.Count; k++) for (int i = 0; i < wrap; i++)
            {
                int a = first + k * n + i, b = first + k * n + (i + 1) % n, c = b + n, d = a + n; if (facing < 0) { (a, b) = (b, a); (c, d) = (d, c); }
                t.Add(a); t.Add(b); t.Add(c); t.Add(a); t.Add(c); t.Add(d);
            }
        }

        /// A smooth rod with round ends, so that rods meeting at an angle join up.
        public void Pipe(Vector3 a, Vector3 b, float r, int sides = 20)
        {
            Vector3 d = (b - a).normalized; const int cap = 5; var profile = new List<Vector2>(); float l = (b - a).magnitude;
            for (int i = 0; i <= cap; i++) { float q = 0.5f * Mathf.PI * i / cap; profile.Add(new Vector2(r * Mathf.Sin(q), -r * Mathf.Cos(q))); }
            for (int i = cap; i >= 0; i--) { float q = 0.5f * Mathf.PI * i / cap; profile.Add(new Vector2(r * Mathf.Sin(q), l + r * Mathf.Cos(q))); }
            Turned(a, d, profile, sides);
        }

        /// A body turned on a lathe: x is the radius, y the place along the axis.
        public void Turned(Vector3 at, Vector3 axis, List<Vector2> profile, int sides)
        {
            Vector3 x = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized, y = Vector3.Cross(axis, x); var rows = new List<Vector3[]>();
            foreach (Vector2 p in profile)
            {
                var ring = new Vector3[sides]; for (int i = 0; i < sides; i++) { float q = 2 * Mathf.PI * i / sides; ring[i] = at + axis * p.y + (x * Mathf.Cos(q) + y * Mathf.Sin(q)) * p.x; }
                rows.Add(ring);
            }
            Skin(rows, true);
        }

        public Mesh Build(string name)
        {
            var m = new Mesh { name = name, hideFlags = HideFlags.DontSave, indexFormat = v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            m.SetVertices(v); m.SetTriangles(t, 0); m.RecalculateNormals();
            // Where a row closes to a point, all its vertices look the same way.
            if (poles.Count > 0)
            {
                var n = new List<Vector3>(); m.GetNormals(n);
                foreach (Vector2Int p in poles) { Vector3 sum = Vector3.zero; for (int i = 0; i < p.y; i++) sum += n[p.x + i]; if (sum.sqrMagnitude > 1e-8f) for (int i = 0; i < p.y; i++) n[p.x + i] = sum.normalized; }
                m.SetNormals(n);
            }
            m.RecalculateBounds(); return m;
        }
    }

    public static class Shapes
    {
        public static GameObject Part(Transform parent, string name, Mesh mesh, Material material)
        {
            var g = new GameObject(name) { hideFlags = HideFlags.DontSave };
            g.transform.SetParent(parent, false);
            g.AddComponent<MeshFilter>().sharedMesh = mesh; g.AddComponent<MeshRenderer>().sharedMaterial = material;
            return g;
        }

        /// Destroys the generated children and the meshes they own.
        public static void Clear(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                GameObject g = parent.GetChild(i).gameObject;
                foreach (MeshFilter f in g.GetComponentsInChildren<MeshFilter>(true)) Object.Destroy(f.sharedMesh);
                g.SetActive(false); Object.Destroy(g);
            }
        }

        /// Ear clipping for simple polygons given as x, z. Returns indices, clockwise from above.
        public static List<int> Triangulate(List<Vector2> p)
        {
            var o = new List<int>(); var idx = new List<int>(); float area = 0;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) area += p[j].x * p[i].y - p[i].x * p[j].y;
            for (int i = 0; i < p.Count; i++) idx.Add(area > 0 ? p.Count - 1 - i : i);
            int guard = p.Count * p.Count;
            while (idx.Count > 3 && guard-- > 0)
            {
                bool cut = false;
                for (int i = 0; i < idx.Count && !cut; i++)
                {
                    int a = idx[(i + idx.Count - 1) % idx.Count], b = idx[i], c = idx[(i + 1) % idx.Count];
                    if (Cross(p[a], p[b], p[c]) >= 0) continue;
                    bool ear = true;
                    foreach (int k in idx) if (k != a && k != b && k != c && Cross(p[a], p[b], p[k]) <= 0 && Cross(p[b], p[c], p[k]) <= 0 && Cross(p[c], p[a], p[k]) <= 0) { ear = false; break; }
                    if (!ear) continue;
                    o.Add(a); o.Add(b); o.Add(c); idx.RemoveAt(i); cut = true;
                }
                if (!cut) break;
            }
            if (idx.Count == 3) o.AddRange(idx);
            return o;
        }

        static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
    }
}
