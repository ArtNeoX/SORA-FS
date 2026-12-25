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
        readonly double half, step; readonly int n; readonly float[] h; readonly List<Double3> pads = new List<Double3>(); const double PadRadius = 10;

        public GroundGrid(double halfSize, double spacing, Func<double, double, double> height)
        {
            step = spacing; int k = (int)Math.Ceiling(halfSize / spacing); half = k * spacing; n = 2 * k + 1; h = new float[n * n];
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) h[j * n + i] = (float)height(i * step - half, j * step - half);
        }

        GroundGrid(GroundGrid o) { half = o.half; step = o.step; n = o.n; h = o.h; pads.AddRange(o.pads); }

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
            double fx = Num.Clamp((x + half) / step, 0, n - 1.001), fz = Num.Clamp((z + half) / step, 0, n - 1.001);
            int i = (int)fx, j = (int)fz, c = j * n + i; double a = fx - i, b = fz - j;
            return (h[c] * (1 - a) + h[c + 1] * a) * (1 - b) + (h[c + n] * (1 - a) + h[c + n + 1] * a) * b;
        }
    }

    /// Buildings, roads and pads around a geographic origin, heights above the local ground. Loaded from the JSON that
    /// SceneryDataGen/city_exporter writes from OpenStreetMap or PLATEAU, or made synthetically.
    [Serializable] public class CityData
    {
        public string format = "sora-city", name = "", source = "";
        public double originLat = 35.6896, originLon = 139.6922, halfSize = 600;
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
                b.Bounds(); double low = double.MaxValue, mid = g.At(0.5 * (b.minX + b.maxX), 0.5 * (b.minZ + b.maxZ));
                for (int i = 0; i < b.x.Count; i++) low = Math.Min(low, g.At(b.x[i], b.z[i]));
                // Walls reach down to the lowest corner, so nothing floats on a slope.
                double bottom = b.bottom < 0.5 ? Math.Min(low, mid) - 1 : mid + b.bottom;
                c.buildings.Add(new Building { name = b.name, x = b.x, z = b.z, bottom = bottom, height = mid + b.Top - bottom });
                for (int i = 0; i < lift.Length; i++) if (vertiports[i].y > 1 && Math.Abs(vertiports[i].y - b.Top) < 1 && b.Contains(vertiports[i].x, vertiports[i].z)) lift[i] = mid;
            }
            for (int i = 0; i < lift.Length; i++) { Vertiport v = vertiports[i]; c.vertiports.Add(new Vertiport { name = v.name, kind = v.kind, x = v.x, y = v.y + lift[i], z = v.z, radius = v.radius }); }
            return c;
        }
    }

    public sealed class CityModel
    {
        public readonly CityData data; public readonly GroundGrid ground;
        const double Cell = 40;
        readonly Dictionary<long, List<Building>> grid = new Dictionary<long, List<Building>>();
        static long Key(int i, int j) => ((long)i << 32) ^ (uint)j;

        public double Ground(double x, double z) => ground == null ? 0 : ground.At(x, z);

        /// With a ground grid the data must already stand on it (CityData.OnGround).
        public CityModel(CityData d, GroundGrid g = null)
        {
            data = d; ground = g;
            foreach (Building b in d.buildings)
            {
                if (b.x.Count < 3 || b.x.Count != b.z.Count || b.height <= 0) continue;
                b.Bounds();
                for (int i = (int)Math.Floor(b.minX / Cell); i <= (int)Math.Floor(b.maxX / Cell); i++)
                    for (int j = (int)Math.Floor(b.minZ / Cell); j <= (int)Math.Floor(b.maxZ / Cell); j++)
                    {
                        if (!grid.TryGetValue(Key(i, j), out List<Building> l)) grid[Key(i, j)] = l = new List<Building>();
                        l.Add(b);
                    }
            }
        }

        List<Building> Near(double x, double z) => grid.TryGetValue(Key((int)Math.Floor(x / Cell), (int)Math.Floor(z / Cell)), out List<Building> l) ? l : null;

        /// Highest roof or ground not above y plus a metre and a half.
        public double SurfaceBelow(double x, double y, double z)
        {
            double top = Ground(x, z); List<Building> l = Near(x, z);
            if (l != null) foreach (Building b in l) if (b.Top > top && b.Top <= y + 1.5 && b.Contains(x, z)) top = b.Top;
            return top;
        }

        public bool Solid(double x, double y, double z)
        {
            List<Building> l = Near(x, z);
            if (l != null) foreach (Building b in l) if (y < b.Top && y >= b.bottom && b.Contains(x, z)) return true;
            return false;
        }

        /// A stand-in for west Shinjuku when no exported data is present: a grid of towers with
        /// the real district's scale (150 to 240 m) over low-rise blocks. Not real buildings.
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
