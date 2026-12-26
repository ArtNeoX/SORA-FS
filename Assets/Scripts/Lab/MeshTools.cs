using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SoraFlightLab.Lab
{
    /// Collects triangles, flat shaded unless they come from Loft; the lab draws plain geometry on purpose.
    public sealed class MeshBuilder
    {
        readonly List<Vector3> v = new List<Vector3>(); readonly List<int> t = new List<int>();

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

        /// A smooth skin through closed rings of equal length. The rings share their vertices, so the normals blend.
        public void Loft(List<Vector3[]> rings)
        {
            int first = v.Count, n = rings[0].Length; foreach (Vector3[] r in rings) v.AddRange(r);
            for (int k = 0; k + 1 < rings.Count; k++)
                for (int i = 0; i < n; i++) { int a = first + k * n + i, b = first + k * n + (i + 1) % n; t.Add(a); t.Add(b); t.Add(b + n); t.Add(a); t.Add(b + n); t.Add(a + n); }
        }

        public Mesh Build(string name)
        {
            var m = new Mesh { name = name, hideFlags = HideFlags.DontSave, indexFormat = v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            m.SetVertices(v); m.SetTriangles(t, 0); m.RecalculateNormals(); m.RecalculateBounds();
            return m;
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
