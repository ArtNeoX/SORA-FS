using System.Collections.Generic;
using SoraFlightLab.Evtol;
using UnityEngine;
using UnityEngine.Rendering;

namespace SoraFlightLab.Lab
{
    /// The city on the terrain: extruded buildings, roads and railways, pads, the route and the wind.
    public sealed class CityView : MonoBehaviour
    {
        public Material building, road, pad, slab, route, windMaterial;
        const float Block = 500; // buildings and roads are batched per block, so blocks out of view are culled
        Transform city, marks, wind, streamed; CityStream stream;
        public CityStream Stream => stream;

        /// Vertices with whatever the city and road shaders read.
        public sealed class Batch
        {
            public readonly List<Vector3> v = new List<Vector3>(), n = new List<Vector3>(); public readonly List<Vector4> uv = new List<Vector4>(); public readonly List<Vector2> end = new List<Vector2>(); public readonly List<Color32> c = new List<Color32>(); public readonly List<int> t = new List<int>();
            public Mesh Build(string name)
            {
                var m = new Mesh { name = name, indexFormat = v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                m.SetVertices(v); if (n.Count > 0) m.SetNormals(n); m.SetUVs(0, uv); if (end.Count > 0) m.SetUVs(1, end); if (c.Count > 0) m.SetColors(c); m.SetTriangles(t, 0); m.UploadMeshData(true); return m;
            }
        }

        static Batch In(Dictionary<Vector2Int, Batch> d, double x, double z)
        {
            var k = new Vector2Int(Mathf.FloorToInt((float)x / Block), Mathf.FloorToInt((float)z / Block)); if (!d.TryGetValue(k, out Batch b)) d[k] = b = new Batch(); return b;
        }

        Transform Child(string n) { var g = new GameObject(n) { hideFlags = HideFlags.DontSave }; g.transform.SetParent(transform, false); return g.transform; }

        void Awake() { city = Child("City"); marks = Child("Marks"); wind = Child("Wind"); streamed = Child("Tiles"); }

        void OnDestroy() { stream?.Clear(); }

        /// A tiled city around the origin, drawn as the camera moves; null for none.
        public void Follow(CityTiles tiles, double lat, double lon, GroundGrid ground, LabWorld world, CityModel model)
        {
            stream?.Clear(); stream = tiles == null ? null : new CityStream(this, streamed, world, tiles, lat, lon, ground, model); stream?.Set(detail);
        }

        CityDetail detail = CityDetail.Levels[2]; bool shadows = true;

        /// How much is drawn, and whether it casts shadows.
        public void Show(CityDetail d, bool shade)
        {
            detail = d; stream?.Set(d); if (shade == shadows) return; shadows = shade;
            foreach (Transform t in new[] { city, streamed }) foreach (MeshRenderer r in t.GetComponentsInChildren<MeshRenderer>(true)) if (r.name == "Buildings") r.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        }

        public void Look(Vector3 eye) => stream?.Follow(eye);

        /// Buildings, and roads if there are any, as children of a parent. Returns the buildings.
        public GameObject Draw(Transform parent, Batch houses, Batch roads = null)
        {
            if (roads != null && roads.v.Count > 0) Shapes.Part(parent, "Roads", roads.Build("Roads"), road).GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
            GameObject g = Shapes.Part(parent, "Buildings", houses.Build("Buildings"), building); if (roads == null || !shadows) g.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off; return g;
        }

        /// d must stand on the ground already (CityData.OnGround).
        public void Build(CityData d, GroundGrid ground)
        {
            Shapes.Clear(city); var houses = new Dictionary<Vector2Int, Batch>(); var roads = new Dictionary<Vector2Int, Batch>();
            foreach (Building b in d.buildings) if (b.x.Count >= 3) Extrude(In(houses, b.x[0], b.z[0]), b);
            foreach (Road r in d.roads) if (r.x.Count >= 2 && r.x.Count == r.z.Count) Ribbon(In(roads, r.x[0], r.z[0]), r, ground);
            foreach (Batch b in houses.Values) Shapes.Part(city, "Buildings", b.Build("Buildings"), building).GetComponent<MeshRenderer>().shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            foreach (Batch b in roads.Values) Shapes.Part(city, "Roads", b.Build("Roads"), road).GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
            foreach (Vertiport v in d.vertiports) Pad(city, new Vector3((float)v.x, (float)v.y, (float)v.z), (float)v.radius);
        }

