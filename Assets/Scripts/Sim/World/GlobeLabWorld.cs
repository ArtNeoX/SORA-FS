using SoraFlightLab.Geo;
using SoraFlightLab.Lab;
using UnityEngine;

namespace SoraFlightLab.Sim
{
    /// Lends the globe terrain to the flight lab.
    [DisallowMultipleComponent]
    public class GlobeLabWorld : LabWorld
    {
        public override bool Height(double latitude, double longitude, out double height)
        {
            height = 0;
            if (GlobeTerrain.Active == null || !GlobeTerrain.Active.TryGetSurfaceHeight(latitude, longitude, out float h)) return false;
            height = h >= 0 || !AtSea(latitude, longitude, h) ? h : 0; return true;
        }

        /// Below zero is either land that lies lower than the sea, as in Tokyo's east, or the exporter's sea floor and
        /// the slope down to it, which the terrain shader draws at sea level.
        static bool AtSea(double lat, double lon, float h)
        {
            GlobeTerrain t = GlobeTerrain.Active; float floor = t.Data.SeaHeight + 0.3f; if (h < floor) return true;
            const double Cell = 0.0003;   // degrees; the height samples are as far apart
            for (int i = 0; i < 8; i++)
            {
                int k = i < 4 ? i : i + 1;
                if (t.TryGetHeight(lat + (k / 3 - 1) * Cell, lon + (k % 3 - 1) * Cell, out float g) && g < floor) return true;
            }
            return false;
        }

        public override void Follow(Transform t) { if (GlobeTerrain.Active != null) GlobeTerrain.Active.focus = t; }
    }
}
