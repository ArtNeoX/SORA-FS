using System.Collections.Generic;
using SoraFlightLab.Evtol;
using UnityEngine;

namespace SoraFlightLab.Lab
{
    /// Draws a design from its aircraft file. The transform is the design origin.
    public sealed class AircraftView : MonoBehaviour
    {
        public Material body, wing, control, rotor, disc, failed;
        sealed class RotorPart { public Transform pivot, blades; public Renderer disc; public RotorDef def; public float angle; }
        sealed class WingPart { public Transform pivot; }
        /// An aileron, elevator or rudder on its hinge. A positive deflection adds lift.
        sealed class Flap { public Transform part; public Vector3 hinge; public string control; public int side; }
        readonly List<Flap> flaps = new List<Flap>();
        readonly List<RotorPart> rotors = new List<RotorPart>(); readonly List<WingPart> tilting = new List<WingPart>();

        static Vector3 V(double x, double y, double z) => new Vector3((float)x, (float)y, (float)z);

        public void Build(AircraftDesign d)
        {
            Shapes.Clear(transform); rotors.Clear(); tilting.Clear(); flaps.Clear();
            Fuselage(d); foreach (WingSurface w in d.wings) Wing(w);
            var booms = new MeshBuilder();
            foreach (RotorDef r in d.rotors) { Rotor(r); Boom(d, r, booms); }
            var gear = booms; float gy = -(float)d.gearHeight;
            foreach (int s in new[] { -1, 1 })
            {
                gear.Tube(V(s * d.gearHalfTrack, gy + 0.04, d.gearHalfBase), V(s * d.gearHalfTrack, gy + 0.04, -d.gearHalfBase), 0.04f);
                foreach (int e in new[] { -1, 1 }) gear.Tube(V(s * d.gearHalfTrack, gy + 0.04, e * 0.6 * d.gearHalfBase), V(s * 0.4, -0.35, e * 0.5 * d.gearHalfBase), 0.035f);
            }
            Shapes.Part(transform, "Structure", booms.Build("Structure"), control);
        }

        /// A smooth curve through the design's stations. It never swells past them, so the drawn body stays the
        /// one the mass and drag are worked out from.
        void Fuselage(AircraftDesign d)
        {
            const int sides = 32, cuts = 5; List<FuselageStation> s = d.fuselage.stations; int last = s.Count - 1; var rings = new List<Vector3[]>();
            var z = new float[s.Count]; float[] w = new float[s.Count], h = new float[s.Count], y = new float[s.Count];
            for (int k = 0; k <= last; k++) { z[k] = (float)s[k].z; w[k] = (float)s[k].width; h[k] = (float)s[k].height; y[k] = (float)s[k].yOffset; }
            float[] dw = Slopes(z, w), dh = Slopes(z, h), dy = Slopes(z, y);
            for (int k = 0; k < last; k++)
                for (int c = k == 0 ? 0 : 1; c <= cuts; c++)
                {
                    float q = (float)c / cuts, a = Curve(z, w, dw, k, q) / 2, b = Curve(z, h, dh, k, q) / 2, mid = Curve(z, y, dy, k, q), at = Mathf.Lerp(z[k], z[k + 1], q); var ring = new Vector3[sides];
                    for (int i = 0; i < sides; i++) { float p = 2 * Mathf.PI * i / sides; ring[i] = new Vector3(a * Mathf.Cos(p), mid + b * Mathf.Sin(p), at); }
                    rings.Add(ring);
                }
            var m = new MeshBuilder(); m.Loft(rings); Vector3[] tail = rings[0], nose = rings[rings.Count - 1];
            for (int i = 0; i < sides; i++) { int e = (i + 1) % sides; m.Tri(new Vector3(0, y[0], z[0]), tail[e], tail[i]); m.Tri(new Vector3(0, y[last], z[last]), nose[i], nose[e]); }
            Shapes.Part(transform, "Fuselage", m.Build("Fuselage"), body);
        }

