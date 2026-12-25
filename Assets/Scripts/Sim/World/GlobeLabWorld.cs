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
            height = h; return true;
        }

        public override void Follow(Transform t) { if (GlobeTerrain.Active != null) GlobeTerrain.Active.focus = t; }
    }
}