        /// Boxes of CityTiles.ReadSkyline.
        public static void Boxes(Batch m, float[] q, TileFrame f, GroundGrid ground)
        {
            var b = new Building(); for (int k = 0; k < 4; k++) { b.x.Add(0); b.z.Add(0); }
            for (int i = 0; i + 7 < q.Length; i += 8)
            {
                for (int k = 0; k < 4; k++) { float u = (k == 0 || k == 3 ? -1 : 1) * q[i + 2], w = (k < 2 ? -1 : 1) * q[i + 3]; Geo.Double3 p = f.At(q[i] + u * q[i + 4] - w * q[i + 5], q[i + 1] + u * q[i + 5] + w * q[i + 4]); b.x[k] = p.x; b.z[k] = p.z; }
                b.bottom = q[i + 6]; b.height = q[i + 7] - q[i + 6]; b.Bounds(); b.Stand(ground); Extrude(m, b);
            }
        }

        public static void Extrude(Batch m, Building b)
        {
            int seed = unchecked((int)(b.x[0] * 73856.093) ^ (int)(b.z[0] * 19349.663)); var rng = new System.Random(seed); float s = (float)rng.NextDouble();
            // Tokyo's towers and blocks: concrete, tile and paint between warm grey and off-white.
            float g = 0.42f + 0.36f * (float)rng.NextDouble(), warm = 0.06f * (float)(rng.NextDouble() - 0.35); var tint = new Color(g + warm, g + warm * 0.4f, g - warm * 0.6f, b.Top - b.bottom > 60 ? 0.45f + 0.55f * s : 0.59f * s);
            float y0 = (float)b.bottom, y1 = (float)b.Top, area = 0, along = 0; var p = new List<Vector2>(); for (int i = 0; i < b.x.Count; i++) p.Add(new Vector2((float)b.x[i], (float)b.z[i]));
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) area += p[j].x * p[i].y - p[i].x * p[j].y; if (area > 0) p.Reverse();
            Color32 paint = tint; Vector3 normal = Vector3.up; void V(float x, float y, float z, float u, float h) { m.v.Add(new Vector3(x, y, z)); m.n.Add(normal); m.uv.Add(new Vector4(u, h)); m.c.Add(paint); }
            for (int i = 0; i < p.Count; i++)
            {
                Vector2 a = p[i], c = p[(i + 1) % p.Count]; float l = Vector2.Distance(a, c); int k = m.v.Count; normal = l > 0 ? new Vector3((a.y - c.y) / l, 0, (c.x - a.x) / l) : Vector3.up;
                V(a.x, y0, a.y, along, 0); V(c.x, y0, c.y, along + l, 0); V(c.x, y1, c.y, along + l, y1 - y0); V(a.x, y1, a.y, along, y1 - y0); along += l;
                m.t.Add(k); m.t.Add(k + 1); m.t.Add(k + 2); m.t.Add(k); m.t.Add(k + 2); m.t.Add(k + 3);
            }
            normal = Vector3.up; int roof = m.v.Count; foreach (Vector2 q in p) V(q.x, y1, q.y, 0, -1); foreach (int i in Shapes.Triangulate(p)) m.t.Add(roof + i);
        }