        /// Slopes of a monotone cubic (Fritsch and Butland): zero at a peak, so there is no overshoot.
        static float[] Slopes(float[] x, float[] f)
        {
            int n = x.Length; var g = new float[n]; float D(int i) => (f[i + 1] - f[i]) / (x[i + 1] - x[i]);
            g[0] = D(0); g[n - 1] = D(n - 2);
            for (int i = 1; i < n - 1; i++) { float a = D(i - 1), b = D(i), u = x[i] - x[i - 1], v = x[i + 1] - x[i]; g[i] = a * b <= 0 ? 0 : 3 * (u + v) / ((2 * v + u) / a + (v + 2 * u) / b); }
            return g;
        }

        static float Curve(float[] x, float[] f, float[] g, int i, float t)
        {
            float w = x[i + 1] - x[i], u = t * t, c = u * t; return (2 * c - 3 * u + 1) * f[i] + (c - 2 * u + t) * w * g[i] + (3 * u - 2 * c) * f[i + 1] + (c - u) * w * g[i + 1];
        }

        void Wing(WingSurface w)
        {
            var pivot = new GameObject(w.name) { hideFlags = HideFlags.DontSave }.transform; pivot.SetParent(transform, false); pivot.localPosition = V(w.x, w.y, w.z);
            if (w.tilts) tilting.Add(new WingPart { pivot = pivot });
            var skin = new MeshBuilder();
            foreach (int side in w.mirrored && !w.vertical ? new[] { -1, 1 } : new[] { 1 })
            {
                Vector3 root = Vector3.zero;
                foreach (WingPanel p in w.panels)
                {
                    float dih = (float)p.dihedralDeg * Mathf.Deg2Rad, sw = Mathf.Tan((float)p.sweepDeg * Mathf.Deg2Rad), t = (float)Airfoil.Get(p.airfoil).thickness;
                    Vector3 dir = w.vertical ? new Vector3(0, Mathf.Cos(dih), -sw) : new Vector3(side * Mathf.Cos(dih), Mathf.Sin(dih), -sw), tip = root + dir * (float)p.span;
                    Vector3 thick = w.vertical ? Vector3.right : Vector3.up;
                    float cut = p.control != "" ? 1 - (float)p.flapChord : 1;
                    Section(skin, root, tip, p, w, thick, t, 0, cut);
                    if (cut < 1) Hinged(pivot, root, tip, p, w, thick, t, cut, side);
                    root = tip;
                }
            }
            Shapes.Part(pivot, "Skin", skin.Build(w.name), wing);
        }

        void Hinged(Transform pivot, Vector3 root, Vector3 tip, WingPanel p, WingSurface w, Vector3 thick, float t, float cut, int side)
        {
            Vector3 On(Vector3 q, double chord, double twist, float x) { float an = (float)(twist + w.incidenceDeg) * Mathf.Deg2Rad; return q + (Vector3.forward * Mathf.Cos(an) + thick * Mathf.Sin(an)) * ((0.25f - x) * (float)chord); }
            Vector3 a = On(root, p.rootChord, p.twistRootDeg, cut), b = On(tip, p.tipChord, p.twistTipDeg, cut), hinge = (b - a).normalized, lift = w.vertical ? Vector3.left : Vector3.up;
            // Turning by a positive angle must carry the trailing edge away from the lift.
            if (Vector3.Dot(Vector3.Cross(hinge, Vector3.back), lift) > 0) hinge = -hinge;
            var m = new MeshBuilder(); Section(m, root - a, tip - a, p, w, thick, t, cut, 1);
            Transform part = Shapes.Part(pivot, p.control, m.Build(w.name + " " + p.control), control).transform; part.localPosition = a; flaps.Add(new Flap { part = part, hinge = hinge, control = p.control, side = w.vertical ? 0 : side });
        }

