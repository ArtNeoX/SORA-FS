using System.Collections.Generic;
using SoraFlightLab.Evtol;
using UnityEngine;

namespace SoraFlightLab.Lab
{
    /// Draws a design from its aircraft file. The transform is the design origin.
    public sealed class AircraftView : MonoBehaviour
    {
        public Material body, wing, control, rotor, disc, failed;
        [Tooltip("Lights the aircraft by itself, for the Design page.")] public Material studio;
        /// The aircraft has a layer of its own, so a camera can show it alone. The project gives it no name.
        public const int Layer = 30;
        bool inStudio; readonly Dictionary<Material, Material> studioLook = new Dictionary<Material, Material>();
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
                gear.Pipe(V(s * d.gearHalfTrack, gy + 0.04, d.gearHalfBase), V(s * d.gearHalfTrack, gy + 0.04, -d.gearHalfBase), 0.04f);
                foreach (int e in new[] { -1, 1 }) gear.Pipe(V(s * d.gearHalfTrack, gy + 0.04, e * 0.6 * d.gearHalfBase), V(s * 0.4, -0.35, e * 0.5 * d.gearHalfBase), 0.035f);
            }
            Shapes.Part(transform, "Structure", booms.Build("Structure"), control);
            foreach (Transform t in GetComponentsInChildren<Transform>(true)) t.gameObject.layer = Layer; Dress();
        }

        /// Even light on the Design page, whatever the time of day; the sun and sky everywhere else.
        public void Studio(bool on) { if (inStudio == on) return; inStudio = on; Dress(); }

        void Dress()
        {
            if (studio == null) return;
            foreach (Material m in new[] { body, wing, control, rotor }) if (!studioLook.ContainsKey(m)) studioLook[m] = new Material(studio) { name = m.name + " in the studio", hideFlags = HideFlags.DontSave, color = m.color };
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
                foreach (KeyValuePair<Material, Material> k in studioLook) if (r.sharedMaterial == (inStudio ? k.Key : k.Value)) { r.sharedMaterial = inStudio ? k.Value : k.Key; break; }
        }

        void OnDestroy() { foreach (Material m in studioLook.Values) Destroy(m); }

        /// The size of the drawn aircraft about its origin, as it stands.
        public Bounds Extent()
        {
            var b = new Bounds(transform.position, Vector3.one * 0.5f); foreach (Renderer r in GetComponentsInChildren<Renderer>()) b.Encapsulate(r.bounds); b.center -= transform.position; return b;
        }

        /// A smooth curve through the design's stations, rounded off within the first and the last. It never swells
        /// past them, so the drawn body stays the one the mass and drag are worked out from.
        void Fuselage(AircraftDesign d)
        {
            const int sides = 72, cuts = 16, round = 14; List<FuselageStation> s = d.fuselage.stations; int last = s.Count - 1; var rings = new List<Vector3[]>();
            var z = new float[s.Count]; float[] w = new float[s.Count], h = new float[s.Count], y = new float[s.Count];
            for (int k = 0; k <= last; k++) { z[k] = (float)s[k].z; w[k] = (float)s[k].width; h[k] = (float)s[k].height; y[k] = (float)s[k].yOffset; }
            float[] dw = Slopes(z, w), dh = Slopes(z, h), dy = Slopes(z, y);
            float tail = Mathf.Min(0.5f * Mathf.Max(w[0], h[0]), 0.6f * (z[1] - z[0])), nose = Mathf.Min(0.5f * Mathf.Max(w[last], h[last]), 0.6f * (z[last] - z[last - 1]));
            void Ring(float at, float full)
            {
                int k = 0; while (k < last - 1 && at > z[k + 1]) k++; float q = Mathf.Clamp01((at - z[k]) / (z[k + 1] - z[k])), a = full * Curve(z, w, dw, k, q) / 2, b = full * Curve(z, h, dh, k, q) / 2, mid = Curve(z, y, dy, k, q);
                var ring = new Vector3[sides]; for (int i = 0; i < sides; i++) { float p = 2 * Mathf.PI * i / sides; ring[i] = new Vector3(a * Mathf.Cos(p), mid + b * Mathf.Sin(p), at); }
                rings.Add(ring);
            }
            for (int i = 0; i < round; i++) { float q = 0.5f * Mathf.PI * i / round; Ring(z[0] + tail * (1 - Mathf.Cos(q)), Mathf.Sin(q)); }
            for (int k = 0; k < last; k++) for (int c = 0; c < cuts; c++) { float at = Mathf.Lerp(z[k], z[k + 1], (float)c / cuts); if (at >= z[0] + tail && at < z[last] - nose - 1e-4f) Ring(at, 1); }
            for (int i = round; i >= 0; i--) { float q = 0.5f * Mathf.PI * i / round; Ring(z[last] - nose * (1 - Mathf.Cos(q)), Mathf.Sin(q)); }
            var m = new MeshBuilder(); m.Skin(rings, true); Shapes.Part(transform, "Fuselage", m.Build("Fuselage"), body);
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
                for (int k = 0; k < w.panels.Count; k++)
                {
                    WingPanel p = w.panels[k]; bool end = k == w.panels.Count - 1;
                    float dih = (float)p.dihedralDeg * Mathf.Deg2Rad, sw = Mathf.Tan((float)p.sweepDeg * Mathf.Deg2Rad), t = (float)Airfoil.Get(p.airfoil).thickness;
                    Vector3 dir = w.vertical ? new Vector3(0, Mathf.Cos(dih), -sw) : new Vector3(side * Mathf.Cos(dih), Mathf.Sin(dih), -sw), tip = root + dir * (float)p.span;
                    Vector3 thick = w.vertical ? Vector3.right : Vector3.up;
                    float cut = p.control != "" ? 1 - (float)p.flapChord : 1;
                    Section(skin, root, tip, p, w, thick, t, 0, cut, end);
                    if (cut < 1) Hinged(pivot, root, tip, p, w, thick, t, cut, side, end);
                    root = tip;
                }
            }
            Shapes.Part(pivot, "Skin", skin.Build(w.name), wing);
        }

        void Hinged(Transform pivot, Vector3 root, Vector3 tip, WingPanel p, WingSurface w, Vector3 thick, float t, float cut, int side, bool end)
        {
            Vector3 On(Vector3 q, double chord, double twist, float x) { float an = (float)(twist + w.incidenceDeg) * Mathf.Deg2Rad; return q + (Vector3.forward * Mathf.Cos(an) + thick * Mathf.Sin(an)) * ((0.25f - x) * (float)chord); }
            Vector3 a = On(root, p.rootChord, p.twistRootDeg, cut), b = On(tip, p.tipChord, p.twistTipDeg, cut), hinge = (b - a).normalized, lift = w.vertical ? Vector3.left : Vector3.up;
            // Turning by a positive angle must carry the trailing edge away from the lift.
            if (Vector3.Dot(Vector3.Cross(hinge, Vector3.back), lift) > 0) hinge = -hinge;
            var m = new MeshBuilder(); Section(m, root - a, tip - a, p, w, thick, t, cut, 1, end);
            Transform part = Shapes.Part(pivot, p.control, m.Build(w.name + " " + p.control), control).transform; part.localPosition = a; flaps.Add(new Flap { part = part, hinge = hinge, control = p.control, side = w.vertical ? 0 : side });
        }

        /// Half thickness of a NACA four-digit section with a closed trailing edge, in chords.
        static float Half(float t, float x) => 5 * t * (0.2969f * Mathf.Sqrt(x) - 0.1260f * x - 0.3516f * x * x + 0.2843f * x * x * x - 0.1036f * x * x * x * x);

        /// A panel between two chord fractions. The last one of a wing is rounded off within its span; a control
        /// surface gets a round nose that turns inside the wing.
        static void Section(MeshBuilder m, Vector3 a, Vector3 b, WingPanel p, WingSurface w, Vector3 up, float t, float from, float to, bool end)
        {
            const int n = 18, spans = 6, round = 8, nose = 6;
            Vector3 At(Vector3 q, double chord, double twist, float x, float y)
            {
                float an = (float)(twist + w.incidenceDeg) * Mathf.Deg2Rad, c = (float)chord; Vector3 f = Vector3.forward * Mathf.Cos(an) + up * Mathf.Sin(an), u = up * Mathf.Cos(an) - Vector3.forward * Mathf.Sin(an);
                return q + f * ((0.25f - x) * c) + u * (y * c);
            }
            // Over the top from back to front and home along the bottom.
            var outline = new List<Vector2>(); for (int i = 0; i <= n; i++) { float x = Mathf.Lerp(to, from, 0.5f - 0.5f * Mathf.Cos(Mathf.PI * i / n)); outline.Add(new Vector2(x, Half(t, x))); }
            if (from > 0) for (int i = 1; i < nose; i++) { float q = Mathf.PI * i / nose, r = 0.9f * Half(t, from); // clear of the wing's skin
                    outline.Add(new Vector2(from - r * Mathf.Sin(q), r * Mathf.Cos(q))); }
            for (int i = from > 0 ? n : n - 1; i >= 0; i--) outline.Add(new Vector2(outline[i].x, -outline[i].y));
            var rows = new List<Vector3[]>();
            void Row(float s, float full)
            {
                var r = new Vector3[outline.Count]; for (int i = 0; i < r.Length; i++) r[i] = Vector3.Lerp(At(a, p.rootChord, p.twistRootDeg, outline[i].x, outline[i].y * full), At(b, p.tipChord, p.twistTipDeg, outline[i].x, outline[i].y * full), s);
                rows.Add(r);
            }
            float tip = end ? Mathf.Min(0.4f, 0.7f * t * (float)p.tipChord / (b - a).magnitude) : 0; for (int i = 0; i <= spans; i++) Row((1 - tip) * i / spans, 1);
            if (end) for (int i = 1; i <= round; i++) { float q = 0.5f * Mathf.PI * i / round; Row(1 - tip + tip * Mathf.Sin(q), Mathf.Cos(q)); }
            m.Skin(rows, false);
            // Flat faces where the skin stops: the root, a tip that carries on in another panel, and the slot of a control surface.
            void Face(Vector3[] r) { for (int i = 0; i + 1 < r.Length / 2; i++) m.Sheet(r[i], r[i + 1], r[r.Length - 2 - i], r[r.Length - 1 - i]); }
            Face(rows[0]); if (!end) Face(rows[rows.Count - 1]);
            if (to < 1) for (int k = 0; k + 1 < rows.Count; k++) m.Sheet(rows[k][0], rows[k + 1][0], rows[k + 1][outline.Count - 1], rows[k][outline.Count - 1]);
        }

        void Rotor(RotorDef r)
        {
            var part = new RotorPart { def = r }; float R = (float)r.radius;
            part.pivot = new GameObject(r.name) { hideFlags = HideFlags.DontSave }.transform; part.pivot.SetParent(transform, false); part.pivot.localPosition = V(r.x, r.y, r.z);
            var blades = new MeshBuilder(); const int along = 22, round = 6, half = 9; float hub = 0.09f * R;
            // Motor below, spinner on top.
            var spinner = new List<Vector2> { new Vector2(0, -0.10f), new Vector2(0.75f * hub, -0.10f), new Vector2(0.95f * hub, -0.085f), new Vector2(hub, -0.05f) };
            for (int i = 0; i <= 10; i++) { float q = 0.5f * Mathf.PI * i / 10; spinner.Add(new Vector2(hub * Mathf.Cos(q), 0.02f + 0.9f * hub * Mathf.Sin(q))); }
            blades.Turned(Vector3.zero, Vector3.up, spinner, 32); float t = Mathf.Max(0.08f, (float)Airfoil.Get(r.airfoil).thickness);
            for (int b = 0; b < r.blades; b++)
            {
                Quaternion q = Quaternion.AngleAxis(360f * b / r.blades, Vector3.up); var rows = new List<Vector3[]>(); float tip = 0.03f;
                void Row(float at, float full)
                {
                    double x = r.rootCutout + (1 - r.rootCutout) * at; r.Section(x, out double c, out double tw);
                    // Leading edge faces the way the blade moves; pitch lifts it.
                    float an = (float)(tw + (r.variablePitch ? 10 : r.collectiveDeg)) * Mathf.Deg2Rad; Vector3 dir = new Vector3(0, Mathf.Sin(an), -r.spin * Mathf.Cos(an)), up = new Vector3(0, Mathf.Cos(an), r.spin * Mathf.Sin(an)), p = Vector3.right * ((float)x * R);
                    var row = new Vector3[2 * half + 1]; float chord = (float)c * Mathf.Lerp(0.55f, 1, full);
                    for (int i = 0; i < row.Length; i++) { float s = Mathf.Abs(i - half) / (float)half, u = 1 - Mathf.Cos(0.5f * Mathf.PI * s); row[i] = q * (p + dir * ((0.25f - u) * chord) + up * ((i < half ? 1 : -1) * Half(t, u) * chord * full)); }
                    rows.Add(row);
                }
                for (int i = 0; i <= along; i++) Row((1 - tip) * i / along, 1); for (int i = 1; i <= round; i++) { float a = 0.5f * Mathf.PI * i / round; Row(1 - tip + tip * Mathf.Sin(a), Mathf.Cos(a)); }
                blades.Skin(rows, false); r.Section(r.rootCutout, out double rootChord, out _); blades.Pipe(Vector3.zero, q * Vector3.right * ((float)r.rootCutout * R + 0.1f * (float)rootChord), Mathf.Min(0.35f * hub, 0.14f * (float)rootChord), 14);
            }
            part.blades = Shapes.Part(part.pivot, "Blades", blades.Build(r.name), rotor).transform;
            var dm = new MeshBuilder(); const int seg = 96;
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
            m.Pipe(p, new Vector3(q.x, p.y, q.z), 0.06f); if (Mathf.Abs(p.y - q.y) > 0.05f) m.Pipe(new Vector3(q.x, p.y, q.z), q, 0.06f);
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
