using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SoraFlightLab.Evtol;
using UnityEngine;

namespace SoraFlightLab.Lab
{
    /// How much of the city is drawn. The flight model, collisions and wind always use all of it.
    public sealed class CityDetail
    {
        public string name; public float near, skyline; /* metres */ public double lowRise; /* share of the buildings under 15 m */ public bool roads = true;
        public static readonly CityDetail[] Levels =
        {
            new CityDetail { name = "Skyline only", near = 0, skyline = 6000, lowRise = 0, roads = false },
            new CityDetail { name = "Low", near = 900, skyline = 6000, lowRise = 0.4 },
            new CityDetail { name = "Medium", near = 1700, skyline = 12000, lowRise = 0.7 },
            new CityDetail { name = "Full", near = 3000, skyline = 1e6f, lowRise = 1 },
        };
    }

    /// Draws a tiled city around the camera: every building and road nearby, and beyond that the taller buildings as
    /// plain boxes. Files are read and meshes prepared on worker threads; a frame uploads one tile at most.
    public sealed class CityStream
    {
        const float Margin = 400; const int Workers = 3, SkylinePerFrame = 40;

        sealed class Tile { public CityTileInfo info; public TileFrame frame; public Task<Parts> task; public int version; public GameObject near, far; public bool failed; public float distance; }
        sealed class Parts { public CityView.Batch houses = new CityView.Batch(), roads = new CityView.Batch(); public CityTile data; public GroundGrid ground; }

        readonly CityView view; readonly Transform root; readonly LabWorld world; readonly CityTiles tiles; readonly GroundGrid site; readonly CityModel model; readonly List<Tile> all = new List<Tile>();
        Task<List<CityView.Batch>> skyline; int skylineAt, version; CityDetail detail = CityDetail.Levels[2];

        public int Shown { get; private set; }
        public int Loading { get; private set; }
        public bool SkylineReady => skyline == null;

        /// The origin of Unity's space must be at the given place already.
        public CityStream(CityView v, Transform parent, LabWorld w, CityTiles t, double lat, double lon, GroundGrid ground, CityModel m)
        {
            view = v; root = parent; world = w; tiles = t; site = ground; model = m; var grounds = new List<GroundGrid>();
            foreach (CityTileInfo i in t.index.tiles)
            {
                var q = new Tile { info = i, frame = CityTiles.Frame(i, lat, lon) }; all.Add(q); double x = q.frame.x, z = q.frame.z;
                grounds.Add(i.tall == 0 ? null : new GroundGrid(600, 300, w.Local, x, z));
            }
            skyline = Task.Run(() =>
            {
                List<float[]> boxes = t.ReadSkyline(); var l = new List<CityView.Batch>();
                for (int i = 0; i < all.Count; i++) { var b = new CityView.Batch(); if (boxes[i].Length > 0) CityView.Boxes(b, boxes[i], all[i].frame, grounds[i]); l.Add(b); }
                return l;
            });
        }

        /// Takes effect tile by tile, nearest first.
        public void Set(CityDetail d) { if (d == detail) return; detail = d; version++; }

        /// Call once per frame with the camera's place.
        public void Follow(Vector3 eye)
        {
            if (skyline != null && skyline.IsCompleted) AddSkyline();
            Tile next = null; bool uploaded = false; Shown = Loading = 0; int busy = 0; float near = detail.near;
            foreach (Tile t in all)
            {
                double dx = Math.Max(Math.Abs(eye.x - t.frame.x) - 565, 0), dz = Math.Max(Math.Abs(eye.z - t.frame.z) - 555, 0); t.distance = (float)Math.Sqrt(dx * dx + dz * dz);
                if (t.task != null)
                {
                    if (!t.task.IsCompleted) { busy++; Loading++; continue; }
                    if (uploaded) { Loading++; continue; }
                    Task<Parts> done = t.task; t.task = null;
                    if (done.IsFaulted) { t.failed = true; Debug.LogError("City tile not drawn: " + done.Exception.GetBaseException().Message); }
                    else if (t.version == version && t.distance < near + Margin) { Drop(t); Add(t, done.Result); uploaded = true; }
                }
                if (t.near != null) { if (t.distance > near + Margin || near == 0) Drop(t); else Shown++; }
                // A tile drawn at another density stays until its replacement is ready.
                if ((t.near == null || t.version != version) && !t.failed && t.distance < near) { Loading++; if (next == null || t.distance < next.distance) next = t; }
                if (t.far != null) { bool on = t.near == null && t.distance < detail.skyline; if (t.far.activeSelf != on) t.far.SetActive(on); }
            }
            if (next != null && busy < Workers) Start(next);
        }

