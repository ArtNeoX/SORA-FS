using SoraFlightLab.Evtol;
using SoraFlightLab.Geo;
using UnityEngine;

namespace SoraFlightLab.Lab
{
    /// The globe as the lab sees it. The terrain streamer lives outside this assembly, so the scene
    /// supplies an implementation (GlobeLabWorld).
    public abstract class LabWorld : MonoBehaviour
    {
        /// Height of the drawn ground above the ellipsoid, 0 at sea; false where there is no terrain data.
        public abstract bool Height(double latitude, double longitude, out double height);
        /// Terrain detail follows this object.
        public abstract void Follow(Transform t);

        /// Height of the ground, sea included, above the horizontal plane through Unity's origin. The Earth curves away
        /// from that plane: 2 m at 5 km, 31 m at 20 km.
        public double Local(double x, double z)
        {
            GeoMath.EcefToGeodetic(GeoOrigin.Ecef + GeoOrigin.East * x + GeoOrigin.North * z, out double lat, out double lon, out double plane);
            Height(lat, lon, out double h); return h - plane;
        }

        /// East and north metres of one place seen from another.
        public static Double3 Offset(double lat, double lon, double fromLat, double fromLon)
        {
            Double3 d = GeoMath.EcefToEnu(GeoMath.GeodeticToEcef(lat, lon, 0) - GeoMath.GeodeticToEcef(fromLat, fromLon, 0), fromLat, fromLon); return new Double3(d.x, 0, d.y);
        }

        /// Puts Unity's origin on the ground at a place, so that Unity coordinates are the
        /// simulation's local east, up, north metres, and samples the ground around it.
        /// The lab stays within ten kilometres, so the origin need not float.
        public GroundGrid MoveTo(double latitude, double longitude, double half, out bool found)
        {
            found = Height(latitude, longitude, out double h0);
            GeoOrigin.Reset(GeoMath.GeodeticToEcef(latitude, longitude, h0));
            return new GroundGrid(half, 25, Local);
        }
    }
}
