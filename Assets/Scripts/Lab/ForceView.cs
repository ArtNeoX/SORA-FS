using System.Collections.Generic;
using SoraFlightLab.Evtol;
using SoraFlightLab.Geo;
using UnityEngine;
using UnityEngine.Rendering;

namespace SoraFlightLab.Lab
{
    /// The force beams of SORA FS for the lab's own aerodynamics: lift and drag of every blade
    /// element on the wings and on every rotor blade, in the colours the globe simulator uses. Wing and blade beams are loads per metre of span, so their length does not
    /// depend on how finely the model is divided. One mesh, facing the camera, rebuilt per frame.
    public sealed class ForceView
    {
        public static readonly Color Lift = new Color(0.16f, 0.90f, 0.35f), Drag = new Color(0.92f, 0.24f, 0.20f), Parasitic = new Color(1f, 0.51f, 0.08f), Thrust = new Color(0.25f, 0.75f, 1f), Weight = Color.white;
        public const float MetresPerLoad = 0.001f;    // 1 m of beam per 1 kN/m
        public const float MetresPerForce = 0.00025f; // 1 m of arrow per 4 kN
        public const float MetresPerWingDrag = 0.005f; // 1 m per 200 N/m; at the lift scale it would not show
        public const float MetresPerDrag = 0.004f;    // 1 m per 250 N, fuselage

        readonly GameObject go; readonly Mesh mesh; readonly List<Vector3> v = new List<Vector3>(); readonly List<Color> c = new List<Color>(); readonly List<int> t = new List<int>(); Vector3 eye; float pixel;

        public ForceView(Transform aircraft, Material material)
        {
            // No DontSave here: at the scene root it would outlive Play, and the next session would draw over the old arrows.
            go = new GameObject("Forces") { layer = AircraftView.Layer }; go.transform.SetParent(aircraft.parent, false);
            mesh = new Mesh { name = "Forces", indexFormat = IndexFormat.UInt32 }; mesh.MarkDynamic();
            go.AddComponent<MeshFilter>().sharedMesh = mesh; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = material; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; go.SetActive(false);
        }

        public void Hide() { if (go.activeSelf) go.SetActive(false); }

        public void Show(LoadState s, AircraftModel m, AircraftView view, Camera cam)
        {
            Transform a = view.transform; go.transform.SetPositionAndRotation(a.position, a.rotation); eye = a.InverseTransformPoint(cam.transform.position - (cam.orthographic ? 1000 * cam.transform.forward : Vector3.zero)); pixel = cam.orthographic ? 3 * cam.orthographicSize / Screen.height : 0; v.Clear(); c.Clear(); t.Clear();

            Vector3 lastL = default, lastD = default; int surface = -1, side = 0;
            for (int i = 0; i < s.lift.Length; i++)
            {
                WingStrip w = m.wing.strips[i]; Vector3 o = WingBet.StripPosition(w, s.wingTilt).ToVector3(); float per = 1 / (float)w.width;
                Vector3 l = o + s.lift[i].ToVector3() * (MetresPerLoad * per), d = o + s.drag[i].ToVector3() * (MetresPerWingDrag * per); Beam(o, l, 0.035f, Lift); Beam(o, d, 0.035f, Drag);
                // The curve through the tips is the span loading.
                if (w.surface == surface && w.side == side) { Beam(lastL, l, 0.02f, Lift); Beam(lastD, d, 0.02f, Drag); }
                lastL = l; lastD = d; surface = w.surface; side = w.side;
            }

            for (int i = 0; i < s.omega.Length; i++)
            {
                if (s.omega[i] < 5) continue; RotorUnit u = m.rotors[i]; int n = u.bet.Elements; var fz = new double[n]; var ft = new double[n]; Vector3 hub = u.def.Position.ToVector3(), axis = default;
                for (int b = 0; b < u.def.blades; b++)
                {
                    Vector3 dir = view.BladeDirection(i, b); s.Blade(u, i, new Double3(dir.x, dir.y, dir.z), fz, ft, out Double3 ax, out Double3 tan); axis = ax.ToVector3(); Vector3 tangent = tan.ToVector3(); Vector3 pl = default, pd = default;
                    for (int e = 0; e < n; e++)
                    {
                        Vector3 o = hub + dir * (float)u.bet.ElementRadius(e), l = o + axis * ((float)fz[e] * MetresPerLoad), d = o - tangent * ((float)ft[e] * MetresPerLoad);
                        Beam(o, l, 0.018f, Lift); Beam(o, d, 0.018f, Drag); if (e > 0) { Beam(pl, l, 0.012f, Lift); Beam(pd, d, 0.012f, Drag); } pl = l; pd = d;
                    }
                }
                Arrow(hub, hub + axis * (s.thrust[i] * MetresPerForce), Thrust);
            }

            Vector3 body = m.mass.fuselageCentre.ToVector3(); Beam(body, body + s.fuselage.ToVector3() * MetresPerDrag, 0.05f, Parasitic);
            Vector3 cg = m.mass.cg.ToVector3(); Arrow(cg, cg + a.InverseTransformDirection(Vector3.down) * ((float)m.Weight * MetresPerForce), Weight);
            // Meshes carry linear colours.
            for (int i = 0; i < c.Count; i++) c[i] = c[i].linear;
            mesh.Clear(); mesh.SetVertices(v); mesh.SetColors(c); mesh.SetTriangles(t, 0); mesh.RecalculateBounds(); if (!go.activeSelf) go.SetActive(true);
        }

        void Beam(Vector3 a, Vector3 b, float width, Color k)
        {
            Vector3 d = b - a; if (d.sqrMagnitude < 1e-5f) return; float thin = pixel > 0 ? pixel : (a - eye).magnitude * 0.0016f;
            // Never thinner than about a pixel and a half.
            Vector3 s = Vector3.Cross(d, a - eye).normalized * (0.5f * Mathf.Max(width, thin)); int i = v.Count;
            v.Add(a - s); v.Add(b - s); v.Add(b + s); v.Add(a + s); for (int q = 0; q < 4; q++) c.Add(k); t.Add(i); t.Add(i + 1); t.Add(i + 2); t.Add(i); t.Add(i + 2); t.Add(i + 3);
        }

        void Arrow(Vector3 a, Vector3 b, Color k)
        {
            Vector3 d = b - a; float l = d.magnitude; if (l < 0.05f) return; d /= l; float h = Mathf.Min(0.35f, l * 0.4f); Beam(a, b - d * h, 0.06f, k);
            Vector3 s = Vector3.Cross(d, a - eye).normalized * (h * 0.4f); int i = v.Count; v.Add(b - d * h - s); v.Add(b); v.Add(b - d * h + s); for (int q = 0; q < 3; q++) c.Add(k); t.Add(i); t.Add(i + 1); t.Add(i + 2);
        }
    }
}
