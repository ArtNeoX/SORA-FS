using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

namespace SoraFlightLab.Lab
{
    /// Short builders for the controls the lab uses. Two looks share them: white cards and pills
    /// for the frame of the program, dark "win" windows for everything technical.
    public static class Ui
    {
        public static VisualElement Box(VisualElement parent, string css) { var e = new VisualElement(); foreach (string c in css.Split(' ')) e.AddToClassList(c); parent?.Add(e); return e; }
        public static Label Text(VisualElement parent, string text, string css) { var l = new Label(text); foreach (string c in css.Split(' ')) l.AddToClassList(c); parent.Add(l); return l; }

        public static Button Button(VisualElement parent, string text, Action click, string css = "")
        {
            var b = new Button(click) { text = text }; b.AddToClassList("btn"); if (css != "") b.AddToClassList(css); parent.Add(b); return b;
        }

        /// A titled dark window; returns its body.
        public static VisualElement Window(VisualElement parent, string title, string css = "")
        {
            VisualElement w = Box(parent, "win"); if (css != "") foreach (string c in css.Split(' ')) w.AddToClassList(c); Text(w, title, "win-title"); return Box(w, "win-body");
        }

        /// Plane Maker's row of tabs. Rebuilt with the page, so it holds no state.
        public static VisualElement Tabs(VisualElement parent, IList<string> names, int selected, Action<int> pick, string css = "tabs")
        {
            VisualElement r = Box(parent, css);
            for (int i = 0; i < names.Count; i++) { int k = i; var b = new Button(() => pick(k)) { text = names[i] }; b.AddToClassList("tab"); b.EnableInClassList("on", i == selected); r.Add(b); }
            return r;
        }

        /// A bordered box with a centred title; its children flow in columns.
        public static VisualElement Group(VisualElement parent, string title, string css = "cols") { VisualElement g = Box(parent, "group"); if (title != "") Text(g, title, "group-title"); return Box(g, css); }

        public static VisualElement Field(VisualElement parent, string label) { VisualElement f = Box(parent, "field"); Text(f, label, "field-k"); return f; }

        public static Roller Number(VisualElement parent, string label, string unit, double value, Action<double> set, int whole, int decimals, double min = double.NegativeInfinity, double max = double.PositiveInfinity)
        {
            VisualElement f = Field(parent, label); var r = new Roller(value, set, whole, decimals, min, max); f.Add(r); if (unit != "") Text(f, "(" + unit + ")", "unit"); return r;
        }

        public static DropdownField Choice(VisualElement parent, string label, List<string> options, int index, Action<int> set)
        {
            VisualElement f = Field(parent, label); var d = new DropdownField(options, Math.Max(0, Math.Min(index, options.Count - 1))); f.Add(d); d.RegisterValueChangedCallback(_ => set(d.index)); return d;
        }

        public static Toggle Check(VisualElement parent, string label, string note, bool value, Action<bool> set)
        {
            VisualElement f = Field(parent, label); var t = new Toggle(); t.SetValueWithoutNotify(value); f.Add(t); if (note != "") Text(f, "(" + note + ")", "unit"); t.RegisterValueChangedCallback(e => set(e.newValue)); return t;
        }

        public static Label Pair(VisualElement parent, string key, string value = "") { VisualElement r = Box(parent, "pair"); Text(r, key, "pair-k"); return Text(r, value, "pair-v"); }

        /// The numbered section tag: a circle with the number, then a pill with the name.
        public static void Tag(VisualElement parent, string number, string text) { VisualElement r = Box(parent, "tag"); Text(r, number, "tag-n"); Text(r, text, "tag-t"); }

        public static void Show(VisualElement e, bool on) => e.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
    }
}