        void Start(Tile t)
        {
            t.version = version; CityDetail c = detail; TileFrame f = t.frame; double reach = site.Half - 900;
            // Beyond the ground the flight model knows, the terrain is sampled for the tile alone.
            GroundGrid g = Math.Abs(f.x) < reach && Math.Abs(f.z) < reach ? site : new GroundGrid(800, 50, world.Local, f.x, f.z);
            CityTileInfo i = t.info; CityModel m = g == site ? model : null; CityTiles from = tiles;
            t.task = Task.Run(() =>
            {
                var p = new Parts { data = from.Read(i), ground = g }; uint k = 0;
                foreach (Building b in p.data.Buildings(f, g)) if (b.Top - b.bottom >= 15 || unchecked(k++ * 2654435769u) < c.lowRise * uint.MaxValue || c.lowRise >= 1) CityView.Extrude(p.houses, b);
                if (c.roads) foreach (Road r in p.data.Roads(f)) CityView.Ribbon(p.roads, r, g);
                m?.Warm(f.x, f.z, 0); return p;
            });
        }

        void Add(Tile t, Parts p)
        {
            t.near = new GameObject("Tile " + t.info.row + " " + t.info.col); t.near.transform.SetParent(root, false); view.Draw(t.near.transform, p.houses, p.roads);
            for (int i = 0; i < p.data.padHeight.Length; i++)
            {
                Geo.Double3 q = t.frame.At(p.data.pad[2 * i], p.data.pad[2 * i + 1]); double y = p.data.padHeight[i];
                // On the roof the simulation stands it on, or level on the highest ground under it.
                if (y > 1) y = model != null && p.ground == site ? model.RoofAt(q.x, q.z, y) : p.ground.At(q.x, q.z) + y; else p.ground.WithPad(q.x, q.z, out y);
                view.Pad(t.near.transform, new Vector3((float)q.x, (float)y, (float)q.z), p.data.padRadius[i]);
            }
        }

        static void Free(GameObject g)
        {
            if (g == null) return; foreach (MeshFilter f in g.GetComponentsInChildren<MeshFilter>(true)) UnityEngine.Object.Destroy(f.sharedMesh); g.SetActive(false); UnityEngine.Object.Destroy(g);
        }

        static void Drop(Tile t) { Free(t.near); t.near = null; }

        void AddSkyline()
        {
            if (skyline.IsFaulted) { Debug.LogError("Skyline not drawn: " + skyline.Exception.GetBaseException().Message); skyline = null; return; }
            List<CityView.Batch> l = skyline.Result;
            for (int k = 0; k < SkylinePerFrame && skylineAt < l.Count; skylineAt++)
            {
                if (l[skylineAt].v.Count == 0) continue; Tile t = all[skylineAt]; k++;
                t.far = view.Draw(root, l[skylineAt]); t.far.name = "Skyline " + t.info.row + " " + t.info.col; t.far.SetActive(false);
            }
            if (skylineAt == l.Count) skyline = null;
        }

        /// Work under way finishes on its own and is dropped.
        public void Clear() { foreach (Tile t in all) { Free(t.near); Free(t.far); } all.Clear(); skyline = null; }
    }
}
