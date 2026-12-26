using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SoraFlightLab.Evtol;
using UnityEngine;
using UnityEngine.UIElements;

namespace SoraFlightLab.Lab
{
    public sealed partial class LabApp
    {
        readonly List<AircraftDesign> undo = new List<AircraftDesign>(); AircraftDesign committed; float editedAt = -10;
        VisualElement editor, live, analysePage; float designTilt; Slider tiltSlider; Button[] loadButtons; Button undoButton;
        int section, part; Vector2 editorAt; ScrollView editorScroll;
        Label[] cards; Label bigMass, bigRange, bigLd; VisualElement warningBox; CorridorChart liveCorridor; static readonly List<string> Controls = new List<string> { "none", "aileron", "elevator", "rudder" };

        static readonly string[] ConfigNames = { "Multicopter", "Lift+cruise", "Tilt-rotor", "Tilt-wing" };
        static readonly string[] Sections = { "Aircraft", "Fuselage", "Wings", "Rotors", "Blades", "Thrust", "Power", "Mass", "Reference" };

        void BuildDesignPage(VisualElement p)
        {
            editor = Ui.Window(p, "Aircraft", "maker"); VisualElement m = Viewport(p);
            VisualElement bar = Ui.Box(m, "bar"); for (int i = 0; i < 4; i++) { int k = i; viewButtons[i] = Ui.Button(bar, ViewNames[i], () => SetView(k)); } viewButtons[3].AddToClassList("on");
            Ui.Box(bar, "bar-line"); BuildSheet(m);
            loadButtons = new[] { Ui.Button(bar, "Hover", () => SetLoads(false)), Ui.Button(bar, "Cruise", () => SetLoads(true)) }; tiltSlider = new Slider("Tilt", 0, 90); tiltSlider.RegisterValueChangedCallback(e => designTilt = e.newValue); bar.Add(tiltSlider);
            ForceLegend(m, 0); loadButtons[0].AddToClassList("on");

            ScrollView right = Scroll(Ui.Box(p, "card results")); live = right.contentContainer; Ui.Tag(live, "1", "Live results"); VisualElement big = Ui.Box(live, "bigs");
            Label Big(string k) { VisualElement b = Ui.Box(big, "big"); Label v = Ui.Text(b, "", "big-v"); Ui.Text(b, k, "big-k"); return v; }
            bigMass = Big("take-off mass, kg"); bigRange = Big("range, km"); bigLd = Big("cruise L/D");
            string[] keys = { "Centre of gravity (z, y)", "Disk loading", "Hover power", "Hover figure of merit", "Hover margin, one motor out", "Best-range speed", "Stall speed", "Maximum speed", "Energy per 30 km trip", "Static margin" };
            cards = new Label[keys.Length]; for (int i = 0; i < keys.Length; i++) cards[i] = Ui.Pair(live, keys[i]);
            liveCorridor = new CorridorChart(); live.Add(liveCorridor); warningBox = Ui.Box(live, "warnings");
        }

        /// Hover or cruise: which loads M shows, with the rotors tilted to match.
        void SetLoads(bool cruise) { cruiseLoads = cruise; loadButtons[0].EnableInClassList("on", !cruise); loadButtons[1].EnableInClassList("on", cruise); tiltSlider.value = cruise ? 90 : 0; }

        /// Every edit goes through here, so all of them can be undone. Quick steps of a digit count
        /// as one edit.
        void Edit(Action change, bool layout = false)
        {
            if (layout || Time.realtimeSinceStartup - editedAt > 0.8f) { undo.Add(committed); if (undo.Count > 60) undo.RemoveAt(0); }
            editedAt = layout ? -10 : Time.realtimeSinceStartup; change(); committed = DesignStore.Clone(Current); undoButton.SetEnabled(undo.Count > 0); Rebuild(); if (layout) RebuildDesigner();
        }

        void Undo()
        {
            if (undo.Count == 0) return; Current = undo[undo.Count - 1]; undo.RemoveAt(undo.Count - 1); editedAt = -10;
            committed = DesignStore.Clone(Current); Rebuild(); RebuildDesigner();
        }

