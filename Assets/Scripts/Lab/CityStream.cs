using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SoraFlightLab.Evtol;
using UnityEngine;

namespace SoraFlightLab.Lab
{
    /// Draws a tiled city around the camera: every building and road nearby, and beyond that the taller buildings as
    /// plain boxes. Files are read and meshes prepared on worker threads; a frame uploads one tile at most.
    public sealed class CityStream
    {
        const float Near = 3000, Keep = 3400; const int Workers = 3, SkylinePerFrame = 40;

        sealed class Tile { public CityTileInfo info; public TileFrame frame; public Task<Parts> task; public GameObject near, far; public bool failed; public float distance; }
        sealed class Parts { public CityView.Batch houses = new CityView.Batch(), roads = new CityView.Batch(); public CityTile data; public GroundGrid ground; }

        readonly CityView view; readonly Transform root; readonly LabWorld world; readonly CityTiles tiles; readonly GroundGrid site; readonly CityModel model; readonly List<Tile> all = new List<Tile>();
        Task<List<CityView.Batch>> skyline; int skylineAt;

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

        /// Call once per frame with the camera's place.
        public void Follow(Vector3 eye)
        {
            if (skyline != null && skyline.IsCompleted) AddSkyline();
            Tile next = null; bool uploaded = false; Shown = Loading = 0; int busy = 0;
            foreach (Tile t in all)
            {
                double dx = Math.Max(Math.Abs(eye.x - t.frame.x) - 565, 0), dz = Math.Max(Math.Abs(eye.z - t.frame.z) - 555, 0); t.distance = (float)Math.Sqrt(dx * dx + dz * dz);
                if (t.task != null)
                {
                    if (!t.task.IsCompleted) { busy++; Loading++; continue; }
                    if (uploaded) { Loading++; continue; }
                    Task<Parts> done = t.task; t.task = null;
                    if (done.IsFaulted) { t.failed = true; Debug.LogError("City tile not drawn: " + done.Exception.GetBaseException().Message); }
                    else if (t.distance < Keep) { Add(t, done.Result); uploaded = true; }
                }
                if (t.near != null) { if (t.distance > Keep) Drop(t); else Shown++; }
                else if (!t.failed && t.distance < Near) { Loading++; if (next == null || t.distance < next.distance) next = t; }
            }
            if (next != null && busy < Workers) Start(next);
        }

        void Start(Tile t)
        {
            TileFrame f = t.frame; double reach = site.Half - 900;
            // Beyond the ground the flight model knows, the terrain is sampled for the tile alone.
            GroundGrid g = Math.Abs(f.x) < reach && Math.Abs(f.z) < reach ? site : new GroundGrid(800, 50, world.Local, f.x, f.z);
            CityTileInfo i = t.info; CityModel m = g == site ? model : null; CityTiles from = tiles;
            t.task = Task.Run(() =>
            {
                var p = new Parts { data = from.Read(i), ground = g }; foreach (Building b in p.data.Buildings(f, g)) CityView.Extrude(p.houses, b); foreach (Road r in p.data.Roads(f)) CityView.Ribbon(p.roads, r, g);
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
            if (t.far != null) t.far.SetActive(false);
        }

        static void Free(GameObject g)
        {
            if (g == null) return; foreach (MeshFilter f in g.GetComponentsInChildren<MeshFilter>(true)) UnityEngine.Object.Destroy(f.sharedMesh); g.SetActive(false); UnityEngine.Object.Destroy(g);
        }

        static void Drop(Tile t) { Free(t.near); t.near = null; if (t.far != null) t.far.SetActive(true); }

        void AddSkyline()
        {
            if (skyline.IsFaulted) { Debug.LogError("Skyline not drawn: " + skyline.Exception.GetBaseException().Message); skyline = null; return; }
            List<CityView.Batch> l = skyline.Result;
            for (int k = 0; k < SkylinePerFrame && skylineAt < l.Count; skylineAt++)
            {
                if (l[skylineAt].v.Count == 0) continue; Tile t = all[skylineAt]; k++;
                t.far = view.Draw(root, l[skylineAt]); t.far.name = "Skyline " + t.info.row + " " + t.info.col; t.far.SetActive(t.near == null);
            }
            if (skylineAt == l.Count) skyline = null;
        }

        /// Work under way finishes on its own and is dropped.
        public void Clear() { foreach (Tile t in all) { Free(t.near); Free(t.far); } all.Clear(); skyline = null; }
    }
}
