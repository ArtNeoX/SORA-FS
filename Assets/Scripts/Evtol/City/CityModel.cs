using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    [Serializable] public class Building
    {
        public string name = "";
        public double bottom, height;            // m above the local ground
        public List<double> x = new List<double>(), z = new List<double>(); // footprint, east / north
        [NonSerialized] public double minX, maxX, minZ, maxZ;
        public double Top => bottom + height;

        public void Bounds()
        {
            minX = minZ = double.MaxValue; maxX = maxZ = double.MinValue;
            for (int i = 0; i < x.Count; i++) { minX = Math.Min(minX, x[i]); maxX = Math.Max(maxX, x[i]); minZ = Math.Min(minZ, z[i]); maxZ = Math.Max(maxZ, z[i]); }
        }

        public bool Contains(double px, double pz)
        {
            if (px < minX || px > maxX || pz < minZ || pz > maxZ) return false;
            bool inside = false;
            for (int i = 0, j = x.Count - 1; i < x.Count; j = i++)
                if (z[i] > pz != z[j] > pz && px < (x[j] - x[i]) * (pz - z[i]) / (z[j] - z[i]) + x[i]) inside = !inside;
            return inside;
        }

        /// From heights above the ground to local metres. Walls reach down to the lowest corner, so nothing floats on a slope.
        /// Returns the ground it was measured from. Needs Bounds.
        public double Stand(GroundGrid g)
        {
            double low = double.MaxValue, mid = g.At(0.5 * (minX + maxX), 0.5 * (minZ + maxZ)), top = mid + Top;
            for (int i = 0; i < x.Count; i++) low = Math.Min(low, g.At(x[i], z[i]));
            bottom = bottom < 0.5 ? Math.Min(low, mid) - 1 : mid + bottom; height = top - bottom; return mid;
        }
    }

    [Serializable] public class Vertiport { public string name = "", kind = "vertiport"; public double x, y, z, radius = 9; }

    [Serializable] public class Road
    {
        public string kind = "";                 // OpenStreetMap highway value, or "rail"
        public double width = 6, level;          // m; level 1 is a bridge or viaduct
        public List<double> x = new List<double>(), z = new List<double>();
    }

    /// Ground heights around the local origin, sampled once from the terrain so that worker
    /// threads can read them.
    public sealed class GroundGrid
    {
        readonly double half, step, cx, cz; readonly int n; readonly float[] h; readonly List<Double3> pads = new List<Double3>(); const double PadRadius = 10;

        public double Half => half;

        /// A square around (centreX, centreZ).
        public GroundGrid(double halfSize, double spacing, Func<double, double, double> height, double centreX = 0, double centreZ = 0)
        {
            step = spacing; cx = centreX; cz = centreZ; int k = (int)Math.Ceiling(halfSize / spacing); half = k * spacing; n = 2 * k + 1; h = new float[n * n];
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) h[j * n + i] = (float)height(cx + i * step - half, cz + j * step - half);
        }

        GroundGrid(GroundGrid o) { half = o.half; cx = o.cx; cz = o.cz; step = o.step; n = o.n; h = o.h; pads.AddRange(o.pads); }

        /// The same ground with a level pad on it, just clear of the highest point it covers.
        public GroundGrid WithPad(double x, double z, out double y)
        {
            var g = new GroundGrid(this); y = At(x, z);
            for (int i = 0; i < 16; i++) y = Math.Max(y, At(x + PadRadius * Math.Cos(i * Math.PI / 8), z + PadRadius * Math.Sin(i * Math.PI / 8)));
            y += 0.1; g.pads.Add(new Double3(x, y, z)); return g;
        }

        /// Bilinear; the edge value outside the grid.
        public double At(double x, double z)
        {
            foreach (Double3 p in pads) if ((x - p.x) * (x - p.x) + (z - p.z) * (z - p.z) < PadRadius * PadRadius) return p.y;
            double fx = Num.Clamp((x - cx + half) / step, 0, n - 1.001), fz = Num.Clamp((z - cz + half) / step, 0, n - 1.001);
            int i = (int)fx, j = (int)fz, c = j * n + i; double a = fx - i, b = fz - j;
            return (h[c] * (1 - a) + h[c + 1] * a) * (1 - b) + (h[c + n] * (1 - a) + h[c + n + 1] * a) * b;
        }
    }

    /// Buildings, roads and pads around a geographic origin, heights above the local ground. Loaded from the JSON that
    /// SceneryDataGen/city_exporter writes from OpenStreetMap or PLATEAU, or made synthetically.
    [Serializable] public class CityData
    {
        public string format = "sora-city", name = "", source = "";
        public double originLat = 35.692274, originLon = 139.728374, halfSize = 600;
        public double windHalf = 600;            // half side of the square whose wind is solved
        public List<Building> buildings = new List<Building>();
        public List<Vertiport> vertiports = new List<Vertiport>();
        public List<Road> roads = new List<Road>();

        /// The same city standing on the terrain: every height becomes local metres.
        public CityData OnGround(GroundGrid g)
        {
            var c = (CityData)MemberwiseClone(); c.buildings = new List<Building>(buildings.Count); c.vertiports = new List<Vertiport>();
            var lift = new double[vertiports.Count]; for (int i = 0; i < lift.Length; i++) lift[i] = g.At(vertiports[i].x, vertiports[i].z);
            foreach (Building b in buildings)
            {
                if (b.x.Count < 3 || b.x.Count != b.z.Count) continue;
                var s = new Building { name = b.name, x = b.x, z = b.z, bottom = b.bottom, height = b.height }; b.Bounds(); s.Bounds(); double mid = s.Stand(g); c.buildings.Add(s);
                for (int i = 0; i < lift.Length; i++) if (vertiports[i].y > 1 && Math.Abs(vertiports[i].y - b.Top) < 1 && b.Contains(vertiports[i].x, vertiports[i].z)) lift[i] = mid;
            }
            for (int i = 0; i < lift.Length; i++) { Vertiport v = vertiports[i]; c.vertiports.Add(new Vertiport { name = v.name, kind = v.kind, x = v.x, y = v.y + lift[i], z = v.z, radius = v.radius }); }
            return c;
        }
    }

    /// The buildings an aircraft can hit or land on: a list of them, or a tiled city read as the flight reaches it.
    /// Safe to share between flights on several threads.
    public sealed class CityModel
    {
        public readonly CityData data; public readonly GroundGrid ground;
        const double Cell = 40;
        readonly List<Part> parts = new List<Part>();
        static long Key(int i, int j) => ((long)i << 32) ^ (uint)j;

        /// Buildings by 40 m square.
        sealed class Grid
        {
            public readonly Dictionary<long, List<Building>> cells = new Dictionary<long, List<Building>>();
            public readonly List<Building> all;
            public Grid(List<Building> buildings)
            {
                all = buildings;
                foreach (Building b in buildings)
                {
                    if (b.x.Count < 3 || b.x.Count != b.z.Count || b.height <= 0) continue;
                    b.Bounds();
                    for (int i = (int)Math.Floor(b.minX / Cell); i <= (int)Math.Floor(b.maxX / Cell); i++)
                        for (int j = (int)Math.Floor(b.minZ / Cell); j <= (int)Math.Floor(b.maxZ / Cell); j++)
                        {
                            if (!cells.TryGetValue(Key(i, j), out List<Building> l)) cells[Key(i, j)] = l = new List<Building>();
                            l.Add(b);
                        }
                }
            }
        }

        /// A tile, or the whole of a city that has none, with the reach of its buildings.
        struct Part { public double minX, maxX, minZ, maxZ; public Lazy<Grid> grid; public bool Has(double x, double z) => x >= minX && x <= maxX && z >= minZ && z <= maxZ; }

        public double Ground(double x, double z) => ground == null ? 0 : ground.At(x, z);

        /// With a ground grid the data must already stand on it (CityData.OnGround).
        public CityModel(CityData d, GroundGrid g = null)
        {
            data = d; ground = g; var all = new Grid(d.buildings); parts.Add(new Part { minX = double.MinValue, maxX = double.MaxValue, minZ = double.MinValue, maxZ = double.MaxValue, grid = new Lazy<Grid>(() => all) });
        }

        /// A tiled city around a local origin, as far as the ground reaches. d holds the landing pads.
        public CityModel(CityTiles tiles, double originLat, double originLon, GroundGrid g, CityData d = null)
        {
            data = d; ground = g;
            foreach (CityTileInfo t in tiles.index.tiles)
            {
                if (t.buildings == 0) continue; TileFrame f = CityTiles.Frame(t, originLat, originLon); var p = new Part { minX = double.MaxValue, maxX = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue };
                foreach (double e in new[] { t.minX, t.maxX }) foreach (double n in new[] { t.minZ, t.maxZ }) { Double3 q = f.At(e, n); p.minX = Math.Min(p.minX, q.x); p.maxX = Math.Max(p.maxX, q.x); p.minZ = Math.Min(p.minZ, q.z); p.maxZ = Math.Max(p.maxZ, q.z); }
                if (p.minX > g.Half || p.maxX < -g.Half || p.minZ > g.Half || p.maxZ < -g.Half) continue;
                p.grid = new Lazy<Grid>(() => new Grid(tiles.Read(t).Buildings(f, g))); parts.Add(p);
            }
        }

        /// Reads the tiles near a place now, so that a flight need not wait for them.
        public void Warm(double x, double z, double reach) { foreach (Part p in parts) if (x + reach >= p.minX && x - reach <= p.maxX && z + reach >= p.minZ && z - reach <= p.maxZ) { Grid unused = p.grid.Value; } }

        List<Building> Near(Part p, double x, double z) => p.Has(x, z) && p.grid.Value.cells.TryGetValue(Key((int)Math.Floor(x / Cell), (int)Math.Floor(z / Cell)), out List<Building> l) ? l : null;

        /// Highest roof or ground not above y plus a metre and a half.
        public double SurfaceBelow(double x, double y, double z)
        {
            double top = Ground(x, z);
            for (int i = 0; i < parts.Count; i++) { List<Building> l = Near(parts[i], x, z); if (l != null) foreach (Building b in l) if (b.Top > top && b.Top <= y + 1.5 && b.Contains(x, z)) top = b.Top; }
            return top;
        }

        public bool Solid(double x, double y, double z)
        {
            for (int i = 0; i < parts.Count; i++) { List<Building> l = Near(parts[i], x, z); if (l != null) foreach (Building b in l) if (y < b.Top && y >= b.bottom && b.Contains(x, z)) return true; }
            return false;
        }

        /// Local height of the roof that is `height` metres above the ground at a place, or of the ground plus that height.
        public double RoofAt(double x, double z, double height)
        {
            double at = Ground(x, z) + height, best = double.MaxValue, y = at;
            for (int i = 0; i < parts.Count; i++) { List<Building> l = Near(parts[i], x, z); if (l != null) foreach (Building b in l) if (b.Contains(x, z) && Math.Abs(b.Top - at) < Math.Min(best, 15)) { best = Math.Abs(b.Top - at); y = b.Top; } }
            return y;
        }

        /// Calls back with each building that comes within `side` metres of the line from a to b, and how far along it starts.
        public void Along(Double3 a, Double3 b, double side, Action<Building, double> found)
        {
            double dx = b.x - a.x, dz = b.z - a.z, len = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-6); dx /= len; dz /= len;
            double x0 = Math.Min(a.x, b.x) - side, x1 = Math.Max(a.x, b.x) + side, z0 = Math.Min(a.z, b.z) - side, z1 = Math.Max(a.z, b.z) + side;
            // Offsets of a rectangle from the line: its middle, give or take its reach across.
            bool Beside(double minX, double maxX, double minZ, double maxZ)
            {
                if (minX > x1 || maxX < x0 || minZ > z1 || maxZ < z0) return false;
                double off = (0.5 * (minX + maxX) - a.x) * dz - (0.5 * (minZ + maxZ) - a.z) * dx, reach = 0.5 * ((maxX - minX) * Math.Abs(dz) + (maxZ - minZ) * Math.Abs(dx)); return Math.Abs(off) <= side + reach;
            }
            foreach (Part p in parts)
            {
                if (p.minX != double.MinValue && !Beside(p.minX, p.maxX, p.minZ, p.maxZ)) continue;
                foreach (Building q in p.grid.Value.all)
                {
                    if (q.x.Count < 3 || !Beside(q.minX, q.maxX, q.minZ, q.maxZ)) continue;
                    double middle = (0.5 * (q.minX + q.maxX) - a.x) * dx + (0.5 * (q.minZ + q.maxZ) - a.z) * dz, reach = 0.5 * ((q.maxX - q.minX) * Math.Abs(dx) + (q.maxZ - q.minZ) * Math.Abs(dz));
                    if (middle - reach <= len + side && middle + reach >= 0) found(q, Math.Max(middle - reach, 0));
                }
            }
        }

        /// A stand-in for the landing district when no exported data is present: a grid of towers with
        /// west Shinjuku's scale (150 to 240 m) over low-rise blocks. Not real buildings.
        public static CityData Synthetic(int seed = 3)
        {
            var c = new CityData { name = "Synthetic Shinjuku-scale district", source = "synthetic, not real buildings" };
            var rng = new Random(seed);
            double[,] towers = { { -170, 150, 46, 46, 225 }, { -30, 160, 50, 38, 200 }, { 110, 150, 42, 42, 210 }, { -180, 10, 55, 40, 180 }, { 0, 0, 58, 58, 202 }, { 150, 0, 40, 52, 165 }, { -150, -150, 48, 48, 190 }, { 10, -160, 60, 36, 155 }, { 160, -150, 44, 44, 235 }, { 290, 70, 40, 40, 140 }, { -310, 80, 38, 50, 150 } };
            for (int i = 0; i < towers.GetLength(0); i++) Box(c, "Tower " + (i + 1), towers[i, 0], towers[i, 1], towers[i, 2], towers[i, 3], towers[i, 4]);
            for (double x = -570; x <= 570; x += 48)
                for (double z = -570; z <= 570; z += 44)
                {
                    bool clear = true;
                    for (int i = 0; i < towers.GetLength(0); i++) if (Math.Abs(x - towers[i, 0]) < towers[i, 2] / 2 + 34 && Math.Abs(z - towers[i, 1]) < towers[i, 3] / 2 + 30) clear = false;
                    if (!clear || rng.NextDouble() < 0.12) continue;
                    double h = 9 + 30 * Math.Pow(rng.NextDouble(), 2) + (rng.NextDouble() < 0.06 ? 35 : 0);
                    Box(c, "", x, z, 24 + 12 * rng.NextDouble(), 22 + 10 * rng.NextDouble(), h);
                }
            for (double q = -594; q <= 600; q += 48) c.roads.Add(new Road { kind = "residential", width = 7, x = { q, q }, z = { -592, 592 } });
            for (double q = -592; q <= 600; q += 88) c.roads.Add(new Road { kind = "secondary", width = 11, x = { -594, 594 }, z = { q, q } });
            c.vertiports.Add(new Vertiport { name = "Tower 5 roof", x = 0, y = 202, z = 0 });
            c.vertiports.Add(new Vertiport { name = "Tower 8 roof", x = 10, y = 155, z = -160 });
            return c;
        }

        static void Box(CityData c, string name, double x, double z, double w, double d, double h) => c.buildings.Add(new Building
        {
            name = name, height = h,
            x = { x - w / 2, x + w / 2, x + w / 2, x - w / 2 }, z = { z - d / 2, z - d / 2, z + d / 2, z + d / 2 }
        });
    }
}