        void SaveCurrent()
        {
            string id = DesignStore.MakeId(Current.name);
            if (id != Current.id && Store.DesignIds().Contains(id)) throw new ArgumentException("A design called " + id + " already exists. Choose another name.");
            Store.CopyReference(Current.id, id); Current.id = id; committed.id = id; Store.Save(Current); if (Analysis != null && !Busy) Store.SaveAnalysis(id, Analysis);
            RebuildDesigner(); Say("Saved to aircraft/" + id);
        }

        public void OpenSection(int s, int p = 0) { if (s == ReferenceTab) { if (section != s) p = flat < 3 ? flat : 1; if (flat != p) SetView(p, false); } section = s; part = p; editorAt = Vector2.zero; RebuildDesigner(); }

        void N(VisualElement g, string label, string unit, double v, Action<double> set, int whole, int decimals, double min = double.NegativeInfinity, double max = double.PositiveInfinity) => Ui.Number(g, label, unit, v, x => Edit(() => set(x)), whole, decimals, min, max);
        /// A roller without a label, for tables.
        void R(VisualElement row, double v, Action<double> set, int whole, int decimals, double min, double max = double.PositiveInfinity) { VisualElement c = Ui.Box(row, "cell"); c.Add(new Roller(v, x => Edit(() => set(x)), whole, decimals, min, max)); }
        static void Head(VisualElement g, params string[] names) { VisualElement r = Ui.Box(g, "table-row"); foreach (string n in names) Ui.Text(r, n, "cell cell-h"); }

        void RebuildDesigner()
        {
            if (editorScroll != null) editorAt = editorScroll.scrollOffset; editor.Clear(); thrustChart = null; AircraftDesign d = Current; List<string> ids = Store.DesignIds(); if (!ids.Contains(d.id)) ids.Insert(0, d.id);
            VisualElement file = Ui.Box(editor, "file"); var open = new DropdownField(ids, ids.IndexOf(d.id)); open.RegisterValueChangedCallback(_ => { int i = open.index; Try(() => Open(Store.Load(ids[i]))); }); open.AddToClassList("grow"); file.Add(open);
            var names = new List<string> { "New..." }; names.AddRange(ConfigNames); names.Add("NASA reference"); var make = new DropdownField(names, 0); make.style.width = 120; file.Add(make);
            make.RegisterValueChangedCallback(_ =>
            {
                int i = make.index; if (i <= 0) return; AircraftDesign n = i == names.Count - 1 ? DesignLibrary.NasaLiftCruise() : DesignLibrary.Create((Configuration)(i - 1));
                string stem = n.name; for (int k = 2; Store.DesignIds().Contains(DesignStore.MakeId(n.name)); k++) n.name = stem + " " + k; n.id = DesignStore.MakeId(n.name); Open(n);
            });
            Ui.Button(file, "Save", () => Try(SaveCurrent), "main"); undoButton = Ui.Button(file, "Undo", Undo); undoButton.SetEnabled(undo.Count > 0);
            Ui.Tabs(editor, Sections, section, i => OpenSection(i)); VisualElement sub = Ui.Box(editor, "fixed"); ScrollView s = editorScroll = Scroll(editor, "grow"); VisualElement g = s.contentContainer;
            switch (section)
            {
                case 0: AircraftSection(g, d); break;
                case 1: FuselageSection(g, d); break;
                case 2: WingSection(sub, g, d); break;
                case 6: PowerSection(g, d); break;
                case 7: MassSection(g, d); break;
                case ReferenceTab: ReferenceSection(sub, g); break;
                default: RotorSection(sub, g, d); break;
            }
            Vector2 at = editorAt; s.schedule.Execute(() => s.scrollOffset = at);
        }

        void AircraftSection(VisualElement p, AircraftDesign d)
        {
            VisualElement g = Ui.Group(p, "Identity", "one"); VisualElement f = Ui.Field(g, "name"); var name = new TextField { value = d.name, isDelayed = true }; name.RegisterValueChangedCallback(e => Edit(() => d.name = e.newValue)); f.Add(name);
            Ui.Choice(g, "configuration", new List<string>(ConfigNames), (int)d.configuration, i => Edit(() => d.configuration = (Configuration)i));
            g = Ui.Group(p, "Payload and weight"); N(g, "payload", "kg", d.payloadKg, v => d.payloadKg = v, 4, 0, 0); N(g, "payload longitudinal", "m", d.payloadZ, v => d.payloadZ = v, 1, 2);
            N(g, "fixed take-off mass", "kg", d.mtowOverrideKg, v => d.mtowOverrideKg = v, 5, 0, 0); Ui.Text(g, "Zero lets the mass follow from the parts. A fixed mass scales the empty weight to match.", "note");
            g = Ui.Group(p, "Landing gear"); N(g, "origin above ground", "m", d.gearHeight, v => d.gearHeight = v, 1, 2, 0.2); N(g, "half track", "m", d.gearHalfTrack, v => d.gearHalfTrack = v, 1, 2, 0.2); N(g, "half base", "m", d.gearHalfBase, v => d.gearHalfBase = v, 1, 2, 0.2);
        }

