using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    [Serializable] public class RotorResult
    {
        public string name;
        public double hoverThrustN, hoverTorqueNm, hoverPowerKw, hoverRpm, collectiveDeg, figureOfMerit, maxThrustN, tipMach, bladeLoading;
    }

    /// The live parameters panel, and results/analysis.json. NaN never leaves this class: a value
    /// that does not exist (stall speed without a wing) is -1.
    [Serializable] public class AnalysisResult
    {
        public double mtowKg, emptyKg, payloadKg, cgX, cgY, cgZ, ixx, iyy, izz;
        public double diskLoading;            // N/m^2 over the lifting rotors
        public double hoverPowerKw, hoverFigureOfMerit, thrustToWeight;
        public double oneMotorOutMargin;      // trimmed thrust over weight, minus 1, worst motor
        public string criticalMotor = "";
        public double cruiseSpeed, cruisePowerKw, cruiseLD; // cruiseLD = weight x speed / shaft power
        public double wingLD;                 // lift / drag of the airframe alone, -1 without a wing
        public double maxSpeed, stallSpeed, clMax;
        public double rangeKm, enduranceMin, energyPerTripKwh;
        public double clAlpha, cmAlpha, staticMargin, clBeta, cnBeta, clP, cmQ, cnR, spanEfficiency;
        public bool canHover, canCruise;
        public List<RotorResult> rotors = new List<RotorResult>();
        public List<double> liftY = new List<double>(), liftCl = new List<double>(), liftLoad = new List<double>();
        public List<double> sweepSpeed = new List<double>(), sweepPowerKw = new List<double>();
        public double corridorMaxSpeed; public string corridorAxis = "";
        public List<double> corridorSpeeds = new List<double>(), corridorAngles = new List<double>();
        public List<int> corridor = new List<int>(); // row per angle: 1 trimmed flight possible, 0 not
        public List<string> warnings = new List<string>();
    }

    public static class DesignAnalysis
    {
        public const double TripKm = 30, HoverSeconds = 90, ReserveFraction = 0.10;

        public static AnalysisResult Run(AircraftDesign d, double altitude = 0, bool corridor = true)
        {
            var m = new AircraftModel(d);
            double rho = Atmosphere.Density(altitude), a = Atmosphere.SpeedOfSound(altitude);
            var o = new AnalysisResult
            {
                mtowKg = m.mass.total, payloadKg = d.payloadKg, emptyKg = m.mass.total - d.payloadKg,
                cgX = m.mass.cg.x, cgY = m.mass.cg.y, cgZ = m.mass.cg.z, ixx = m.mass.ixx, iyy = m.mass.iyy, izz = m.mass.izz,
                stallSpeed = -1, wingLD = -1
            };
            Hover(m, o, rho, a);
            if (m.HasWing) Wing(m, o, rho);
            Cruise(m, o, rho, a);
            if (corridor) Corridor(m, o, rho, a);
            if (!o.canHover) o.warnings.Add("Cannot hover in trim at take-off mass.");
            else if (o.thrustToWeight < 1.2) o.warnings.Add("Hover thrust-to-weight is below 1.2, so little is left for control.");
            if (o.oneMotorOutMargin < 0) o.warnings.Add("Cannot hold a trimmed hover after losing " + o.criticalMotor + ".");
            if (m.HasWing && o.staticMargin < 0.02) o.warnings.Add("Static margin is " + (o.staticMargin * 100).ToString("F0") + " % of the mean chord.");
            if (!o.canCruise) o.warnings.Add("No cruise speed where lift, trim and power all close.");
            return o;
        }

        /// Rotor thrusts that hold level flight at `weight`, or false. yawFree gives up heading.
        static bool HoverTrim(AircraftModel m, double[] max, double weight, bool yawFree, double[] torquePerThrust, double[] t)
        {
            int n = m.rotors.Length;
            var b = new double[4, n];
            for (int i = 0; i < n; i++)
            {
                RotorDef r = m.rotors[i].def;
                Double3 arm = r.Position - m.mass.cg;
                b[0, i] = 1; b[1, i] = arm.z; b[2, i] = arm.x; b[3, i] = -r.spin * torquePerThrust[i];
            }
            var res = new double[4];
            Linear.BoxLeastSquares(b, new[] { weight, 0, 0, 0 }, new[] { 1, 1, 1, yawFree ? 1e-3 : 1 }, new double[n], max, new double[n], weight * weight * 1e-6, t, 400, res);
            return Math.Abs(res[0]) < 0.01 * weight && Math.Abs(res[1]) < 0.01 * weight && Math.Abs(res[2]) < 0.01 * weight && (yawFree || Math.Abs(res[3]) < 0.02 * weight);
        }

        static double TrimmedCapability(AircraftModel m, double[] max, double[] q)
        {
            double lo = 0, hi = 3 * m.Weight;
            var t = new double[max.Length];
            for (int k = 0; k < 14; k++)
            {
                double mid = 0.5 * (lo + hi);
                Array.Clear(t, 0, t.Length);
                if (HoverTrim(m, max, mid, true, q, t)) lo = mid; else hi = mid;
            }
            return lo;
        }

        static void Hover(AircraftModel m, AnalysisResult o, double rho, double a)
        {
            int n = m.rotors.Length;
            var max = new double[n]; var q = new double[n]; var t = new double[n];
            double area = 0, ideal = 0, total = 0;
            var cache = new Dictionary<string, double>();
            for (int i = 0; i < n; i++)
            {
                RotorUnit u = m.rotors[i];
                q[i] = 0.08 * u.def.radius;
                if (!u.def.IsLifter) continue;
                area += u.bet.Area;
                max[i] = u.MaxThrust(false, 0, 0, rho, a);
            }
            o.diskLoading = m.Weight / area;
            o.thrustToWeight = TrimmedCapability(m, max, q) / m.Weight;
            o.canHover = HoverTrim(m, max, m.Weight, false, q, t) || HoverTrim(m, max, m.Weight, true, q, t);
            for (int i = 0; i < n; i++)
            {
                if (max[i] <= 0) continue;
                RotorUnit u = m.rotors[i];
                RotorUnit.Point p = u.Trim(t[i], false, 0, 0, rho, a);
                total += p.loads.power / u.efficiency;
                ideal += t[i] * Math.Sqrt(Math.Max(t[i], 0) / (2 * rho * u.bet.Area));
                double tip = p.omega * u.def.radius;
                o.rotors.Add(new RotorResult
                {
                    name = u.def.name, hoverThrustN = p.loads.thrust, hoverTorqueNm = p.loads.torque, hoverPowerKw = p.loads.power / 1000,
                    hoverRpm = p.omega * 30 / Math.PI, collectiveDeg = p.collective / Num.Deg, figureOfMerit = p.loads.figureOfMerit,
                    maxThrustN = max[i], tipMach = tip / a, bladeLoading = p.loads.thrust / Math.Max(rho * u.bet.Area * tip * tip * u.def.Solidity, 1e-9)
                });
            }
            o.hoverPowerKw = total / 1000;
            double shaft = 0; foreach (RotorResult r in o.rotors) shaft += r.hoverPowerKw * 1000;
            o.hoverFigureOfMerit = shaft > 0 ? ideal / shaft : 0;
            if (total > m.design.powertrain.MaxPowerW) { o.canHover = false; o.warnings.Add("Hover power exceeds the battery power limit."); }
            double worst = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                if (max[i] <= 0) continue;
                double keep = max[i]; max[i] = 0;
                double c = TrimmedCapability(m, max, q) / m.Weight;
                if (c < worst) { worst = c; o.criticalMotor = m.rotors[i].def.name; }
                max[i] = keep;
            }
            o.oneMotorOutMargin = worst - 1;
        }

        static void Wing(AircraftModel m, AnalysisResult o, double rho)
        {
            const double v = 60, h = 0.5 * Num.Deg;
            double qs = 0.5 * rho * v * v * m.wingArea, c = m.meanChord, b = m.wingSpan;
            m.SetControls(0, 0, 0);
            WingLoads p = m.UniformFlow(v, h, 0, 90, rho), n = m.UniformFlow(v, -h, 0, 90, rho);
            o.clAlpha = (p.force.y - n.force.y) / (2 * h * qs);
            o.cmAlpha = -(p.moment.x - n.moment.x) / (2 * h * qs * c);
            o.staticMargin = -o.cmAlpha / o.clAlpha;
            WingLoads s = m.UniformFlow(v, 0, h, 90, rho), s2 = m.UniformFlow(v, 0, -h, 90, rho);
            o.clBeta = -(s.moment.z - s2.moment.z) / (2 * h * qs * b);  // positive roll is right wing down
            o.cnBeta = (s.moment.y - s2.moment.y) / (2 * h * qs * b);
            double w = 0.05;
            o.clP = -Rate(m, rho, v, new Double3(0, 0, -w)).z / (w * b / (2 * v) * qs * b);
            o.cmQ = -Rate(m, rho, v, new Double3(-w, 0, 0)).x / (w * c / (2 * v) * qs * c);
            o.cnR = Rate(m, rho, v, new Double3(0, w, 0)).y / (w * b / (2 * v) * qs * b);
            // First section to reach its maximum lift sets the stall.
            double lo = -5 * Num.Deg, hi = 25 * Num.Deg;
            for (int i = 0; i < 24; i++)
            {
                double mid = 0.5 * (lo + hi);
                if (WingOnlyLoading(m, rho, v, mid) < 1) lo = mid; else hi = mid;
            }
            o.clMax = m.UniformFlow(v, lo, 0, 90, rho).force.y / qs;
            o.stallSpeed = Math.Sqrt(2 * m.Weight / (rho * m.wingArea * o.clMax));
        }

        static double WingOnlyLoading(AircraftModel m, double rho, double v, double alpha)
        {
            var cl = new double[m.wing.strips.Count];
            m.UniformFlow(v, alpha, 0, 90, rho, default, cl);
            double worst = 0;
            for (int i = 0; i < cl.Length; i++)
            {
                WingStrip s = m.wing.strips[i];
                if (m.design.wings[s.surface].name != "Wing") continue;
                worst = Math.Max(worst, 2 * m.wing.Circulation(i) / (v * s.chord) / s.foil.clMax);
            }
            return worst;
        }

        /// Change of moment caused by a body rate.
        static Double3 Rate(AircraftModel m, double rho, double v, Double3 rate) =>
            (m.UniformFlow(v, 0, 0, 90, rho, rate).moment - m.UniformFlow(v, 0, 0, 90, rho, rate * -1).moment) * 0.5;

        public struct CruiseTrim { public bool ok; public double alpha, elevator, drag, lift, loading, induced; }

        /// Wing-borne trim at speed v: incidence and elevator for lift = weight and no pitching moment.
        public static CruiseTrim TrimWing(AircraftModel m, double v, double rho, double liftShare = 1)
        {
            double al = 0, de = 0; WingLoads w = default; Double3 f = default;
            void Eval(double x, double e, out double fy, out double mx)
            {
                m.SetControls(0, e, 0);
                w = m.UniformFlow(v, x, 0, 90, rho);
                f = m.FuselageForce(new Double3(0, Math.Sin(x) * v, -Math.Cos(x) * v), rho, true);
                Double3 t = w.force + f;
                // Resolve along the flight path.
                fy = t.y * Math.Cos(x) + t.z * Math.Sin(x) - m.Weight * liftShare;
                mx = w.moment.x + Double3.Cross(m.mass.fuselageCentre - m.mass.cg, f).x;
            }
            for (int i = 0; i < 6; i++)
            {
                Eval(al, de, out double f0, out double m0);
                Eval(al + 0.002, de, out double f1, out double m1);
                Eval(al, de + 0.002, out double f2, out double m2);
                double a = (f1 - f0) / 0.002, b = (f2 - f0) / 0.002, c = (m1 - m0) / 0.002, d = (m2 - m0) / 0.002, det = a * d - b * c;
                if (Math.Abs(det) < 1e-6 * Math.Abs(a) * m.Weight * 1e-3) { al -= Num.Clamp(f0 / a, -0.1, 0.1); continue; }
                al = Num.Clamp(al - Num.Clamp((f0 * d - b * m0) / det, -0.1, 0.1), -0.3, 0.4);
                de = Num.Clamp(de - Num.Clamp((a * m0 - c * f0) / det, -0.2, 0.2), -0.45, 0.45);
            }
            Eval(al, de, out double ef, out double em);
            Double3 tot = w.force + f;
            var o = new CruiseTrim { alpha = al, elevator = de, loading = w.maxLoading, induced = w.inducedDrag };
            o.drag = tot.y * Math.Sin(al) - tot.z * Math.Cos(al);
            o.lift = ef + m.Weight * liftShare;
            o.ok = Math.Abs(ef) < 0.02 * m.Weight && Math.Abs(em) < 0.02 * m.Weight * m.meanChord && w.maxLoading < 1;
            m.SetControls(0, 0, 0);
            return o;
        }

        /// Shaft power for level flight at v, or false if it cannot be flown.
        public static bool CruisePower(AircraftModel m, double v, double rho, double a, out double shaft, out double electric, out double wingLD)
        {
            shaft = electric = 0; wingLD = -1;
            if (m.HasWing)
            {
                CruiseTrim t = TrimWing(m, v, rho);
                if (!t.ok) return false;
                wingLD = t.lift / t.drag;
                int n = 0; foreach (RotorUnit u in m.rotors) if (u.def.IsPropulsor) n++;
                if (n == 0) return false;
                foreach (RotorUnit u in m.rotors)
                {
                    if (!u.def.IsPropulsor) continue;
                    RotorUnit.Point p = u.Trim(t.drag / n, true, v, 0, rho, a);
                    if (p.saturated) return false;
                    shaft += p.loads.power; electric += p.loads.power / u.efficiency;
                }
            }
            else
            {
                double h = 0, th = 0, each = m.Weight / m.rotors.Length;
                for (int k = 0; k < 3; k++)
                {
                    Double3 f = m.FuselageForce(new Double3(0, -Math.Sin(th) * v, -Math.Cos(th) * v), rho, false);
                    double drag = -f.z * Math.Cos(th) - f.y * Math.Sin(th) + h, lift = m.Weight + Math.Abs(f.y);
                    th = Math.Atan2(drag, lift); each = Math.Sqrt(drag * drag + lift * lift) / m.rotors.Length;
                    if (th > 35 * Num.Deg) return false;
                    if (k == 2) break;
                    h = 0;
                    RotorUnit.Point p = m.rotors[0].Trim(each, false, v * Math.Sin(th), v * Math.Cos(th), rho, a);
                    h = p.loads.hForce * m.rotors.Length;
                }
                foreach (RotorUnit u in m.rotors)
                {
                    RotorUnit.Point p = u.Trim(each, false, v * Math.Sin(th), v * Math.Cos(th), rho, a);
                    if (p.saturated) return false;
                    shaft += p.loads.power; electric += p.loads.power / u.efficiency;
                }
            }
            return electric < m.design.powertrain.MaxPowerW;
        }

        /// Blade element and lattice loads of a design in trimmed hover or at its cruise speed, for
        /// the force view. alpha is the body incidence in cruise, radians.
        public static LoadState Loads(AircraftModel m, AnalysisResult o, bool cruise, out double alpha, double altitude = 0)
        {
            double rho = Atmosphere.Density(altitude), a = Atmosphere.SpeedOfSound(altitude), v = o.cruiseSpeed; alpha = 0;
            int n = m.rotors.Length, props = 0; var s = new LoadState(n, m.wing.strips.Count) { rho = rho, sound = a };
            double each = 0; CruiseTrim t = default;
            foreach (RotorUnit u in m.rotors) if (u.def.IsPropulsor) props++;
            if (cruise && m.HasWing)
            {
                t = TrimWing(m, v, rho); alpha = t.alpha; m.SetControls(0, t.elevator, 0); m.UniformFlow(v, alpha, 0, 90, rho); m.SetControls(0, 0, 0);
                Array.Copy(m.wing.stripLift, s.lift, s.lift.Length); Array.Copy(m.wing.stripDrag, s.drag, s.drag.Length); each = t.drag / Math.Max(props, 1);
            }
            else if (m.tiltWing) s.wingTilt = 90 * Num.Deg;
            var air = new Double3(0, Math.Sin(alpha) * v, -Math.Cos(alpha) * v);
            if (cruise && !m.HasWing)
            {
                double drag = -m.FuselageForce(new Double3(0, 0, -v), rho, false).z; alpha = -Math.Atan2(drag, m.Weight);
                air = new Double3(0, Math.Sin(alpha) * v, -Math.Cos(alpha) * v); each = Math.Sqrt(drag * drag + m.Weight * m.Weight) / n;
            }
            if (cruise) s.fuselage = m.FuselageForce(air, rho, m.HasWing);
            for (int i = 0; i < n; i++)
            {
                RotorUnit u = m.rotors[i]; bool on = !cruise || !m.HasWing || u.def.IsPropulsor; double want = each;
                s.tilt[i] = (float)(u.def.tilting ? cruise ? 90 : 0 : u.def.tiltDeg);
                if (!cruise) { RotorResult r = o.rotors.Find(q => q.name == u.def.name); on = r != null; want = r?.hoverThrustN ?? 0; }
                if (!on || want <= 0) continue;
                s.hub[i] = cruise ? air * -1 : Double3.Zero; Double3 axis = u.def.Axis(s.tilt[i]); double vn = Double3.Dot(s.hub[i], axis), vt = (s.hub[i] - axis * vn).Magnitude;
                RotorUnit.Point p = u.Trim(want, cruise && m.HasWing, vn, vt, rho, a);
                s.omega[i] = (float)p.omega; s.collective[i] = (float)p.collective; s.inflow[i] = (float)p.loads.inflow; s.thrust[i] = (float)p.loads.thrust;
            }
            return s;
        }

        static void Cruise(AircraftModel m, AnalysisResult o, double rho, double a)
        {
            double best = double.MaxValue, least = double.MaxValue, first = m.HasWing ? Math.Max(1.2 * o.stallSpeed, 20) : 5;
            int miss = 0;
            for (double v = first; v < 125; v += m.HasWing ? 5 : 4)
            {
                if (!CruisePower(m, v, rho, a, out double shaft, out double el, out double ld)) { if (o.canCruise && ++miss > 1) break; continue; }
                o.canCruise = true; o.maxSpeed = v;
                o.sweepSpeed.Add(v); o.sweepPowerKw.Add(el / 1000);
                least = Math.Min(least, el);
                if (el / v >= best) continue;
                best = el / v; o.cruiseSpeed = v; o.cruisePowerKw = el / 1000; o.cruiseLD = m.Weight * v / shaft; o.wingLD = ld;
            }
            if (m.HasWing && o.canCruise)
            {
                CruiseTrim t = TrimWing(m, o.cruiseSpeed, rho);
                double q = 0.5 * rho * o.cruiseSpeed * o.cruiseSpeed;
                o.spanEfficiency = t.lift * t.lift / (Math.PI * q * m.wingSpan * m.wingSpan * t.induced);
                var cl = new double[m.wing.strips.Count];
                m.SetControls(0, t.elevator, 0);
                m.UniformFlow(o.cruiseSpeed, t.alpha, 0, 90, rho, default, cl);
                m.SetControls(0, 0, 0);
                for (int i = 0; i < cl.Length; i++)
                {
                    WingStrip s = m.wing.strips[i];
                    if (m.design.wings[s.surface].name != "Wing") continue;
                    o.liftY.Add(s.quarter.x); o.liftCl.Add(cl[i]); o.liftLoad.Add(cl[i] * q * s.chord);
                }
            }
            double usable = m.design.powertrain.EnergyJ * m.design.powertrain.usableFraction * (1 - ReserveFraction) - o.hoverPowerKw * 1000 * HoverSeconds;
            if (!o.canCruise || usable <= 0) return;
            o.rangeKm = usable / best / 1000;
            o.enduranceMin = usable / least / 60;
            o.energyPerTripKwh = (o.hoverPowerKw * 1000 * HoverSeconds + best * TripKm * 1000) / 3.6e6;
        }

        /// Trimmed level flight over speed and tilt (or body pitch without a tilt mechanism).
        static void Corridor(AircraftModel m, AnalysisResult o, double rho, double a)
        {
            bool tilting = false;
            foreach (RotorUnit u in m.rotors) tilting |= u.def.tilting;
            o.corridorAxis = tilting ? "Rotor tilt (deg)" : "Body pitch (deg)";
            double top = m.HasWing ? Math.Max(1.8 * o.stallSpeed, 50) : Math.Max(o.maxSpeed, 30);
            const int nv = 13, na = 13;
            for (int j = 0; j < nv; j++) o.corridorSpeeds.Add(top * j / (nv - 1));
            for (int i = 0; i < na; i++) o.corridorAngles.Add(tilting ? 90.0 * i / (na - 1) : -20 + 35.0 * i / (na - 1));
            // One representative coarse rotor per kind is plenty for a feasibility map.
            RotorUnit lift = null, prop = null, tilt = null; int nl = 0, np = 0, nt = 0;
            foreach (RotorUnit u in m.rotors)
            {
                if (u.def.tilting) { nt++; tilt = tilt ?? Coarse(m, u); }
                else if (u.def.IsLifter) { nl++; lift = lift ?? Coarse(m, u); }
                else { np++; prop = prop ?? Coarse(m, u); }
            }
            foreach (double ang in o.corridorAngles)
                foreach (double v in o.corridorSpeeds)
                    o.corridor.Add(Feasible(m, tilting, ang, v, rho, a, lift, nl, prop, np, tilt, nt) ? 1 : 0);
            for (int j = 0; j < nv; j++)
                for (int i = 0; i < na; i++) if (o.corridor[i * nv + j] == 1) o.corridorMaxSpeed = Math.Max(o.corridorMaxSpeed, o.corridorSpeeds[j]);
        }

        static RotorUnit Coarse(AircraftModel m, RotorUnit u) => new RotorUnit(u.def, m.design.MotorFor(u.def), 6, 6);

        static bool Feasible(AircraftModel m, bool tilting, double angle, double v, double rho, double a,
            RotorUnit lift, int nl, RotorUnit prop, int np, RotorUnit tilt, int nt)
        {
            double tl = 0, tp = 0, tt = 0;
            int steps = tilting ? 15 : 1;
            for (int k = 0; k < steps; k++)
            {
                double pitch = (tilting ? -3 + k : angle) * Num.Deg, tiltAng = tilting ? angle : 0;
                double sp = Math.Sin(pitch), cp = Math.Cos(pitch);
                if (k == 0 || !tilting)
                {
                    if (nl > 0) tl = nl * lift.MaxThrust(false, -v * sp, v * cp, rho, a);
                    if (np > 0) tp = np * prop.MaxThrust(v > 25, v * cp, 0, rho, a);
                    if (nt > 0) { double t = tiltAng * Num.Deg; tt = nt * tilt.MaxThrust(tiltAng > 60, v * Math.Sin(t), v * Math.Cos(t), rho, a); }
                }
                Double3 f = m.FuselageForce(new Double3(0, sp * v, -cp * v), rho, false);
                if (m.HasWing && v > 0)
                {
                    WingLoads w = m.UniformFlow(v, pitch, 0, tiltAng, rho);
                    if (w.maxLoading > 1 && v > 12 && !m.tiltWing) continue;
                    f += w.force;
                }
                double up = f.y * cp + f.z * sp, fwd = f.z * cp - f.y * sp;
                double tx = tiltAng * Num.Deg + (tilting ? -pitch : 0);
                var b = new[,] { { cp, sp, Math.Cos(tx) }, { -sp, cp, Math.Sin(tx) } };
                var res = new double[2];
                Linear.BoxLeastSquares(b, new[] { m.Weight - up, -fwd }, new[] { 1.0, 1.0 }, new double[3], new[] { Math.Max(tl, 0), Math.Max(tp, 0), Math.Max(tt, 0) },
                    new double[3], 1, new double[3], 200, res);
                if (Math.Abs(res[0]) < 0.04 * m.Weight && Math.Abs(res[1]) < 0.04 * m.Weight) return true;
            }
            return false;
        }
    }
}
