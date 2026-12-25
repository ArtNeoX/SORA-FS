using System;
using System.Collections.Generic;
using SoraFlightLab.Evtol;
using UnityEngine;
using UnityEngine.UIElements;

namespace SoraFlightLab.Lab
{
    public static class Palette
    {
        /// Text and lines on the dark plot ground, #273444 in the style sheet.
        public static readonly Color Ink = C(0xEEF2F6), Muted = C(0xA9B6C4), Grid = C(0x3A4A5D), Surface = C(0x273444), Accent = C(0x4FB3F0);
        /// Status text on white cards.
        public static readonly Color Good = C(0x0F7A54), Warn = C(0xA35F00), Bad = C(0xC22F2A);
        /// One colour per configuration, the same everywhere, and always with its own marker shape.
        public static readonly Color[] Series = { C(0xB8942F), C(0x2F93CC), C(0x6FE68A), C(0xE6B8FF) };
        static Color C(int h) => new Color((h >> 16 & 255) / 255f, (h >> 8 & 255) / 255f, (h & 255) / 255f);
        public static int Kind(string c) => Enum.TryParse(c, out Configuration k) ? (int)k : 0;

        static Color Blend(Color[] s, double t) { float x = Mathf.Clamp01((float)t) * (s.Length - 1); int i = Mathf.Min((int)x, s.Length - 2); return Color.Lerp(s[i], s[i + 1], x - i); }
        /// One hue, dark to light: low to high.
        public static Color Ramp(double t) => Blend(ramp, t);
        /// Low to high altitude, as on Plane Maker's engine page: cyan, blue, violet, white. The lines are also named.
        public static Color Altitude(float t) => Blend(sky, t);
        static readonly Color[] ramp = { C(0x20507A), C(0x2F7DB8), C(0x62ADE0), C(0xA6D3F2), C(0xE8F4FD) }, sky = { C(0x46D6E8), C(0x4FA3F0), C(0x9A8CF5), C(0xD9B8FF), C(0xFFFFFF) };

        public static string Num(double v) { double a = Math.Abs(v); return a >= 1000 ? v.ToString("0") : a >= 100 ? v.ToString("0") : a >= 10 ? v.ToString("0.#") : v.ToString("0.##"); }
    }

    /// Shared axes, ticks and labels.
    public abstract class Plot : VisualElement
    {
        protected double x0, x1 = 1, y0, y1 = 1; protected const float L = 46, T = 34, B = 36; protected float R = 12;
        readonly List<Label> labels = new List<Label>(); int used; string xLabel = "", yLabel = "";
        protected Rect Area => new Rect(L, T, Mathf.Max(contentRect.width - L - R, 10), Mathf.Max(contentRect.height - T - B, 10));

        protected Plot() { AddToClassList("plot"); generateVisualContent += c => Draw(c.painter2D); RegisterCallback<GeometryChangedEvent>(_ => Refresh()); }

        protected void Axes(string x, string y) { xLabel = x; yLabel = y; }
        protected Vector2 P(double x, double y) { Rect a = Area; return new Vector2(a.x + (float)((x - x0) / (x1 - x0)) * a.width, a.yMax - (float)((y - y0) / (y1 - y0)) * a.height); }

        protected void Range(double a, double b, double c, double d, bool zeroY = false)
        {
            if (zeroY) { c = Math.Min(c, 0); d = Math.Max(d, 0); }
            if (b - a < 1e-9) { a -= 1; b += 1; } if (d - c < 1e-9) { c -= 1; d += 1; }
            double py = 0.06 * (d - c); x0 = a; x1 = b; y0 = zeroY && c == 0 ? 0 : c - py; y1 = d + py;
        }

