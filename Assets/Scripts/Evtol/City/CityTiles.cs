using System;
using System.Collections.Generic;
using System.IO;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    /// One tile of a city, as listed in index.json. The bounds are the reach of its buildings.
    [Serializable] public class CityTileInfo { public int row, col, buildings, tall; public double lat, lon, top, minX, maxX, minZ, maxZ; }

    /// index.json of SceneryDataGen/city_exporter/tile_exporter.py.
    [Serializable] public class CityIndex
    {
        public string format = "", name = "", source = "";
        public double originLat, originLon, halfSize = 1500, windHalf = 600;
        public List<Vertiport> vertiports = new List<Vertiport>();
        public List<CityTileInfo> tiles = new List<CityTileInfo>();
    }

    /// Where a tile's own metres (east x, north z of its centre) lie in the local frame of the lab.
    public struct TileFrame
    {
        public double x, z, ex, ez, nx, nz;
        public Double3 At(double e, double n) => new Double3(x + e * ex + n * nx, 0, z + e * ez + n * nz);
        /// The tile's own metres of a local place.
        public void Inverse(double px, double pz, out double e, out double n) { double d = ex * nz - ez * nx, a = px - x, b = pz - z; e = (a * nz - b * nx) / d; n = (b * ex - a * ez) / d; }
    }

    /// The contents of a tile, in the tile's own metres, heights above the ground.
    public sealed class CityTile
    {
        public float[] bottom, top, outline, roadWidth, roadLevel, roadLine, pad, padHeight, padRadius; public ushort[] corners, roadPoints; public byte[] roadKind;

        public static CityTile Read(string path)
        {
            byte[] b = File.ReadAllBytes(path); if (b.Length < 16 || b[0] != 'S' || b[1] != 'C' || b[2] != 'T' || b[3] != '1') throw new FormatException(path + " is not a city tile.");
            int at = 16, n = BitConverter.ToInt32(b, 4), r = BitConverter.ToInt32(b, 8), p = BitConverter.ToInt32(b, 12);
            float[] F(int k) { var a = new float[k]; Buffer.BlockCopy(b, at, a, 0, 4 * k); at += 4 * k; return a; }
            ushort[] H(int k) { var a = new ushort[k]; Buffer.BlockCopy(b, at, a, 0, 2 * k); at += 2 * k; return a; }
            int Sum(ushort[] a) { int s = 0; foreach (ushort k in a) s += k; return s; }
            try
            {
                var t = new CityTile { bottom = F(n), top = F(n), corners = H(n) }; t.outline = F(2 * Sum(t.corners)); t.roadKind = new byte[r]; Buffer.BlockCopy(b, at, t.roadKind, 0, r); at += r;
                t.roadWidth = F(r); t.roadLevel = F(r); t.roadPoints = H(r); t.roadLine = F(2 * Sum(t.roadPoints)); t.pad = F(2 * p); t.padHeight = F(p); t.padRadius = F(p); return t;
            }
            catch (Exception e) when (e is ArgumentException || e is OverflowException) { throw new FormatException(path + " is cut short."); }
        }

        /// The buildings in local metres: standing on the ground, or above a flat one when there is none.
        public List<Building> Buildings(TileFrame f, GroundGrid g)
        {
            var l = new List<Building>(corners.Length);
            for (int i = 0, k = 0; i < corners.Length; i++)
            {
                var b = new Building { bottom = bottom[i], height = top[i] - bottom[i], x = new List<double>(corners[i]), z = new List<double>(corners[i]) };
                for (int c = 0; c < corners[i]; c++, k++) { Double3 q = f.At(outline[2 * k], outline[2 * k + 1]); b.x.Add(q.x); b.z.Add(q.z); }
                b.Bounds(); if (g != null) b.Stand(g); l.Add(b);
            }
            return l;
        }

        static readonly string[] Kinds = { "road", "rail", "footway" };

        public List<Road> Roads(TileFrame f)
        {
            var l = new List<Road>(roadPoints.Length);
            for (int i = 0, k = 0; i < roadPoints.Length; i++)
            {
                var r = new Road { kind = Kinds[Math.Min((int)roadKind[i], 2)], width = roadWidth[i], level = roadLevel[i] };
                for (int c = 0; c < roadPoints[i]; c++, k++) { Double3 q = f.At(roadLine[2 * k], roadLine[2 * k + 1]); r.x.Add(q.x); r.z.Add(q.z); }
                l.Add(r);
            }
            return l;
        }
    }

    /// A tiled city on disk. Reading is safe from any thread.
    public sealed class CityTiles
    {
        public readonly CityIndex index; readonly string folder;
        public CityTiles(CityIndex i, string f) { index = i; folder = f; }

        public CityTile Read(CityTileInfo t) => CityTile.Read(Path.Combine(folder, "tiles", t.row + "_" + t.col + ".bin"));

        /// Boxes of the taller buildings per tile: centre, half sizes, direction, bottom and top; eight numbers each.
        public List<float[]> ReadSkyline()
        {
            byte[] b = File.ReadAllBytes(Path.Combine(folder, "skyline.bin")); var l = new List<float[]>(); int at = 0;
            foreach (CityTileInfo t in index.tiles)
            {
                if (at + 4 > b.Length) throw new FormatException("skyline.bin is cut short."); int n = 8 * BitConverter.ToInt32(b, at); at += 4;
                if (n != 8 * t.tall || at + 4 * n > b.Length) throw new FormatException("skyline.bin does not match index.json."); var a = new float[n]; Buffer.BlockCopy(b, at, a, 0, 4 * n); at += 4 * n; l.Add(a);
            }
            return l;
        }

        /// The tile seen from a local origin, exact on the ellipsoid; the tangent plane is good to centimetres over one tile.
        public static TileFrame Frame(CityTileInfo t, double originLat, double originLon)
        {
            GeoMath.EnuBasis(originLat, originLon, out Double3 east, out Double3 north, out _); GeoMath.EnuBasis(t.lat, t.lon, out Double3 e, out Double3 n, out _);
            Double3 d = GeoMath.GeodeticToEcef(t.lat, t.lon, 0) - GeoMath.GeodeticToEcef(originLat, originLon, 0);
            return new TileFrame { x = Double3.Dot(d, east), z = Double3.Dot(d, north), ex = Double3.Dot(e, east), ez = Double3.Dot(e, north), nx = Double3.Dot(n, east), nz = Double3.Dot(n, north) };
        }

        /// The landing district above flat ground: what the wind is solved around and where the pads are.
        public CityData District()
        {
            var c = new CityData { name = index.name, source = index.source, originLat = index.originLat, originLon = index.originLon, halfSize = index.halfSize, windHalf = index.windHalf, vertiports = index.vertiports };
            foreach (CityTileInfo t in index.tiles)
            {
                TileFrame f = Frame(t, c.originLat, c.originLon); if (Math.Abs(f.x) > c.halfSize + 1200 || Math.Abs(f.z) > c.halfSize + 1200) continue;
                foreach (Building b in Read(t).Buildings(f, null)) if (Math.Max(Math.Abs(b.minX + b.maxX), Math.Abs(b.minZ + b.maxZ)) <= 2 * c.halfSize) c.buildings.Add(b);
            }
            return c;
        }
    }
}
