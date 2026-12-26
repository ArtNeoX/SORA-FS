using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    /// One blade element of a lifting surface.
    public sealed class WingStrip
    {
        public int surface, panel;
        public Double3 quarter;         // quarter chord point, body axes
        public double chord, width;     // streamwise chord and width across the stream
        public Double3 span, normal, forward; // unit, square to each other; forward runs along the twisted chord
        public double sweepCos;
        public double flap;             // section flap effectiveness, 0 without a control
        public string control;
        public int side;                // -1 left, +1 right, 0 centre
        public bool tilts;
        public Double3 pivot;
        public Airfoil foil;
        public double Area => chord * width;
    }

    public struct WingLoads
    {
        public Double3 force, moment;   // N and N m about the reference point, body axes
        public double lift, inducedDrag, profileDrag, maxLoading; // maxLoading = max |cl| / clMax
    }

    /// Blade element theory for the lifting surfaces, the same way RotorBet treats a rotor.
    ///
    /// Every strip reads its section polar at the local flow angle, less the angle of the induced
    /// velocity. That velocity comes from momentum theory: Glauert's formula for a rotor in fast
    /// edgewise flight, thrust = 2 rho A V v with A the circle around the span, is also the exact
    /// result for an elliptic wing. Taken slice by slice, a strip at y works on air of depth
    /// h = 2 sqrt(R^2 - y^2), so v = (dL/dy) / (2 rho V h). It grows at the tip as Prandtl's tip loss
    /// does. Loads of opposite sign on the two halves need twice that, as for the second mode of
    /// lifting line theory; without it roll damping and ailerons come out too strong.
    ///
    /// A surface behind another flies in its downwash, which grows from v at the wing to 2 v far behind.
    public sealed class WingBet
    {
        public readonly List<WingStrip> strips = new List<WingStrip>();
        /// Lift and drag of every strip from the last Evaluate, N in body axes.
        public readonly Double3[] stripLift, stripDrag;
        /// Section lift wanted over the section maximum, from the last Evaluate. Above 1 is stalled.
        public readonly double[] loading;

        sealed class Surface
        {
            public int first, count; public bool mirrored, vertical, tilts; public double radius; public Double3 centre;
            public double[] behind; // share of this surface's induced velocity met by each strip
        }
        readonly List<Surface> order = new List<Surface>(); // front to back
        readonly double[] relief;      // induced angle per unit section lift
        readonly double[] alpha, induced;
        readonly Double3[] wash, flow;

        public WingBet(AircraftDesign d, int spanwise = 16)
        {
            var k = new List<double>();
            for (int s = 0; s < d.wings.Count; s++)
            {
                WingSurface ws = d.wings[s]; if (ws.panels.Count == 0) continue;
                var f = new Surface { first = strips.Count, mirrored = ws.mirrored && !ws.vertical, vertical = ws.vertical, tilts = ws.tilts };
                double length = 0; foreach (WingPanel p in ws.panels) length += p.span;
                f.radius = f.mirrored ? length : 0.5 * length;
                if (f.mirrored) AddSide(ws, s, -1, spanwise, length, f, k);
                AddSide(ws, s, 1, spanwise, length, f, k);
                f.count = strips.Count - f.first;
                double area = 0; for (int i = f.first; i < strips.Count; i++) { f.centre += strips[i].quarter * strips[i].Area; area += strips[i].Area; }
                f.centre = f.centre * (1 / area); order.Add(f);
            }
            relief = k.ToArray(); int n = strips.Count;
            order.Sort((a, b) => b.centre.z.CompareTo(a.centre.z));
            foreach (Surface f in order)
            {
                f.behind = new double[n]; if (f.vertical) continue;
                foreach (Surface g in order)
                {
                    if (order.IndexOf(g) <= order.IndexOf(f)) continue;
                    for (int i = g.first; i < g.first + g.count; i++)
                    {
                        // Growth along the wake, and decay above and below it, both for elliptic loading.
                        Double3 q = strips[i].quarter; double aft = f.centre.z - q.z, up = Math.Abs(q.y - f.centre.y), R = f.radius;
                        if (aft <= 0 || Math.Abs(q.x - f.centre.x) >= R) continue;
                        f.behind[i] = (1 + aft / Math.Sqrt(aft * aft + R * R)) * (1 - up / Math.Sqrt(up * up + R * R));
                    }
                }
            }
            stripLift = new Double3[n]; stripDrag = new Double3[n]; loading = new double[n]; alpha = new double[n]; induced = new double[n]; wash = new Double3[n]; flow = new Double3[n];
        }

        void AddSide(WingSurface ws, int index, int side, int ns, double total, Surface f, List<double> relief)
        {
            Double3 pivot = new Double3(ws.x, ws.y, ws.z), root = pivot; double done = 0;
            var list = new List<WingStrip>(); var k = new List<double>();
            for (int j = 0; j < ws.panels.Count; j++)
            {
                WingPanel p = ws.panels[j]; Airfoil foil = Airfoil.Get(p.airfoil);
                double dih = p.dihedralDeg * Num.Deg, sw = Math.Tan(p.sweepDeg * Num.Deg);
                Double3 dir = ws.vertical ? new Double3(0, Math.Cos(dih), -sw) : new Double3(side * Math.Cos(dih), Math.Sin(dih), -sw);
                // Share strips by length, finer near a free tip.
                int n = Math.Max(4, (int)Math.Round(ns * p.span / total)); bool tip = j == ws.panels.Count - 1;
                for (int i = 0; i < n; i++)
                {
                    double At(double x) => tip ? Math.Sin(0.5 * Math.PI * x / n) : x / n;
                    double t0 = At(i), t1 = At(i + 1), tm = At(i + 0.5);
                    // Spans run left to right, or bottom to top.
                    Double3 s = (side < 0 ? dir * -1 : dir).Normalized, up = new Double3(-s.y, s.x, 0).Normalized;
                    double inc = (ws.incidenceDeg + Num.Lerp(p.twistRootDeg, p.twistTipDeg, tm)) * Num.Deg;
                    // The element lies square to the swept span, so only the flow across it makes lift.
                    Double3 c = new Double3(0, 0, Math.Cos(inc)) + up * Math.Sin(inc), forward = (c - s * Double3.Dot(c, s)).Normalized;
                    var e = new WingStrip
                    {
                        surface = index, panel = j, side = ws.vertical ? 0 : side, quarter = root + dir * (tm * p.span), chord = Num.Lerp(p.rootChord, p.tipChord, 0.5 * (t0 + t1)), width = (t1 - t0) * p.span,
                        span = s, forward = forward, normal = (up - forward * Double3.Dot(up, forward)).Normalized, sweepCos = 1 / Math.Sqrt(1 + sw * sw),
                        foil = foil, control = p.control ?? "", tilts = ws.tilts, pivot = pivot
                    };
                    if (e.control != "")
                    {
                        // Glauert thin-aerofoil flap effectiveness, with 20 % viscous loss.
                        double th = Math.Acos(Num.Clamp(2 * p.flapChord - 1, -1, 1));
                        e.flap = 0.8 * (1 - (th - Math.Sin(th)) / Math.PI);
                    }
                    double y = done + tm * p.span - (f.mirrored ? 0 : f.radius), depth = 2 * Math.Sqrt(Math.Max(f.radius * f.radius - y * y, 1e-6));
                    list.Add(e); k.Add(e.chord * e.sweepCos / (4 * depth));
                }
                root += dir * p.span; done += p.span;
            }
            if (side < 0) { list.Reverse(); k.Reverse(); }
            strips.AddRange(list); relief.AddRange(k);
        }

        /// air[i] is the velocity of the air relative to strip i in body axes (gusts, rotation and
        /// slipstream included). delta(strip) is the control deflection in radians, positive for more
        /// lift along the strip normal. Not thread safe: one instance per simulation.
        public WingLoads Evaluate(Double3[] air, double[] delta, double wingTilt, double rho, Double3 reference, double[] cl = null)
        {
            double ct = Math.Cos(wingTilt), st = Math.Sin(wingTilt); var o = new WingLoads(); Array.Clear(wash, 0, wash.Length);
            foreach (Surface f in order)
            {
                int end = f.first + f.count; double area = 0, speedSum = 0; Double3 total = default;
                for (int i = f.first; i < end; i++)
                {
                    Double3 v = air[i] + wash[i]; if (f.tilts) v = Untilt(v, ct, st);
                    flow[i] = v; alpha[i] = Math.Atan2(Double3.Dot(v, strips[i].normal), -Double3.Dot(v, strips[i].forward));
                }
                for (int i = f.first; i < end; i++)
                {
                    int j = f.mirrored ? f.first + end - 1 - i : i; if (j < i) break;
                    Induce(i, j, delta);
                }
                for (int i = f.first; i < end; i++)
                {
                    WingStrip s = strips[i]; stripLift[i] = stripDrag[i] = default; loading[i] = 0; if (cl != null) cl[i] = 0;
                    double vf = -Double3.Dot(flow[i], s.forward), vn = Double3.Dot(flow[i], s.normal), speed2 = vf * vf + vn * vn; if (speed2 < 0.0025) continue;
                    double c = Section(i, induced[i], delta[i], out double cd, out double load), q = 0.5 * rho * speed2 * s.Area, x = alpha[i] - induced[i], sin = Math.Sin(x), cos = Math.Cos(x);
                    loading[i] = load; if (load > o.maxLoading) o.maxLoading = load; if (cl != null) cl[i] = c;
                    // Lift needs the flow across the span; skin friction follows the whole stream.
                    Double3 along = s.span * Double3.Dot(flow[i], s.span), across = flow[i] - along; double full = flow[i].Magnitude;
                    Double3 viscous = (s.normal * sin - s.forward * cos) * (q * cd) + (flow[i] * full - across * Math.Sqrt(speed2)) * (0.5 * rho * s.Area * s.foil.cd0);
                    Double3 all = (s.normal * cos + s.forward * sin) * (q * c) + viscous;
                    // Lift and drag are taken against the air ahead of the aircraft, so that the tilt of the
                    // lift by the strip's own induced velocity and by a wing ahead both count as induced drag.
                    Double3 v0 = f.tilts ? Untilt(air[i], ct, st) : air[i]; double a0 = Math.Atan2(Double3.Dot(v0, s.normal), -Double3.Dot(v0, s.forward));
                    Double3 back = v0.Normalized; double drag = Double3.Dot(all, back), profile = Double3.Dot(viscous, back);
                    Double3 fd = back * drag, fl = all - fd, pos = s.quarter, up = LiftAxis(s, a0);
                    o.lift += Double3.Dot(all, up);
                    if (f.tilts) { all = Tilt(all, ct, st); fl = Tilt(fl, ct, st); fd = Tilt(fd, ct, st); pos = s.pivot + Tilt(pos - s.pivot, ct, st); }
                    stripLift[i] = fl; stripDrag[i] = fd; total += fl; area += s.Area; speedSum += s.Area * flow[i].Magnitude;
                    o.force += all; o.moment += Double3.Cross(pos - reference, all) - s.span * (q * s.chord * s.sweepCos * s.foil.cm0 * (1 - Num.Smooth(1.0, 1.9, load)));
                    o.profileDrag += profile; o.inducedDrag += drag - profile;
                }
                // The surface pushes the air against its lift; those behind meet it.
                double mean = area > 0 ? speedSum / area : 0; if (f.vertical || mean < 0.5) continue;
                Double3 push = total * (-(f.tilts ? Math.Max(0, ct) : 1) / (2 * rho * Math.PI * f.radius * f.radius * mean));
                double most = 0.3 * mean, size = push.Magnitude; if (size > most) push = push * (most / size);
                for (int i = 0; i < wash.Length; i++) if (f.behind[i] != 0) wash[i] += push * f.behind[i];
            }
            return o;
        }

        static Double3 LiftAxis(WingStrip s, double a) => s.normal * Math.Cos(a) + s.forward * Math.Sin(a);

        /// Section lift and drag of strip i with an induced angle e, from the same polar as the blades.
        double Section(int i, double e, double delta, out double cd, out double load)
        {
            WingStrip s = strips[i]; double x = alpha[i] - e, a = x + s.flap * delta * Math.Max(0, Math.Cos(x));
            s.foil.Coefficients(a, 0, out double c, out cd); cd += 0.03 * delta * delta;
            double want = s.foil.clAlphaPerRad * (Num.Wrap(a) - s.foil.alpha0Deg * Num.Deg); load = want >= 0 ? want / s.foil.clMax : want / s.foil.clMin;
            return c;
        }

        /// Balances blade element and momentum lift on a strip and its mirror image. The even and odd
        /// parts are separate, so a linear section needs one pass and a stalling one a few.
        void Induce(int i, int j, double[] delta)
        {
            double k = relief[i], g = k * strips[i].foil.clAlphaPerRad, even = 0, odd = 0; induced[i] = induced[j] = 0;
            for (int n = 0; n < 12; n++)
            {
                double ci = Section(i, induced[i], delta[i], out _, out _), cj = i == j ? ci : Section(j, induced[j], delta[j], out _, out _);
                double de = (k * 0.5 * (ci + cj) - even) / (1 + g), dd = (2 * k * 0.5 * (ci - cj) - odd) / (1 + 2 * g);
                even += de; odd += dd; induced[i] = even + odd; induced[j] = i == j ? even : even - odd;
                if (Math.Abs(de) + Math.Abs(dd) < 1e-7) break;
            }
        }

        /// Rotation of a wing about the span axis; positive tilt lifts the leading edge.
        static Double3 Tilt(Double3 v, double c, double s) => new Double3(v.x, v.y * c + v.z * s, v.z * c - v.y * s);
        static Double3 Untilt(Double3 v, double c, double s) => new Double3(v.x, v.y * c - v.z * s, v.z * c + v.y * s);
        public static Double3 StripPosition(WingStrip s, double tilt) => s.tilts ? s.pivot + Tilt(s.quarter - s.pivot, Math.Cos(tilt), Math.Sin(tilt)) : s.quarter;
    }
}
