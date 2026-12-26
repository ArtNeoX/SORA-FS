using System;
using System.IO;
using NUnit.Framework;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol.Tests
{
    /// A tiled city: reading, placing on the curved Earth, and routes that clear it.
    public class CityTileTests
    {
        const double Lat = 35.69, Lon = 139.73; string folder;

        [SetUp] public void MakeFolder() { folder = Path.Combine(Path.GetTempPath(), "sora_tiles_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(Path.Combine(folder, "tiles")); }
        [TearDown] public void RemoveFolder() => Directory.Delete(folder, true);

        /// One square building per tile, given as centre, half width and height in the tile's metres; one road and one pad on its roof.
        CityTileInfo Tile(int col, double lat, double lon, float x, float z, float half, float height)
        {
            using (var w = new BinaryWriter(File.Create(Path.Combine(folder, "tiles", "0_" + col + ".bin"))))
            {
                w.Write(new[] { (byte)'S', (byte)'C', (byte)'T', (byte)'1' }); w.Write(1); w.Write(1); w.Write(1); w.Write(0f); w.Write(height); w.Write((ushort)4);
                foreach (float f in new[] { x - half, z - half, x + half, z - half, x + half, z + half, x - half, z + half }) w.Write(f);
                w.Write((byte)1); w.Write(3.2f); w.Write(1f); w.Write((ushort)2); foreach (float f in new[] { 0f, 0f, 100f, 50f }) w.Write(f); w.Write(x); w.Write(z); w.Write(height); w.Write(9f);
            }
            return new CityTileInfo { row = 0, col = col, lat = lat, lon = lon, buildings = 1, top = height, minX = x - half, maxX = x + half, minZ = z - half, maxZ = z + half };
        }

        static Double3 Exact(double lat, double lon) { Double3 d = GeoMath.EcefToEnu(GeoMath.GeodeticToEcef(lat, lon, 0) - GeoMath.GeodeticToEcef(Lat, Lon, 0), Lat, Lon); return new Double3(d.x, 0, d.y); }

        [Test] public void TileIsReadAsWritten()
        {
            CityTile t = new CityTiles(new CityIndex(), folder).Read(Tile(0, Lat, Lon, 20, 30, 10, 80));
            Assert.That(t.top[0], Is.EqualTo(80)); Assert.That(t.corners[0], Is.EqualTo(4)); Assert.That(t.roadKind[0], Is.EqualTo(1)); Assert.That(t.roadLine[3], Is.EqualTo(50)); Assert.That(t.padRadius[0], Is.EqualTo(9));
            File.WriteAllBytes(Path.Combine(folder, "tiles", "0_0.bin"), new byte[] { (byte)'S', (byte)'C', (byte)'T', (byte)'1', 9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 });
            Assert.Throws<FormatException>(() => CityTile.Read(Path.Combine(folder, "tiles", "0_0.bin")));
        }

        /// Metres east and north of a tile's centre must land where geodesy puts them, 25 km away too.
        [TestCase(0.004, 0.005)] [TestCase(-0.18, 0.27)]
        public void TilesLieWhereTheyBelong(double dLat, double dLon)
        {
            double lat = Lat + dLat, lon = Lon + dLon; TileFrame f = CityTiles.Frame(new CityTileInfo { lat = lat, lon = lon }, Lat, Lon);
            Double3 e = GeoMath.EcefToEnu(GeoMath.GeodeticToEcef(lat + 0.004, lon + 0.005, 0) - GeoMath.GeodeticToEcef(lat, lon, 0), lat, lon), want = Exact(lat + 0.004, lon + 0.005), got = f.At(e.x, e.y);
            Assert.That(got.x, Is.EqualTo(want.x).Within(0.05)); Assert.That(got.z, Is.EqualTo(want.z).Within(0.05)); f.Inverse(got.x, got.z, out double x, out double z); Assert.That(x, Is.EqualTo(e.x).Within(1e-6)); Assert.That(z, Is.EqualTo(e.y).Within(1e-6));
        }

        [Test] public void BuildingsAcrossATileEdgeAreSolid()
        {
            var i = new CityIndex(); i.tiles.Add(Tile(0, Lat, Lon, 560, 0, 40, 100)); i.tiles.Add(Tile(1, Lat, Lon + 0.0125, 200, 0, 20, 60)); var g = new GroundGrid(3000, 50, (x, z) => 12);
            var m = new CityModel(new CityTiles(i, folder), Lat, Lon, g);
            foreach (double x in new[] { 530, 560, 590 }) { Assert.That(m.Solid(x, 100, 0), Is.True, "x " + x); Assert.That(m.SurfaceBelow(x, 115, 0), Is.EqualTo(112).Within(0.01)); Assert.That(m.RoofAt(x, 0, 100), Is.EqualTo(112).Within(0.01)); }
            Assert.That(m.Solid(560, 113, 0), Is.False); Assert.That(m.SurfaceBelow(700, 50, 0), Is.EqualTo(12)); Double3 next = Exact(Lat, Lon + 0.0125); Assert.That(m.Solid(next.x + 200, 40, next.z), Is.True);
        }

        [Test] public void RouteClearsTheCity()
        {
            var i = new CityIndex(); i.tiles.Add(Tile(0, Lat, Lon, 0, 300, 20, 180)); i.tiles.Add(Tile(1, Lat, Lon - 0.0125, -300, 0, 20, 400)); var g = new GroundGrid(3000, 50, (x, z) => 0); var m = new CityModel(new CityTiles(i, folder), Lat, Lon, g);
            Scenario free = Scenario.Circuit(g), sc = Scenario.Circuit(g, m);
            Assert.That(free.climbOut, Is.EqualTo(20)); Assert.That(free.cruiseAltitude, Is.EqualTo(120)); // The 400 m tower stands beside no leg.
            Assert.That(sc.cruiseAltitude, Is.EqualTo(225).Within(0.1)); foreach (Double3 w in sc.waypoints) Assert.That(w.y, Is.EqualTo(sc.cruiseAltitude)); Assert.That(sc.climbOut, Is.InRange(180, 205));
            GroundGrid p = sc.PlacePads(g); var s = new FlightSession(new AircraftModel(DesignLibrary.LiftCruise(), 6, 8), sc, new FlightEnvironment(sc.wind, m, null, 1, p), 54, 1); double lowest = double.MaxValue;
            while (!s.done) { s.Step(default); Double3 q = s.sim.position; if (Math.Abs(q.x) < 25 && Math.Abs(q.z - 300) < 25) lowest = Math.Min(lowest, q.y); }
            Assert.That(s.result.success, s.result.outcome); Assert.That(lowest, Is.GreaterThan(195));
        }
    }
}