        public virtual void Refresh()
        {
            used = 0; if (contentRect.width < 20) return; Rect a = Area;
            foreach (double v in Ticks(x0, x1)) Text(Palette.Num(v), P(v, y0).x - 25, a.yMax + 1, 50, TextAnchor.UpperCenter);
            foreach (double v in Ticks(y0, y1)) Text(Palette.Num(v), 0, P(x0, v).y - 8, L - 5, TextAnchor.MiddleRight);
            Text(xLabel, a.x, a.yMax + 15, a.width, TextAnchor.UpperCenter); Text(yLabel, 8, 5, contentRect.width - 14, TextAnchor.UpperLeft, true);
            Extra(); for (int i = used; i < labels.Count; i++) labels[i].style.display = DisplayStyle.None;
            MarkDirtyRepaint();
        }

        protected virtual void Extra() { }

        protected void Text(string s, float x, float y, float w, TextAnchor anchor, bool title = false, Color? color = null)
        {
            if (used == labels.Count) { var n = new Label { pickingMode = PickingMode.Ignore }; n.style.position = Position.Absolute; labels.Add(n); Add(n); }
            Label l = labels[used++]; l.text = s; l.style.display = DisplayStyle.Flex; l.style.left = x; l.style.top = y; l.style.width = w;
            l.style.unityTextAlign = anchor; l.style.fontSize = title ? 12 : 10.5f; l.style.color = color ?? (title ? Palette.Ink : Palette.Muted); l.style.whiteSpace = WhiteSpace.NoWrap; l.style.paddingLeft = l.style.paddingRight = l.style.marginLeft = l.style.paddingTop = 0;
        }

        protected static List<double> Ticks(double a, double b)
        {
            double raw = (b - a) / 4, mag = Math.Pow(10, Math.Floor(Math.Log10(raw))), n = raw / mag, step = (n < 1.5 ? 1 : n < 3.5 ? 2 : n < 7.5 ? 5 : 10) * mag; var l = new List<double>();
            for (double v = Math.Ceiling(a / step) * step; v <= b + 1e-9 * step; v += step) l.Add(Math.Abs(v) < 1e-9 * step ? 0 : v);
            return l;
        }

        protected virtual void Draw(Painter2D p)
        {
            Rect a = Area; p.lineWidth = 1; p.strokeColor = Palette.Grid;
            foreach (double v in Ticks(y0, y1)) { Vector2 q = P(x0, v); p.BeginPath(); p.MoveTo(q); p.LineTo(new Vector2(a.xMax, q.y)); p.Stroke(); }
            foreach (double v in Ticks(x0, x1)) { Vector2 q = P(v, y0); p.BeginPath(); p.MoveTo(new Vector2(q.x, a.yMax)); p.LineTo(new Vector2(q.x, a.y)); p.Stroke(); }
        }

        /// Circle, square, triangle, diamond.
        public static void Marker(Painter2D p, Vector2 c, float r, Color fill, int shape)
        {
            p.fillColor = fill; p.BeginPath(); if (shape == 0) { p.Arc(c, r, 0, 360); p.Fill(); return; }
            int n = shape == 2 ? 3 : 4; float turn = shape == 1 ? 45 : -90, q = r * (shape == 1 ? 1.25f : shape == 2 ? 1.35f : 1.3f);
            for (int i = 0; i < n; i++) { float a = (turn + 360f * i / n) * Mathf.Deg2Rad; Vector2 v = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * q; if (i == 0) p.MoveTo(v); else p.LineTo(v); }
            p.ClosePath(); p.Fill();
        }

        Label tip;
        /// A small box beside the pointer; empty text hides it.
        protected void Tip(string text, Vector2 at)
        {
            if (tip == null) { if (text == "") return; tip = new Label { pickingMode = PickingMode.Ignore }; tip.AddToClassList("tip"); Add(tip); }
            tip.style.display = text == "" ? DisplayStyle.None : DisplayStyle.Flex; if (text == "") return; tip.text = text; tip.BringToFront();
            bool right = at.x < contentRect.width * 0.55f; tip.style.left = right ? at.x + 12 : StyleKeyword.Auto; tip.style.right = right ? StyleKeyword.Auto : contentRect.width - at.x + 12; tip.style.top = Mathf.Clamp(at.y - 20, 4, Mathf.Max(contentRect.height - 70, 4));
        }
    }

