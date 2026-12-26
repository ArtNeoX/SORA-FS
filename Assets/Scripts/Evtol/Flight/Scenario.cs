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
        public double climbOut = 20;                    // m straight up from the start before flying off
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

        /// The lab's flight test: round and back to a second pad beside the start. The corners are 45 degrees, which
        /// the autopilot flies without braking out of cruise.
        public static Scenario Circuit(GroundGrid g, CityModel city = null)
        {
            double high = double.MinValue; for (double x = -300; x <= 3200; x += 100) for (double z = -2500; z <= 2500; z += 100) high = Math.Max(high, g.At(x, z));
            double y = 120 + high;
            var s = new Scenario
            {
                id = "Circuit", name = "Circuit", start = new Double3(0, g.At(0, 0), 0), cruiseAltitude = y, pad = new Double3(-40, g.At(-40, 0), 0), timeLimit = 900,
                waypoints = { new Double3(0, y, 1300), new Double3(900, y, 2200), new Double3(2000, y, 2200), new Double3(2900, y, 1300), new Double3(2900, y, -1300), new Double3(2000, y, -2200), new Double3(860, y, -2200), new Double3(-40, y, -1300) }
            };
            s.ClearCity(city); return s;
        }

        const double Clear = 25, ClimbSlope = 0.065; // m above any building; winged aircraft climb 4 m/s at 55 m/s

        /// Lifts the route over the city: the legs above every building beside them, and the take-off straight up until
        /// the climb along the first leg clears them too.
        void ClearCity(CityModel city)
        {
            if (city == null) return; double high = double.MinValue; var route = new List<Double3> { start }; route.AddRange(waypoints); route.Add(pad);
            for (int i = 0; i + 1 < route.Count; i++) city.Along(route[i], route[i + 1], 150, (b, _) => high = Math.Max(high, b.Top));
            cruiseAltitude = Math.Max(cruiseAltitude, high + 45); for (int i = 0; i < waypoints.Count; i++) waypoints[i] = new Double3(waypoints[i].x, cruiseAltitude, waypoints[i].z);
            city.Along(start, route[1], 60, (b, along) => climbOut = Math.Max(climbOut, b.Top + Clear - start.y - Math.Max(along - 25, 0) * ClimbSlope));
            climbOut = Math.Min(climbOut, cruiseAltitude - start.y);
        }

        /// Levels pads for the start and for a landing on the ground; returns the ground with them.
        public GroundGrid PlacePads(GroundGrid g)
        {
            g = g.WithPad(start.x, start.z, out start.y); return city ? g : g.WithPad(pad.x, pad.z, out pad.y);
        }

        /// The showcase: across the city to a rooftop, landing into the wind. Without a take-off place it starts
        /// 3.7 km downwind.
        public static Scenario Rooftop(CityModel city, double windSpeed = 8, double fromDeg = 315, int vertiport = 0, GroundGrid g = null, Double3? from = null)
        {
            Vertiport p = city.data.vertiports[vertiport]; double alt = p.y + 45;
            // Final approach runs upwind, so the landing is into the wind.
            double a = (fromDeg + 180) * Num.Deg; var down = new Double3(Math.Sin(a), 0, Math.Cos(a)); var side = new Double3(down.z, 0, -down.x);
            Double3 roof = new Double3(p.x, p.y, p.z), start = from ?? roof + down * 3600 + side * 900, mid = roof + down * 1700;
            // Raise the gate until the final approach clears every building beside the path by 25 m.
            double gate = Clear; city.Along(roof, mid, 60, (b, along) => gate = Math.Max(gate, b.Top + Clear - p.y - Math.Max(along - 25, 0) * Autopilot.ApproachSlope));
            // Rising ground under the first leg lifts the whole cruise.
            if (g != null) for (double t = 0; t <= 1; t += 0.05) { Double3 q = start + (roof - start) * t; alt = Math.Max(alt, g.At(q.x, q.z) + 90); }
            var legs = new List<Double3>(); Double3 off = start - roof; off.y = 0;
            // Coming from upwind, a base leg to one side avoids flying over the pad and turning right round.
            if (Double3.Dot(off, down) < 0.3 * off.Magnitude) { Double3 q = mid + side * (Double3.Dot(off, side) < 0 ? -1500 : 1500); legs.Add(new Double3(q.x, alt, q.z)); }
            legs.Add(new Double3(mid.x, alt, mid.z));
            var s = new Scenario
            {
                timeLimit = from == null ? 420 : 900, gateHeight = gate, id = "TokyoRooftop", name = "Rooftop landing: " + p.name, city = true,
                start = new Double3(start.x, g == null ? 0 : g.At(start.x, start.z), start.z), waypoints = legs, pad = roof, padRadius = p.radius,
                cruiseAltitude = alt, wind = new WindSettings { speed = windSpeed, fromDeg = fromDeg }
            };
            s.ClearCity(city); return s;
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