        void FuselageSection(VisualElement p, AircraftDesign d)
        {
            Fuselage q = d.fuselage; VisualElement g = Ui.Group(p, "Drag"); N(g, "extra drag area", "m²", q.extraDragArea, v => q.extraDragArea = v, 1, 2, 0); N(g, "form factor", "", q.formFactor, v => q.formFactor = v, 1, 2, 1);
            g = Ui.Group(p, "Cross sections, tail to nose (m)", "one"); Head(g, "station", "longitudinal", "width", "height", "centre height", "");
            for (int i = 0; i < q.stations.Count; i++)
            {
                FuselageStation s = q.stations[i]; int k = i; VisualElement r = Ui.Box(g, "table-row"); Ui.Text(r, (i + 1).ToString(), "cell cell-n");
                R(r, s.z, v => s.z = v, 2, 2, -99); R(r, s.width, v => s.width = v, 1, 2, 0.02); R(r, s.height, v => s.height = v, 1, 2, 0.02); R(r, s.yOffset, v => s.yOffset = v, 1, 2, -9); VisualElement b = Ui.Box(r, "cell row");
                if (k + 1 < q.stations.Count) Ui.Button(b, "+", () => Edit(() => { FuselageStation t = q.stations[k + 1]; q.stations.Insert(k + 1, new FuselageStation { z = (s.z + t.z) / 2, width = (s.width + t.width) / 2, height = (s.height + t.height) / 2, yOffset = (s.yOffset + t.yOffset) / 2 }); }, true), "tiny").tooltip = "Insert after";
                if (q.stations.Count > 2) Ui.Button(b, "-", () => Edit(() => q.stations.RemoveAt(k), true), "tiny").tooltip = "Remove";
            }
        }

        void WingSection(VisualElement sub, VisualElement p, AircraftDesign d)
        {
            part = Math.Min(part, d.wings.Count); var names = d.wings.ConvertAll(q => q.name); names.Add("+ Add"); void Add() => Edit(() => { d.wings.Add(new WingSurface { name = d.HasWing ? "Surface " + (d.wings.Count + 1) : "Wing", panels = { new WingPanel() } }); part = d.wings.Count - 1; }, true);
            Ui.Tabs(sub, names, part, i => { if (i == d.wings.Count) Add(); else OpenSection(2, i); }, "tabs sub"); if (part >= d.wings.Count) { Ui.Text(p, "This design has no wing. Use + Add to give it one.", "note"); return; }
            WingSurface w = d.wings[part]; int index = part; var foils = new List<string>(Airfoil.Names); VisualElement g = Ui.Group(p, "Root quarter chord");
            N(g, "lateral", "m", w.x, v => w.x = v, 2, 2); N(g, "vertical", "m", w.y, v => w.y = v, 1, 2); N(g, "longitudinal", "m", w.z, v => w.z = v, 2, 2); N(g, "incidence", "degrees", w.incidenceDeg, v => w.incidenceDeg = v, 2, 1, -15, 15);
            Ui.Check(g, "both sides", "mirrored left and right", w.mirrored, v => Edit(() => w.mirrored = v)); Ui.Check(g, "vertical", "a fin: panels go up", w.vertical, v => Edit(() => w.vertical = v)); Ui.Check(g, "tilts", "turns with the rotors", w.tilts, v => Edit(() => w.tilts = v));
            for (int i = 0; i < w.panels.Count; i++)
            {
                WingPanel q = w.panels[i]; int k = i; g = Ui.Group(p, "Panel " + (i + 1) + (w.panels.Count > 1 ? i == 0 ? ", root" : i == w.panels.Count - 1 ? ", tip" : "" : ""));
                N(g, "span, one side", "m", q.span, v => q.span = v, 2, 2, 0.05); N(g, "root chord", "m", q.rootChord, v => q.rootChord = v, 1, 2, 0.05); N(g, "tip chord", "m", q.tipChord, v => q.tipChord = v, 1, 2, 0.05);
                N(g, "sweep", "degrees", q.sweepDeg, v => q.sweepDeg = v, 2, 1, -45, 60); N(g, "dihedral", "degrees", q.dihedralDeg, v => q.dihedralDeg = v, 2, 1, -45, 45); N(g, "root twist", "degrees", q.twistRootDeg, v => q.twistRootDeg = v, 2, 1, -20, 20); N(g, "tip twist", "degrees", q.twistTipDeg, v => q.twistTipDeg = v, 2, 1, -20, 20);
                Ui.Choice(g, "airfoil", foils, foils.IndexOf(q.airfoil), j => Edit(() => q.airfoil = foils[j])); Ui.Choice(g, "control surface", Controls, Math.Max(0, Controls.IndexOf(q.control)), j => Edit(() => q.control = j == 0 ? "" : Controls[j])); N(g, "control chord", "share of chord", q.flapChord, v => q.flapChord = v, 1, 2, 0.05, 0.6);
                if (w.panels.Count > 1) Ui.Button(g, "Remove panel", () => Edit(() => w.panels.RemoveAt(k), true));
            }
            VisualElement b = Ui.Box(p, "wrap"); Ui.Button(b, "Add panel", () => Edit(() => { WingPanel l = w.panels[w.panels.Count - 1]; w.panels.Add(new WingPanel { span = l.span / 2, rootChord = l.tipChord, tipChord = l.tipChord * 0.8, airfoil = l.airfoil, dihedralDeg = l.dihedralDeg, sweepDeg = l.sweepDeg, twistRootDeg = l.twistTipDeg, twistTipDeg = l.twistTipDeg }); }, true));
            Ui.Button(b, "Remove surface", () => Edit(() => { d.wings.RemoveAt(index); part = 0; }, true));
        }

