using System;

namespace SoraFlightLab.Evtol
{
    /// A drawing laid over one view of the aircraft, with a ruler to bring it to size. All in metres in the plane of
    /// the view, from the design origin: x to the right and y up as seen.
    [Serializable]
    public sealed class ReferenceSheet
    {
        public string file = "";
        public double x, y, width = 10, angleDeg, opacity = 0.5;
        public bool inFront = true, visible = true;
        public double ax = -1, ay, bx = 1, by;

        public double RulerLength => Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));

        /// Scales the drawing about the ruler's first end, so that what the ruler spans becomes the given length.
        public void Calibrate(double length)
        {
            double now = RulerLength; if (now < 1e-3) throw new ArgumentException("Lay the ruler along something of known length first.");
            if (!(length > 0.001 && length < 1000)) throw new ArgumentException("The true length must be more than zero.");
            double s = length / now; x = ax + (x - ax) * s; y = ay + (y - ay) * s; bx = ax + (bx - ax) * s; by = ay + (by - ay) * s; width *= s;
        }

        /// Turns the drawing about the ruler's first end until the ruler is level, or upright if that is nearer.
        public void Level()
        {
            double l = RulerLength; if (l < 1e-3) throw new ArgumentException("Lay the ruler along a line that should be level or upright first.");
            double a = Math.Atan2(by - ay, bx - ax), turn = Math.Round(a / (Math.PI / 2)) * (Math.PI / 2) - a, c = Math.Cos(turn), s = Math.Sin(turn);
            double dx = x - ax, dy = y - ay; x = ax + c * dx - s * dy; y = ay + s * dx + c * dy; angleDeg = Num.Wrap((angleDeg + turn / Num.Deg) * Num.Deg) / Num.Deg;
            dx = bx - ax; dy = by - ay; bx = ax + c * dx - s * dy; by = ay + s * dx + c * dy;
        }
    }

    [Serializable]
    public sealed class ReferenceSet
    {
        public ReferenceSheet front = new ReferenceSheet(), side = new ReferenceSheet(), top = new ReferenceSheet();
        public ReferenceSheet this[int view] => view == 0 ? front : view == 1 ? side : top;
        public static readonly string[] Names = { "front", "side", "top" };
    }
}