        static void Section(MeshBuilder m, Vector3 a, Vector3 b, WingPanel p, WingSurface w, Vector3 up, float t, float from, float to)
        {
            const int n = 7;
            // Closed NACA thickness outline between two chord fractions, front to back and round.
            Vector3 At(Vector3 q, double chord, double twist, float x, int s)
            {
                float y = 5 * t * (0.2969f * Mathf.Sqrt(x) - 0.1260f * x - 0.3516f * x * x + 0.2843f * x * x * x - 0.1036f * x * x * x * x), c = (float)chord;
                float an = (float)(twist + w.incidenceDeg) * Mathf.Deg2Rad; Vector3 f = Vector3.forward * Mathf.Cos(an) + up * Mathf.Sin(an), u = up * Mathf.Cos(an) - Vector3.forward * Mathf.Sin(an);
                return q + f * ((0.25f - x) * c) + u * (s * y * c);
            }
            for (int s = -1; s <= 1; s += 2)
                for (int i = 0; i < n; i++)
                {
                    float x0 = from + (to - from) * i * i / (n * n), x1 = from + (to - from) * (i + 1) * (i + 1) / (n * n);
                    m.Sheet(At(a, p.rootChord, p.twistRootDeg, x0, s), At(b, p.tipChord, p.twistTipDeg, x0, s), At(b, p.tipChord, p.twistTipDeg, x1, s), At(a, p.rootChord, p.twistRootDeg, x1, s));
                }
            for (int i = 0; i < n; i++)
            {
                float x0 = from + (to - from) * i * i / (n * n), x1 = from + (to - from) * (i + 1) * (i + 1) / (n * n);
                m.Sheet(At(b, p.tipChord, p.twistTipDeg, x0, 1), At(b, p.tipChord, p.twistTipDeg, x1, 1), At(b, p.tipChord, p.twistTipDeg, x1, -1), At(b, p.tipChord, p.twistTipDeg, x0, -1));
                m.Sheet(At(a, p.rootChord, p.twistRootDeg, x0, 1), At(a, p.rootChord, p.twistRootDeg, x1, 1), At(a, p.rootChord, p.twistRootDeg, x1, -1), At(a, p.rootChord, p.twistRootDeg, x0, -1));
            }
        }

        void Rotor(RotorDef r)
        {
            var part = new RotorPart { def = r };
            part.pivot = new GameObject(r.name) { hideFlags = HideFlags.DontSave }.transform; part.pivot.SetParent(transform, false); part.pivot.localPosition = V(r.x, r.y, r.z);
            var blades = new MeshBuilder(); const int n = 8; blades.Tube(new Vector3(0, -0.10f, 0), new Vector3(0, 0.08f, 0), 0.09f * (float)r.radius, 12);
            for (int b = 0; b < r.blades; b++)
            {
                Quaternion q = Quaternion.AngleAxis(360f * b / r.blades, Vector3.up); Vector3 lead = Vector3.zero, trail = Vector3.zero;
                for (int i = 0; i <= n; i++)
                {
                    double x = r.rootCutout + (1 - r.rootCutout) * i / n; r.Section(x, out double c, out double tw);
                    // Leading edge faces the way the blade moves; pitch lifts it.
                    float an = (float)(tw + (r.variablePitch ? 10 : r.collectiveDeg)) * Mathf.Deg2Rad; Vector3 dir = new Vector3(0, Mathf.Sin(an), -r.spin * Mathf.Cos(an));
                    Vector3 p = Vector3.right * (float)(x * r.radius), l = q * (p + dir * (float)(0.25 * c)), t = q * (p - dir * (float)(0.75 * c));
                    if (i > 0) blades.Sheet(lead, l, t, trail);
                    lead = l; trail = t;
                }
            }
            part.blades = Shapes.Part(part.pivot, "Blades", blades.Build(r.name), rotor).transform;
            var dm = new MeshBuilder(); const int seg = 48; float R = (float)r.radius;
            for (int i = 0; i < seg; i++) { float a = 2 * Mathf.PI * i / seg, b = 2 * Mathf.PI * (i + 1) / seg; Vector3 u = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * R, w = new Vector3(Mathf.Cos(b), 0, Mathf.Sin(b)) * R; dm.Sheet(u, w, w * 0.12f, u * 0.12f); }
            part.disc = Shapes.Part(part.pivot, "Disc", dm.Build(r.name + " disc"), disc).GetComponent<Renderer>();
            rotors.Add(part); Tilt(part, (float)r.tiltDeg);
        }