        /// A strip draped on the ground, cut into pieces short enough to follow it.
        public static void Ribbon(Batch m, Road r, GroundGrid ground)
        {
            var p = new List<Vector2>();
            for (int i = 0; i + 1 < r.x.Count; i++)
            {
                Vector2 a = new Vector2((float)r.x[i], (float)r.z[i]), b = new Vector2((float)r.x[i + 1], (float)r.z[i + 1]); int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / 15)); for (int k = 0; k < n; k++) p.Add(Vector2.Lerp(a, b, (float)k / n));
            }
            p.Add(new Vector2((float)r.x[r.x.Count - 1], (float)r.z[r.z.Count - 1]));
            float total = 0, at = 0, w = (float)r.width, kind = r.kind == "rail" ? 1 : r.kind == "footway" || r.kind == "pedestrian" ? 2 : 0, lift = 0.25f + (kind == 2 ? -0.05f : 0) + 6 * (float)r.level; for (int i = 1; i < p.Count; i++) total += Vector2.Distance(p[i - 1], p[i]);
            for (int i = 0; i < p.Count; i++)
            {
                if (i > 0) at += Vector2.Distance(p[i - 1], p[i]); Vector2 d0 = i > 0 ? (p[i] - p[i - 1]).normalized : Vector2.zero, d1 = i + 1 < p.Count ? (p[i + 1] - p[i]).normalized : Vector2.zero, d = (d0 + d1).normalized, s = new Vector2(d.y, -d.x);
                // Mitre, limited at sharp corners.
                float half = 0.5f * w / Mathf.Max(0.5f, d0 == Vector2.zero || d1 == Vector2.zero ? 1 : Vector2.Dot(d, d1));
                for (int q = -1; q <= 1; q += 2) { Vector2 e = p[i] + s * (q * half); m.v.Add(new Vector3(e.x, (float)ground.At(e.x, e.y) + lift, e.y)); m.uv.Add(new Vector4(q * w / 2, at, w, kind)); m.end.Add(new Vector2(Mathf.Min(at, total - at), 0)); }
                if (i == 0) continue; int k = m.v.Count - 4; m.t.Add(k); m.t.Add(k + 2); m.t.Add(k + 3); m.t.Add(k); m.t.Add(k + 3); m.t.Add(k + 1);
            }
        }

        public void ShowCity(bool on) => city.gameObject.SetActive(on);

        public void Mark(Scenario s)
        {
            Shapes.Clear(marks); if (s == null) return;
            Pad(marks, s.start.ToVector3(), 9); if (!s.city) Pad(marks, s.pad.ToVector3(), (float)s.padRadius);
            var pts = new List<Vector3> { new Vector3((float)s.start.x, (float)s.cruiseAltitude, (float)s.start.z) }; foreach (var w in s.waypoints) pts.Add(w.ToVector3());
            pts.Add(s.pad.ToVector3() + Vector3.up * (float)s.gateHeight); var m = new MeshBuilder();
            m.Tube(s.start.ToVector3(), pts[0], 0.12f, 6); for (int i = 0; i + 1 < pts.Count; i++) m.Tube(pts[i], pts[i + 1], 0.15f, 6);
            m.Tube(pts[pts.Count - 1], s.pad.ToVector3(), 0.12f, 6);
            Shapes.Part(marks, "Route", m.Build("Route"), route).GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
        }

        /// One pad on its own, for the parked aircraft.
        public void MarkPad(Vector3 at) { Shapes.Clear(marks); Pad(marks, at, 9); }

        /// Arrows on a horizontal slice, 30 m apart, length proportional to the local mean wind.
        /// height is above the ground at the city's origin.
        public void ShowWind(UrbanWindField f, float height, float speed)
        {
            Shapes.Clear(wind); if (f == null || speed <= 0) return; var m = new MeshBuilder();
            for (float x = -570; x <= 570; x += 30) for (float z = -570; z <= 570; z += 30)
            {
                if (!f.Sample(new Geo.Double3(x, height, z), out Geo.Double3 v, out _)) continue; Vector3 d = v.ToVector3() * (speed * 1.6f); d.y = 0; if (d.magnitude < 0.5f) continue;
                Vector3 a = new Vector3(x, height, z), s = Vector3.Cross(Vector3.up, d.normalized), e = a + d; m.Sheet(a - s * 0.5f, e - s * 0.5f, e + s * 0.5f, a + s * 0.5f); Vector3 tip = e + d.normalized * 4; m.Tri(e - s * 2, tip, e + s * 2); m.Tri(e + s * 2, tip, e - s * 2);
            }
            Shapes.Part(wind, "Wind", m.Build("Wind"), windMaterial).GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
        }

        public void Pad(Transform parent, Vector3 c, float r)
        {
            // A slab whose skirt reaches into sloping ground, with the ring and the H on top.
            const int n = 48; var b = new MeshBuilder(); var m = new MeshBuilder(); Vector3 low = c + Vector3.down * 2, top = c + Vector3.up * 0.02f; c.y += 0.05f;
            Vector3 On(int i, float q) => new Vector3(Mathf.Cos(2 * Mathf.PI * i / n), 0, Mathf.Sin(2 * Mathf.PI * i / n)) * q;
            for (int i = 0; i < n; i++)
            {
                Vector3 u = On(i, r + 1), w = On(i + 1, r + 1); b.Tri(top, top + w, top + u); b.Quad(low + u, top + u, top + w, low + w);
                m.Sheet(c + On(i, r), c + On(i + 1, r), c + On(i + 1, r * 0.94f), c + On(i, r * 0.94f));
            }
            float h = r * 0.35f, k = r * 0.06f;
            void Bar(float x0, float x1, float z0, float z1) => m.Sheet(c + new Vector3(x0, 0, z0), c + new Vector3(x0, 0, z1), c + new Vector3(x1, 0, z1), c + new Vector3(x1, 0, z0));
            Bar(-h, -h + 2 * k, -h, h); Bar(h - 2 * k, h, -h, h); Bar(-h, h, -k, k);
            Shapes.Part(parent, "Slab", b.Build("Slab"), slab); Shapes.Part(parent, "Pad", m.Build("Pad"), pad).GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
        }
    }
}