        static string FreeRotorName(AircraftDesign d) { int i = d.rotors.Count + 1; while (d.rotors.Exists(r => r.name == "Rotor" + i)) i++; return "Rotor" + i; }

        void AddRotor(AircraftDesign d) => Edit(() =>
        {
            RotorDef n = d.rotors.Count > 0 ? DesignStore.Clone(d).rotors[Math.Min(part, d.rotors.Count - 1)] : new RotorDef(); string from = n.name; n.name = FreeRotorName(d); n.x = -n.x; n.spin = -n.spin; d.rotors.Add(n); part = d.rotors.Count - 1;
            Motor m = d.powertrain.motors.Find(q => q.rotor == from); d.powertrain.motors.Add(new Motor { rotor = n.name, maxPowerKw = m?.maxPowerKw ?? 100, efficiency = m?.efficiency ?? 0.93 });
        }, true);

        void RotorSection(VisualElement sub, VisualElement p, AircraftDesign d)
        {
            part = Math.Max(0, Math.Min(part, d.rotors.Count - 1)); var names = d.rotors.ConvertAll(q => q.name); names.Add("+ Add"); Ui.Tabs(sub, names, part, i => { if (i == d.rotors.Count) AddRotor(d); else OpenSection(section, i); }, "tabs sub"); if (d.rotors.Count == 0) return;
            RotorDef r = d.rotors[part]; int index = part; var foils = new List<string>(Airfoil.Names); VisualElement g;
            if (section == 3)
            {
                g = Ui.Group(p, "Hub location"); N(g, "lateral", "m", r.x, v => r.x = v, 2, 2); N(g, "vertical", "m", r.y, v => r.y = v, 1, 2); N(g, "longitudinal", "m", r.z, v => r.z = v, 2, 2); N(g, "thrust axis tilt", "0 up, 90 fwd", r.tiltDeg, v => r.tiltDeg = v, 3, 0, -30, 100);
                Ui.Check(g, "tilting", "turns forward for cruise", r.tilting, v => Edit(() => r.tilting = v)); N(g, "tilt rate", "deg/s", r.tiltRateDegPerSec, v => r.tiltRateDegPerSec = v, 2, 1, 0.5);
                g = Ui.Group(p, "Rotor"); N(g, "radius", "m", r.radius, v => r.radius = v, 1, 2, 0.1, 9.99); N(g, "blades", "", r.blades, v => r.blades = (int)Math.Round(v), 2, 0, 1, 12); N(g, "maximum speed", "rpm", r.maxRpm, v => r.maxRpm = v, 4, 0, 10); N(g, "cruise speed", "rpm", r.cruiseRpm, v => r.cruiseRpm = v, 4, 0, 10);
                Ui.Choice(g, "spin", new List<string> { "+1", "-1" }, r.spin == 1 ? 0 : 1, i => Edit(() => r.spin = i == 0 ? 1 : -1)); Ui.Check(g, "variable pitch", "constant speed", r.variablePitch, v => Edit(() => r.variablePitch = v)); N(g, "fixed pitch, 75 % r", "degrees", r.collectiveDeg, v => r.collectiveDeg = v, 2, 1, -5, 45); N(g, "root cutout", "r / R", r.rootCutout, v => r.rootCutout = v, 1, 2, 0.05, 0.6);
                Motor m = d.MotorFor(r); if (m != null) { N(g, "motor power", "kW", m.maxPowerKw, v => m.maxPowerKw = v, 3, 1, 0.1); N(g, "motor efficiency", "", m.efficiency, v => m.efficiency = v, 1, 2, 0.5, 1); }
            }
            else if (section == 4)
            {
                g = Ui.Group(p, "Blade stations", "one"); Ui.Choice(g, "airfoil", foils, foils.IndexOf(r.airfoil), i => Edit(() => r.airfoil = foils[i])); Head(g, "r / R", "chord (m)", "twist (degrees)", "");
                for (int i = 0; i < r.stations.Count; i++)
                {
                    BladeStation s = r.stations[i]; int k = i; VisualElement row = Ui.Box(g, "table-row"); double low = i > 0 ? r.stations[i - 1].r + 0.01 : 0, high = i + 1 < r.stations.Count ? r.stations[i + 1].r - 0.01 : 1;
                    R(row, s.r, v => s.r = v, 1, 2, low, high); R(row, s.chord, v => s.chord = v, 1, 3, 0.005); R(row, s.twistDeg, v => s.twistDeg = v, 2, 1, -40, 60); VisualElement b = Ui.Box(row, "cell row");
                    if (k + 1 < r.stations.Count) Ui.Button(b, "+", () => Edit(() => { BladeStation t = r.stations[k + 1]; r.stations.Insert(k + 1, new BladeStation { r = (s.r + t.r) / 2, chord = (s.chord + t.chord) / 2, twistDeg = (s.twistDeg + t.twistDeg) / 2 }); }, true), "tiny").tooltip = "Insert after";
                    if (r.stations.Count > 2) Ui.Button(b, "-", () => Edit(() => r.stations.RemoveAt(k), true), "tiny").tooltip = "Remove";
                }
                VisualElement two = Ui.Box(p, "wrap"); chordChart = new LineChart(); twistChart = new LineChart(); chordChart.AddToClassList("half"); twistChart.AddToClassList("half"); two.Add(chordChart); two.Add(twistChart); DrawBlade();
            }
            else
            {
                thrustChart = new LineChart { endNames = true }; thrustChart.AddToClassList("tall"); p.Add(thrustChart); g = Ui.Group(p, "Point to check"); N2(g, "altitude", "m", pointAlt, v => pointAlt = v, 4, 0, 0, 6000); N2(g, "airspeed", "m/s", pointSpeed, v => pointSpeed = v, 3, 0, 0, 120); thrustAnswer = Ui.Text(g, "", "answer");
                Ui.Text(p, r.IsPropulsor ? "Thrust along the direction of flight, at maximum rotor speed or full motor power, whichever limits first. One line per altitude." : "Thrust with the air crossing the disc edge-on, as in slow forward flight, at maximum rotor speed or full motor power, whichever limits first. One line per altitude.", "note"); thrustFor = -1;
            }
            VisualElement foot = Ui.Box(p, "wrap"); Ui.Button(foot, "Copy to similar rotors", () => Edit(() =>
            {
                foreach (RotorDef o in d.rotors)
                {
                    if (o == r || o.IsLifter != r.IsLifter || o.tilting != r.tilting) continue;
                    o.radius = r.radius; o.blades = r.blades; o.maxRpm = r.maxRpm; o.cruiseRpm = r.cruiseRpm; o.collectiveDeg = r.collectiveDeg; o.variablePitch = r.variablePitch; o.airfoil = r.airfoil; o.rootCutout = r.rootCutout;
                    o.stations = r.stations.ConvertAll(s => new BladeStation { r = s.r, chord = s.chord, twistDeg = s.twistDeg });
                }
            }, true)).tooltip = "Size, speed and blades go to every rotor of the same kind";
            if (d.rotors.Count > 1) Ui.Button(foot, "Remove rotor", () => Edit(() => { d.powertrain.motors.RemoveAll(m => m.rotor == r.name); d.rotors.RemoveAt(index); part = 0; }, true));
        }

