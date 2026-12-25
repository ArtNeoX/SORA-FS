using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace SoraFlightLab.Lab
{
    /// A number with an up and a down arrow on every digit, as in X-Plane's Plane Maker. Click or
    /// hold an arrow, turn the wheel over a digit, or click the digits and type.
    public sealed class Roller : VisualElement
    {
        const float Slot = 11, Dot = 5, Pad = 5, Arrow = 9, Box = 19;
        readonly double min, max; readonly int whole, decimals; readonly bool signed; readonly Action<double> set;
        readonly List<(float x, int power, Label text)> digits = new List<(float, int, Label)>(); readonly Label sign; TextField typing;
        double value; int hover = -1, hoverWay; IVisualElementScheduledItem repeat;

        public double Value => value;

        public Roller(double v, Action<double> changed, int wholeDigits, int decimalDigits, double lowest, double highest)
        {
            set = changed; min = lowest; max = highest; decimals = decimalDigits; signed = min < 0; value = v;
            // Room for the value that is already there, whatever the layout asked for.
            whole = Math.Max(wholeDigits, (int)Math.Floor(Math.Log10(Math.Max(Math.Abs(v), 1))) + 1);
            AddToClassList("roller"); focusable = true; float x = Pad;
            if (signed) { sign = Cell(x); x += Slot - 3; }
            for (int p = whole - 1; p >= -decimals; p--)
            {
                if (p == -1) { Cell(x, Dot).text = "."; x += Dot; }
                digits.Add((x, p, Cell(x))); x += Slot;
            }
            style.width = x + Pad; style.height = 2 * Arrow + Box; Write();
            generateVisualContent += c => Draw(c.painter2D);
            RegisterCallback<PointerMoveEvent>(e => Hover(e.localPosition)); RegisterCallback<PointerLeaveEvent>(_ => Hover(new Vector2(-1, -1)));
            RegisterCallback<PointerDownEvent>(Down); RegisterCallback<PointerUpEvent>(e => { repeat?.Pause(); if (this.HasPointerCapture(e.pointerId)) this.ReleasePointer(e.pointerId); });
            RegisterCallback<PointerCaptureOutEvent>(_ => repeat?.Pause()); RegisterCallback<DetachFromPanelEvent>(_ => repeat?.Pause());
            RegisterCallback<WheelEvent>(e => { int i = At(e.localMousePosition.x); if (i < 0 || typing != null) return; Step(digits[i].power, e.delta.y < 0 ? 1 : -1); e.StopPropagation(); });
        }

        Label Cell(float x, float width = Slot)
        {
            var l = new Label { pickingMode = PickingMode.Ignore }; l.AddToClassList("roller-digit"); l.style.left = x; l.style.top = Arrow; l.style.width = width; l.style.height = Box; Add(l); return l;
        }

        public void Show(double v) { value = v; Write(); }

        void Write()
        {
            string s = Math.Abs(value).ToString("F" + decimals, CultureInfo.InvariantCulture).Replace(".", "").PadLeft(whole + decimals, '0'); int extra = s.Length - digits.Count;
            for (int i = 0; i < digits.Count; i++) digits[i].text.text = extra > 0 ? "9" : s[i].ToString();
            if (sign != null) sign.text = value < 0 && s.Trim('0') != "" ? "-" : "";
        }

        int At(float x) { for (int i = 0; i < digits.Count; i++) if (x >= digits[i].x && x < digits[i].x + Slot) return i; return -1; }

        void Hover(Vector2 p)
        {
            int i = At(p.x), way = p.y < 0 ? 0 : p.y < Arrow + 2 ? 1 : p.y > Arrow + Box - 2 ? -1 : 0; if (way == 0) i = -1;
            if (i == hover && way == hoverWay) return; hover = i; hoverWay = way; MarkDirtyRepaint();
        }

        void Down(PointerDownEvent e)
        {
            if (typing != null || e.button != 0) return; Hover(e.localPosition); e.StopPropagation();
            if (hover < 0) { if (signed && e.localPosition.x < Pad + Slot - 3) Put(-value); else Type(); return; }
            int power = digits[hover].power, way = hoverWay; Step(power, way); this.CapturePointer(e.pointerId);
            repeat?.Pause(); repeat = schedule.Execute(() => Step(power, way)).StartingIn(400).Every(70);
        }

        void Step(int power, int way) => Put(value + way * Math.Pow(10, power));

        void Put(double v)
        {
            v = Math.Round(Math.Min(Math.Max(v, min), max), 6); double top = Math.Pow(10, whole) - Math.Pow(10, -decimals);
            v = Math.Min(Math.Max(v, -top), top); if (v == value) return; value = v; Write(); set(v);
        }

        void Type()
        {
            typing = new TextField { value = value.ToString("0.####", CultureInfo.InvariantCulture) }; typing.AddToClassList("roller-typing"); typing.style.top = Arrow; typing.style.height = Box; Add(typing); TextField f = typing;
            void Close(bool keep)
            {
                if (typing != f) return; typing = null; string t = f.value.Replace(',', '.'); f.RemoveFromHierarchy();
                if (keep && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && !double.IsNaN(v) && !double.IsInfinity(v)) Put(v);
            }
            f.RegisterCallback<FocusOutEvent>(_ => Close(true));
            f.RegisterCallback<KeyDownEvent>(k => { if (k.keyCode == KeyCode.Return || k.keyCode == KeyCode.KeypadEnter) Close(true); else if (k.keyCode == KeyCode.Escape) Close(false); }, TrickleDown.TrickleDown);
            f.schedule.Execute(() => { f.Focus(); f.SelectAll(); });
        }

        void Draw(Painter2D p)
        {
            float w = contentRect.width; const float r = 4; p.fillColor = new Color(0.105f, 0.105f, 0.113f); p.strokeColor = new Color(0.40f, 0.40f, 0.42f); p.lineWidth = 1; p.BeginPath();
            p.MoveTo(new Vector2(r, Arrow)); p.ArcTo(new Vector2(w, Arrow), new Vector2(w, Arrow + r), r); p.ArcTo(new Vector2(w, Arrow + Box), new Vector2(w - r, Arrow + Box), r); p.ArcTo(new Vector2(0, Arrow + Box), new Vector2(0, Arrow + Box - r), r); p.ArcTo(new Vector2(0, Arrow), new Vector2(r, Arrow), r); p.ClosePath(); p.Fill(); p.Stroke();
            for (int i = 0; i < digits.Count; i++)
                for (int way = 1; way >= -1; way -= 2)
                {
                    float x = digits[i].x + Slot / 2, tip = way > 0 ? 2 : 2 * Arrow + Box - 2, foot = way > 0 ? Arrow - 2 : Arrow + Box + 2;
                    p.fillColor = i == hover && way == hoverWay ? Color.white : new Color(0.60f, 0.60f, 0.62f); p.BeginPath(); p.MoveTo(new Vector2(x, tip)); p.LineTo(new Vector2(x + 3.5f, foot)); p.LineTo(new Vector2(x - 3.5f, foot)); p.ClosePath(); p.Fill();
                }
        }
    }
}
