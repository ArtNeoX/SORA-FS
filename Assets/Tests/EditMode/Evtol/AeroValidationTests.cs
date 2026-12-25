using System;
using NUnit.Framework;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol.Tests
{
    /// Blade element and lattice results against published data and closed-form theory.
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
            var v = new VortexLattice(d, 12, 6); int n = v.strips.Count; var air = new Double3[n]; const double a = 0.02;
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
            Assert.That(slope, Is.EqualTo(theory).Within(8).Percent);
        }

        /// A planar wing cannot beat elliptic loading, and a mild taper comes within a few percent.
        [Test] public void InducedDragNearElliptic()
        {
            Wing(0, 0.45, out _, out double e);
            Assert.That(e, Is.InRange(0.95, 1.005));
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