        void PowerSection(VisualElement p, AircraftDesign d)
        {
            Powertrain t = d.powertrain; VisualElement g = Ui.Group(p, "Battery"); N(g, "mass", "kg", t.batteryMassKg, v => t.batteryMassKg = v, 4, 0, 1); N(g, "specific energy", "Wh/kg", t.specificEnergyWhKg, v => t.specificEnergyWhKg = v, 3, 0, 10); N(g, "usable share", "0 to 1", t.usableFraction, v => t.usableFraction = v, 1, 2, 0.05, 1);
            N(g, "peak power", "W/kg", t.maxSpecificPowerWKg, v => t.maxSpecificPowerWKg = v, 4, 0, 10); N(g, "longitudinal", "m", t.batteryZ, v => t.batteryZ = v, 2, 2); N(g, "vertical", "m", t.batteryY, v => t.batteryY = v, 1, 2);
            g = Ui.Group(p, "Motor power"); foreach (Motor m in t.motors) { Motor q = m; N(g, q.rotor, "kW", q.maxPowerKw, v => q.maxPowerKw = v, 3, 1, 0.1); }
        }

        void MassSection(VisualElement p, AircraftDesign d)
        {
            VisualElement g = Ui.Group(p, "Fixed masses", "one"); Head(g, "item", "mass (kg)", "lateral (m)", "vertical (m)", "longitudinal (m)", "");
            for (int i = 0; i < d.masses.Count; i++)
            {
                MassItem m = d.masses[i]; int k = i; VisualElement r = Ui.Box(g, "table-row"), n = Ui.Box(r, "cell"); var f = new TextField { value = m.name, isDelayed = true }; f.RegisterValueChangedCallback(e => Edit(() => m.name = e.newValue)); n.Add(f);
                R(r, m.kg, v => m.kg = v, 4, 0, 0); R(r, m.x, v => m.x = v, 1, 2, -9); R(r, m.y, v => m.y = v, 1, 2, -9); R(r, m.z, v => m.z = v, 1, 2, -9); Ui.Button(Ui.Box(r, "cell"), "-", () => Edit(() => d.masses.RemoveAt(k), true), "tiny").tooltip = "Remove";
            }
            Ui.Button(p, "Add mass", () => Edit(() => d.masses.Add(new MassItem { name = "Item " + (d.masses.Count + 1), kg = 10 }), true)); Ui.Text(p, "Structure, motors, battery and payload are worked out from the other pages. The full breakdown is under Analyse.", "note");
        }

