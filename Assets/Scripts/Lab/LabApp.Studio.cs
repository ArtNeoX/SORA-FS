using System;
using System.IO;
using SoraFlightLab.Evtol;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace SoraFlightLab.Lab
{
    /// The Design page's empty room: a camera that sees only the aircraft, flat views square to its axes, and the
    /// reference drawings laid over them.
    public sealed partial class LabApp
    {
        const int ReferenceTab = 8; const float Handle = 9, TurnArm = 26;
        static readonly string[] ViewNames = { "Front", "Side", "Top", "3D" };
        /// Where each flat view looks: at the nose, at the right side with the nose to the right, down with the nose up.
        static readonly Quaternion[] Facing = { Quaternion.LookRotation(Vector3.back, Vector3.up), Quaternion.LookRotation(Vector3.left, Vector3.up), Quaternion.LookRotation(Vector3.down, Vector3.forward) };

        Camera studioCamera; readonly Button[] viewButtons = new Button[4]; int flat = 3; bool fit; Vector2 centre; float perPixel = 0.02f; // metres
        public bool Studio => Page == LabPage.Design; bool Flat => Studio && flat < 3; Camera Eye => Studio ? studioCamera : view;
        /// 0 front, 1 side, 2 top, 3 in perspective.
        public int FlatView => flat;

        enum Grab { None, Pan, Move, Scale, Turn, RulerA, RulerB }
        ReferenceSet reference = new ReferenceSet(); Grab grab; Vector2 grabAt; GameObject sheet; Material sheetLook; readonly Texture2D[] drawings = new Texture2D[3]; VisualElement guide; Label rulerLabel; double trueLength = 1;
        ReferenceSheet Sheet => reference[Mathf.Min(flat, 2)]; bool Editing => Flat && section == ReferenceTab; public ReferenceSet Reference => reference;

        void BuildStudio()
        {
            var g = new GameObject("Design camera"); g.transform.SetParent(transform, false); studioCamera = g.AddComponent<Camera>(); studioCamera.enabled = false; studioCamera.cullingMask = 1 << AircraftView.Layer;
            studioCamera.clearFlags = CameraClearFlags.SolidColor; studioCamera.backgroundColor = new Color32(43, 44, 47, 255); studioCamera.nearClipPlane = 0.3f; studioCamera.farClipPlane = 3000; studioCamera.fieldOfView = view.fieldOfView;
            TimeOfDay.TimeOfDayFeature.Indoors = studioCamera;
            // No volumes, so no clouds, bloom or grading.
            UniversalAdditionalCameraData d = studioCamera.GetUniversalAdditionalCameraData(); d.renderShadows = false; d.volumeLayerMask = 0; d.renderPostProcessing = true; d.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing; d.antialiasingQuality = AntialiasingQuality.High;
            sheet = GameObject.CreatePrimitive(PrimitiveType.Quad); sheet.name = "Reference"; sheet.layer = AircraftView.Layer; Destroy(sheet.GetComponent<Collider>()); sheet.transform.SetParent(transform, false);
            sheetLook = new Material(sheetMaterial) { hideFlags = HideFlags.DontSave }; var r = sheet.GetComponent<MeshRenderer>(); r.sharedMaterial = sheetLook; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; sheet.SetActive(false);
        }

        // ---- flat views ---------------------------------------------------------------------

        public void SetView(int v, bool sync = true)
        {
            flat = v; fit = v < 3; grab = Grab.None; for (int i = 0; i < 4; i++) viewButtons[i].EnableInClassList("on", i == v); if (v == 3) SetOrbit(35, 14, 17);
            if (sync && v < 3 && section == ReferenceTab) OpenSection(ReferenceTab, v);
        }

        Vector2 InView(Vector3 p) { Quaternion q = Facing[flat]; return new Vector2(Vector3.Dot(p, q * Vector3.right), Vector3.Dot(p, q * Vector3.up)); }

        void MoveFlat(Rect m, Rect r)
        {
            if (fit)
            {
                fit = false; Bounds b = aircraft.Extent(); centre = InView(b.center); Vector2 s = InView(b.size); perPixel = Mathf.Max(Mathf.Abs(s.x) / (0.84f * m.width), Mathf.Abs(s.y) / (0.72f * m.height));
            }
            // The panel's middle shows `centre`; the camera sits in the middle of the screen.
            Quaternion q = Facing[flat]; Vector2 c = centre + new Vector2(r.center.x - m.center.x, m.center.y - r.center.y) * perPixel;
            studioCamera.orthographic = true; studioCamera.orthographicSize = 0.5f * r.height * perPixel; studioCamera.transform.SetPositionAndRotation(aircraft.transform.position + q * new Vector3(c.x, c.y, -200), q);
        }

        Vector2 ToMetres(Vector2 p) => centre + new Vector2(p.x - 0.5f * middle.layout.width, 0.5f * middle.layout.height - p.y) * perPixel;
        Vector2 ToPanel(double x, double y) => new Vector2(0.5f * middle.layout.width + ((float)x - centre.x) / perPixel, 0.5f * middle.layout.height - ((float)y - centre.y) / perPixel);

        void ZoomFlat(Vector2 at, float by) { Vector2 p = ToMetres(at); perPixel = Mathf.Clamp(perPixel * by, 0.0005f, 0.2f); centre += p - ToMetres(at); }

        // ---- moving the drawing and the ruler -----------------------------------------------

        Texture2D Drawing => drawings[Mathf.Min(flat, 2)]; bool HasDrawing => Drawing != null && Sheet.visible;
        /// A point of the drawing, from its middle in half widths and half heights.
        Vector2 Corner(float u, float v) { ReferenceSheet s = Sheet; float w = (float)s.width / 2, h = w * Drawing.height / Drawing.width, a = (float)s.angleDeg * Mathf.Deg2Rad, c = Mathf.Cos(a), q = Mathf.Sin(a); return new Vector2((float)s.x + c * u * w - q * v * h, (float)s.y + q * u * w + c * v * h); }
        Vector2 TurnHandle { get { Vector2 top = Corner(0, 1), mid = ToPanel(Sheet.x, Sheet.y), p = ToPanel(top.x, top.y), d = (p - mid).normalized; return p + d * TurnArm; } }

        void GrabSheet(Vector2 at, int button)
        {
            grab = Grab.Pan; grabAt = ToMetres(at); if (!Editing || button != 0) return; ReferenceSheet s = Sheet; bool On(Vector2 p) => (p - at).magnitude < Handle + 3;
            if (On(ToPanel(s.bx, s.by))) grab = Grab.RulerB; else if (On(ToPanel(s.ax, s.ay))) grab = Grab.RulerA; else if (!HasDrawing) return;
            else if (On(TurnHandle)) grab = Grab.Turn;
            else
            {
                foreach (Vector2 c in new[] { Corner(-1, -1), Corner(1, -1), Corner(1, 1), Corner(-1, 1) }) if (On(ToPanel(c.x, c.y))) { grab = Grab.Scale; return; }
                float a = -(float)s.angleDeg * Mathf.Deg2Rad; Vector2 d = grabAt - new Vector2((float)s.x, (float)s.y); float u = Mathf.Cos(a) * d.x - Mathf.Sin(a) * d.y, v = Mathf.Sin(a) * d.x + Mathf.Cos(a) * d.y, w = (float)s.width / 2; if (Mathf.Abs(u) < w && Mathf.Abs(v) < w * Drawing.height / Drawing.width) grab = Grab.Move;
            }
        }

        void DragFlat(Vector2 at, Vector2 by)
        {
            Vector2 p = ToMetres(at), d = p - grabAt; ReferenceSheet s = Sheet; var mid = new Vector2((float)s.x, (float)s.y);
            switch (grab)
            {
                case Grab.Pan: centre += new Vector2(-by.x, by.y) * perPixel; return;
                case Grab.Move: s.x += d.x; s.y += d.y; break;
                case Grab.Scale: s.width = Math.Max(0.05, Math.Min(500, s.width * (p - mid).magnitude / Mathf.Max((grabAt - mid).magnitude, 1e-4f))); break;
                case Grab.Turn: s.angleDeg = Mathf.Atan2(p.y - mid.y, p.x - mid.x) * Mathf.Rad2Deg - 90; s.angleDeg = Num.Wrap(s.angleDeg * Num.Deg) / Num.Deg; double square = Math.Round(s.angleDeg / 90) * 90; if (Math.Abs(s.angleDeg - square) < 0.6) s.angleDeg = square; break;
                case Grab.RulerA: s.ax = p.x; s.ay = p.y; break;
                case Grab.RulerB: s.bx = p.x; s.by = p.y; break;
            }
            grabAt = p;
        }

        void DropSheet() { if (grab > Grab.Pan) KeepReference(true); grab = Grab.None; }

        // ---- files --------------------------------------------------------------------------

        void OpenReference()
        {
            reference = new ReferenceSet(); Try(() => reference = Store.LoadReference(Current.id)); for (int i = 0; i < 3; i++) Try(() => LoadDrawing(i));
        }

        void LoadDrawing(int i)
        {
            if (drawings[i] != null) Destroy(drawings[i]); drawings[i] = null; string f = reference[i].file; if (f == "") return; string p = Store.ReferenceFile(Current.id, f); if (!File.Exists(p)) throw new ArgumentException("The drawing " + p + " is missing.");
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = f, wrapMode = TextureWrapMode.Clamp, anisoLevel = 4, hideFlags = HideFlags.DontSave }; if (!t.LoadImage(File.ReadAllBytes(p), true)) { Destroy(t); throw new ArgumentException(f + " is not a readable PNG or JPG picture."); }
            drawings[i] = t;
        }

        void KeepReference(bool rebuild = false) { Try(() => Store.SaveReference(Current.id, reference)); if (rebuild && section == ReferenceTab) RebuildDesigner(); }

        /// Puts a picture over the view, as wide as the aircraft until it is scaled.
        public void PlaceDrawing(int v, string path) => Try(() =>
        {
            if (flat != v) SetView(v, false); // it is sized to the aircraft as seen in its own view
            ReferenceSheet s = reference[v]; bool first = s.file == ""; s.file = Store.ImportReference(Current.id, v, path); s.visible = true; LoadDrawing(v);
            if (first) { Bounds b = aircraft.Extent(); Vector2 c = InView(b.center), z = InView(b.size); s.x = c.x; s.y = c.y; s.width = Mathf.Abs(z.x); s.ax = c.x - 0.25 * s.width; s.bx = c.x + 0.25 * s.width; s.ay = s.by = c.y; }
            Say(""); KeepReference(true);
        });

        void ReferenceSection(VisualElement sub, VisualElement p)
        {
            Ui.Tabs(sub, new[] { "Front", "Side", "Top" }, part, i => OpenSection(ReferenceTab, i), "tabs sub"); ReferenceSheet s = reference[part]; int v = part; bool any = drawings[v] != null; void Set(Action a) { a(); KeepReference(); }
            VisualElement g = Ui.Group(p, "Drawing", "one"), f = Ui.Field(g, "picture"); var path = new TextField { value = s.file, isDelayed = true }; path.RegisterValueChangedCallback(e => { if (e.newValue.Trim() != "" && e.newValue != s.file) PlaceDrawing(v, e.newValue); }); f.Add(path);
#if UNITY_EDITOR
            Ui.Button(f, "Browse...", () => { string file = UnityEditor.EditorUtility.OpenFilePanelWithFilters("Drawing for the " + ReferenceSet.Names[v] + " view", "", new[] { "Pictures", "png,jpg,jpeg" }); if (file != "") PlaceDrawing(v, file); });
#endif
            if (!any) { Ui.Text(g, "Choose a PNG or JPG, or paste its full path and press Enter. It is copied into the design's folder.", "note"); }
            else
            {
                g = Ui.Group(p, "Placement"); Ui.Number(g, "width", "m", s.width, q => Set(() => s.width = q), 3, 2, 0.05, 500); Ui.Number(g, "angle", "degrees", s.angleDeg, q => Set(() => s.angleDeg = q), 3, 1, -180, 180);
                Ui.Number(g, "across", "m", s.x, q => Set(() => s.x = q), 2, 2, -99, 99); Ui.Number(g, "up", "m", s.y, q => Set(() => s.y = q), 2, 2, -99, 99);
                Ui.Number(g, "opacity", "", s.opacity, q => Set(() => s.opacity = q), 1, 2, 0, 1); Ui.Choice(g, "drawn", new System.Collections.Generic.List<string> { "in front", "behind" }, s.inFront ? 0 : 1, i => Set(() => s.inFront = i == 0)); Ui.Check(g, "shown", "", s.visible, q => Set(() => s.visible = q));
                Ui.Text(g, "Drag the drawing to move it, a corner to scale it, the round handle to turn it. Drag beside it to move the view, and scroll to zoom.", "note");
                Ui.Button(g, "Remove drawing", () => { s.file = ""; Try(() => LoadDrawing(v)); KeepReference(true); });
            }
            g = Ui.Group(p, "Ruler"); Ui.Pair(g, "Ruler now", s.RulerLength.ToString("0.000") + " m").parent.style.width = new Length(100, LengthUnit.Percent); Ui.Number(g, "true length", "m", trueLength, q => trueLength = q, 2, 3, 0.001, 99);
            VisualElement row = Ui.Box(g, "wrap"); if (any)
            {
                Ui.Button(row, "Scale drawing", () => Try(() => { s.Calibrate(trueLength); Say(""); KeepReference(true); }), "main").tooltip = "Makes what the ruler spans exactly the true length"; Ui.Button(row, "Straighten", () => Try(() => { s.Level(); Say(""); KeepReference(true); })).tooltip = "Turns the drawing until the ruler is level or upright";
            }
            Ui.Text(g, "Drag the ruler's two ends onto something you know the size of, such as the span, enter its true length, then scale the drawing. Without a drawing the ruler measures the aircraft.", "note");
        }

        // ---- drawing it ---------------------------------------------------------------------

        void BuildSheet(VisualElement m)
        {
            guide = Ui.Box(m, "guide"); guide.pickingMode = PickingMode.Ignore; guide.generateVisualContent += DrawGuide; guide.SendToBack(); rulerLabel = Ui.Text(guide, "", "ruler"); rulerLabel.pickingMode = PickingMode.Ignore;
        }

        void UpdateReference()
        {
            studioCamera.orthographic = Flat; bool on = Flat && HasDrawing; if (sheet.activeSelf != on) sheet.SetActive(on);
            if (on)
            {
                ReferenceSheet s = Sheet; Quaternion q = Facing[flat]; sheet.transform.SetPositionAndRotation(aircraft.transform.position + q * new Vector3((float)s.x, (float)s.y, s.inFront ? -100 : 100), q * Quaternion.Euler(0, 0, (float)s.angleDeg));
                sheet.transform.localScale = new Vector3((float)s.width, (float)s.width * Drawing.height / Drawing.width, 1); sheetLook.mainTexture = Drawing; sheetLook.color = new Color(1, 1, 1, (float)s.opacity);
            }
            Ui.Show(guide, Editing); if (!Editing) return; guide.MarkDirtyRepaint(); ReferenceSheet z = Sheet; Vector2 a = ToPanel(z.ax, z.ay), b = ToPanel(z.bx, z.by); rulerLabel.text = z.RulerLength.ToString("0.000") + " m"; rulerLabel.style.left = (a.x + b.x) / 2 + 10; rulerLabel.style.top = (a.y + b.y) / 2 + 8;
        }

        void DrawGuide(MeshGenerationContext c)
        {
            if (!Editing) return; Painter2D p = c.painter2D; ReferenceSheet s = Sheet; var accent = new Color(0.55f, 0.52f, 1f); var ink = new Color(1f, 0.78f, 0.25f);
            void Line(Vector2 a, Vector2 b, Color k, float w) { p.strokeColor = k; p.lineWidth = w; p.BeginPath(); p.MoveTo(a); p.LineTo(b); p.Stroke(); }
            void Dot(Vector2 a, float r, Color k) { p.fillColor = k; p.BeginPath(); p.Arc(a, r, 0, 360); p.Fill(); }
            // The aircraft's own axes.
            float W = middle.layout.width, H = middle.layout.height; Vector2 o = ToPanel(0, 0); var faint = new Color(1, 1, 1, 0.18f); Line(new Vector2(0, o.y), new Vector2(W, o.y), faint, 1); Line(new Vector2(o.x, 0), new Vector2(o.x, H), faint, 1);
            if (HasDrawing)
            {
                var q = new Vector2[4]; int n = 0; foreach (Vector2 k in new[] { Corner(-1, -1), Corner(1, -1), Corner(1, 1), Corner(-1, 1) }) q[n++] = ToPanel(k.x, k.y); for (int i = 0; i < 4; i++) Line(q[i], q[(i + 1) % 4], accent, 1.5f);
                Vector2 t = TurnHandle; Line((q[2] + q[3]) / 2, t, accent, 1.5f); Dot(t, Handle - 2, accent); foreach (Vector2 k in q) Dot(k, Handle - 3, accent);
            }
            Vector2 ra = ToPanel(s.ax, s.ay), rb = ToPanel(s.bx, s.by); Line(ra, rb, new Color(0, 0, 0, 0.6f), 4); Line(ra, rb, ink, 2); float len = (float)s.RulerLength; if (len < 1e-3f) return;
            Vector2 d = (rb - ra) / len, side = new Vector2(-d.y, d.x).normalized; float step = 1 / perPixel > 260 ? 0.1f : 1 / perPixel > 8 ? 1 : 10; for (int i = 1; i * step < len && i < 400; i++) { bool big = step < 1 && i % 10 == 0; Line(ra + d * (i * step), ra + d * (i * step) + side * (big ? 11 : 6), ink, 1); }
            foreach (Vector2 e in new[] { ra, rb }) { Line(e - side * 11, e + side * 11, ink, 2); Dot(e, Handle - 3, ink); }
        }

        // ---- settings -----------------------------------------------------------------------

        Button settingsButton; VisualElement settings; Label frames; float smooth = 1 / 60f, framesAt; int density; bool cityShadows;

        void BuildSettings()
        {
            density = Mathf.Clamp(PlayerPrefs.GetInt("lab.cityDensity", 2), 0, CityDetail.Levels.Length - 1); cityShadows = PlayerPrefs.GetInt("lab.cityShadows", 1) == 1; ApplyCity();
            VisualElement b = Ui.Window(root, "Settings", "settings"); settings = b.parent; VisualElement g = Ui.Group(b, "City", "one"); var names = new System.Collections.Generic.List<string>(); foreach (CityDetail l in CityDetail.Levels) names.Add(l.name);
            Ui.Choice(g, "density", names, density, i => { density = i; PlayerPrefs.SetInt("lab.cityDensity", i); ApplyCity(); }); Ui.Check(g, "shadows", "cast by buildings", cityShadows, v => { cityShadows = v; PlayerPrefs.SetInt("lab.cityShadows", v ? 1 : 0); ApplyCity(); });
            Ui.Text(g, "Only the picture changes. Buildings that are not drawn still count for collisions and wind.", "note"); frames = Ui.Pair(b, "Frames per second"); Ui.Show(settings, false);
        }

        void ApplyCity() => cityView.Show(CityDetail.Levels[density], cityShadows);
        void ToggleSettings() { bool on = settings.resolvedStyle.display == DisplayStyle.None; Ui.Show(settings, on); settingsButton.EnableInClassList("on", on); settings.BringToFront(); }
        void UpdateSettings() { smooth += (Time.unscaledDeltaTime - smooth) * 0.05f; if (Time.unscaledTime < framesAt) return; framesAt = Time.unscaledTime + 0.5f; frames.text = (1 / smooth).ToString("0"); }
    }
}
