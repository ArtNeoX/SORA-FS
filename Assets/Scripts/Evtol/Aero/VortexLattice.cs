using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    /// One spanwise strip of a lifting surface.
    public sealed class WingStrip
    {
        public int surface, panel;
        public Double3 a, b, quarter;   // bound-line ends and middle, body axes
        public double chord, width;
        public Double3 span, normal, forward; // unit; forward runs along the twisted chord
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

    /// Vortex lattice for all lifting surfaces together.
    ///
    /// Horseshoe vortices sit on the quarter chord of each lattice panel with the wake trailing aft
    /// along the body axis; flow tangency holds at the three-quarter chord. The lattice is condensed
    /// once to a strip matrix, circulation = M * normal velocity, which is exact for a normal
    /// velocity that is constant along the chord. The analysis and the flight simulation both use
    /// that matrix, so a gust at one wingtip changes the lift of every strip as the lattice says.
    /// Induced drag comes from the far wake (Trefftz plane). Stall uses the section polars.
    public sealed class VortexLattice
    {
        public readonly List<WingStrip> strips = new List<WingStrip>();
        readonly double[,] m;       // strip circulation per unit normal velocity
        readonly double[,] wake;    // normal velocity at strips in the far wake per unit circulation
        readonly double[] w, gamma;
        /// Lift and drag of every strip from the last Evaluate, N in body axes.
        public readonly Double3[] stripLift, stripDrag;

        // Aero axes used only inside this class: X aft, Y right, Z up, right-handed.
        static Double3 A(Double3 v) => new Double3(-v.z, v.x, v.y);
        static Double3 B(Double3 v) => new Double3(v.y, v.z, -v.x);

        public VortexLattice(AircraftDesign d, int spanwise = 8, int chordwise = 4)
        {
            for (int s = 0; s < d.wings.Count; s++)
            {
                WingSurface ws = d.wings[s];
                if (ws.mirrored && !ws.vertical) AddSide(ws, s, -1, spanwise);
                AddSide(ws, s, 1, spanwise);
            }
            int ns = strips.Count, nc = chordwise, n = ns * nc;
            m = new double[ns, ns]; wake = new double[ns, ns]; w = new double[ns]; gamma = new double[ns]; stripLift = new Double3[ns]; stripDrag = new Double3[ns];
            if (ns == 0) return;
            var aic = new double[n, n];
            for (int i = 0; i < ns; i++)
                for (int ci = 0; ci < nc; ci++)
                {
                    WingStrip si = strips[i];
                    // Flat lattice: camber and twist enter through the boundary condition.
                    Double3 cp = A(si.quarter) + new Double3((-0.25 + (ci + 0.75) / nc) * si.chord, 0, 0);
                    Double3 nrm = FlatNormal(si);
                    for (int j = 0; j < ns; j++)
                        for (int cj = 0; cj < nc; cj++)
                        {
                            WingStrip sj = strips[j];
                            double x = -0.25 + (cj + 0.25) / nc;
                            Double3 p = A(sj.a) + new Double3(x * EndChord(sj, 0), 0, 0), q = A(sj.b) + new Double3(x * EndChord(sj, 1), 0, 0);
                            aic[i * nc + ci, j * nc + cj] = Double3.Dot(Horseshoe(cp, p, q, si.surface == sj.surface ? 0 : sj.width), nrm);
                        }
                }
            int[] piv = Linear.Factor(aic);
            for (int j = 0; j < ns; j++)
            {
                var rhs = new double[n];
                for (int c = 0; c < nc; c++) rhs[j * nc + c] = -1;
                double[] g = Linear.Solve(aic, piv, rhs);
                for (int i = 0; i < ns; i++) for (int c = 0; c < nc; c++) m[i, j] += g[i * nc + c];
            }
            for (int i = 0; i < ns; i++)
                for (int j = 0; j < ns; j++)
                    wake[i, j] = Double3.Dot(Trailing2D(A(strips[i].quarter), A(strips[j].a), A(strips[j].b), strips[i].surface == strips[j].surface ? 0 : strips[j].width), FlatNormal(strips[i]));
        }

        readonly Dictionary<WingStrip, double[]> endChords = new Dictionary<WingStrip, double[]>();
        double EndChord(WingStrip s, int end) => endChords[s][end];

        static Double3 FlatNormal(WingStrip s) => Double3.Cross(new Double3(1, 0, 0), (A(s.b) - A(s.a))).Normalized;

        void AddSide(WingSurface ws, int index, int side, int ns)
        {
            Double3 pivot = new Double3(ws.x, ws.y, ws.z), root = pivot;
            var list = new List<WingStrip>();
            for (int k = 0; k < ws.panels.Count; k++)
            {
                WingPanel p = ws.panels[k];
                double dih = p.dihedralDeg * Num.Deg, sw = Math.Tan(p.sweepDeg * Num.Deg);
                Double3 dir = ws.vertical
                    ? new Double3(0, Math.Cos(dih), -sw)
                    : new Double3(side * Math.Cos(dih), Math.Sin(dih), -sw);
                // Share strips by length, finer near a free tip.
                double total = 0; foreach (WingPanel q in ws.panels) total += q.span;
                int n = Math.Max(2, (int)Math.Round(ns * p.span / total));
                bool tip = k == ws.panels.Count - 1;
                for (int i = 0; i < n; i++)
                {
                    double t0 = tip ? Math.Sin(0.5 * Math.PI * i / n) : (double)i / n;
                    double t1 = tip ? Math.Sin(0.5 * Math.PI * (i + 1) / n) : (double)(i + 1) / n;
                    Double3 e0 = root + dir * (t0 * p.span), e1 = root + dir * (t1 * p.span);
                    double c0 = Num.Lerp(p.rootChord, p.tipChord, t0), c1 = Num.Lerp(p.rootChord, p.tipChord, t1);
                    bool flip = side < 0; // bound line always runs left to right, or bottom to top
                    var s = new WingStrip
                    {
                        surface = index, panel = k, side = ws.vertical ? 0 : side, a = flip ? e1 : e0, b = flip ? e0 : e1,
                        chord = 0.5 * (c0 + c1), foil = Airfoil.Get(p.airfoil), control = p.control ?? "",
                        tilts = ws.tilts, pivot = pivot
                    };
                    // Control points at the cosine midpoint near a tip keep the induced drag unbiased.
                    double tm = tip ? Math.Sin(0.5 * Math.PI * (i + 0.5) / n) : 0.5 * (t0 + t1);
                    s.quarter = root + dir * (tm * p.span);
                    Double3 l = s.b - s.a; l.z = 0; // width across the stream
                    s.width = l.Magnitude; s.span = l.Normalized;
                    double inc = (ws.incidenceDeg + Num.Lerp(p.twistRootDeg, p.twistTipDeg, 0.5 * (t0 + t1)) - s.foil.alpha0Deg) * Num.Deg;
                    Double3 up = B(FlatNormal(s)), fwd = new Double3(0, 0, 1);
                    // The zero-lift direction of the section, so normal velocity 0 means no lift.
                    s.forward = fwd * Math.Cos(inc) + up * Math.Sin(inc);
                    s.normal = up * Math.Cos(inc) - fwd * Math.Sin(inc);
                    if (s.control != "")
                    {
                        // Glauert thin-aerofoil flap effectiveness, with 20 % viscous loss.
                        double th = Math.Acos(Num.Clamp(2 * p.flapChord - 1, -1, 1));
                        s.flap = 0.8 * (1 - (th - Math.Sin(th)) / Math.PI);
                    }
                    endChords[s] = flip ? new[] { c1, c0 } : new[] { c0, c1 };
                    list.Add(s);
                }
                root += dir * p.span;
            }
            if (side < 0) list.Reverse();
            strips.AddRange(list);
        }

        static Double3 Segment(Double3 p, Double3 a, Double3 b)
        {
            Double3 r1 = p - a, r2 = p - b, c = Double3.Cross(r1, r2);
            double c2 = c.SqrMagnitude, l2 = (b - a).SqrMagnitude;
            if (c2 < 1e-10 * l2 * l2 + 1e-16) return Double3.Zero;
            return c * (Double3.Dot(b - a, r1.Normalized - r2.Normalized) / (4 * Math.PI * c2));
        }

        /// Semi-infinite vortex from a, downstream along +X. A wake that passes another surface gets a
        /// core one strip wide: closer than that the discrete vortices are not a sheet any more.
        static Double3 Ray(Double3 p, Double3 a, double core)
        {
            Double3 r = p - a;
            double d2 = r.y * r.y + r.z * r.z;
            if (d2 < 1e-10) return Double3.Zero;
            double k = (1 + r.x / r.Magnitude) / (4 * Math.PI * Math.Sqrt(d2 * d2 + core * core * core * core));
            return new Double3(0, -r.z, r.y) * k;
        }

        static Double3 Horseshoe(Double3 p, Double3 a, Double3 b, double core) => Segment(p, a, b) - Ray(p, a, core) + Ray(p, b, core);

        static Double3 Trailing2D(Double3 p, Double3 a, Double3 b, double core)
        {
            Double3 V(Double3 q)
            {
                double y = p.y - q.y, z = p.z - q.z, d = y * y + z * z;
                return d < 1e-10 ? Double3.Zero : new Double3(0, -z, y) * (1 / (2 * Math.PI * Math.Sqrt(d * d + core * core * core * core)));
            }
            return V(b) - V(a);
        }

        public double Circulation(int strip) => gamma[strip];

        /// air[i] is the velocity of the air relative to strip i in body axes (gusts, rotation and
        /// slipstream included). delta(strip) is the control deflection in radians, positive for more
        /// lift along the strip normal. Not thread safe: one instance per simulation.
        public WingLoads Evaluate(Double3[] air, double[] delta, double wingTilt, double rho, Double3 reference, double[] cl = null, double maxStallAlphaDeg = 0)
        {
            int n = strips.Count;
            double ct = Math.Cos(wingTilt), st = Math.Sin(wingTilt);
            for (int i = 0; i < n; i++)
            {
                WingStrip s = strips[i];
                Double3 v = s.tilts ? Untilt(air[i], ct, st) : air[i];
                w[i] = Double3.Dot(v, s.normal) + s.flap * delta[i] * Math.Max(0, -Double3.Dot(v, s.forward));
                // Beyond stall a strip cannot keep driving its neighbours.
                double c = Math.Max(0.5, -Double3.Dot(v, s.forward));
                w[i] = Num.Clamp(w[i], -0.45 * c, 0.45 * c);
            }
            var o = new WingLoads();
            for (int i = 0; i < n; i++)
            {
                double g = 0;
                for (int j = 0; j < n; j++) g += m[i, j] * w[j];
                gamma[i] = g;
            }
            for (int i = 0; i < n; i++)
            {
                WingStrip s = strips[i];
                Double3 v = s.tilts ? Untilt(air[i], ct, st) : air[i];
                double vf = -Double3.Dot(v, s.forward), vn = Double3.Dot(v, s.normal);
                double speed2 = vf * vf + vn * vn, speed = Math.Sqrt(speed2);
                if (cl != null) cl[i] = 0;
                stripLift[i] = stripDrag[i] = Double3.Zero;
                if (speed < 0.05) continue;
                double wi = 0;
                for (int j = 0; j < n; j++) wi += wake[i, j] * gamma[j];
                wi *= 0.5; // half the far-wake value at the bound line
                double c = 2 * gamma[i] / (speed * s.chord), limit = c >= 0 ? s.foil.clMax : -s.foil.clMin;
                double load = Math.Abs(c) / limit;
                if (load > o.maxLoading) o.maxLoading = load;
                double alpha = Math.Atan2(vn, vf);
                double sep = Math.Max(Num.Smooth(1.0, 1.6, load), Num.Smooth(18 * Num.Deg, 32 * Num.Deg, Math.Abs(alpha)));
                double ca = Num.Clamp(c, s.foil.clMin, s.foil.clMax);
                if (cl != null) cl[i] = ca * (1 - sep) + sep * 1.1 * Math.Sin(2 * alpha);
                double q = 0.5 * rho * speed2 * s.Area;
                // Unit lift direction: normal to the local stream, in the section plane.
                Double3 lift = (s.normal * vf + s.forward * vn) / speed, drag = (s.normal * vn - s.forward * vf) / speed;
                double dc = ca - s.foil.clMinDrag;
                double cdp = s.foil.cd0 + s.foil.cdK * dc * dc + (delta[i] != 0 ? 0.03 * delta[i] * delta[i] : 0);
                double di = rho * gamma[i] * -wi * s.width * (1 - sep);
                double lf = q * ca * (1 - sep), pf = q * cdp * (1 - sep), nf = q * sep * 1.9 * Math.Sin(alpha);
                Double3 fl = lift * lf + s.normal * nf, fd = drag * (di + pf) - s.forward * (q * sep * 0.02), f = fl + fd;
                Double3 pos = s.quarter;
                if (s.tilts) { f = Tilt(f, ct, st); fl = Tilt(fl, ct, st); fd = Tilt(fd, ct, st); pos = s.pivot + Tilt(pos - s.pivot, ct, st); }
                stripLift[i] = fl; stripDrag[i] = fd;
                o.force += f; o.moment += Double3.Cross(pos - reference, f);
                o.moment -= new Double3(s.span.x, s.span.y, 0) * (q * s.chord * s.foil.cm0 * (1 - sep));
                o.lift += lf; o.inducedDrag += di; o.profileDrag += pf;
            }
            return o;
        }

        /// Rotation of a wing about the span axis; positive tilt lifts the leading edge.
        static Double3 Tilt(Double3 v, double c, double s) => new Double3(v.x, v.y * c + v.z * s, v.z * c - v.y * s);
        static Double3 Untilt(Double3 v, double c, double s) => new Double3(v.x, v.y * c - v.z * s, v.z * c + v.y * s);
        public static Double3 StripPosition(WingStrip s, double tilt) => s.tilts ? s.pivot + Tilt(s.quarter - s.pivot, Math.Cos(tilt), Math.Sin(tilt)) : s.quarter;
    }
}