        // ---- blade and thrust curves ----------------------------------------------------------

        LineChart chordChart, twistChart, thrustChart; Label thrustAnswer; double pointAlt, pointSpeed; int thrustFor = -1; double thrustAlt = -1, thrustSpeed = -1;
        sealed class ThrustCurves { public int version; public double alt, speed, thrust, power, rpm; public List<double> x = new List<double>(); public List<List<double>> y = new List<List<double>>(); }
        Task<ThrustCurves> thrusting; static readonly double[] Altitudes = { 0, 1000, 2000, 3000, 4000, 5000 };

        /// A roller that only drives a read-out, not the design.
        static void N2(VisualElement g, string label, string unit, double v, Action<double> set, int whole, int decimals, double min, double max) => Ui.Number(g, label, unit, v, set, whole, decimals, min, max);

        void DrawBlade()
        {
            RotorDef r = Current.rotors[part]; var x = new List<double>(); var c = new List<double>(); var t = new List<double>();
            for (int i = 0; i <= 30; i++) { double q = r.rootCutout + (1 - r.rootCutout) * i / 30; r.Section(q, out double ch, out double tw); x.Add(q); c.Add(ch * 1000); t.Add(tw + (r.variablePitch ? 0 : r.collectiveDeg)); }
            chordChart.Set("r / R", "Chord (mm)", true, ("Chord", x, c, Palette.Accent)); twistChart.Set("r / R", r.variablePitch ? "Twist (deg)" : "Pitch (deg)", false, ("Twist", x, t, Palette.Accent));
        }

