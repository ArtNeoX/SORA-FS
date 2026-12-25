using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    public enum FailureKind { None, MotorOut, PowerLoss, TiltJam, GnssLoss, AirspeedLoss }
    public enum FailureTrigger { Time, Transition, Approach }

    [Serializable] public class FailureEvent
    {
        public FailureKind kind = FailureKind.None;
        public FailureTrigger trigger = FailureTrigger.Transition;
        /// Seconds for Time. For Transition, the airspeed over the wing-borne speed (0 to 1) while
        /// accelerating. For Approach, metres above the pad.
        public double at = 0.6;
        public string rotor = "";            // empty: chosen from the seed
        public double remainingPower = 0.35;  // PowerLoss: battery power still available
    }

    [Serializable] public class WindSettings
    {
        public double speed = 0;             // mean at 10 m, m/s
        public double fromDeg = 315;         // where it blows from, clockwise from north
        public double shearExponent = 0.27;  // power law, dense city
        public double turbulence = 0.15;     // intensity at 10 m
        public bool buildings = true;        // use the precomputed city field when there is one
    }

    /// scenarios/*.json: a mission, its wind and its failures.
    [Serializable] public class Scenario
    {
        public string id = "FlatGround", name = "Flat ground circuit";
        public bool city;
        public Double3 start = Double3.Zero;            // pad surface, local east / up / north
        public List<Double3> waypoints = new List<Double3>();
        public Double3 pad = new Double3(0, 0, 0);      // landing pad surface
        public double padRadius = 9;
        public double gateHeight = 25;                  // m above the pad where the vertical descent starts
        public double cruiseAltitude = 120;             // local metres
        public double cruiseSpeed = 0;                  // 0: the design's own best-range speed
        public WindSettings wind = new WindSettings();
        public List<FailureEvent> failures = new List<FailureEvent>();
        public double timeLimit = 420;

        public Scenario Clone()
        {
            var s = (Scenario)MemberwiseClone();
            s.waypoints = new List<Double3>(waypoints);
            s.wind = new WindSettings { speed = wind.speed, fromDeg = wind.fromDeg, shearExponent = wind.shearExponent, turbulence = wind.turbulence, buildings = wind.buildings };
            s.failures = new List<FailureEvent>();
            foreach (FailureEvent f in failures) s.failures.Add(new FailureEvent { kind = f.kind, trigger = f.trigger, at = f.at, rotor = f.rotor, remainingPower = f.remainingPower });
            return s;
        }

        /// A 3 km circuit; with a ground grid both pads stand on the terrain and the legs clear it.
        public static Scenario FlatGround(GroundGrid g = null)
        {
            double At(double x, double z) => g == null ? 0 : g.At(x, z);
            double high = 0; if (g != null) { high = double.MinValue; for (double x = -300; x <= 3300; x += 100) for (double z = -300; z <= 2900; z += 100) high = Math.Max(high, g.At(x, z)); }
            double y = 120 + high;
            return new Scenario
            {
                start = new Double3(0, At(0, 0), 0), cruiseAltitude = y, pad = new Double3(3000, At(3000, 0), 0),
                waypoints = { new Double3(0, y, 1800), new Double3(1500, y, 2600), new Double3(3000, y, 1800) }
            };
        }

        /// Levels pads for the start and for a landing on the ground; returns the ground with them.
        public GroundGrid PlacePads(GroundGrid g)
        {
            g = g.WithPad(start.x, start.z, out start.y); return city ? g : g.WithPad(pad.x, pad.z, out pad.y);
        }

        /// The showcase: across the city from the south-east to a rooftop, in north-westerly wind.
        public static Scenario Rooftop(CityData city, double windSpeed = 8, double fromDeg = 315, int vertiport = 0, GroundGrid g = null)
        {
            Vertiport p = city.vertiports[vertiport];
            double tallest = 0; foreach (Building b in city.buildings) tallest = Math.Max(tallest, b.Top);
            double alt = Math.Max(tallest, p.y) + 45;
            // Final approach runs upwind, so the landing is into the wind.
            double a = (fromDeg + 180) * Num.Deg; var down = new Double3(Math.Sin(a), 0, Math.Cos(a)); var side = new Double3(down.z, 0, -down.x);
            Double3 roof = new Double3(p.x, p.y, p.z), start = roof + down * 3600 + side * 900, mid = roof + down * 1700;
            // Raise the gate until the final approach clears every building beside the path by 25 m.
            double gate = 25;
            foreach (Building b in city.buildings)
                for (int i = 0; i < b.x.Count; i++)
                {
                    Double3 r = new Double3(b.x[i] - p.x, 0, b.z[i] - p.z); double along = Double3.Dot(r, down);
                    if (along < 0 || Math.Abs(Double3.Dot(r, side)) > 60) continue;
                    gate = Math.Max(gate, b.Top + 25 - p.y - Math.Max(along - 25, 0) * Autopilot.ApproachSlope);
                }
            // Rising ground under the first leg lifts the whole cruise.
            if (g != null) for (double t = 0; t <= 1; t += 0.05) { Double3 q = start + (roof - start) * t; alt = Math.Max(alt, g.At(q.x, q.z) + 90); }
            return new Scenario
            {
                gateHeight = gate, id = "ShinjukuRooftop", name = "Rooftop landing: " + p.name, city = true,
                start = new Double3(start.x, g == null ? 0 : g.At(start.x, start.z), start.z), waypoints = { new Double3(mid.x, alt, mid.z) }, pad = roof, padRadius = p.radius,
                cruiseAltitude = alt, wind = new WindSettings { speed = windSpeed, fromDeg = fromDeg }
            };
        }
    }

    /// The air and the surfaces around the aircraft.
    public interface IEnvironment
    {
        Double3 Wind(Double3 position, double time);
        double SurfaceBelow(Double3 position);
        bool Collides(Double3 position, double radius);
    }
}
