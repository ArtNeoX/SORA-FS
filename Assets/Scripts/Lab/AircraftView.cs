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
        readonly List<RotorPart> rotors = new List<RotorPart>(); readonly List<WingPart> tilting = new List<WingPart>();

        static Vector3 V(double x, double y, double z) => new Vector3((float)x, (float)y, (float)z);

        public void Build(AircraftDesign d)
        {
            Shapes.Clear(transform); rotors.Clear(); tilting.Clear();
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

        void Fuselage(AircraftDesign d)
        {
            const int n = 20; var m = new MeshBuilder(); List<FuselageStation> s = d.fuselage.stations;
            Vector3 P(FuselageStation q, int i) { float a = 2 * Mathf.PI * i / n; return new Vector3((float)q.width / 2 * Mathf.Cos(a), (float)(q.yOffset + q.height / 2 * Mathf.Sin(a)), (float)q.z); }
            for (int k = 0; k + 1 < s.Count; k++) for (int i = 0; i < n; i++) m.Quad(P(s[k], i), P(s[k], i + 1), P(s[k + 1], i + 1), P(s[k + 1], i));
            for (int i = 0; i < n; i++)
            {
                FuselageStation a = s[0], b = s[s.Count - 1];
                m.Tri(V(0, a.yOffset, a.z), P(a, i + 1), P(a, i)); m.Tri(V(0, b.yOffset, b.z), P(b, i), P(b, i + 1));
            }
            Shapes.Part(transform, "Fuselage", m.Build("Fuselage"), body);
        }

        void Wing(WingSurface w)
        {
            var pivot = new GameObject(w.name) { hideFlags = HideFlags.DontSave }.transform; pivot.SetParent(transform, false); pivot.localPosition = V(w.x, w.y, w.z);
            if (w.tilts) tilting.Add(new WingPart { pivot = pivot });
            var skin = new MeshBuilder(); var flap = new MeshBuilder(); bool hasFlap = false;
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
                    if (cut < 1) { Section(flap, root, tip, p, w, thick, t, cut, 1); hasFlap = true; }
                    root = tip;
                }
            }
            Shapes.Part(pivot, "Skin", skin.Build(w.name), wing);
            if (hasFlap) Shapes.Part(pivot, "Control", flap.Build(w.name + " control"), control);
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

        /// Live state from a simulation, or a slow idle spin when sim is null.
        public void Animate(FlightModel sim, float dt, float tilt)
        {
            for (int i = 0; i < rotors.Count; i++)
            {
                RotorPart p = rotors[i]; float w = sim != null ? (float)sim.omega[i] : 2.5f;
                // Slowed down so the blades do not alias on screen.
                p.angle += Mathf.Min(w, 28) * dt * Mathf.Rad2Deg * p.def.spin; p.blades.localRotation = Quaternion.AngleAxis(-p.angle, Vector3.up);
                bool dead = sim != null && sim.motorFailed[i];
                p.disc.enabled = sim == null || w > 8 || dead; p.disc.sharedMaterial = dead ? failed : disc;
                Tilt(p, p.def.tilting ? sim != null ? (float)sim.tilt[i] : tilt : (float)p.def.tiltDeg);
            }
            foreach (WingPart w in tilting) w.pivot.localRotation = Quaternion.AngleAxis(-(90 - (sim != null ? (float)sim.WingTilt() : tilt)), Vector3.right);
        }
    }
}
