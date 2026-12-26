using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    /// A rotor with its motor: finds the rpm or blade pitch for a thrust, and the thrust limit.
    public sealed class RotorUnit
    {
        public readonly RotorDef def;
        public readonly RotorBet bet;
        public readonly double maxPower, efficiency;
        public double MaxOmega => def.maxRpm * Math.PI / 30;
        public double CruiseOmega => def.cruiseRpm * Math.PI / 30;

        public RotorUnit(RotorDef d, Motor m, int radial, int azimuthal)
        {
            def = d; bet = new RotorBet(d, radial, azimuthal);
            maxPower = m.maxPowerKw * 1000; efficiency = m.efficiency;
        }

        public struct Point { public double omega, collective; public RotorLoads loads; public bool saturated; }

        /// Pitch window that brackets the usable incidence at 75 % radius.
        public static void PitchRange(double omega, double radius, double vn, out double lo, out double hi)
        {
            double phi = Math.Atan2(vn, 0.75 * Math.Max(omega, 1) * radius);
            lo = phi - 6 * Num.Deg; hi = phi + 20 * Num.Deg;
        }

        Point At(double u, bool cruise, double vn, double vt, double rho, double a)
        {
            var p = new Point();
            if (def.variablePitch)
            {
                p.omega = cruise ? CruiseOmega : MaxOmega;
                PitchRange(p.omega, def.radius, vn, out double lo, out double hi);
                p.collective = Num.Lerp(lo, hi, u);
            }
            else { p.omega = u * MaxOmega; p.collective = def.collectiveDeg * Num.Deg; }
            p.loads = bet.Solve(p.omega, p.collective, vn, vt, rho, a);
            return p;
        }

        /// The operating point giving a thrust, or the highest one the rotor and motor allow.
        public Point Trim(double thrust, bool cruise, double vn, double vt, double rho, double a)
        {
            double lo = 0, hi = 1;
            Point p = default;
            for (int i = 0; i < 16; i++)
            {
                double mid = 0.5 * (lo + hi);
                p = At(mid, cruise, vn, vt, rho, a);
                if (p.loads.thrust < thrust && p.loads.power < maxPower) lo = mid; else hi = mid;
            }
            p.saturated = p.loads.thrust < 0.985 * thrust;
            return p;
        }

        public double MaxThrust(bool cruise, double vn, double vt, double rho, double a) => Limit(cruise, vn, vt, rho, a).loads.thrust;

        /// The operating point with the most thrust: top speed and pitch, or full motor power.
        public Point Limit(bool cruise, double vn, double vt, double rho, double a)
        {
            Point p = At(1, cruise, vn, vt, rho, a);
            if (p.loads.power <= maxPower) return p;
            double lo = 0, hi = 1;
            for (int i = 0; i < 12; i++)
            {
                double mid = 0.5 * (lo + hi);
                p = At(mid, cruise, vn, vt, rho, a);
                if (p.loads.power < maxPower) lo = mid; else hi = mid;
            }
            return p;
        }
    }

    /// Everything the analysis and the simulation need to know about one design, built once.
    /// Not thread safe: the wing keeps scratch space, so give each thread its own.
    public sealed class AircraftModel
    {
        public readonly AircraftDesign design;
        public readonly MassModel mass;
        public readonly WingBet wing;
        public readonly RotorUnit[] rotors;
        public readonly double wingArea, wingSpan, meanChord;
        public readonly double fuselageDragArea, parkedRotorDragArea;
        public readonly bool tiltWing;
        public readonly Double3[] stripAir;
        public readonly double[] delta;
        public double Weight => mass.total * Num.G;
        public bool HasWing => wingArea > 0;

        /// Blade stations in flight; the analysis uses twice as many.
        public const int FlightStations = 12;

        public AircraftModel(AircraftDesign d, int radial = 24, int azimuthal = 8)
        {
            List<string> errors = d.Validate();
            if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
            design = d;
            mass = new MassModel(d);
            wing = new WingBet(d);
            rotors = new RotorUnit[d.rotors.Count];
            for (int i = 0; i < rotors.Length; i++) rotors[i] = new RotorUnit(d.rotors[i], d.MotorFor(d.rotors[i]), radial, azimuthal);
            foreach (WingSurface w in d.wings)
            {
                tiltWing |= w.tilts;
                if (w.vertical || w.name != "Wing") continue;
                double n = w.mirrored ? 2 : 1;
                foreach (WingPanel p in w.panels) { wingArea += n * p.span * 0.5 * (p.rootChord + p.tipChord); wingSpan += n * p.span * Math.Cos(p.dihedralDeg * Num.Deg); }
            }
            meanChord = wingArea > 0 ? wingArea / wingSpan : 1;
            stripAir = new Double3[wing.strips.Count]; delta = new double[wing.strips.Count];
            // Turbulent flat plate at the fuselage Reynolds number for 60 m/s.
            double re = 60 * mass.fuselageLength / 1.46e-5, cf = 0.455 / Math.Pow(Math.Log10(re), 2.58);
            fuselageDragArea = cf * d.fuselage.formFactor * mass.fuselageWetted + d.fuselage.extraDragArea;
            foreach (RotorDef r in d.rotors) if (!r.IsPropulsor) parkedRotorDragArea += 0.055 * r.radius / 1.5;
        }

        public Double3 FuselageForce(Double3 air, double rho, bool parked)
        {
            double v = air.Magnitude, x = fuselageDragArea + (parked ? parkedRotorDragArea : 0.6 * parkedRotorDragArea);
            return new Double3(air.x * 0.55 * mass.fuselageSideArea, air.y * 0.65 * mass.fuselageTopArea, air.z * x) * (0.5 * rho * v);
        }

        public void SetControls(double aileron, double elevator, double rudder)
        {
            for (int i = 0; i < delta.Length; i++)
            {
                WingStrip s = wing.strips[i];
                delta[i] = s.control == "aileron" ? -s.side * aileron : s.control == "elevator" ? elevator : s.control == "rudder" ? rudder : 0;
            }
        }

        public WingLoads UniformFlow(double speed, double alpha, double beta, double tiltDeg, double rho, Double3 rate = default, double[] cl = null)
        {
            var air = new Double3(-Math.Sin(beta) * speed, Math.Sin(alpha) * Math.Cos(beta) * speed, -Math.Cos(alpha) * Math.Cos(beta) * speed);
            for (int i = 0; i < stripAir.Length; i++) stripAir[i] = air - Double3.Cross(rate, wing.strips[i].quarter - mass.cg);
            return wing.Evaluate(stripAir, delta, tiltWing ? (90 - tiltDeg) * Num.Deg : 0, rho, mass.cg, cl);
        }
    }
}