        void UpdateDesigner()
        {
            if (Page != LabPage.Design || Current == null || Current.rotors.Count == 0) return;
            if (section == 4 && dirtyAt >= 0 && chordChart?.panel != null) DrawBlade(); if (section != 5 || thrustChart == null) return;
            if (thrusting != null && thrusting.IsCompleted)
            {
                Task<ThrustCurves> done = thrusting; thrusting = null; if (done.Status != TaskStatus.RanToCompletion) { Say(done.Exception.GetBaseException().Message, true); return; }
                ThrustCurves q = done.Result; if (q.version == version)
                {
                    var lines = new (string, IList<double>, IList<double>, Color)[Altitudes.Length]; for (int i = 0; i < lines.Length; i++) lines[i] = (Altitudes[i].ToString("0") + " m", q.x, q.y[i], Palette.Altitude((float)i / (lines.Length - 1)));
                    thrustChart.Mark(q.speed, q.thrust); thrustChart.Set("Airspeed (m/s)", Current.rotors[part].name + ": greatest thrust (N) against airspeed, by altitude", true, lines);
                    thrustAnswer.text = q.thrust.ToString("N0") + " N   at " + q.power.ToString("F1") + " kW, " + q.rpm.ToString("F0") + " rpm";
                }
            }
            if (thrusting != null || Current.Validate().Count > 0 || thrustFor == version * 64 + part && thrustAlt == pointAlt && thrustSpeed == pointSpeed) return;
            thrustFor = version * 64 + part; thrustAlt = pointAlt; thrustSpeed = pointSpeed; RotorDef r = DesignStore.Clone(Current).rotors[part]; var m = new Motor { maxPowerKw = Current.MotorFor(r).maxPowerKw, efficiency = Current.MotorFor(r).efficiency }; int v = version; double alt = pointAlt, at = pointSpeed;
            thrusting = Task.Run(() =>
            {
                var u = new RotorUnit(r, m, 12, 8); var o = new ThrustCurves { version = v, alt = alt, speed = at }; double top = r.IsPropulsor ? 100 : 40;
                RotorUnit.Point P(double h, double s) => u.Limit(false, r.IsPropulsor ? s : 0, r.IsPropulsor ? 0 : s, Atmosphere.Density(h), Atmosphere.SpeedOfSound(h));
                for (int i = 0; i <= 10; i++) o.x.Add(top * i / 10); foreach (double h in Altitudes) { var y = new List<double>(); foreach (double s in o.x) y.Add(Math.Max(P(h, s).loads.thrust, 0)); o.y.Add(y); }
                RotorUnit.Point p = P(alt, at); o.thrust = p.loads.thrust; o.power = p.loads.power / 1000; o.rpm = p.omega * 30 / Math.PI; return o;
            });
        }

        // ---- results ------------------------------------------------------------------------

        void BuildAnalysePage(VisualElement p) { p.AddToClassList("sheet"); analysePage = Scroll(p, "sheet-scroll").contentContainer; }

        static string F(double v, string f, string unit) => Num.Finite(v) ? v.ToString(f) + unit : "none";