    public sealed class LineChart : Plot
    {
        readonly List<(string name, IList<double> x, IList<double> y, Color c)> lines = new List<(string, IList<double>, IList<double>, Color)>();
        double cursor = double.NaN, hover = double.NaN; Vector2? mark; string xName = "";
        /// Dragging sets a value on the x axis.
        public Action<double> scrub;
        /// Names at the ends of the lines instead of a legend, for ordered families of curves.
        public bool endNames;

        public LineChart()
        {
            RegisterCallback<PointerDownEvent>(e => { if (scrub == null || lines.Count == 0) return; this.CapturePointer(e.pointerId); scrub(X(e.localPosition)); });
            RegisterCallback<PointerMoveEvent>(e => { if (this.HasPointerCapture(e.pointerId)) scrub(X(e.localPosition)); Hover(e.localPosition); });
            RegisterCallback<PointerUpEvent>(e => { if (this.HasPointerCapture(e.pointerId)) this.ReleasePointer(e.pointerId); });
            RegisterCallback<PointerLeaveEvent>(_ => { hover = double.NaN; Tip("", default); MarkDirtyRepaint(); });
        }

        double X(Vector2 q) { Rect a = Area; return x0 + (x1 - x0) * Mathf.Clamp01((q.x - a.x) / a.width); }

        static int Nearest(IList<double> x, double at) { int k = 0; for (int i = 1; i < x.Count; i++) if (Math.Abs(x[i] - at) < Math.Abs(x[k] - at)) k = i; return k; }

        void Hover(Vector2 q)
        {
            if (lines.Count == 0 || lines[0].x.Count < 2) { Tip("", q); return; } hover = lines[0].x[Nearest(lines[0].x, X(q))]; string t = xName + "  " + Palette.Num(hover);
            for (int i = lines.Count - 1; i >= 0; i--) if (lines[i].x.Count > 0) t += "\n" + lines[i].name + "  " + Palette.Num(lines[i].y[Nearest(lines[i].x, hover)]);
            Tip(t, q); MarkDirtyRepaint();
        }

        public void Set(string x, string y, bool zero, params (string name, IList<double> x, IList<double> y, Color c)[] data)
        {
            lines.Clear(); lines.AddRange(data); xName = x; R = endNames ? 54 : 12; Axes(x, y); double a = 1e30, b = -1e30, c = 1e30, d = -1e30;
            foreach (var l in lines) for (int i = 0; i < l.x.Count; i++) { a = Math.Min(a, l.x[i]); b = Math.Max(b, l.x[i]); c = Math.Min(c, l.y[i]); d = Math.Max(d, l.y[i]); }
            if (mark is Vector2 m) { b = Math.Max(b, m.x); c = Math.Min(c, m.y); d = Math.Max(d, m.y); }
            if (a > b) { a = c = 0; b = d = 1; } Range(a, b, c, d, zero); Refresh();
        }

        public void Cursor(double x) { cursor = x; MarkDirtyRepaint(); }
        /// A cross at one point; call before Set, so the axes reach it.
        public void Mark(double x, double y) => mark = new Vector2((float)x, (float)y);

        protected override void Extra()
        {
            if (lines.Count < 2) return;
            if (endNames)
            {
                // Pushed apart where the curves end close together.
                var at = new List<(float y, string s)>(); foreach (var l in lines) if (l.x.Count > 0) at.Add((P(x1, l.y[l.y.Count - 1]).y, l.name)); at.Sort((a, b) => a.y.CompareTo(b.y)); float low = -1e9f;
                foreach ((float y, string s) in at) { float q = Mathf.Max(y - 7, low + 12); low = q; Text(s, Area.xMax + 5, q, R, TextAnchor.MiddleLeft); }
                return;
            }
            foreach ((string s, float x, Color _) in Legend()) Text(s, x + 14, 7, 90, TextAnchor.UpperLeft);
        }

