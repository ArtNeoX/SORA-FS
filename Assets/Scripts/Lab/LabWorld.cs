using SoraFlightLab.Evtol;
using SoraFlightLab.Geo;
using UnityEngine;

namespace SoraFlightLab.Lab
{
    /// The globe as the lab sees it. The terrain streamer lives outside this assembly, so the scene
    /// supplies an implementation (GlobeLabWorld).
    public abstract class LabWorld : MonoBehaviour
    {
        /// Height of the drawn ground above the ellipsoid; false where there is no terrain data.
        public abstract bool Height(double latitude, double longitude, out double height);
        /// Terrain detail follows this object.
        public abstract void Follow(Transform t);

        /// Puts Unity's origin on the ground at a place, so that Unity coordinates are the
        /// simulation's local east, up, north metres, and samples the ground around it.
        /// The lab stays within a few kilometres, so the origin need not float.
        public GroundGrid MoveTo(double latitude, double longitude, out bool found)
        {
            found = Height(latitude, longitude, out double h0); h0 = System.Math.Max(h0, 0);
            GeoOrigin.Reset(GeoMath.GeodeticToEcef(latitude, longitude, h0));
            // The same local metres as the city exporter; curvature drops the ground 2 m at 5 km.
            double s = System.Math.Sin(latitude * System.Math.PI / 180), w = System.Math.Sqrt(1 - GeoMath.E2 * s * s), east = GeoMath.A / w * System.Math.Cos(latitude * System.Math.PI / 180) * System.Math.PI / 180, north = GeoMath.A * (1 - GeoMath.E2) / (w * w * w) * System.Math.PI / 180;
            return new GroundGrid(5250, 25, (x, z) => { Height(latitude + z / north, longitude + x / east, out double h); return System.Math.Max(h, 0) - h0 - (x * x + z * z) / (2 * GeoMath.A); });
        }
    }
}