        void ShowAnalysis()
        {
            AnalysisResult a = Analysis; warningBox.Clear(); analysePage.Clear(); Ui.Tag(analysePage, "2", "Analysis"); Ui.Text(analysePage, Current.name, "headline");
            if (a == null) { foreach (Label l in cards) l.text = "-"; bigMass.text = bigRange.text = bigLd.text = "-"; Ui.Text(analysePage, "Fix the problem shown above to see results.", "muted"); return; }
            bool wing = a.stallSpeed > 0; bigMass.text = a.mtowKg.ToString("N0"); bigRange.text = a.rangeKm.ToString("F0"); bigLd.text = a.canCruise ? a.cruiseLD.ToString("F1") : "-";
            string[] v = { F(a.cgZ, "F2", ", ") + F(a.cgY, "F2", " m"), F(a.diskLoading, "F0", " N/m²"), F(a.hoverPowerKw, "F0", " kW"), F(a.hoverFigureOfMerit, "F2", ""), F(100 * a.oneMotorOutMargin, "F0", " %"), a.canCruise ? F(a.cruiseSpeed, "F0", " m/s") : "none",
                wing ? F(a.stallSpeed, "F1", " m/s") : "no wing", F(a.maxSpeed, "F0", " m/s"), F(a.energyPerTripKwh, "F1", " kWh"), wing ? F(100 * a.staticMargin, "F0", " % chord") : "no wing" };
            for (int i = 0; i < cards.Length; i++) cards[i].text = v[i];
            cards[4].style.color = a.oneMotorOutMargin < 0 ? Palette.Bad : a.oneMotorOutMargin < 0.05 ? Palette.Warn : Palette.Good;
            liveCorridor.Set(a); foreach (string w in a.warnings) Ui.Text(warningBox, w, "warn");

            VisualElement grid = Ui.Box(analysePage, "wrap"); T Chart<T>(string title, T c) where T : Plot { VisualElement w = Ui.Window(grid, title, "tile"); c.AddToClassList("tile-plot"); w.Add(c); return c; }
            Chart("Power required", new LineChart()).Set("Airspeed (m/s)", "Electric power in level flight (kW)", true, ("Power", a.sweepSpeed, a.sweepPowerKw, Palette.Accent));
            Chart("Transition corridor", new CorridorChart()).Set(a);
            if (wing)
            {
                Chart("Span loading", new LineChart()).Set("Span position (m)", "Lift per metre of span at cruise (N/m)", true, ("Lift", a.liftY, a.liftLoad, Palette.Accent));
                Chart("Section lift", new LineChart()).Set("Span position (m)", "Section lift coefficient at cruise", true, ("cl", a.liftY, a.liftCl, Palette.Accent));
            }
            VisualElement card = Ui.Box(analysePage, "card pad"); Ui.Text(card, "Rotors in hover", "h"); VisualElement head = Ui.Box(card, "th");
            string[] h = { "Rotor", "Thrust (N)", "Torque (Nm)", "Power (kW)", "rpm", "Pitch (deg)", "Figure of merit", "Max thrust (N)", "Tip Mach" };
            for (int i = 0; i < h.Length; i++) Cell(head, h[i], i == 0);
            foreach (RotorResult r in a.rotors)
            {
                VisualElement t = Ui.Box(card, "tr"); Cell(t, r.name, true);
                foreach (string s in new[] { r.hoverThrustN.ToString("F0"), r.hoverTorqueNm.ToString("F0"), r.hoverPowerKw.ToString("F1"), r.hoverRpm.ToString("F0"), r.collectiveDeg.ToString("F1"), r.figureOfMerit.ToString("F2"), r.maxThrustN.ToString("F0"), r.tipMach.ToString("F2") }) Cell(t, s, false);
            }
            VisualElement two = Ui.Box(analysePage, "wrap");
            if (wing)
            {
                VisualElement c1 = Ui.Box(two, "card pad column"); Ui.Text(c1, "Stability derivatives (per radian)", "h");
                (string, double)[] dv = { ("CL alpha", a.clAlpha), ("Cm alpha", a.cmAlpha), ("Cl beta", a.clBeta), ("Cn beta", a.cnBeta), ("Cl p", a.clP), ("Cm q", a.cmQ), ("Cn r", a.cnR), ("Span efficiency", a.spanEfficiency), ("Airframe L/D", a.wingLD) };
                foreach ((string k, double x) in dv) Ui.Pair(c1, k, x.ToString("F3"));
            }
            VisualElement c2 = Ui.Box(two, "card pad column"); Ui.Text(c2, "Mass and inertia", "h"); foreach (MassEntry e in new MassModel(Current).entries) Ui.Pair(c2, e.name, e.kg.ToString("F0") + " kg");
            Ui.Pair(c2, "Pitch inertia", a.ixx.ToString("F0") + " kg m²"); Ui.Pair(c2, "Yaw inertia", a.iyy.ToString("F0") + " kg m²"); Ui.Pair(c2, "Roll inertia", a.izz.ToString("F0") + " kg m²");
        }

        static Label Cell(VisualElement row, string text, bool name) { Label l = Ui.Text(row, text, "td"); if (name) l.AddToClassList("name"); return l; }
    }
}
