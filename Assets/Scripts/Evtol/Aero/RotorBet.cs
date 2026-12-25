using System;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    public struct RotorLoads
    {
        public double thrust;     // N along the rotor axis
        public double torque;     // N m, always resisting rotation
        public double power;      // W at the shaft
        public double hForce;     // N opposing the in-plane motion
        public double sideForce;  // N along axis x motion
        public double momentAlong, momentAcross; // N m about the motion direction and axis x motion
        public double inflow;     // mean induced velocity, m/s
        public double figureOfMerit;
        public double stalledFraction; // share of the disc area past the section stall
    }

    /// Blade element theory for one rotor, from tables of chord and twist.
    ///
    /// Solve finds the steady inflow annulus by annulus, equating blade element thrust with
    /// momentum thrust 4 pi r rho F v sqrt(Vt^2 + (Vn + v)^2). That is the classic BEMT in hover and
    /// climb and Glauert's formula in edgewise flow. Evaluate takes the inflow as given and is
    /// what the flight simulation calls, with the inflow as a dynamic state.
    public sealed class RotorBet
    {
        /// Induced power factor: non-uniform inflow, swirl and wake contraction that momentum
        /// theory leaves out. 1.15 is the usual textbook value (Leishman).
        public const double Kappa = 1.15;
        readonly int nr, naz;
        readonly double[] r, dr, chord, twist, tipFactor;
        readonly double[] sinAz, cosAz;
        readonly Airfoil foil;
        public readonly double Radius, Area;
        public readonly int Blades;

        public RotorBet(RotorDef d, int radial = 14, int azimuthal = 12)
        {
            nr = radial; naz = azimuthal;
            Radius = d.radius; Area = Math.PI * Radius * Radius; Blades = d.blades;
            foil = Airfoil.Get(d.airfoil);
            r = new double[nr]; dr = new double[nr]; chord = new double[nr]; twist = new double[nr]; tipFactor = new double[nr];
            double x0 = d.rootCutout;
            for (int i = 0; i < nr; i++)
            {
                // Cosine clustering toward the tip, where the loading changes fastest.
                double a = x0 + (1 - x0) * Math.Sin(0.5 * Math.PI * i / nr);
                double b = x0 + (1 - x0) * Math.Sin(0.5 * Math.PI * (i + 1) / nr);
                double x = 0.5 * (a + b);
                r[i] = x * Radius; dr[i] = (b - a) * Radius;
                d.Section(x, out chord[i], out double tw);
                twist[i] = tw * Num.Deg;
            }
            sinAz = new double[naz]; cosAz = new double[naz];
            for (int k = 0; k < naz; k++) { double p = 2 * Math.PI * (k + 0.5) / naz; sinAz[k] = Math.Sin(p); cosAz[k] = Math.Cos(p); }
        }

        /// Prandtl tip loss, with the inflow angle at radius x.
        double TipLoss(double x, double phi)
        {
            double s = Math.Max(Math.Abs(Math.Sin(phi)), 1e-3);
            double f = 0.5 * Blades * (1 - x) / (x * s);
            return f > 20 ? 1 : Math.Max(2 / Math.PI * Math.Acos(Math.Exp(-f)), 0.02);
        }

        double AnnulusThrust(int i, double omega, double coll, double vn, double vt, double v, double rho, double a, int az)
        {
            double sum = 0;
            for (int k = 0; k < az; k++)
            {
                double ut = omega * r[i] - (az == 1 ? 0 : vt * sinAz[k]), up = vn + v;
                double u2 = ut * ut + up * up, phi = Math.Atan2(up, ut);
                foil.Coefficients(coll + twist[i] - phi, Math.Sqrt(u2) / a, out double cl, out double cd);
                sum += 0.5 * rho * u2 * chord[i] * (cl * Math.Cos(phi) - cd * Math.Sin(phi));
            }
            return sum * Blades / az;
        }

        /// Steady loads. omega rad/s, collective rad (pitch added to the twist table), vn = hub speed
        /// along its thrust axis (climb positive), vt = in-plane speed.
        public RotorLoads Solve(double omega, double collective, double vn, double vt, double rho, double sound)
        {
            var v = new double[nr];
            if (omega > 1e-3)
            {
                int az = vt > 0.5 ? naz : 1;
                double vtip = omega * Radius;
                for (int i = 0; i < nr; i++)
                {
                    double lo = -0.3 * vtip, hi = 0.6 * vtip + Math.Max(0, -vn);
                    for (int it = 0; it < 26; it++)
                    {
                        double mid = 0.5 * (lo + hi), w = vn + mid;
                        double f = TipLoss(r[i] / Radius, Math.Atan2(w, omega * r[i]));
                        double vm = mid / Kappa, mom = 4 * Math.PI * rho * r[i] * f * vm * Math.Sqrt(vt * vt + (vn + vm) * (vn + vm));
                        if (AnnulusThrust(i, omega, collective, vn, vt, mid, rho, sound, az) > mom) lo = mid; else hi = mid;
                    }
                    v[i] = 0.5 * (lo + hi);
                }
            }
            return Integrate(omega, collective, vn, vt, 1, rho, sound, v, 0);
        }

        /// Loads for a given uniform inflow. spin is +1 or -1 about the thrust axis.
        public RotorLoads Evaluate(double omega, double collective, double vn, double vt, int spin, double inflow, double rho, double sound) =>
            Integrate(omega, collective, vn, vt, spin, rho, sound, null, inflow);

        /// Load of one blade per metre of radius: fz along the thrust axis, ft against the rotation.
        double Element(int i, double omega, double coll, double vn, double vt, int spin, double vi, double kx, double sn, double cs, double loss, double rho, double sound, out double fz, out double ft)
        {
            double ut = omega * r[i] - spin * vt * sn, up = vn + vi * (1 - kx * (r[i] / Radius) * cs);
            double u2 = ut * ut + up * up, phi = Math.Atan2(up, ut), alpha = coll + twist[i] - phi;
            foil.Coefficients(alpha, Math.Sqrt(u2) / sound, out double cl, out double cd);
            cl *= loss;
            double q = 0.5 * rho * u2 * chord[i], cp = Math.Cos(phi), sp = Math.Sin(phi);
            fz = q * (cl * cp - cd * sp); ft = q * (cl * sp + cd * cp);
            return alpha;
        }

        public int Elements => nr;
        public double ElementRadius(int i) => r[i];
        public double ElementLength(int i) => dr[i];

        /// Blade element loads (N/m) of one blade at azimuth psi from the direction of motion, for
        /// a uniform inflow: the same sections that Evaluate sums.
        public void BladeLoads(double omega, double coll, double vn, double vt, int spin, double inflow, double rho, double sound, double psi, double[] fz, double[] ft)
        {
            double chi = Math.Atan2(vt, Math.Abs(vn + inflow) + 1e-6), kx = vt > 0.5 ? Math.Tan(0.5 * chi) : 0, sn = vt > 0.5 ? Math.Sin(psi) : 0, cs = vt > 0.5 ? Math.Cos(psi) : 0;
            for (int i = 0; i < nr; i++)
                Element(i, omega, coll, vn, vt, spin, inflow, kx, sn, cs, TipLoss(r[i] / Radius, Math.Atan2(vn + inflow, Math.Max(omega * r[i], 1))), rho, sound, out fz[i], out ft[i]);
        }

        RotorLoads Integrate(double omega, double coll, double vn, double vt, int spin, double rho, double sound, double[] v, double v0)
        {
            var o = new RotorLoads();
            int az = vt > 0.5 ? naz : 1;
            double mean = 0, area = 0, stalled = 0;
            for (int i = 0; i < nr; i++) { double w = r[i] * dr[i]; area += w; mean += w * (v != null ? v[i] : v0); }
            mean /= area;
            // Fore-aft inflow gradient of Drees / Coleman: tan(chi / 2), stronger at the rear.
            double chi = Math.Atan2(vt, Math.Abs(vn + mean) + 1e-6), kx = az == 1 ? 0 : Math.Tan(0.5 * chi);
            for (int i = 0; i < nr; i++)
            {
                double x = r[i] / Radius, vi = v != null ? v[i] : v0;
                // The uniform-inflow path applies tip loss to the loading instead of the inflow.
                double loss = v != null ? 1 : TipLoss(x, Math.Atan2(vn + vi, Math.Max(omega * r[i], 1)));
                for (int k = 0; k < az; k++)
                {
                    double sn = az == 1 ? 0 : sinAz[k], cs = az == 1 ? 0 : cosAz[k];
                    double alpha = Element(i, omega, coll, vn, vt, spin, vi, kx, sn, cs, loss, rho, sound, out double fz, out double ft);
                    double share = dr[i] * Blades / az; fz *= share; ft *= share;
                    o.thrust += fz; o.torque += ft * r[i];
                    // Tangential unit vector of the blade: spin (cos e2 - sin e1).
                    o.hForce += -ft * spin * sn; o.sideForce += -ft * spin * cs;
                    // r x (fz axis) with e1 x axis = -e2 and e2 x axis = e1.
                    o.momentAlong += r[i] * sn * fz; o.momentAcross += -r[i] * cs * fz;
                    if (Math.Abs(Num.Wrap(alpha - foil.alpha0Deg * Num.Deg)) * foil.clAlphaPerRad > foil.clMax) stalled += r[i] * dr[i] / az;
                }
            }
            if (omega < 1e-3) { o.torque = 0; }
            o.inflow = mean; o.power = o.torque * omega; o.stalledFraction = stalled / area;
            double ideal = o.thrust > 0 ? o.thrust * Math.Sqrt(o.thrust / (2 * rho * Area)) : 0;
            o.figureOfMerit = o.power > 0 ? ideal / o.power : 0;
            return o;
        }
    }
}