        /// Names from the right edge, each behind a short stroke of its line.
        IEnumerable<(string, float, Color)> Legend() { float x = contentRect.width - 8; for (int i = lines.Count - 1; i >= 0; i--) { x -= lines[i].name.Length * 6.4f + 24; yield return (lines[i].name, x, lines[i].c); } }

        protected override void Draw(Painter2D p)
        {
            base.Draw(p); p.lineWidth = 2; p.lineJoin = LineJoin.Round; void Line(Vector2 a, Vector2 b) { p.BeginPath(); p.MoveTo(a); p.LineTo(b); p.Stroke(); }
            foreach (var l in lines)
            {
                if (l.x.Count < 2) continue; p.strokeColor = l.c; p.BeginPath(); int step = Math.Max(1, l.x.Count / 600); p.MoveTo(P(l.x[0], l.y[0]));
                for (int i = step; i < l.x.Count; i += step) p.LineTo(P(l.x[i], l.y[i])); p.LineTo(P(l.x[l.x.Count - 1], l.y[l.x.Count - 1])); p.Stroke();
            }
            if (lines.Count > 1 && !endNames) foreach ((string _, float x, Color c) in Legend()) { p.strokeColor = c; Line(new Vector2(x, 15), new Vector2(x + 10, 15)); }
            if (mark is Vector2 m) { Vector2 q = P(m.x, m.y); p.strokeColor = Palette.Ink; Line(q + new Vector2(-6, -6), q + new Vector2(6, 6)); Line(q + new Vector2(-6, 6), q + new Vector2(6, -6)); }
            p.lineWidth = 1; if (!double.IsNaN(cursor)) { p.strokeColor = Palette.Ink; Line(P(cursor, y0), P(cursor, y1)); }
            if (double.IsNaN(hover) || lines.Count == 0) return; p.strokeColor = Palette.Muted; Line(P(hover, y0), P(hover, y1));
            foreach (var l in lines) if (l.x.Count > 0) { int k = Nearest(l.x, hover); Vector2 q = P(l.x[k], l.y[k]); Marker(p, q, 5, Palette.Surface, 0); Marker(p, q, 3.5f, l.c, 0); }
        }
    }

    /// Speed against tilt: filled where trimmed level flight is possible.
    public sealed class CorridorChart : Plot
    {
        AnalysisResult r;
        public void Set(AnalysisResult a) { r = a; Axes("Airspeed (m/s)", "Level flight possible: " + a.corridorAxis); if (a.corridorSpeeds.Count > 1) { x0 = 0; x1 = a.corridorSpeeds[a.corridorSpeeds.Count - 1]; y0 = a.corridorAngles[0]; y1 = a.corridorAngles[a.corridorAngles.Count - 1]; } Refresh(); }
        protected override void Draw(Painter2D p)
        {
            if (r != null && r.corridor.Count > 0)
            {
                int nv = r.corridorSpeeds.Count, na = r.corridorAngles.Count; Rect a = Area; float w = a.width / (nv - 1), h = a.height / (na - 1); p.fillColor = new Color(Palette.Accent.r, Palette.Accent.g, Palette.Accent.b, 0.55f);
                for (int i = 0; i < na; i++) for (int j = 0; j < nv; j++) if (r.corridor[i * nv + j] == 1)
                {
                    Vector2 c = P(r.corridorSpeeds[j], r.corridorAngles[i]); float l = Mathf.Max(a.x, c.x - w / 2), q = Mathf.Min(a.xMax, c.x + w / 2), t = Mathf.Max(a.y, c.y - h / 2), b = Mathf.Min(a.yMax, c.y + h / 2);
                    p.BeginPath(); p.MoveTo(new Vector2(l, t)); p.LineTo(new Vector2(q, t)); p.LineTo(new Vector2(q, b)); p.LineTo(new Vector2(l, b)); p.ClosePath(); p.Fill();
                }
            }
            base.Draw(p);
        }
    }