        void Boom(AircraftDesign d, RotorDef r, MeshBuilder m)
        {
            Vector3 p = V(r.x, r.y - 0.12, r.z); WingSurface w = d.MainWing;
            if (r.tilting && w != null && w.tilts && Mathf.Abs((float)(r.z - w.z)) < 1.5f) return;
            Vector3 q;
            if (Mathf.Abs((float)r.x) < 0.3f) q = V(0, 0.1, r.z * 0.8);
            else if (w != null) { float dih = (float)w.panels[0].dihedralDeg * Mathf.Deg2Rad; q = V(r.x, w.y + Mathf.Abs((float)r.x) * Mathf.Sin(dih), w.z - 0.2); if (d.configuration == Configuration.TiltWing) q = V(0, 0.4, r.z); }
            else q = V(0, 0.75, 0);
            m.Tube(p, new Vector3(q.x, p.y, q.z), 0.06f); if (Mathf.Abs(p.y - q.y) > 0.05f) m.Tube(new Vector3(q.x, p.y, q.z), q, 0.06f);
        }

        /// Where a blade points now, in body axes.
        public Vector3 BladeDirection(int rotor, int blade) { RotorPart p = rotors[rotor]; return p.pivot.localRotation * p.blades.localRotation * Quaternion.AngleAxis(360f * blade / p.def.blades, Vector3.up) * Vector3.right; }

        static void Tilt(RotorPart p, float deg) => p.pivot.localRotation = Quaternion.AngleAxis(deg, Vector3.right);

        /// Live state from a simulation, or recorded loads in a replay, or a slow idle spin when both are null.
        public void Animate(FlightModel sim, LoadState replay, float dt, float tilt)
        {
            for (int i = 0; i < rotors.Count; i++)
            {
                RotorPart p = rotors[i]; float w = sim != null ? (float)sim.omega[i] : replay != null ? replay.omega[i] : 2.5f;
                // Slowed down so the blades do not alias on screen.
                p.angle += Mathf.Min(w, 28) * dt * Mathf.Rad2Deg * p.def.spin; p.blades.localRotation = Quaternion.AngleAxis(-p.angle, Vector3.up);
                bool dead = sim != null && sim.motorFailed[i];
                p.disc.enabled = sim == null && replay == null || w > 8 || dead; p.disc.sharedMaterial = dead ? failed : disc;
                Tilt(p, p.def.tilting ? sim != null ? (float)sim.tilt[i] : tilt : (float)p.def.tiltDeg);
            }
            foreach (WingPart w in tilting) w.pivot.localRotation = Quaternion.AngleAxis(-(90 - (sim != null ? (float)sim.WingTilt() : tilt)), Vector3.right);

            float aileron = sim != null ? (float)sim.aileron : replay?.aileron ?? 0, elevator = sim != null ? (float)sim.elevator : replay?.elevator ?? 0, rudder = sim != null ? (float)sim.rudder : replay?.rudder ?? 0;
            // The same signs as AircraftModel.SetControls: roll right raises the right aileron.
            foreach (Flap f in flaps) f.part.localRotation = Quaternion.AngleAxis(Mathf.Rad2Deg * (f.control == "aileron" ? -f.side * aileron : f.control == "elevator" ? elevator : f.control == "rudder" ? rudder : 0), f.hinge);
        }
    }
}
