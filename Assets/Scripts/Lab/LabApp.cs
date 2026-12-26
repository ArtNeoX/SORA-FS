using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SoraFlightLab.Evtol;
using SoraFlightLab.TimeOfDay;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace SoraFlightLab.Lab
{
    public enum LabPage { Design, Analyse, Flight, Tokyo, Select }

    /// The tool's one controller: owns the open design and the pages that read it. All physics is in
    /// SoraFlightLab.Evtol; this assembly only draws and forwards input.
    [RequireComponent(typeof(UIDocument))]
    public sealed partial class LabApp : MonoBehaviour
    {
        public StyleSheet style; public Camera view; public AircraftView aircraft; public CityView cityView; public LabWorld world; public Material forceMaterial, sheetMaterial; public AudioClip rotorClip;
        [Tooltip("Empty: FlightLabData beside the project in the editor, the user's data folder in a build.")] public string dataFolder = "";

        public LabPage Page { get; private set; }
        public DesignStore Store { get; private set; }
        public AircraftDesign Current { get; private set; }
        public AnalysisResult Analysis { get; private set; }
        public bool Busy => analysing != null || dirtyAt >= 0 || study != null;

        readonly Button[] tabs = new Button[5]; readonly VisualElement[] pages = new VisualElement[5];
        VisualElement root, middle, clock; Label status, hour; Slider hours; Button forceButton; Vector3 orbit = new Vector3(35, 14, 17), area = new Vector3(35, 28, 500), focus; int dragPointer = -1;
        Task<AnalysisResult> analysing; float dirtyAt = -1; int version, analysedVersion;
        readonly CancellationTokenSource quit = new CancellationTokenSource();

        static readonly string[] TabNames = { "Design", "Analyse", "Flight test", "Tokyo", "Select" };

        // ---- places -------------------------------------------------------------------------

        /// Tokyo Heliport, for everything outside the city.
        const double FieldLat = 35.635929, FieldLon = 139.839466;
        /// Take-off for the Tokyo mission, in Toyosu. It lands in the city file's district.
        const double StartLat = 35.650481, StartLon = 139.789756;
        Geo.Double3 CityStart => LabWorld.Offset(StartLat, StartLon, cityFlat.originLat, cityFlat.originLon);
        readonly GroundGrid[] grounds = new GroundGrid[2]; int site = -1; Vector3 fieldPad;
        GroundGrid Ground => site < 0 ? null : grounds[site];

        /// Moves the world to the heliport (0) or the city (1); each site's ground is sampled once.
        void MoveTo(int s)
        {
            if (site == s) return; site = s; double lat = s == 0 ? FieldLat : cityFlat.originLat, lon = s == 0 ? FieldLon : cityFlat.originLon;
            double half = 5250; if (s == 1) { Geo.Double3 far = CityStart; half = Math.Max(half, Math.Max(Math.Abs(far.x), Math.Abs(far.z)) + 1500); }
            GroundGrid g = world.MoveTo(lat, lon, half, out bool found); if (!found) Say("No terrain data here. Run the terrain exporter to see the ground.", true);
            if (grounds[s] == null) { grounds[s] = g; if (s == 0) grounds[0] = g.WithPad(0, 0, out _); }
            PlaceCity(s, lat, lon);
            fieldPad = new Vector3(0, (float)grounds[0].At(0, 0), 0); ExposureController.Active?.SnapExposure();
        }

        // ---- start --------------------------------------------------------------------------

        void Start()
        {
            string folder = dataFolder != "" ? dataFolder : Application.isEditor ? Path.Combine(Path.GetDirectoryName(Application.dataPath), "FlightLabData") : Path.Combine(Application.persistentDataPath, "FlightLabData");
            Application.runInBackground = true; Store = new DesignStore(folder); forces = new ForceView(aircraft.transform, forceMaterial); sound = new RotorSound(aircraft.gameObject, rotorClip);
            if (Store.DesignIds().Count == 0) foreach (Configuration c in Enum.GetValues(typeof(Configuration))) Store.Save(DesignLibrary.Create(c));

            root = GetComponent<UIDocument>().rootVisualElement; root.Clear(); if (style != null) root.styleSheets.Add(style); root.AddToClassList("root");
            VisualElement body = Ui.Box(root, "body"); for (int i = 0; i < 5; i++) pages[i] = Ui.Box(body, "page"); BuildHeader(); BuildStudio();
            var hint = Ui.Text(root, "", "hint"); hint.pickingMode = PickingMode.Ignore; Ui.Show(hint, false);
            // UI Toolkit shows tooltips only in the editor.
            root.RegisterCallback<PointerOverEvent>(e => { VisualElement q = e.target as VisualElement; string t = q?.tooltip ?? ""; Ui.Show(hint, t != ""); if (t == "") return; hint.text = t; Rect b = q.worldBound; hint.style.left = Mathf.Min(b.x, root.layout.width - 260); hint.style.top = b.yMax + 6; hint.BringToFront(); });
            LoadCity(); world.Follow(aircraft.transform); MoveTo(0);
            BuildDesignPage(pages[0]); BuildAnalysePage(pages[1]); BuildFlightPage(pages[2], false); BuildFlightPage(pages[3], true); BuildSelectPage(pages[4]);
            Open(Store.Load(Store.DesignIds().Contains("LiftCruise_A") ? "LiftCruise_A" : Store.DesignIds()[0]));
            Go(LabPage.Design);
        }

        void BuildHeader()
        {
            VisualElement top = Ui.Box(root, "top"); top.pickingMode = PickingMode.Ignore; VisualElement brand = Ui.Box(top, "pill brand"); Ui.Text(brand, "SORA", "brand-a"); Ui.Text(brand, "Flight Lab", "brand-b");
            VisualElement nav = Ui.Box(top, "pill nav");
            for (int i = 0; i < 5; i++) { var p = (LabPage)i; tabs[i] = new Button(() => Go(p)); tabs[i].AddToClassList("link"); Ui.Text(tabs[i], (i + 1).ToString(), "link-n"); Ui.Text(tabs[i], TabNames[i].ToUpperInvariant(), "link-t"); nav.Add(tabs[i]); }
            Ui.Box(top, "grow").pickingMode = PickingMode.Ignore; status = Ui.Text(top, "", "pill status");
            forceButton = new Button(() => ShowForces(!forcesOn)) { text = "FORCES  M" }; forceButton.AddToClassList("pill"); forceButton.AddToClassList("outline"); top.Add(forceButton);
            settingsButton = new Button(ToggleSettings) { text = "SETTINGS" }; settingsButton.AddToClassList("pill"); settingsButton.AddToClassList("outline"); top.Add(settingsButton); BuildSettings();
            clock = Ui.Box(top, "pill clock"); hour = Ui.Text(clock, "", "clock-t"); hours = new Slider(0, 24); clock.Add(hours);
            hours.RegisterValueChangedCallback(e => { TimeOfDayClock c = TimeOfDaySystem.Active?.Clock; if (c != null) c.SetLocalHours(Mathf.Min(e.newValue, 23.99f)); });
        }

        void UpdateClock()
        {
            TimeOfDayClock c = TimeOfDaySystem.Active?.Clock; if (c == null) return; float h = c.LocalHours; hours.SetValueWithoutNotify(h); string t = c.Local.ToString("HH:mm"); if (hour.text != t) hour.text = t;
        }

        void OnDisable() { quit?.Cancel(); studyCancel?.Cancel(); }

        public void Say(string text, bool problem = false) { status.text = text; Ui.Show(status, text != ""); status.EnableInClassList("bad", problem); }

        /// Runs a user action; a refused one is explained in the header, not thrown away in the log.
        void Try(Action a)
        {
            try { a(); }
            catch (Exception e) when (e is ArgumentException || e is FormatException || e is IOException || e is UnauthorizedAccessException) { Say(e.Message, true); }
        }

        bool Flying => Page == LabPage.Flight || Page == LabPage.Tokyo;

        public void Go(LabPage p)
        {
            Page = p; for (int i = 0; i < 5; i++) { Ui.Show(pages[i], i == (int)p); tabs[i].EnableInClassList("on", i == (int)p); }
            middle = pages[(int)p].Q("view"); bool back = !view.enabled; view.enabled = middle != null && !Studio; studioCamera.enabled = Studio; aircraft.Studio(Studio); Ui.Show(clock, view.enabled);
            if (back && view.enabled) ExposureController.Active?.SnapExposure(); Ui.Show(forceButton, middle != null); forces.Hide();
            if (p == LabPage.Tokyo) FreshCity(); MoveTo(p == LabPage.Tokyo ? 1 : 0); cityView.ShowCity(p == LabPage.Tokyo && tiles == null);
            if (Flying) EnterFlight(p == LabPage.Tokyo); else { cityView.ShowWind(null, 0, 0); if (Current != null) Park(); }
            if (p == LabPage.Select) RefreshSelect();
        }

        void Park() { cityView.MarkPad(fieldPad); aircraft.transform.SetPositionAndRotation(fieldPad + Vector3.up * (float)Current.gearHeight, Quaternion.identity); focus = aircraft.transform.position; }

        public void Open(AircraftDesign d)
        {
            Current = d; StopFlight(); undo.Clear(); committed = DesignStore.Clone(d); part = 0;
            OpenReference(); RebuildDesigner(); Rebuild(); if (Flying) EnterFlight(Page == LabPage.Tokyo); else Park();
        }

        /// The design changed: redraw now, analyse once the edits pause.
        void Rebuild()
        {
            version++; dirtyAt = Time.realtimeSinceStartup; List<string> bad = Current.Validate();
            if (bad.Count == 0) { aircraft.Build(Current); Say(""); if (!Flying) Park(); } else { dirtyAt = -1; Analysis = null; Say(bad[0], true); ShowAnalysis(); }
        }

        void Update()
        {
            // A script edit during play reloads the code and drops everything held here.
            if (Store == null) { Debug.LogWarning("Scripts were reloaded during play. Stop and press Play again."); enabled = false; return; }
            if (dirtyAt >= 0 && analysing == null && Time.realtimeSinceStartup - dirtyAt > 0.15f)
            {
                dirtyAt = -1; analysedVersion = version; AircraftDesign copy = DesignStore.Clone(Current); analysing = Task.Run(() => DesignAnalysis.Run(copy), quit.Token);
            }
            if (analysing != null && analysing.IsCompleted)
            {
                Task<AnalysisResult> t = analysing; analysing = null;
                if (analysedVersion == version)
                {
                    if (t.IsFaulted) { Analysis = null; Say(t.Exception.GetBaseException().Message, true); } else if (!t.IsCanceled) Analysis = t.Result;
                    ShowAnalysis();
                }
            }
            if (Keyboard.current != null && Keyboard.current.mKey.wasPressedThisFrame && !Typing && middle != null) ShowForces(!forcesOn);
            if (Flying) UpdateFlight(); else aircraft.Animate(null, null, Time.deltaTime, designTilt);
            UpdateSound();
            UpdateStudy(); UpdateDesigner(); UpdateClock(); MoveCamera(); UpdateReference(); UpdateSettings(); if (view.enabled) cityView.Look(view.transform.position); if (middle != null) DrawForces();
        }

        bool Typing => root.focusController?.focusedElement is VisualElement e && (e is TextField || e.GetFirstAncestorOfType<TextField>() != null);

        static ScrollView Scroll(VisualElement parent, string css = "")
        {
            var s = new ScrollView { horizontalScrollerVisibility = ScrollerVisibility.Hidden }; s.AddToClassList("scroll"); if (css != "") s.AddToClassList(css); parent.Add(s); return s;
        }

        // ---- camera -------------------------------------------------------------------------

        VisualElement Viewport(VisualElement parent)
        {
            VisualElement m = Ui.Box(parent, "middle"); m.name = "view";
            m.RegisterCallback<PointerDownEvent>(e => { if (e.target != m) return; dragPointer = e.pointerId; m.CapturePointer(e.pointerId); m.focusable = true; m.Focus(); if (Flat) GrabSheet(e.localPosition, e.button); });
            m.RegisterCallback<PointerMoveEvent>(e => { if (dragPointer != e.pointerId || !m.HasPointerCapture(e.pointerId)) return; if (Flat) { DragFlat(e.localPosition, e.deltaPosition); return; } Orbit.x += e.deltaPosition.x * 0.3f; Orbit.y = Mathf.Clamp(Orbit.y + e.deltaPosition.y * 0.3f, Studio ? -89 : -10, 89); });
            m.RegisterCallback<PointerUpEvent>(e => { if (m.HasPointerCapture(e.pointerId)) m.ReleasePointer(e.pointerId); dragPointer = -1; DropSheet(); });
            m.RegisterCallback<WheelEvent>(e => { if (Flat) ZoomFlat(e.localMousePosition, Mathf.Exp(Mathf.Clamp(e.delta.y, -5, 5) * 0.06f)); else Orbit.z = Mathf.Clamp(Orbit.z * Mathf.Exp(Mathf.Clamp(e.delta.y, -5, 5) * 0.06f), 5, 2500); });
            return m;
        }

        /// The landing area has a view of its own, so the distance to the aircraft is kept.
        bool AreaView => Flying && cameraMode == 3;
        ref Vector3 Orbit { get { if (AreaView) return ref area; return ref orbit; } }

        public void SetOrbit(float yaw, float pitch, float distance) => orbit = new Vector3(yaw, pitch, distance);

        /// The camera fills the screen behind the panels; the aircraft is kept in the middle of the
        /// space they leave.
        void MoveCamera()
        {
            // Sizes are NaN until the first layout.
            if (middle == null) return; Rect m = middle.worldBound, r = root.worldBound; if (!(r.width > 1 && m.width > 2)) return; if (Flat) { MoveFlat(m, r); return; }
            Camera view = Eye; float up = Mathf.Tan(view.fieldOfView * 0.5f * Mathf.Deg2Rad), across = up * view.aspect, cx = (m.center.x - r.center.x) / (0.5f * r.width) * across, cy = (m.center.y - r.center.y) / (0.5f * r.height) * up; Vector3 eye;
            if (Flying && cameraMode == 2)
            {
                eye = scenario.pad.ToVector3() + new Vector3(30, 14, -30); if (focus != eye) view.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(focus - eye) * Quaternion.Euler(-Mathf.Atan(cy) * Mathf.Rad2Deg, -Mathf.Atan(cx) * Mathf.Rad2Deg, 0)); return;
            }
            // Orbit is measured from the nose; the chase view turns with the heading and starts behind.
            Vector3 o = Orbit, at = AreaView ? scenario.pad.ToVector3() : focus; Quaternion q = Quaternion.Euler(o.y, Flying && cameraMode == 0 ? aircraft.transform.eulerAngles.y + o.x - 35 : o.x + 180, 0);
            eye = at - q * new Vector3(cx, -cy, 1) * o.z; float floor = (float)(Ground?.At(eye.x, eye.z) ?? 0) + 0.5f; if (!Studio && eye.y < floor) eye.y = floor; view.transform.SetPositionAndRotation(eye, q);
        }
    }
}