    /// Two metrics against each other with the Pareto front joined up.
    public sealed class ParetoChart : Plot
    {
        IList<StudyRow> rows; Metric mx, my; int[] front; int selected = -1; public Action<int> picked;
        static readonly string[] Kinds = { "Multicopter", "Lift+cruise", "Tilt-rotor", "Tilt-wing" };
        public ParetoChart()
        {
            RegisterCallback<PointerDownEvent>(e => { int k = Near(e.localPosition); if (k >= 0) picked?.Invoke(k); });
            RegisterCallback<PointerMoveEvent>(e => { int k = Near(e.localPosition); Tip(k < 0 ? "" : rows[k].designName + "\n" + mx.label + "  " + mx.Text(rows[k]) + "\n" + my.label + "  " + my.Text(rows[k]), e.localPosition); });
            RegisterCallback<PointerLeaveEvent>(_ => Tip("", default));
        }

        IEnumerable<(int, float)> Legend() { float x = contentRect.width - 8; for (int k = 3; k >= 0; k--) { bool any = false; if (rows != null) foreach (StudyRow r in rows) any |= Palette.Kind(r.configuration) == k; if (!any) continue; x -= Kinds[k].Length * 6.2f + 24; yield return (k, x); } }
        protected override void Extra() { foreach ((int k, float x) in Legend()) Text(Kinds[k], x + 16, 7, 90, TextAnchor.UpperLeft); }
        int Near(Vector2 q) { int k = -1; float d = 16; if (rows != null) for (int i = 0; i < rows.Count; i++) { if (front[i] < 0) continue; float e = Vector2.Distance(q, P(mx.get(rows[i]), my.get(rows[i]))); if (e < d) { d = e; k = i; } } return k; }

        public void Set(IList<StudyRow> r, Metric x, Metric y, int sel)
        {
            rows = r; mx = x; my = y; selected = sel; front = Pareto.Fronts(r, new[] { x, y }); double a = 1e30, b = -1e30, c = 1e30, d = -1e30;
            for (int i = 0; i < r.Count; i++) if (front[i] >= 0) { double u = x.get(r[i]), v = y.get(r[i]); a = Math.Min(a, u); b = Math.Max(b, u); c = Math.Min(c, v); d = Math.Max(d, v); }
            if (a > b) { a = c = 0; b = d = 1; } double px = 0.06 * Math.Max(b - a, 1e-6); Range(a - px, b + px, c, d);
            string Dir(Metric m) => m.label + (m.unit == "" ? "" : " (" + m.unit + ")") + (m.better == 0 ? "" : m.better > 0 ? ", higher is better" : ", lower is better");
            Axes(Dir(x), Dir(y)); Refresh();
        }

        protected override void Draw(Painter2D p)
        {
            base.Draw(p); if (rows == null) return; foreach ((int k, float x) in Legend()) Marker(p, new Vector2(x + 7, 15), 5, Palette.Series[k], k); var best = new List<Vector2>();
            for (int i = 0; i < rows.Count; i++) if (front[i] == 0) best.Add(P(mx.get(rows[i]), my.get(rows[i])));
            best.Sort((a, b) => a.x.CompareTo(b.x)); if (best.Count > 1) { p.lineWidth = 1.5f; p.strokeColor = Palette.Muted; p.BeginPath(); p.MoveTo(best[0]); for (int i = 1; i < best.Count; i++) p.LineTo(best[i]); p.Stroke(); }
            for (int i = 0; i < rows.Count; i++)
            {
                if (front[i] < 0) continue; int k = Palette.Kind(rows[i].configuration); Vector2 c = P(mx.get(rows[i]), my.get(rows[i])); float q = front[i] == 0 ? 6 : 4.5f;
                if (i == selected) Marker(p, c, q + 5, Color.white, k); Marker(p, c, q + 2, Palette.Surface, k); Marker(p, c, q, Palette.Series[k], k);
            }
        }
    }

