using System;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    /// The aerodynamic state behind the force view: what the blade elements of the wings carry and
    /// what is needed to work out the blade element loads of any blade at any azimuth.
    public sealed class LoadState
    {
        public readonly float[] omega, collective, inflow, tilt, thrust; public readonly Double3[] hub; // hub velocity through the air, body axes
        public readonly Double3[] lift, drag;  // N per strip, body axes
        public Double3 fuselage; public float aileron, elevator, rudder; // rad
        public double wingTilt, rho = 1.225, sound = 340;

        public LoadState(int rotors, int strips)
        {
            omega = new float[rotors]; collective = new float[rotors]; inflow = new float[rotors]; tilt = new float[rotors]; thrust = new float[rotors];
            hub = new Double3[rotors]; lift = new Double3[strips]; drag = new Double3[strips];
        }

        /// Loads per metre of one blade that points along `blade` (body axes): fz along the thrust
        /// axis, ft along -`tangent`, the way that blade moves.
        public void Blade(RotorUnit u, int i, Double3 blade, double[] fz, double[] ft, out Double3 axis, out Double3 tangent)
        {
            axis = u.def.Axis(tilt[i]); tangent = Double3.Cross(axis, blade) * u.def.spin;
            double vn = Double3.Dot(hub[i], axis); Double3 plane = hub[i] - axis * vn; double vt = plane.Magnitude;
            Double3 e1 = vt > 1e-6 ? plane / vt : blade, e2 = Double3.Cross(axis, e1);
            u.bet.BladeLoads(omega[i], collective[i], vn, vt, u.def.spin, inflow[i], rho, sound, Math.Atan2(Double3.Dot(blade, e2), Double3.Dot(blade, e1)), fz, ft);
        }
    }
}
