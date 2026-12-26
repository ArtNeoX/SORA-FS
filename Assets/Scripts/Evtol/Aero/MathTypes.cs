using System;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    /// Unit quaternion in double. Same algebra and axes as UnityEngine.Quaternion, so the
    /// components copy across unchanged.
    [Serializable]
    public struct Quat
    {
        public double x, y, z, w;
        public Quat(double x, double y, double z, double w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public static readonly Quat Identity = new Quat(0, 0, 0, 1);

        public static Quat operator *(Quat a, Quat b) => new Quat(
            a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
            a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
            a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
            a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);

        public Quat Conjugate => new Quat(-x, -y, -z, w);

        public Double3 Rotate(Double3 v)
        {
            var u = new Double3(x, y, z);
            Double3 t = 2.0 * Double3.Cross(u, v);
            return v + w * t + Double3.Cross(u, t);
        }

        public Quat Normalized
        {
            get { double m = Math.Sqrt(x * x + y * y + z * z + w * w); return new Quat(x / m, y / m, z / m, w / m); }
        }

        public static Quat AxisAngle(Double3 axis, double rad)
        {
            double s = Math.Sin(rad / 2);
            return new Quat(axis.x * s, axis.y * s, axis.z * s, Math.Cos(rad / 2));
        }

        /// Heading clockwise from north, pitch nose up, roll right wing down; radians.
        public static Quat FromAttitude(double heading, double pitch, double roll) =>
            AxisAngle(new Double3(0, 1, 0), heading) * AxisAngle(new Double3(1, 0, 0), -pitch) *
            AxisAngle(new Double3(0, 0, 1), -roll);

        public void ToAttitude(out double heading, out double pitch, out double roll)
        {
            Double3 f = Rotate(new Double3(0, 0, 1)), r = Rotate(new Double3(1, 0, 0)), u = Rotate(new Double3(0, 1, 0));
            heading = Math.Atan2(f.x, f.z);
            pitch = Math.Asin(Num.Clamp(f.y, -1, 1));
            roll = Math.Atan2(-r.y, u.y);
        }

        /// Rotation vector (axis times angle) of the shortest rotation this represents.
        public Double3 ToRotationVector()
        {
            double sgn = w < 0 ? -1 : 1;
            double s = Math.Sqrt(x * x + y * y + z * z);
            if (s < 1e-9) return new Double3(2 * sgn * x, 2 * sgn * y, 2 * sgn * z);
            double k = 2 * Math.Atan2(s, sgn * w) / s * sgn;
            return new Double3(x * k, y * k, z * k);
        }
    }

    public static class Num
    {
        public const double Deg = Math.PI / 180.0;
        public const double G = 9.80665;
        public static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;
        public static double Lerp(double a, double b, double t) => a + (b - a) * t;
        public static double Smooth(double lo, double hi, double v)
        {
            double t = Clamp((v - lo) / (hi - lo), 0, 1);
            return t * t * (3 - 2 * t);
        }
        public static double Wrap(double a)
        {
            while (a > Math.PI) a -= 2 * Math.PI;
            while (a < -Math.PI) a += 2 * Math.PI;
            return a;
        }
        public static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }

    /// International standard atmosphere, troposphere only.
    public static class Atmosphere
    {
        public const double Rho0 = 1.225;
        public static double Temperature(double h) => 288.15 - 0.0065 * h;
        public static double Density(double h) => Rho0 * Math.Pow(Temperature(h) / 288.15, 4.2559);
        public static double SpeedOfSound(double h) => Math.Sqrt(1.4 * 287.053 * Temperature(h));
    }

    /// Small dense solvers.
    public static class Linear
    {
        /// LU factorisation with partial pivoting, in place.
        public static int[] Factor(double[,] a)
        {
            int n = a.GetLength(0);
            var piv = new int[n];
            for (int i = 0; i < n; i++) piv[i] = i;
            for (int k = 0; k < n; k++)
            {
                int p = k;
                for (int i = k + 1; i < n; i++) if (Math.Abs(a[i, k]) > Math.Abs(a[p, k])) p = i;
                if (Math.Abs(a[p, k]) < 1e-14) throw new InvalidOperationException("Singular matrix (overlapping lifting surfaces?)");
                if (p != k)
                {
                    for (int j = 0; j < n; j++) { double t = a[k, j]; a[k, j] = a[p, j]; a[p, j] = t; }
                    int q = piv[k]; piv[k] = piv[p]; piv[p] = q;
                }
                for (int i = k + 1; i < n; i++)
                {
                    double f = a[i, k] /= a[k, k];
                    if (f == 0) continue;
                    for (int j = k + 1; j < n; j++) a[i, j] -= f * a[k, j];
                }
            }
            return piv;
        }

        public static double[] Solve(double[,] lu, int[] piv, double[] b)
        {
            int n = piv.Length;
            var x = new double[n];
            for (int i = 0; i < n; i++)
            {
                double s = b[piv[i]];
                for (int j = 0; j < i; j++) s -= lu[i, j] * x[j];
                x[i] = s;
            }
            for (int i = n - 1; i >= 0; i--)
            {
                double s = x[i];
                for (int j = i + 1; j < n; j++) s -= lu[i, j] * x[j];
                x[i] = s / lu[i, i];
            }
            return x;
        }

        /// min |diag(w)(B u - v)|^2 + eps |(u - pref) / range|^2 with lo <= u <= hi. u is the result.
        ///
        /// Exact, by an active set (Stark and Parker's BVLS): solve for the free ones, stop at the first limit that is
        /// hit and hold that one there, and let go again of any that would rather move back inside. A shortcut that
        /// never lets go returns half the lift now and then, with rotors to spare.
        public static void BoxLeastSquares(double[,] b, double[] v, double[] w, double[] lo, double[] hi,
            double[] pref, double eps, double[] u, double[] residual)
        {
            int m = v.Length, n = u.Length;
            var free = new bool[n]; var p = new double[n]; var z = new double[n]; var k2 = new double[m, m]; var e = new double[m];
            for (int i = 0; i < n; i++) { free[i] = hi[i] > lo[i]; u[i] = p[i] = Num.Clamp(pref[i], lo[i], hi[i]); }
            void Residual()
            {
                for (int r = 0; r < m; r++) { double s = -v[r]; for (int i = 0; i < n; i++) s += b[r, i] * u[i]; residual[r] = s; }
            }
            for (int pass = 0; pass < 6 * n; pass++)
            {
                for (int r = 0; r < m; r++)
                {
                    e[r] = v[r] * w[r];
                    for (int i = 0; i < n; i++) e[r] -= w[r] * b[r, i] * (free[i] ? p[i] : u[i]);
                    for (int c = 0; c < m; c++)
                    {
                        double s = r == c ? eps + 1e-12 : 0;
                        for (int i = 0; i < n; i++) if (free[i]) { double g = hi[i] - lo[i]; s += w[r] * b[r, i] * g * g * b[c, i] * w[c]; }
                        k2[r, c] = s;
                    }
                }
                double[] y = Solve(k2, Factor(k2), e);
                double step = 1; int stop = -1;
                for (int i = 0; i < n; i++)
                {
                    if (!free[i]) continue;
                    double g = hi[i] - lo[i], s = 0; for (int r = 0; r < m; r++) s += b[r, i] * w[r] * y[r];
                    z[i] = p[i] + g * g * s;
                    double to = z[i] > hi[i] ? hi[i] : z[i] < lo[i] ? lo[i] : double.NaN; if (double.IsNaN(to)) continue;
                    double part = (to - u[i]) / (z[i] - u[i]); if (part < step || stop < 0) { step = Num.Clamp(part, 0, 1); stop = i; }
                }
                for (int i = 0; i < n; i++) if (free[i]) u[i] = Num.Clamp(u[i] + step * (z[i] - u[i]), lo[i], hi[i]);
                if (stop >= 0) { free[stop] = false; u[stop] = z[stop] > hi[stop] ? hi[stop] : lo[stop]; continue; }
                Residual();
                double worst = 1e-9; int release = -1;
                for (int i = 0; i < n; i++)
                {
                    double range = hi[i] - lo[i]; if (free[i] || range <= 0) continue;
                    double g = eps * (u[i] - pref[i]) / range; for (int r = 0; r < m; r++) g += range * b[r, i] * w[r] * w[r] * residual[r];
                    double gain = u[i] >= hi[i] ? g : -g; if (gain > worst) { worst = gain; release = i; }
                }
                if (release < 0) return;
                free[release] = true;
            }
            Residual();
        }
    }
}
