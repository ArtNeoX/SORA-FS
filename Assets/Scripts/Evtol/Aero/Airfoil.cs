using System;
using System.Collections.Generic;

namespace SoraFlightLab.Evtol
{
    /// Section polar: linear lift with a drag bucket, a rounded stall, then a flat plate, valid
    /// over the full circle so reversed flow and a vertical tilt-wing are handled.
    /// Values are fits to published section data at Re of a few million (Abbott and von Doenhoff).
    public sealed class Airfoil
    {
        public string name;
        public double alpha0Deg, clAlphaPerRad, clMax, clMin, cd0, cdK, clMinDrag, cm0, thickness;

        static readonly Dictionary<string, Airfoil> Table = new Dictionary<string, Airfoil>();

        static void Add(string name, double a0, double slope, double max, double min, double cd0, double k, double clBucket, double cm0, double t) =>
            Table[name] = new Airfoil { name = name, alpha0Deg = a0, clAlphaPerRad = slope, clMax = max, clMin = min, cd0 = cd0, cdK = k, clMinDrag = clBucket, cm0 = cm0, thickness = t };

        static Airfoil()
        {
            Add("NACA0012", 0, 6.05, 1.5, -1.5, 0.0060, 0.0060, 0, 0, 0.12);
            Add("NACA2412", -2.1, 6.05, 1.6, -1.2, 0.0062, 0.0062, 0.25, -0.047, 0.12);
            Add("NACA4412", -4.0, 6.05, 1.6, -1.0, 0.0064, 0.0062, 0.45, -0.093, 0.12);
            Add("NACA4415", -4.2, 6.0, 1.6, -1.0, 0.0068, 0.0064, 0.45, -0.093, 0.15);
            Add("NACA23012", -1.2, 6.05, 1.7, -1.2, 0.0062, 0.0062, 0.2, -0.013, 0.12);
            Add("ROTOR12", -2.5, 5.9, 1.45, -0.9, 0.0085, 0.0080, 0.35, -0.03, 0.12);
        }

        public static IEnumerable<string> Names => Table.Keys;
        public static bool Exists(string name) => name != null && Table.ContainsKey(name);

        public static Airfoil Get(string name)
        {
            if (Exists(name)) return Table[name];
            throw new ArgumentException("Unknown airfoil '" + name + "'. Known: " + string.Join(", ", Table.Keys));
        }

        /// alpha in radians, any value.
        public void Coefficients(double alpha, double mach, out double cl, out double cd)
        {
            alpha = Num.Wrap(alpha);
            double sin = Math.Sin(alpha), cos = Math.Cos(alpha);
            double pg = 1.0 / Math.Sqrt(1.0 - Math.Min(mach * mach, 0.5));
            double lin = clAlphaPerRad * pg * (alpha - alpha0Deg * Num.Deg);
            double limit = lin >= 0 ? clMax : -clMin;
            double over = Math.Abs(lin) / limit;
            // Beyond about 1.35 clMax worth of incidence the section is fully separated.
            double sep = Num.Smooth(1.0, 1.9, over);
            double clAtt = Num.Clamp(lin, clMin, clMax);
            double d = clAtt - clMinDrag;
            double cdAtt = cd0 + cdK * d * d + 0.02 * Num.Smooth(0.85, 1.1, over);
            cl = clAtt + (1.1 * 2 * sin * cos - clAtt) * sep;
            cd = cdAtt + (0.02 + 1.9 * sin * sin - cdAtt) * sep;
            if (mach > 0.65) cd += 12 * (mach - 0.65) * (mach - 0.65);
        }
    }
}
