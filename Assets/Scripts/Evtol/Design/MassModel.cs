using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    [Serializable] public class MassEntry { public string name; public double kg; public Double3 at; public Double3 size; }

    /// Weight build-up, centre of gravity and inertia. Structure, motors, rotors and tilt gear are
    /// estimated from geometry with conceptual-design areal and specific masses, so the numbers
    /// move as the design is edited. Everything else is listed in the aircraft file.
    public sealed class MassModel
    {
        public readonly List<MassEntry> entries = new List<MassEntry>();
        public readonly double total;
        public readonly Double3 cg;
        public readonly double ixx, iyy, izz;  // about the CG, body axes; products of inertia are neglected
        public readonly double fuselageWetted, fuselageLength, fuselageSideArea, fuselageTopArea, fuselageFrontArea;
        public readonly Double3 fuselageCentre;

        public MassModel(AircraftDesign d)
        {
            double top = 0, sideZ = 0, sideY = 0;
            List<FuselageStation> st = d.fuselage.stations;
            for (int i = 0; i + 1 < st.Count; i++)
            {
                FuselageStation a = st[i], b = st[i + 1];
                double dz = b.z - a.z, s = 0.5 * (a.height + b.height) * dz;
                fuselageWetted += 0.5 * (Perimeter(a) + Perimeter(b)) * dz;
                fuselageSideArea += s; top += 0.5 * (a.width + b.width) * dz;
                sideZ += s * 0.5 * (a.z + b.z); sideY += s * 0.5 * (a.yOffset + b.yOffset);
            }
            foreach (FuselageStation s in st) fuselageFrontArea = Math.Max(fuselageFrontArea, Math.PI / 4 * s.width * s.height);
            fuselageTopArea = top;
            fuselageLength = st[st.Count - 1].z - st[0].z;
            fuselageCentre = new Double3(0, sideY / Math.Max(fuselageSideArea, 1e-6), sideZ / Math.Max(fuselageSideArea, 1e-6));
            double w = top / fuselageLength, h = fuselageSideArea / fuselageLength;
            Add("Fuselage", 9.5 * fuselageWetted, fuselageCentre, new Double3(w, h, fuselageLength));

            foreach (WingSurface s in d.wings)
            {
                double area = 0, span = 0, mz = 0, my = 0, mx = 0, y = 0, z = 0, x = 0;
                foreach (WingPanel p in s.panels)
                {
                    double pa = p.span * 0.5 * (p.rootChord + p.tipChord), t = Math.Tan(p.sweepDeg * Num.Deg), dih = p.dihedralDeg * Num.Deg;
                    double hy = s.vertical ? Math.Cos(dih) : Math.Sin(dih), hx = s.vertical ? 0 : Math.Cos(dih);
                    area += pa; span += p.span;
                    mx += pa * (x + 0.5 * p.span * hx); my += pa * (y + 0.5 * p.span * hy); mz += pa * (z - 0.5 * p.span * t - 0.15 * p.rootChord);
                    x += p.span * hx; y += p.span * hy; z -= p.span * t;
                }
                if (area <= 0) continue;
                bool two = s.mirrored && !s.vertical;
                double n = two ? 2 : 1, ar = (n * span) * (n * span) / (n * area);
                double areal = s.name == "Wing" ? 11.5 * Math.Sqrt(Math.Max(ar, 2) / 10) : 7.5;
                double kg = areal * area * n * (s.tilts ? 1.12 : 1);
                var c = new Double3(s.x, s.y + my / area, s.z + mz / area);
                if (!two) c.x += mx / area;
                Add(s.name, kg, c, s.vertical ? new Double3(0.1, span, area / span) : new Double3(2 * span, 0.1, area / span));
                if (s.tilts) Add(s.name + " tilt gear", 25 + 0.04 * kg * 2, new Double3(s.x, s.y, s.z), new Double3(1, 0.3, 0.3));
            }
            foreach (RotorDef r in d.rotors)
            {
                Motor m = d.MotorFor(r);
                double motor = m == null ? 0 : m.maxPowerKw / 5.0;           // motor, controller, cooling
                double blades = 7.5 * r.Solidity * Math.PI * r.radius * r.radius + 2.0 * r.radius; // blades + hub
                Add(r.name + " motor", motor, r.Position - r.Axis(r.tiltDeg) * 0.2, new Double3(0.3, 0.3, 0.3));
                Add(r.name + " blades", blades, r.Position, new Double3(1.2 * r.radius, 0.05, 1.2 * r.radius));
                if (r.variablePitch) Add(r.name + " pitch gear", 2 + 0.12 * blades, r.Position, new Double3(0.2, 0.2, 0.2));
                if (r.tilting && !d.wings.Exists(q => q.tilts)) Add(r.name + " tilt gear", 6 + 0.15 * (motor + blades), r.Position, new Double3(0.3, 0.3, 0.3));
            }
            foreach (MassItem i in d.masses) Add(i.name, i.kg, new Double3(i.x, i.y, i.z), new Double3(0.6, 0.6, 0.6));
            double empty = 0;
            foreach (MassEntry e in entries) empty += e.kg;
            Powertrain pt = d.powertrain;
            Add("Battery", pt.batteryMassKg, new Double3(pt.batteryX, pt.batteryY, pt.batteryZ), new Double3(1.0, 0.25, 1.6));
            Add("Payload", d.payloadKg, new Double3(d.payloadX, d.payloadY, d.payloadZ), new Double3(1.2, 0.9, 1.8));
            if (d.mtowOverrideKg > 0)
            {
                double k = (d.mtowOverrideKg - pt.batteryMassKg - d.payloadKg) / empty;
                if (k <= 0) throw new InvalidOperationException("The take-off mass override is below battery plus payload.");
                for (int i = 0; i < entries.Count - 2; i++) entries[i].kg *= k;
            }
            Double3 sum = Double3.Zero;
            foreach (MassEntry e in entries) { total += e.kg; sum += e.at * e.kg; }
            cg = sum / total;
            foreach (MassEntry e in entries)
            {
                Double3 p = e.at - cg, s = e.size;
                ixx += e.kg * (p.y * p.y + p.z * p.z + (s.y * s.y + s.z * s.z) / 12);
                iyy += e.kg * (p.x * p.x + p.z * p.z + (s.x * s.x + s.z * s.z) / 12);
                izz += e.kg * (p.x * p.x + p.y * p.y + (s.x * s.x + s.y * s.y) / 12);
            }
        }

        static double Perimeter(FuselageStation s)
        {
            double a = 0.5 * s.width, b = 0.5 * s.height;
            return Math.PI * (3 * (a + b) - Math.Sqrt((3 * a + b) * (a + 3 * b)));
        }

        void Add(string name, double kg, Double3 at, Double3 size)
        {
            if (kg > 0) entries.Add(new MassEntry { name = name, kg = kg, at = at, size = size });
        }
    }
}