    /// Hexagonal component plane with the designs on their nodes.
    public sealed class SomView : VisualElement
    {
        SelfOrganizingMap map; IList<StudyRow> rows; Func<int, double> value; double lo, hi; int selected; public Action<int> picked; readonly Label title = new Label(), scale = new Label(); readonly bool big; public Action clicked;

        public SomView(bool large)
        {
            big = large; AddToClassList("som"); title.AddToClassList("som-title"); scale.AddToClassList("som-scale"); Add(title); Add(scale); title.pickingMode = scale.pickingMode = PickingMode.Ignore;
            generateVisualContent += c => Draw(c.painter2D);
            RegisterCallback<PointerDownEvent>(e =>
            {
                clicked?.Invoke(); if (map == null || picked == null) return; int k = -1; float d = Cell() * 0.9f;
                for (int i = 0; i < rows.Count; i++) { float q = Vector2.Distance(e.localPosition, Spot(i)); if (q < d) { d = q; k = i; } }
                if (k >= 0) picked(k);
            });
        }

        public void Set(SelfOrganizingMap m, IList<StudyRow> r, string name, Func<int, double> v, int sel)
        {
            map = m; rows = r; value = v; selected = sel; lo = 1e30; hi = -1e30; for (int i = 0; i < m.weights.Length; i++) { lo = Math.Min(lo, v(i)); hi = Math.Max(hi, v(i)); }
            title.text = name; scale.text = Palette.Num(lo) + "  to  " + Palette.Num(hi); MarkDirtyRepaint();
        }

        float Cell() => Mathf.Min((contentRect.width - 16) / (map.width + 0.6f), (contentRect.height - 42) / (map.height * 0.866f + 0.3f));
        Vector2 Node(int q)
        {
            float s = Cell(), w = s * (map.width + 0.5f), h = s * (map.height * 0.866f + 0.29f); int x = q % map.width, y = q / map.width;
            return new Vector2((contentRect.width - w) / 2 + s * (float)(SelfOrganizingMap.X(x, y) + 0.5), 22 + (contentRect.height - 42 - h) / 2 + s * (float)(SelfOrganizingMap.Y(y) + 0.58));
        }

        /// Designs that share a node sit on a small ring.
        Vector2 Spot(int i)
        {
            int n = map.bestNode[i], k = 0, c = 0; for (int j = 0; j < map.bestNode.Length; j++) if (map.bestNode[j] == n) { if (j < i) k++; c++; }
            Vector2 p = Node(n); if (c > 1) { float a = 2 * Mathf.PI * k / c; p += new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * Cell() * 0.27f; } return p;
        }

        void Draw(Painter2D p)
        {
            if (map == null || contentRect.width < 30) return; float s = Cell() / Mathf.Sqrt(3);
            for (int q = 0; q < map.weights.Length; q++)
            {
                p.fillColor = Palette.Ramp(hi - lo < 1e-12 ? 0.5 : (value(q) - lo) / (hi - lo)); Vector2 c = Node(q); p.BeginPath();
                for (int k = 0; k < 6; k++) { float a = Mathf.PI / 3 * k + Mathf.PI / 6; Vector2 v = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * s * 0.98f; if (k == 0) p.MoveTo(v); else p.LineTo(v); }
                p.ClosePath(); p.Fill();
            }
            float r = big ? Mathf.Clamp(Cell() * 0.16f, 4, 8) : 2.2f;
            for (int i = 0; i < rows.Count; i++)
            {
                Vector2 c = Spot(i); int k = Palette.Kind(rows[i].configuration); if (!big) { Plot.Marker(p, c, i == selected ? 4 : r, i == selected ? Color.white : Palette.Surface, 0); continue; }
                if (i == selected) Plot.Marker(p, c, r + 6, Color.white, k); Plot.Marker(p, c, r + 2.5f, Palette.Surface, k); Plot.Marker(p, c, r, Palette.Series[k], k);
            }
        }
    }
}
