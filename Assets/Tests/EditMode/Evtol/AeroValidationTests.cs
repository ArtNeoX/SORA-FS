using System;
using NUnit.Framework;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol.Tests
{
    /// Blade element results against published data and closed-form theory.
    public class AeroValidationTests
    {
        static RotorBet CaradonnaTung()
        {
            var d = new RotorDef { blades = 2, radius = 1.143, rootCutout = 0.15, airfoil = "NACA0012" };
            d.stations.Add(new BladeStation { r = 0, chord = 0.1905 }); d.stations.Add(new BladeStation { r = 1, chord = 0.1905 });
            return new RotorBet(d, 30, 12);
        }

        static double Ct(RotorBet b, double collective)
        {
            double om = 1250 * Math.PI / 30, tip = om * b.Radius;
            return b.Solve(om, collective * Num.Deg, 0, 0, 1.225, 340).thrust / (1.225 * b.Area * tip * tip);
        }

        /// Caradonna and Tung (1981), two untwisted NACA 0012 blades, 8 degrees collective: measured
        /// CT about 0.0046. Blade element momentum theory without a wake model is known to
        /// overpredict this stiff two-bladed case, so the band is one-sided and wide on purpose.
        [Test] public void HoverThrustCaradonnaTung()
        {
            double ct = Ct(CaradonnaTung(), 8);
            Assert.That(ct / 0.0046, Is.InRange(0.95, 1.20));
        }

        [Test] public void ThrustGrowsWithCollective()
        {
            RotorBet b = CaradonnaTung();
            Assert.That(Ct(b, 5), Is.LessThan(Ct(b, 8))); Assert.That(Ct(b, 8), Is.LessThan(Ct(b, 12)));
        }

        /// In axial flow the induced power cannot be below ideal momentum theory.
        [Test] public void HoverPowerAboveMomentumLimit()
        {
            RotorUnit u = new AircraftModel(DesignLibrary.LiftCruise()).rotors[0];
            RotorLoads l = u.Trim(3000, false, 0, 0, 1.225, 340).loads;
            Assert.That(l.thrust, Is.EqualTo(3000).Within(20)); Assert.That(l.figureOfMerit, Is.InRange(0.6, 0.8));
        }

        /// Reversing spin mirrors the rotor: same thrust and drag, opposite rolling moment.
        [Test] public void SpinMirrorsEdgewiseLoads()
        {
            RotorBet b = CaradonnaTung();
            RotorLoads p = b.Evaluate(130, 0.14, 0, 20, 1, 6, 1.225, 340), n = b.Evaluate(130, 0.14, 0, 20, -1, 6, 1.225, 340);
            Assert.That(n.thrust, Is.EqualTo(p.thrust).Within(1e-6 * p.thrust)); Assert.That(n.hForce, Is.EqualTo(p.hForce).Within(1e-6 * Math.Abs(p.hForce)));
            Assert.That(n.momentAlong, Is.EqualTo(-p.momentAlong).Within(1e-6 * Math.Abs(p.momentAlong))); Assert.That(p.hForce, Is.GreaterThan(0));
        }

        /// NASA's turboelectric Lift+Cruise (AIAA 2018-3847, table 3): disk loading 9.6 lb/ft^2,
        /// aircraft hover figure of merit 0.70, L/De 7.2.
        [Test] public void NasaLiftCruiseReference()
        {
            AnalysisResult o = DesignAnalysis.Run(DesignLibrary.NasaLiftCruise(), 1829, false);
            Assert.That(o.diskLoading, Is.EqualTo(9.6 * 47.880).Within(3).Percent);
            Assert.That(o.hoverFigureOfMerit, Is.EqualTo(0.70).Within(10).Percent);
            Assert.That(o.cruiseLD, Is.EqualTo(7.2).Within(25).Percent);
        }

        static void Wing(double sweep, double taper, out double slope, out double e)
        {
            var d = new AircraftDesign();
            d.wings.Add(new WingSurface { panels = { new WingPanel { span = 2.5, rootChord = 2 / (1 + taper), tipChord = 2 * taper / (1 + taper), sweepDeg = sweep, airfoil = "NACA0012" } } });
            var v = new WingBet(d, 12); int n = v.strips.Count; var air = new Double3[n]; const double a = 0.02;
            for (int i = 0; i < n; i++) air[i] = new Double3(0, 50 * Math.Sin(a), -50 * Math.Cos(a));
            WingLoads w = v.Evaluate(air, new double[n], 0, 1.225, Double3.Zero);
            double qs = 0.5 * 1.225 * 2500 * 5, cl = w.lift / qs;
            slope = cl / a; e = cl * cl / (Math.PI * 5 * w.inducedDrag / qs);
        }

        /// Helmbold / DATCOM lift slope for aspect ratio 5, straight and swept 45 degrees.
        [TestCase(0, 1.0)] [TestCase(45, 1.0)]
        public void LiftSlopeMatchesHelmbold(double sweep, double taper)
        {
            Wing(sweep, taper, out double slope, out _);
            double t = Math.Tan(sweep * Num.Deg), theory = 2 * Math.PI * 5 / (2 + Math.Sqrt(4 + 25 * (1 + t * t)));
            Assert.That(slope, Is.EqualTo(theory).Within(4).Percent);
        }

        /// A planar wing cannot beat elliptic loading, and a mild taper comes within a few percent.
        [Test] public void InducedDragNearElliptic()
        {
            Wing(0, 0.45, out _, out double e); Wing(45, 0.45, out _, out double swept);
            Assert.That(e, Is.InRange(0.95, 1.005)); Assert.That(swept, Is.InRange(0.90, 1.005));
        }

        /// On an elliptic wing lifting line theory has exact answers: slope a / (1 + a / pi A), span
        /// efficiency 1, and roll damping of an eighth of the slope with twice the induced angle.
        [Test] public void EllipticWingIsExact()
        {
            const int n = 16; const double half = 4, root = 1.2, v = 50, rho = 1.225; var w = new WingSurface(); double Chord(double y) => root * Math.Sqrt(Math.Max(1 - y * y, 0)); double At(int i) => Math.Sin(0.5 * Math.PI * i / n);
            double area = 0;
            for (int i = 0; i < n; i++)
            {
                double y0 = At(i), y1 = At(i + 1), c0 = Chord(y0), c1 = Chord(y1); area += (y1 - y0) * half * (c0 + c1);
                w.panels.Add(new WingPanel { span = (y1 - y0) * half, rootChord = c0, tipChord = Math.Max(c1, 1e-3), airfoil = "NACA0012" });
            }
            var d = new AircraftDesign(); d.wings.Add(w); var b = new WingBet(d, 48); int k = b.strips.Count; var air = new Double3[k]; const double a = 0.02, p = 0.2;
            double q = 0.5 * rho * v * v, A = 4 * half * half / area, a0 = Airfoil.Get("NACA0012").clAlphaPerRad;
            for (int i = 0; i < k; i++) air[i] = new Double3(0, v * Math.Sin(a), -v * Math.Cos(a));
            WingLoads l = b.Evaluate(air, new double[k], 0, rho, Double3.Zero); double cl = l.lift / (q * area);
            Assert.That(cl / a, Is.EqualTo(a0 / (1 + a0 / (Math.PI * A))).Within(2).Percent);
            Assert.That(cl * cl / (Math.PI * A * l.inducedDrag / (q * area)), Is.EqualTo(1).Within(0.02));
            for (int i = 0; i < k; i++) air[i] = new Double3(0, -p * b.strips[i].quarter.x, -v);
            double roll = Math.Abs(b.Evaluate(air, new double[k], 0, rho, Double3.Zero).moment.z) / (q * area * 2 * half) / (p * half / v);
            Assert.That(roll, Is.EqualTo(a0 / (1 + 2 * a0 / (Math.PI * A)) / 8).Within(3).Percent);
        }

        /// Below stall and above it the wing must read the same polar as the blades.
        [Test] public void WingStallsWithItsSection()
        {
            var d = new AircraftDesign(); d.wings.Add(new WingSurface { panels = { new WingPanel { span = 4, rootChord = 1, tipChord = 1, airfoil = "NACA0012" } } });
            var b = new WingBet(d); int n = b.strips.Count; var air = new Double3[n]; var cl = new double[n]; double most = 0;
            for (int deg = 0; deg <= 90; deg += 2)
            {
                double a = deg * Num.Deg; for (int i = 0; i < n; i++) air[i] = new Double3(0, 50 * Math.Sin(a), -50 * Math.Cos(a)); WingLoads l = b.Evaluate(air, new double[n], 0, 1.225, Double3.Zero, cl);
                Assert.That(Num.Finite(l.force.y) && Num.Finite(l.moment.x)); foreach (double c in cl) most = Math.Max(most, c); if (deg == 8) Assert.That(l.maxLoading, Is.LessThan(1)); if (deg == 24) Assert.That(l.maxLoading, Is.GreaterThan(1));
            }
            Assert.That(most, Is.InRange(1.35, 1.5001));
        }

        /// A tail behind a wing meets downwash, so it must lift less than the same tail alone.
        [Test] public void TailFliesInTheDownwash()
        {
            double Tail(bool wing)
            {
                var d = new AircraftDesign(); if (wing) d.wings.Add(new WingSurface { panels = { new WingPanel { span = 5, rootChord = 1.25, tipChord = 1.25, airfoil = "NACA0012" } } });
                d.wings.Add(new WingSurface { name = "Tail", z = -5, panels = { new WingPanel { span = 1.5, rootChord = 0.8, tipChord = 0.8, airfoil = "NACA0012" } } });
                var b = new WingBet(d); int n = b.strips.Count; var air = new Double3[n]; for (int i = 0; i < n; i++) air[i] = new Double3(0, 50 * Math.Sin(0.05), -50 * Math.Cos(0.05));
                b.Evaluate(air, new double[n], 0, 1.225, Double3.Zero); double f = 0; for (int i = 0; i < n; i++) if (d.wings[b.strips[i].surface].name == "Tail") f += b.stripLift[i].y; return f;
            }
            // Far downstream d(epsilon)/d(alpha) = 2 a / pi A, 0.39 for aspect ratio 8; a tail one semi-span back sees most of it.
            Assert.That(1 - Tail(true) / Tail(false), Is.InRange(0.28, 0.39));
        }

        [Test] public void LoadingIsSymmetric()
        {
            var m = new AircraftModel(DesignLibrary.LiftCruise());
            WingLoads w = m.UniformFlow(55, 0.05, 0, 90, 1.225);
            Assert.That(Math.Abs(w.force.x), Is.LessThan(1e-6 * w.force.y)); Assert.That(Math.Abs(w.moment.z), Is.LessThan(1e-6 * w.force.y));
        }

        [TestCase(Configuration.LiftCruise)] [TestCase(Configuration.TiltRotor)] [TestCase(Configuration.TiltWing)]
        public void TemplatesAreStableAndClose(Configuration c)
        {
            AnalysisResult o = DesignAnalysis.Run(DesignLibrary.Create(c));
            Assert.That(o.canHover && o.canCruise); Assert.That(o.staticMargin, Is.GreaterThan(0.03));
            Assert.That(o.cnBeta, Is.GreaterThan(0)); Assert.That(o.clP, Is.LessThan(0)); Assert.That(o.cmQ, Is.LessThan(0));
            Assert.That(o.stallSpeed, Is.InRange(25, 50)); Assert.That(o.rangeKm, Is.GreaterThan(60)); Assert.That(o.corridor, Has.Some.EqualTo(1));
        }
    }
}
