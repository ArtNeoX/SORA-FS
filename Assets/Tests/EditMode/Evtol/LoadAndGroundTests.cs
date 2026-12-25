using System;
using System.Collections.Generic;
using NUnit.Framework;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol.Tests
{
    /// The force view must show the loads the simulation flies with, and the city must stand on the terrain.
    public class LoadAndGroundTests
    {
        [TestCase(0, 0)] [TestCase(3, 25)] [TestCase(30, 5)]
        public void BladeElementsAddUpToTheRotor(double vn, double vt)
        {
            RotorDef d = DesignLibrary.LiftCruise().rotors[0]; var b = new RotorBet(d, 12, 24); const double omega = 90, coll = 0.05, vi = 8, rho = 1.225, a = 340;
            RotorLoads whole = b.Evaluate(omega, coll, vn, vt, 1, vi, rho, a); int n = b.Elements; var fz = new double[n]; var ft = new double[n]; double thrust = 0, torque = 0; const int az = 24;
            for (int k = 0; k < az; k++)
            {
                b.BladeLoads(omega, coll, vn, vt, 1, vi, rho, a, 2 * Math.PI * (k + 0.5) / az, fz, ft);
                for (int i = 0; i < n; i++) { thrust += fz[i] * b.ElementLength(i) * b.Blades / az; torque += ft[i] * b.ElementLength(i) * b.ElementRadius(i) * b.Blades / az; }
            }
            Assert.That(thrust, Is.EqualTo(whole.thrust).Within(0.5).Percent); Assert.That(torque, Is.EqualTo(whole.torque).Within(1).Percent);
        }

        [Test] public void CruiseLoadsCarryTheAircraft()
        {
            AircraftDesign d = DesignLibrary.LiftCruise(); AnalysisResult r = DesignAnalysis.Run(d, 0, false); var m = new AircraftModel(d); LoadState s = DesignAnalysis.Loads(m, r, true, out double alpha);
            Double3 f = s.fuselage; for (int i = 0; i < s.lift.Length; i++) f += s.lift[i] + s.drag[i]; for (int i = 0; i < s.thrust.Length; i++) f += m.rotors[i].def.Axis(s.tilt[i]) * s.thrust[i];
            // Air moves along (0, sin a, -cos a) in body axes, so up in the world is (0, cos a, sin a).
            double up = f.y * Math.Cos(alpha) + f.z * Math.Sin(alpha), along = f.z * Math.Cos(alpha) - f.y * Math.Sin(alpha);
            Assert.That(up, Is.EqualTo(m.Weight).Within(3).Percent); Assert.That(Math.Abs(along), Is.LessThan(0.03 * m.Weight));
        }

        [Test] public void HoverLoadsCarryTheAircraft()
        {
            foreach (Configuration c in Enum.GetValues(typeof(Configuration)))
            {
                AircraftDesign d = DesignLibrary.Create(c); var m = new AircraftModel(d); LoadState s = DesignAnalysis.Loads(m, DesignAnalysis.Run(d, 0, false), false, out _); double t = 0; for (int i = 0; i < s.thrust.Length; i++) t += (m.rotors[i].def.Axis(s.tilt[i]) * s.thrust[i]).y;
                Assert.That(t, Is.EqualTo(m.Weight).Within(3).Percent, c.ToString());
            }
        }

        [Test] public void OneLoadStatePerSample()
        {
            Scenario sc = Scenario.FlatGround(); var s = new FlightSession(new AircraftModel(DesignLibrary.Multicopter(), 6, 8), sc, new FlightEnvironment(sc.wind, null, null, 1), 20, 1) { recordLoads = true };
            while (s.sim.time < 8) s.Step(); Assert.That(s.loads.Count, Is.EqualTo(s.samples.Count)); double t = 0; foreach (float f in s.loads[s.loads.Count - 1].thrust) t += f; Assert.That(t, Is.EqualTo(s.sim.model.Weight).Within(25).Percent);
        }

        [Test] public void CityStandsOnTheTerrain()
        {
            CityData flat = CityModel.Synthetic(); var g = new GroundGrid(1000, 25, (x, z) => 40 + 0.02 * x); CityData c = flat.OnGround(g); var m = new CityModel(c, g);
            Assert.That(c.buildings.Count, Is.EqualTo(flat.buildings.Count)); Assert.That(c.vertiports.Count, Is.EqualTo(flat.vertiports.Count));
            for (int i = 0; i < c.vertiports.Count; i++) { Vertiport v = c.vertiports[i]; Assert.That(v.y - flat.vertiports[i].y, Is.EqualTo(g.At(v.x, v.z)).Within(2)); Assert.That(m.SurfaceBelow(v.x, v.y + 5, v.z), Is.EqualTo(v.y).Within(0.05)); }
            // No wall may end above the ground.
            foreach (Building b in c.buildings) for (int i = 0; i < b.x.Count; i++) Assert.That(b.bottom, Is.LessThanOrEqualTo(g.At(b.x[i], b.z[i])));
        }

        [Test] public void FliesOverSlopingGround()
        {
            var g = new GroundGrid(5000, 25, (x, z) => 0.012 * x + 6 * Math.Sin(z / 300)); Scenario sc = Scenario.FlatGround(g); g = sc.PlacePads(g); AircraftDesign d = DesignLibrary.LiftCruise();
            Assert.That(sc.pad.y - sc.start.y, Is.GreaterThan(25)); Assert.That(g.At(sc.pad.x + 6, sc.pad.z), Is.EqualTo(sc.pad.y));
            var s = new FlightSession(new AircraftModel(d, 6, 8), sc, new FlightEnvironment(sc.wind, null, null, 1, g), 54, 1); s.RunToEnd(); Assert.That(s.result.success, s.result.outcome);
        }
    }
}
