using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using SoraFlightLab.Evtol;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace SoraFlightLab.Lab
{
    public sealed partial class LabApp
    {
        /// Controls that exist once on the heliport page and once on the Tokyo page.
        sealed class FlightUi
        {
            public VisualElement mission, result; public Label speed, height, power, note, eventsText; public Label[] hud; public LineChart altitude, speeds, watts, use, tilt; public Button[] modes; public Button play; public List<string> logs = new List<string>(); public int tab;
        }

        readonly FlightUi[] fui = new FlightUi[2]; FlightUi U => fui[inCity ? 1 : 0];
        /// The city twice: on flat ground for the wind solver, and standing on the terrain.
        CityData cityFlat, cityData; CityModel flatModel; CityTiles tiles; readonly CityModel[] cities = new CityModel[2];
        UrbanWindField field; Task<UrbanWindField> solving; double fieldDir = double.NaN; bool inCity; int vertiport; GroundGrid missionGround;
        readonly WindSettings[] winds = { new WindSettings { speed = 0, buildings = false }, new WindSettings { speed = 6 } };
        readonly FailureEvent failure = new FailureEvent(); int seed = 1, cameraMode, rate = 1; bool showWind; float replanAt = -1;
        Action whenWindReady; Scenario scenario; FlightSession flight; Task fastRun; bool paused = true; double owed; float chartAt;
        List<FlightSample> replay; List<LoadState> replayLoads; double replayTime; double leverLift = 0.625, leverTilt; Vector3 cgOffset;

        public FlightSession Session => flight; public bool Replaying => replay != null; public bool WindReady => field != null && solving == null;
        public Scenario ActiveScenario => scenario; public CityData City => cityData;

        long cityStamp;

        void LoadCity()
        {
            cityStamp = Store.CityStamp();
            tiles = null; try { tiles = Store.LoadCityTiles(); cityFlat = tiles != null ? tiles.District() : Store.LoadCity(); }
            catch (Exception e) when (e is FormatException || e is System.IO.IOException) { UnityEngine.Debug.LogError("City not loaded, using the synthetic one: " + e.Message); tiles = null; cityFlat = CityModel.Synthetic(); }
            flatModel = new CityModel(cityFlat);
        }

        /// Stands the city on the ground of a site. Only a tiled one reaches the heliport.
        void PlaceCity(int s, double lat, double lon)
        {
            if (s == 1 && cityData == null) { cityData = cityFlat.OnGround(grounds[1]); if (tiles == null) { cities[1] = new CityModel(cityData, grounds[1]); cityView.Build(cityData, grounds[1]); } }
            if (tiles != null && cities[s] == null) cities[s] = new CityModel(tiles, lat, lon, grounds[s], s == 1 ? cityData : null);
            cityView.Follow(tiles, lat, lon, grounds[s], world, cities[s]);
        }

        /// Takes up a city exported since the last one was loaded.
        void FreshCity()
        {
            if (study != null || fastRun != null || solving != null || Store.CityStamp() == cityStamp) return;
            StopFlight(); LoadCity(); vertiport = 0; field = null; fieldDir = double.NaN; cityData = null; cities[0] = cities[1] = null; grounds[1] = null; site = -1; BuildMission(true);
        }

        /// The study flies in the city from a page that shows the heliport.
        void NeedCity() { int here = site; FreshCity(); if (cities[1] == null) MoveTo(1); MoveTo(here); }

        static readonly string[] MissionTabs = { "Wind", "Failure", "Replay", "Controls" };

        void BuildFlightPage(VisualElement p, bool tokyo)
        {
            var u = fui[tokyo ? 1 : 0] = new FlightUi(); u.mission = Ui.Window(p, tokyo ? "Tokyo rooftop mission" : "Heliport mission", "mission"); BuildMission(tokyo);

            VisualElement m = Viewport(p), hud = Ui.Box(m, "card hud"); hud.pickingMode = PickingMode.Ignore; VisualElement big = Ui.Box(hud, "bigs");
            Label Big(string k) { VisualElement b = Ui.Box(big, "big"); Label v = Ui.Text(b, "0", "big-v"); Ui.Text(b, k, "big-k"); return v; }
            u.speed = Big("airspeed, m/s"); u.height = Big("above pad, m"); u.power = Big("power, kW");
            string[] keys = { "Phase", "Time", "Ground speed", "Climb", "Pitch / roll", "Tilt", "Wind here", "Control range used" }; VisualElement g = Ui.Box(hud, "hud-grid"); u.hud = new Label[keys.Length]; for (int i = 0; i < keys.Length; i++) u.hud[i] = Ui.Pair(g, keys[i]);
            ForceLegend(m, tokyo ? 3 : 2);

            VisualElement bar = Ui.Box(m, "bar"); u.play = Ui.Button(bar, "Fly", TogglePlay, "main"); Ui.Button(bar, "Reset", () => EnterFlight(inCity)); Ui.Button(bar, "Run to end", RunFast); Ui.Box(bar, "bar-line");
            u.modes = new Button[3]; string[] mn = { "Autopilot", "Fly-by-wire", "Direct" }; for (int i = 0; i < 3; i++) { var q = (ControlMode)i; u.modes[i] = Ui.Button(bar, mn[i], () => SetMode(q)); }
            Ui.Box(bar, "bar-line"); var times = new List<string> { "1x", "2x", "5x", "10x" }; int[] rates = { 1, 2, 5, 10 }; var speed = new DropdownField(times, 0); speed.RegisterValueChangedCallback(_ => rate = rates[speed.index]); bar.Add(speed);
            var cam = new DropdownField(new List<string> { "Chase", "Orbit", "Landing pad", "Landing area" }, 0); cam.RegisterValueChangedCallback(_ => cameraMode = cam.index); bar.Add(cam);

            ScrollView right = Scroll(Ui.Window(p, "Recording", "recording"), "grow"); u.result = Ui.Box(right, "fixed");
            LineChart C() { var c = new LineChart { scrub = Scrub }; right.Add(c); return c; }
            u.altitude = C(); u.speeds = C(); u.watts = C(); u.use = C(); u.tilt = C(); u.eventsText = Ui.Text(right, "", "note");
        }

        void BuildMission(bool tokyo)
        {
            FlightUi u = fui[tokyo ? 1 : 0]; WindSettings w = winds[tokyo ? 1 : 0]; u.mission.Clear(); Ui.Tabs(u.mission, MissionTabs, u.tab, i => { u.tab = i; BuildMission(tokyo); }); ScrollView s = Scroll(u.mission, "grow"); VisualElement g;
            if (u.tab == 0)
            {
                u.note = Ui.Text(s, tokyo ? "From Toyosu to Ichigaya, 7 km. " + cityFlat.name + ". Source: " + cityFlat.source + (tiles != null ? "." : ". Buildings cover " + (2 * cityFlat.halfSize / 1000).ToString("0.#") + " km around the landing point.") + " Choose the Landing area camera to look around the pad from the start." : "Tokyo Heliport. Take off, transition, a 12 km circuit and a landing on the next pad.", "note");
                if (tokyo) { g = Ui.Group(s, "Landing pad", "one"); Ui.Choice(g, "pad", cityFlat.vertiports.ConvertAll(v => v.name + ", " + v.y.ToString("0") + " m up"), vertiport, i => { vertiport = i; EnterFlight(true); }); }
                g = Ui.Group(s, "Wind", "one"); Ui.Number(g, "speed at 10 m", "m/s", w.speed, v => { w.speed = v; Replan(); }, 2, 1, 0, 25); Ui.Number(g, "from", "degrees, 315 is NW", w.fromDeg, v => { w.fromDeg = v; Replan(); }, 3, 0, 0, 360); Ui.Number(g, "turbulence", "intensity", w.turbulence, v => { w.turbulence = v; Replan(); }, 1, 2, 0, 0.6); Ui.Number(g, "gust seed", "", seed, v => { seed = (int)v; Replan(); }, 3, 0, 0, 999);
                if (tokyo) { Ui.Check(g, "around buildings", "gusts, wakes and corner jets", w.buildings, v => { w.buildings = v; EnterFlight(true); }); Ui.Check(g, "show wind", "arrows at pad height", showWind, v => { showWind = v; DrawWind(); }); }
                TimeOfDay.TimeOfDaySystem sky = TimeOfDay.TimeOfDaySystem.Active; if (sky != null) { g = Ui.Group(s, "Haze", "one"); Ui.Number(g, "visibility", "km", sky.visibilityKm, v => sky.SetVisibility((float)v), 3, 0, 1, 200); }
            }
            else if (u.tab == 1)
            {
                g = Ui.Group(s, "Planned failure", "one"); Ui.Choice(g, "failure", new List<string> { "None", "Motor out", "Power loss", "Tilt jam", "GNSS loss", "Airspeed loss" }, (int)failure.kind, i => { failure.kind = (FailureKind)i; EnterFlight(tokyo); });
                Ui.Choice(g, "when", new List<string> { "At a time", "In transition", "On approach" }, (int)failure.trigger, i => { failure.trigger = (FailureTrigger)i; failure.at = i == 1 ? 0.6 : 30; EnterFlight(tokyo); BuildMission(tokyo); });
                int t = (int)failure.trigger; Ui.Number(g, AtLabel[t], AtUnit[t], failure.at, v => { failure.at = v; Replan(); }, t == 1 ? 1 : 3, t == 1 ? 2 : 0, 0, t == 1 ? 1 : 999);
                g = Ui.Group(s, "Fail something now", "wrap"); foreach (FailureKind k in Enum.GetValues(typeof(FailureKind))) { FailureKind q = k; if (k != FailureKind.None) Ui.Button(g, Words(k), () => { if (flight != null && !flight.done && fastRun == null && !paused) flight.Trigger(new FailureEvent { kind = q }); else Say("Start a flight first."); }); }
            }
            else if (u.tab == 2)
            {
                g = Ui.Group(s, "Recorded flights of this design", "one"); if (u.logs.Count == 0) Ui.Text(g, "None yet. Every finished flight is kept here.", "note");
                for (int i = u.logs.Count - 1; i >= 0; i--) { string file = u.logs[i]; Ui.Button(g, System.IO.Path.GetFileNameWithoutExtension(file), () => Try(() => StartReplay(DesignStore.LoadFlight(file))), "file-row"); }
            }
            else
            {
                g = Ui.Group(s, "Keyboard", "one"); foreach ((string k, string v) in new[] { ("W  S", "speed; nose down, up in direct control"), ("A  D", "roll"), ("Q  E", "yaw"), ("R  F", "climb, or lift in direct control"), ("T  G", "tilt or push in direct control"), ("M", "forces") }) Ui.Pair(g, k, v);
                g = Ui.Group(s, "Gamepad or joystick", "one"); foreach ((string k, string v) in new[] { ("Left stick", "pitch and roll"), ("Right stick", "climb and yaw"), ("Triggers", "tilt or push") }) Ui.Pair(g, k, v);
                Ui.Text(s, "Moving a stick takes over from the autopilot.", "note");
            }
        }

        static readonly string[] AtLabel = { "at", "airspeed", "height above pad" }, AtUnit = { "s", "share of wing-borne speed", "m" };
        static string Words(FailureKind k) => k == FailureKind.MotorOut ? "Motor out" : k == FailureKind.PowerLoss ? "Power loss" : k == FailureKind.TiltJam ? "Tilt jam" : k == FailureKind.GnssLoss ? "GNSS loss" : "Airspeed loss";

        void StopFlight() { whenWindReady = null; flight = null; replay = null; replayLoads = null; paused = true; replanAt = -1; }

        /// Digits turn quickly; the mission is set up again when they rest.
        void Replan() { StopFlight(); replanAt = Time.realtimeSinceStartup + 0.3f; }

        /// Puts the aircraft on the start pad, ready to fly.
        void EnterFlight(bool tokyo)
        {
            inCity = tokyo; StopFlight(); if (Current == null || Page != (tokyo ? LabPage.Tokyo : LabPage.Flight)) return;
            WindSettings w = winds[tokyo ? 1 : 0]; scenario = tokyo ? Scenario.Rooftop(cities[1], w.speed, w.fromDeg, vertiport, grounds[1], CityStart) : Scenario.Circuit(grounds[0], cities[0]); scenario.wind = w; scenario = scenario.Clone(); missionGround = scenario.PlacePads(Ground);
            if (failure.kind != FailureKind.None) scenario.failures.Add(new FailureEvent { kind = failure.kind, trigger = failure.trigger, at = failure.at });
            cityView.Mark(scenario); if (tokyo && w.buildings && fieldDir != w.fromDeg && solving == null) { double from = w.fromDeg, sh = w.shearExponent; CityModel c = flatModel; solving = Task.Run(() => new UrbanWindField(c, from, sh)); fieldDir = from; }
            NewSession(); ListLogs(); DrawWind(); ShowFlight();
        }

        void NewSession()
        {
            flight = null; if (Current.Validate().Count > 0) return;
            Try(() =>
            {
                var model = new AircraftModel(DesignStore.Clone(Current), AircraftModel.FlightStations, 8); double v = Analysis != null && Analysis.canCruise ? Analysis.stallSpeed > 0 ? Math.Max(1.4 * Analysis.stallSpeed, Math.Min(Analysis.cruiseSpeed, 0.9 * Analysis.maxSpeed)) : 0.65 * Analysis.maxSpeed : 25;
                cgOffset = model.mass.cg.ToVector3(); flight = new FlightSession(model, scenario, new FlightEnvironment(scenario.wind, cities[inCity ? 1 : 0], inCity ? field : null, seed, missionGround), v, seed) { recordLoads = true }; leverLift = 0.625; leverTilt = 0; owed = 0;
            });
        }

        void ListLogs()
        {
            U.logs = Store.Flights(Current.id); if (U.tab == 2) BuildMission(inCity);
        }

        /// A flight in the city starts only with its wind field; the request is kept until then.
        bool Waits(Action a)
        {
            if (!inCity || replay != null || !scenario.wind.buildings || scenario.wind.speed <= 0 || WindReady) return false;
            whenWindReady = a; Say("Solving the wind around the buildings, then flying..."); return true;
        }

        public void TogglePlay()
        {
            if (fastRun != null || Waits(TogglePlay)) return;
            if (replay != null) { if (replayTime >= replay[replay.Count - 1].t) replayTime = 0; paused = !paused; return; }
            if (flight != null && flight.samples.Count == 0) NewSession(); // picks up the finished analysis and wind field
            if (flight != null && !flight.done) paused = !paused;
        }

        public void RunFast()
        {
            if (fastRun != null || flight == null || flight.done || replay != null) return;
            if (Waits(RunFast)) return;
            if (flight.samples.Count == 0) NewSession(); if (flight.mode != ControlMode.Autopilot) flight.SetMode(ControlMode.Autopilot);
            FlightSession s = flight; paused = true; Say("Flying..."); fastRun = Task.Run(() => s.RunToEnd());
        }

        public void SetMode(ControlMode m)
        {
            if (flight == null || flight.done || fastRun != null || replay != null) return;
            if (m == ControlMode.Direct && flight.mode != ControlMode.Direct)
            {
                // Levers start where the controller left them.
                double t = 0; for (int i = 0; i < flight.sim.thrust.Length; i++) if (flight.sim.model.rotors[i].def.IsLifter) t += flight.sim.thrust[i];
                leverLift = flight.sim.onGround ? 0 : Num.Clamp(t / flight.sim.model.Weight / 1.6, 0, 1); leverTilt = flight.sim.model.design.rotors.Exists(r => r.tilting) ? flight.sim.WingTilt() : 0;
            }
            flight.SetMode(m);
        }

        PilotInput ReadPilot(float dt, out bool moved)
        {
            double pitch = 0, roll = 0, yaw = 0, climb = 0, aux = 0; Keyboard k = Keyboard.current;
            if (k != null && !Typing)
            {
                double A(Key a, Key b) => (k[a].isPressed ? 1 : 0) - (k[b].isPressed ? 1 : 0);
                pitch = A(Key.W, Key.S); roll = A(Key.D, Key.A); yaw = A(Key.E, Key.Q); climb = A(Key.R, Key.F); aux = A(Key.T, Key.G);
            }
            Gamepad g = Gamepad.current;
            if (g != null) { Vector2 l = g.leftStick.ReadValue(), r = g.rightStick.ReadValue(); pitch += l.y; roll += l.x; yaw += r.x; climb += r.y; aux += g.rightTrigger.ReadValue() - g.leftTrigger.ReadValue(); }
            else if (Joystick.current != null) { Vector2 l = Joystick.current.stick.ReadValue(); pitch += l.y; roll += l.x; if (Joystick.current.twist != null) yaw += Joystick.current.twist.ReadValue(); }
            pitch = Num.Clamp(pitch, -1, 1); roll = Num.Clamp(roll, -1, 1); yaw = Num.Clamp(yaw, -1, 1); climb = Num.Clamp(climb, -1, 1); aux = Num.Clamp(aux, -1, 1);
            moved = Math.Abs(pitch) + Math.Abs(roll) + Math.Abs(yaw) + Math.Abs(climb) > 0.35;
            if (flight == null || flight.mode != ControlMode.Direct) return new PilotInput { pitch = pitch, roll = roll, yaw = yaw, climb = climb };
            leverLift = Num.Clamp(leverLift + climb * 0.25 * dt, 0, 1); leverTilt = Num.Clamp(leverTilt + aux * 15 * dt, 0, 95);
            // Stick forward is nose down here, and speed in fly-by-wire.
            return new PilotInput { pitch = -pitch, roll = roll, yaw = yaw, lift = leverLift, push = Math.Max(aux, 0), tiltDeg = leverTilt };
        }

        void UpdateFlight()
        {
            if (solving != null && solving.IsCompleted)
            {
                Task<UrbanWindField> t = solving; solving = null;
                if (t.IsFaulted) { field = null; Say(t.Exception.GetBaseException().Message, true); }
                else if (fieldDir == winds[1].fromDeg) { field = t.Result; Say("Wind field ready."); if (flight != null && flight.samples.Count == 0) NewSession(); DrawWind(); Action a = whenWindReady; whenWindReady = null; a?.Invoke(); }
                else if (inCity) EnterFlight(true);
            }
            if (fastRun != null)
            {
                if (!fastRun.IsCompleted) return; Exception e = fastRun.Exception; fastRun = null;
                if (e != null) { Say(e.GetBaseException().Message, true); return; }
                if (flight != null) Finished();
            }
            if (replanAt >= 0 && Time.realtimeSinceStartup > replanAt) EnterFlight(inCity);
            if (scenario == null) return;
            if (replay != null)
            {
                if (!paused) { replayTime = Math.Min(replayTime + Time.deltaTime * rate, replay[replay.Count - 1].t); if (replayTime >= replay[replay.Count - 1].t) paused = true; }
                Cursor(); ShowSample(At(replay, replayTime), null); return;
            }
            if (flight == null) return;
            if (!paused)
            {
                PilotInput input = ReadPilot(Time.deltaTime, out bool moved); if (moved && flight.mode == ControlMode.Autopilot) SetMode(ControlMode.FlyByWire);
                owed = Math.Min(owed + Time.deltaTime * rate, 0.5); var clock = Stopwatch.StartNew();
                // Falls behind real time rather than freezing the screen.
                while (owed >= FlightModel.Dt && !flight.done && clock.ElapsedMilliseconds < 14) { flight.Step(input); owed -= FlightModel.Dt; }
                if (Time.unscaledTime > chartAt) { chartAt = Time.unscaledTime + 0.5f; Charts(flight.samples); }
                if (flight.done) { Finished(); return; }
            }
            ShowSample(flight.samples.Count > 0 ? flight.samples[flight.samples.Count - 1] : default, flight);
        }

        void Finished()
        {
            FlightResult r = flight.result; Try(() => { Store.Save(Current); Store.SaveFlight(Current.id, flight); }); ListLogs(); Say(r.outcome); U.result.Clear();
            Ui.Text(U.result, r.outcome, r.success ? "chip good" : "chip poor");
            Ui.Pair(U.result, "Tracking error (rms)", r.trackingRms.ToString("F1") + " m"); Ui.Pair(U.result, "Distance from pad centre", r.landingError.ToString("F1") + " m"); Ui.Pair(U.result, "Touchdown speed", r.touchdownSpeed.ToString("F1") + " m/s");
            Ui.Pair(U.result, "Energy", r.energyKwh.ToString("F1") + " kWh"); Ui.Pair(U.result, "Control range used", (100 * r.controlMargin).ToString("F0") + " %"); if (r.failureHappened) Ui.Pair(U.result, "Recovery time", r.recoveryTime < 0 ? "not recovered" : r.recoveryTime.ToString("F1") + " s");
            U.eventsText.text = string.Join("\n", flight.events); StartReplay(flight.samples, flight.loads);
        }

        void StartReplay(List<FlightSample> s, List<LoadState> loads = null)
        {
            if (s.Count == 0) throw new FormatException("The recording is empty."); if (cgOffset == Vector3.zero) cgOffset = new MassModel(Current).cg.ToVector3();
            replanAt = -1; replay = s; replayLoads = loads != null && loads.Count == s.Count ? loads : null; if (replayLoads == null && forcesOn) Say(NoLoads); replayTime = 0; paused = true; Charts(s); Cursor();
        }

        public void Scrub(double t) { if (replay == null) return; paused = true; replayTime = Num.Clamp(t, 0, replay[replay.Count - 1].t); }
        void Cursor() => CursorAt(replayTime);
        void CursorAt(double t) { U.altitude.Cursor(t); U.speeds.Cursor(t); U.watts.Cursor(t); U.use.Cursor(t); U.tilt.Cursor(t); }
        const string NoLoads = "Saved recordings hold the motion only. Fly again to see forces.";

        static int SampleIndex(List<FlightSample> s, double t) { int a = 0, b = s.Count - 1; while (b - a > 1) { int c = (a + b) / 2; if (s[c].t <= t) a = c; else b = c; } return t >= s[b].t ? b : a; }

        static FlightSample At(List<FlightSample> s, double t)
        {
            int a = SampleIndex(s, t), b = Math.Min(a + 1, s.Count - 1);
            if (s[b].t <= s[a].t) return s[a]; float k = Mathf.Clamp01((float)(t - s[a].t) / (s[b].t - s[a].t)); FlightSample r = k < 0.5f ? s[a] : s[b]; FlightSample p = s[a], q = s[b];
            r.t = (float)t; r.x = Mathf.Lerp(p.x, q.x, k); r.y = Mathf.Lerp(p.y, q.y, k); r.z = Mathf.Lerp(p.z, q.z, k); r.tilt = Mathf.Lerp(p.tilt, q.tilt, k);
            Quaternion o = Quaternion.Slerp(new Quaternion(p.qx, p.qy, p.qz, p.qw), new Quaternion(q.qx, q.qy, q.qz, q.qw), k); r.qx = o.x; r.qy = o.y; r.qz = o.z; r.qw = o.w; return r;
        }

        void Charts(List<FlightSample> s)
        {
            int n = s.Count, step = Math.Max(1, n / 500); var t = new List<double>(); List<double> h = new List<double>(), v = new List<double>(), g = new List<double>(), p = new List<double>(), u = new List<double>(), ti = new List<double>();
            double zero = scenario == null ? 0 : scenario.pad.y; for (int i = 0; i < n; i += step) { FlightSample q = s[i]; t.Add(q.t); h.Add(q.y - zero); v.Add(q.airspeed); g.Add(q.groundSpeed); p.Add(q.power); u.Add(100 * q.margin); ti.Add(q.tilt); }
            bool tilts = Current.rotors.Exists(r => r.tilting);
            U.altitude.Set("Time (s)", "Height above landing pad (m)", true, ("Altitude", t, h, Palette.Accent)); U.speeds.Set("Time (s)", "Speed (m/s)", true, ("Air", t, v, Palette.Accent), ("Ground", t, g, Palette.Series[0]));
            U.watts.Set("Time (s)", "Electric power (kW)", true, ("Power", t, p, Palette.Accent)); U.use.Set("Time (s)", "Control range used (%)", true, ("Used", t, u, Palette.Accent));
            Ui.Show(U.tilt, tilts); if (tilts) U.tilt.Set("Time (s)", "Rotor tilt (deg)", true, ("Tilt", t, ti, Palette.Accent));
        }

        void ShowSample(FlightSample s, FlightSession live)
        {
            bool ready = s.qx != 0 || s.qy != 0 || s.qz != 0 || s.qw != 0; Quaternion q; Vector3 p;
            if (live != null) { Quat a = live.sim.attitude; q = new Quaternion((float)a.x, (float)a.y, (float)a.z, (float)a.w); p = live.sim.position.ToVector3(); }
            else if (ready) { q = new Quaternion(s.qx, s.qy, s.qz, s.qw); p = new Vector3(s.x, s.y, s.z); } else return;
            aircraft.transform.SetPositionAndRotation(p - q * cgOffset, q); focus = p; string Whole(float x) => Math.Round(x).ToString("0"); U.speed.text = Whole(s.airspeed); U.height.text = Whole(p.y - (float)scenario.pad.y); U.power.text = Whole(s.power); aircraft.Animate(live != null && live.samples.Count > 0 ? live.sim : null, live == null ? ReplayLoad : null, paused ? 0 : Time.deltaTime, s.tilt);
            string[] v = { (live != null && live.samples.Count == 0 ? "Ready" : ((FlightPhase)s.phase).ToString()) + (replay != null ? " (replay)" : ""), s.t.ToString("F1") + " s", s.groundSpeed.ToString("F1") + " m/s", s.climb.ToString("F1") + " m/s", s.pitch.ToString("F0") + " / " + s.roll.ToString("F0") + " deg", (Current.rotors.Exists(r => r.tilting) ? s.tilt.ToString("F0") + " deg" : "fixed"), s.wind.ToString("F1") + " m/s", (100 * s.margin).ToString("F0") + " %" };
            for (int i = 0; i < v.Length; i++) if (U.hud[i].text != v[i]) U.hud[i].text = v[i];
            int mode = replay != null ? s.mode : live != null ? (int)live.mode : 0; for (int i = 0; i < 3; i++) U.modes[i].EnableInClassList("on", i == mode);
            U.play.text = !paused ? "Pause" : replay != null ? "Play" : "Fly"; if (live != null && live.events.Count > 0) U.eventsText.text = string.Join("\n", live.events);
        }

        LoadState ReplayLoad => replay != null && replayLoads != null ? replayLoads[SampleIndex(replay, replayTime)] : null;

        /// Rotors are heard while a flight or a replay with rotor speeds is running.
        void UpdateSound()
        {
            bool on = Flying && !paused && fastRun == null; LoadState r = on ? ReplayLoad : null; FlightModel m = on && replay == null ? flight?.sim : null;
            if (r != null && flight != null) sound.Set(flight.sim.model, i => r.omega[i], i => r.thrust[i]); else if (m != null) sound.Set(m.model, i => m.omega[i], i => m.thrust[i]); else sound.Silence();
        }

        void ShowFlight() { U.result.Clear(); U.eventsText.text = ""; Charts(new List<FlightSample>()); CursorAt(double.NaN); if (flight != null) ShowSample(default, flight); }
        void DrawWind() => cityView.ShowWind(inCity && showWind && Page == LabPage.Tokyo ? field : null, (float)(cityFlat.vertiports[vertiport].y + 10), (float)winds[1].speed);
        public void ShowWindArrows(bool on) { showWind = on; DrawWind(); }
    }
}
