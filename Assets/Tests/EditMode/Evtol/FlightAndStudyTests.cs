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

        /// Rotors canted fore and aft, as on the SD-05, lose thrust nose-down in fast air. It used to pitch over.
        [TestCase(0)] [TestCase(12)]
        public void CantedMulticopterDoesNotPitchOver(double wind)
        {
            AircraftDesign d = DesignLibrary.Multicopter(); foreach (RotorDef r in d.rotors) r.tiltDeg = r.z > 0 ? 10 : -10;
            Scenario sc = Scenario.FlatGround(); sc.wind.speed = wind; sc.wind.fromDeg = 0;
            var s = new FlightSession(new AircraftModel(d, 6, 8), sc, new FlightEnvironment(sc.wind, null, null, 1), 0.65 * DesignAnalysis.Run(d, 0, false).maxSpeed, 1); s.RunToEnd();
            Assert.That(s.result.success, s.result.outcome); Assert.That(s.result.maxTiltDeg, Is.LessThan(35));
        }

        [TestCase(Configuration.Multicopter)] [TestCase(Configuration.TiltRotor)]
        public void TurnsWithoutSwingingItsNoseOut(Configuration c)
        {
            AircraftDesign d = DesignLibrary.Create(c); StudyRow r = StudyRow.From(d, DesignAnalysis.Run(d, 0, false)); double slip = 0;
            var s = new FlightSession(new AircraftModel(d, 6, 8), Scenario.FlatGround(), new FlightEnvironment(new WindSettings { speed = 0 }, null, null, 1), r.stallSpeed > 0 ? 1.4 * r.stallSpeed : 0.65 * r.maxSpeed, 1);
            while (!s.done) { s.Step(); if (s.sim.airspeed > 20) slip = Math.Max(slip, Math.Abs(Math.Asin(s.sim.airVelocity.x / s.sim.airspeed)) / Num.Deg); }
            Assert.That(s.result.success, s.result.outcome); Assert.That(slip, Is.LessThan(15));
        }

        [Test] public void RulerScalesAndStraightensADrawing()
        {
            var s = new ReferenceSheet { x = 2, y = 1, width = 8, angleDeg = 5, ax = 1, ay = 1, bx = 1 + 4 * Math.Cos(0.1), by = 1 + 4 * Math.Sin(0.1) };
            s.Calibrate(10); Assert.That(s.RulerLength, Is.EqualTo(10).Within(1e-9)); Assert.That(s.width, Is.EqualTo(20).Within(1e-9)); Assert.That(s.ax, Is.EqualTo(1)); Assert.That(s.x, Is.EqualTo(3.5).Within(1e-9));
            s.Level(); Assert.That(s.by, Is.EqualTo(s.ay).Within(1e-9)); Assert.That(s.RulerLength, Is.EqualTo(10).Within(1e-9)); Assert.That(s.angleDeg, Is.EqualTo(5 - 0.1 / Num.Deg).Within(1e-6));
            Assert.Throws<ArgumentException>(() => s.Calibrate(0)); s.bx = s.ax; s.by = s.ay; Assert.Throws<ArgumentException>(() => s.Calibrate(5));
        }

        [Test] public void DrawingsStayWithTheDesign()
        {
            string root = Path.Combine(Path.GetTempPath(), "SoraEvtolTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new DesignStore(root); string from = Path.Combine(root, "plan.png"); File.WriteAllBytes(from, new byte[] { 1, 2, 3 }); Assert.That(store.LoadReference("A").side.file, Is.EqualTo(""));
                var set = new ReferenceSet(); set.side.file = store.ImportReference("A", 1, from); set.side.width = 11.5; store.SaveReference("A", set); store.CopyReference("A", "B");
                Assert.That(store.LoadReference("B").side.width, Is.EqualTo(11.5)); Assert.That(File.Exists(store.ReferenceFile("B", "side.png")));
                File.WriteAllText(Path.Combine(root, "plan.pdf"), ""); Assert.Throws<ArgumentException>(() => store.ImportReference("A", 1, Path.Combine(root, "plan.pdf"))); Assert.Throws<ArgumentException>(() => store.ImportReference("A", 1, Path.Combine(root, "none.png")));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        /// Against a brute-force search: the best thrusts, with one rotor held at its limit.
        [Test] public void AllocationIsTheOptimum()
        {
            var rng = new Random(3);
            for (int k = 0; k < 200; k++)
            {
                var b = new double[2, 3]; var v = new double[2]; var hi = new double[3]; for (int i = 0; i < 3; i++) { hi[i] = 0.5 + rng.NextDouble(); for (int r = 0; r < 2; r++) b[r, i] = 2 * rng.NextDouble() - 1; }
                v[0] = 3 * rng.NextDouble() - 1.5; v[1] = 3 * rng.NextDouble() - 1.5; var u = new double[3]; var res = new double[2]; Linear.BoxLeastSquares(b, v, new[] { 1.0, 1.0 }, new double[3], hi, new double[3], 1e-9, u, res);
                double Cost(double x, double y, double z) { double p = b[0, 0] * x + b[0, 1] * y + b[0, 2] * z - v[0], q = b[1, 0] * x + b[1, 1] * y + b[1, 2] * z - v[1]; return p * p + q * q; }
                double best = double.MaxValue; for (int x = 0; x <= 20; x++) for (int y = 0; y <= 20; y++) for (int z = 0; z <= 20; z++) best = Math.Min(best, Cost(hi[0] * x / 20, hi[1] * y / 20, hi[2] * z / 20));
                for (int i = 0; i < 3; i++) Assert.That(u[i], Is.InRange(0, hi[i])); Assert.That(Cost(u[0], u[1], u[2]), Is.LessThan(best + 1e-6));
            }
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
            Linear.BoxLeastSquares(b, new[] { 6.0, 1.0 }, new[] { 1.0, 1.0 }, new double[4], new[] { 0.5, 3, 3, 3 }, new double[4], 1e-9, u, res);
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
