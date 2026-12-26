using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using NUnit.Framework;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol.Tests
{
    public class FlightAndStudyTests
    {
        static FlightSession Fly(Configuration c, Scenario sc, int seed = 1)
        {
            AircraftDesign d = DesignLibrary.Create(c); StudyRow r = StudyRow.From(d, DesignAnalysis.Run(d, 0, false));
            var s = new FlightSession(new AircraftModel(d, 6, 8), sc, new FlightEnvironment(sc.wind, null, null, seed), r.stallSpeed > 0 ? 1.4 * r.stallSpeed : 0.65 * r.maxSpeed, seed);
            s.RunToEnd(); return s;
        }

        [TestCase(Configuration.Multicopter)] [TestCase(Configuration.LiftCruise)] [TestCase(Configuration.TiltRotor)] [TestCase(Configuration.TiltWing)]
        public void AutopilotFliesTheCircuit(Configuration c)
        {
            FlightSession s = Fly(c, Scenario.FlatGround());
            Assert.That(s.result.success, s.result.outcome); Assert.That(s.result.landingError, Is.LessThan(3)); Assert.That(s.result.touchdownSpeed, Is.LessThan(1.5));
        }

        [TestCase(Configuration.LiftCruise)] [TestCase(Configuration.TiltRotor)]
        public void SurvivesMotorOutInTransition(Configuration c)
        {
            Scenario sc = Scenario.FlatGround(); sc.wind.speed = 4;
            sc.failures.Add(new FailureEvent { kind = FailureKind.MotorOut, trigger = FailureTrigger.Transition, at = 0.6 });
            FlightSession s = Fly(c, sc);
            Assert.That(s.result.failureHappened); Assert.That(s.result.success, s.result.outcome); Assert.That(s.result.recoveryTime, Is.GreaterThanOrEqualTo(0));
        }

        /// Sinking air above 30 m, as behind a tall building.
        sealed class Downdraft : IEnvironment
        {
            public Double3 Wind(Double3 p, double t) => p.y > 30 ? new Double3(0, -4, 0) : Double3.Zero;
            public double SurfaceBelow(Double3 p) => 0; public bool Collides(Double3 p, double r) => false;
        }

        [TestCase(Configuration.LiftCruise)] [TestCase(Configuration.TiltRotor)]
        public void HoldsItsPathInADowndraft(Configuration c)
        {
            AircraftDesign d = DesignLibrary.Create(c); double low = 0;
            var s = new FlightSession(new AircraftModel(d, 6, 8), Scenario.FlatGround(), new Downdraft(), 1.4 * DesignAnalysis.Run(d, 0, false).stallSpeed, 1);
            while (!s.done) { s.Step(); if (s.autopilot.phase == FlightPhase.Cruise || s.autopilot.phase == FlightPhase.Approach) low = Math.Min(low, s.autopilot.altitudeError); }
            Assert.That(s.result.success, s.result.outcome); Assert.That(low, Is.GreaterThan(-10));
        }

        /// Still air only: in wind the ground-speed backup misjudges the airspeed, a known limit (README).
        [TestCase(Configuration.LiftCruise)] [TestCase(Configuration.TiltRotor)]
        public void LandsWithoutAnAirspeedSensorInStillAir(Configuration c)
        {
            Scenario sc = Scenario.FlatGround(); sc.failures.Add(new FailureEvent { kind = FailureKind.AirspeedLoss, trigger = FailureTrigger.Time, at = 40 });
            FlightSession s = Fly(c, sc); Assert.That(s.result.failureHappened); Assert.That(s.result.success, s.result.outcome);
        }

        [Test] public void SameSeedSameFlight()
        {
            Scenario sc = Scenario.FlatGround(); sc.wind.speed = 6;
            FlightSample a = Fly(Configuration.Multicopter, sc, 4).samples[1500], b = Fly(Configuration.Multicopter, sc, 4).samples[1500], c = Fly(Configuration.Multicopter, sc, 5).samples[1500];
            Assert.That(a.x == b.x && a.y == b.y && a.z == b.z); Assert.That(a.x, Is.Not.EqualTo(c.x));
        }

        [Test] public void PilotCanTakeOverAndHandBack()
        {
            AircraftDesign d = DesignLibrary.LiftCruise(); Scenario sc = Scenario.FlatGround();
            var s = new FlightSession(new AircraftModel(d, 6, 8), sc, new FlightEnvironment(sc.wind, null, null, 1), 50, 1);
            while (s.sim.time < 45) s.Step();
            s.SetMode(ControlMode.FlyByWire); double y = s.sim.position.y;
            while (s.sim.time < 60) s.Step(new PilotInput { roll = 0.4 });
            Assert.That(s.sim.crashed, Is.False); Assert.That(s.sim.position.y, Is.EqualTo(y).Within(12));
            s.SetMode(ControlMode.Autopilot); s.RunToEnd();
            Assert.That(s.result.success, s.result.outcome); Assert.That(s.result.autopilotOnly, Is.False);
        }

        [Test] public void FlightLogRoundTrips()
        {
            List<FlightSample> a = Fly(Configuration.Multicopter, Scenario.FlatGround()).samples, b = FlightSession.FromCsv(FlightSession.ToCsv(a));
            Assert.That(b.Count, Is.EqualTo(a.Count)); Assert.That(b[900].z, Is.EqualTo(a[900].z).Within(1e-2)); Assert.That(b[900].phase, Is.EqualTo(a[900].phase));
            Assert.Throws<FormatException>(() => FlightSession.FromCsv("nonsense"));
        }

        [Test] public void AircraftFolderRoundTrips()
        {
            string root = Path.Combine(Path.GetTempPath(), "SoraEvtolTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new DesignStore(root); AircraftDesign d = DesignLibrary.TiltRotor(); store.Save(d);
                Assert.That(File.Exists(Path.Combine(root, "aircraft", d.id, "powertrain.json"))); Assert.That(Directory.GetFiles(Path.Combine(root, "aircraft", d.id, "rotors")).Length, Is.EqualTo(6));
                AircraftDesign e = store.Load(d.id);
                Assert.That(e.rotors[4].name, Is.EqualTo("T5")); Assert.That(e.rotors[4].stations.Count, Is.EqualTo(4));
                Assert.That(DesignAnalysis.Run(e, 0, false).rangeKm, Is.EqualTo(DesignAnalysis.Run(d, 0, false).rangeKm).Within(1e-6));
                d.rotors.RemoveAt(5); d.powertrain.motors.RemoveAt(5); store.Save(d); Assert.That(store.Load(d.id).rotors.Count, Is.EqualTo(5));
                Assert.Throws<ArgumentException>(() => store.Load("../other"));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [Test] public void WindFieldConservesMassAndSheltersTheLee()
        {
            var one = new CityData { halfSize = 250 };
            one.buildings.Add(new Building { height = 60, x = { -20, 20, 20, -20 }, z = { -20, -20, 20, 20 } });
            var f = new UrbanWindField(new CityModel(one), 0, 0.27, 10, 160); // from the north
            Assert.That(f.maxDivergenceAfter, Is.LessThan(0.02));
            f.Sample(new Double3(0, 25, 150), out Double3 up, out _); f.Sample(new Double3(0, 25, -45), out Double3 lee, out double extra);
            Assert.That(up.z, Is.LessThan(-0.9)); Assert.That(lee.z, Is.GreaterThan(0.4 * up.z)); Assert.That(extra, Is.GreaterThan(0.05));
        }

        [Test] public void TurbulenceHasUnitVariance()
        {
            double s = 0; int n = 0;
            for (int seed = 0; seed < 40; seed++) { var t = new Turbulence(seed, Double3.Zero); for (int i = 0; i < 100; i++) { Double3 v = t.Sample(new Double3(i * 137.0, i * 11.0, i * 71.0), 0); s += v.SqrMagnitude; n++; } }
            Assert.That(s / n / 3, Is.EqualTo(1).Within(0.1));
        }

        [Test] public void AllocationStaysInLimitsAndMeetsReachableTargets()
        {
            var b = new double[,] { { 1, 1, 1, 1 }, { 1, 1, -1, -1 } }; var u = new double[4]; var res = new double[2];
            Linear.BoxLeastSquares(b, new[] { 6.0, 1.0 }, new[] { 1.0, 1.0 }, new double[4], new[] { 0.5, 3, 3, 3 }, new double[4], 1e-9, u, 50, res);
            Assert.That(u[0], Is.InRange(0, 0.5)); Assert.That(u[0] + u[1] + u[2] + u[3], Is.EqualTo(6).Within(1e-3)); Assert.That(u[0] + u[1] - u[2] - u[3], Is.EqualTo(1).Within(1e-3));
        }

        [Test] public void ParetoAndMap()
        {
            var rows = new List<StudyRow>();
            for (int i = 0; i < 12; i++) rows.Add(new StudyRow { rangeKm = 100 + 10 * i, payloadKg = 500 - 20 * i });
            rows.Add(new StudyRow { rangeKm = 90, payloadKg = 200 });
            int[] f = Pareto.Fronts(rows, new[] { StudyRow.Find("range"), StudyRow.Find("payload") });
            for (int i = 0; i < 12; i++) Assert.That(f[i], Is.EqualTo(0)); Assert.That(f[12], Is.EqualTo(1));

            // Two clusters must not share a node, and the plane must follow the data.
            var data = new List<double[]>(); var rng = new Random(1);
            for (int i = 0; i < 20; i++) data.Add(new[] { (i < 10 ? 0 : 10) + rng.NextDouble(), (i < 10 ? 5 : -5) + rng.NextDouble(), i == 3 ? double.NaN : rng.NextDouble() });
            var m = new SelfOrganizingMap(data, 7, 5);
            for (int i = 0; i < 10; i++) for (int j = 10; j < 20; j++) Assert.That(m.bestNode[i], Is.Not.EqualTo(m.bestNode[j]));
            Assert.That(m.Value(m.bestNode[0], 0), Is.LessThan(3)); Assert.That(m.Value(m.bestNode[19], 0), Is.GreaterThan(7));
        }

        [Test] public void BatchFillsTheComparison()
        {
            var designs = new List<AircraftDesign> { DesignLibrary.Multicopter(), DesignLibrary.LiftCruise() }; var rows = new List<StudyRow>();
            foreach (AircraftDesign d in designs) rows.Add(StudyRow.From(d, DesignAnalysis.Run(d, 0, false)));
            var plan = new BatchPlan { winds = new[] { 0.0, 5.0 }, seedsPerWind = 1, failureSeeds = 1 }; int last = 0;
            List<FlightResult> r = BatchRunner.Run(designs, rows, Scenario.FlatGround(), null, null, plan, (a, b) => Interlocked.Increment(ref last), CancellationToken.None);
            Assert.That(r.Count, Is.EqualTo(8)); Assert.That(last, Is.EqualTo(8));
            foreach (StudyRow w in rows) { Assert.That(w.Flown); Assert.That(w.windEnvelope, Is.EqualTo(5)); Assert.That(w.failureSuccess, Is.GreaterThanOrEqualTo(0)); }
        }
    }
}
