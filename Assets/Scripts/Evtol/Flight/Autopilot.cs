using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    public enum FlightPhase { Ground, Takeoff, Transition, Cruise, Approach, Descent, Landed, Manual }

    /// Waypoint mission: vertical takeoff, transition, cruise along the legs, decelerating approach
    /// and vertical landing. It only commands velocities, so it is the same for all configurations.
    public sealed class Autopilot
    {
        public const double ApproachSlope = 0.080;
        readonly Scenario sc; readonly FlightController fc;
        readonly List<Double3> route = new List<Double3>();
        readonly double cruise, decel;
        int leg = 1; double speed, heading, settled; Double3 wind; bool windKnown;
        public FlightPhase phase = FlightPhase.Takeoff;
        public double crossTrack, altitudeError;
        public int Leg => leg;
        public IReadOnlyList<Double3> Route => route;

        public Autopilot(Scenario s, FlightController c, double designCruise)
        {
            sc = s; fc = c;
            cruise = s.cruiseSpeed > 0 ? s.cruiseSpeed : Math.Max(designCruise, c.WingborneSpeed * 1.12);
            decel = c.WingborneSpeed > 0 ? 0.60 : 1.2;
            route.Add(new Double3(s.start.x, s.cruiseAltitude, s.start.z));
            route.AddRange(s.waypoints);
            route.Add(new Double3(s.pad.x, s.pad.y + s.gateHeight, s.pad.z));
            heading = Bearing(route[1] - route[0]);
        }

        const double TurnAccel = 3.2; // m/s², an 18 degree bank

        /// Ground speed along a direction that gives an airspeed in the wind measured on the way, crabbing into it.
        /// Always at least a third of the airspeed, so that a strong headwind cannot stop the flight.
        double GroundSpeed(double airspeed, Double3 d)
        {
            double along = Double3.Dot(wind, d), across = wind.x * d.z - wind.z * d.x;
            return Math.Max(Math.Sqrt(Math.Max(airspeed * airspeed - across * across, 0)) + along, airspeed / 3);
        }

        /// The same course and speed, reached round a curve. A velocity error across the path would otherwise slow the
        /// aircraft down at every corner and swing its nose out of the turn.
        static Double3 Turn(Double3 want, Double3 now)
        {
            now.y = 0; double v = now.Magnitude, w = Math.Sqrt(want.x * want.x + want.z * want.z); if (v < 8 || w < 8) return want;
            double off = Num.Wrap(Bearing(want) - Bearing(now)); if (Math.Abs(off) > 2) return want;
            Double3 f = now / v, r = new Double3(f.z, 0, -f.x); double across = Num.Clamp(v * off / 2.2, -TurnAccel, TurnAccel) / FlightController.VelocityGain;
            Double3 o = f * w + r * across; o.y = want.y; double k = Num.Smooth(8, 16, Math.Min(v, w)); return want * (1 - k) + o * k;
        }

        public static double Bearing(Double3 d) => Math.Atan2(d.x, d.z);
        public double InitialHeading => heading;

        /// Pick the mission up again from wherever the pilot left it.
        public void Resume(SensedState s, bool airborne)
        {
            if (!airborne) { phase = FlightPhase.Takeoff; return; }
            if (phase != FlightPhase.Descent) phase = leg == route.Count - 1 ? FlightPhase.Approach : FlightPhase.Transition;
            speed = Math.Sqrt(s.velocity.x * s.velocity.x + s.velocity.z * s.velocity.z);
        }

        public void Step(SensedState s, bool onGround, double dt)
        {
            Double3 p = s.position, vel = Double3.Zero, air = s.velocity - s.attitude.Rotate(s.airVelocity); air.y = 0;
            wind = windKnown ? wind + (air - wind) * (dt / 4) : air; windKnown = true;
            double accel = 2.5;
            if (phase == FlightPhase.Takeoff)
            {
                double top = Math.Max(sc.start.y + sc.climbOut, 0);
                Double3 hold = new Double3(sc.start.x - p.x, 0, sc.start.z - p.z) * 0.5;
                vel = Limit(hold, 3); vel.y = Num.Clamp(0.8 * (top + 3 - p.y), 0.5, 3);
                if (p.y > top) { phase = FlightPhase.Transition; speed = 0; }
            }
            else if (phase == FlightPhase.Transition || phase == FlightPhase.Cruise || phase == FlightPhase.Approach)
            {
                Double3 a = route[leg - 1], b = route[leg], d = b - a; d.y = 0;
                double len = Math.Max(d.Magnitude, 1); d = d / len;
                Double3 rel = p - a; rel.y = 0;
                double along = Double3.Dot(rel, d), left = len - along;
                Double3 side = rel - d * along;
                // Distance to the route itself: a turn that starts early is not an error on the next leg.
                crossTrack = Distance(p, a, b);
                if (leg > 1) crossTrack = Math.Min(crossTrack, Distance(p, route[leg - 2], a));
                bool last = leg == route.Count - 1;
                if (!last && left < Math.Max(8, TurnLead(d, speed))) { leg++; Step(s, onGround, dt); return; }

                double remaining = left; for (int i = leg + 1; i < route.Count; i++) { Double3 q = route[i] - route[i - 1]; q.y = 0; remaining += q.Magnitude; }
                double allowed = Math.Sqrt(2 * decel * Math.Max(remaining - 4, 0)), top = GroundSpeed(cruise, d), want = Math.Min(top, Math.Min(allowed, 0.35 * remaining + 0.3));
                double ground = Double3.Dot(new Double3(s.velocity.x, 0, s.velocity.z), d), over = Math.Sqrt(s.velocity.x * s.velocity.x + s.velocity.z * s.velocity.z);
                if (over < 8) over = Math.Max(ground, 0);
                // Never let the command run far ahead of the aircraft.
                speed = Math.Min(Num.Clamp(want, speed - 3 * dt, speed + 1.8 * dt), over + 7);
                if (want < top - 0.5 && last) phase = FlightPhase.Approach; else if (speed > 0.93 * top) phase = FlightPhase.Cruise;

                double yRef = a.y + (b.y - a.y) * Num.Clamp(along / len, 0, 1);
                if (last)
                {
                    // Stay at altitude, then a 4.6 degree path to the gate above the pad.
                    double gate = b.y; yRef = Math.Min(a.y, gate + Math.Max(remaining - 25, 0) * ApproachSlope);
                    if (a.y < gate) yRef = Math.Max(a.y, gate);
                }
                altitudeError = p.y - yRef;
                double climb = speed > 15 ? 4 : 2.5;
                Double3 corr = Limit(side * -0.25, Math.Max(3, 0.35 * speed));
                vel = Turn(d * speed + corr, s.velocity);
                vel.y = Num.Clamp(0.45 * (yRef - p.y), -Math.Min(climb, 3.5), climb);
                if (speed > 3) heading = over > 10 && ground > 0 ? Bearing(s.velocity) : Bearing(d);
                if (last && remaining < 6 && Math.Abs(ground) < 1.5 || last && along > len + 2) phase = FlightPhase.Descent;
                accel = 3.2;
            }
            else if (phase == FlightPhase.Descent)
            {
                Double3 e = new Double3(sc.pad.x - p.x, 0, sc.pad.z - p.z);
                double h = p.y - sc.pad.y - 1.5, off = e.Magnitude;
                vel = Limit(e * 0.45, 4);
                double down = h > 8 ? 2.0 : h > 3 ? 1.0 : 0.6;
                // Come back over the pad before going lower.
                if (off > 3 + 0.25 * Math.Max(h, 0) && h > 2) down = off > 8 ? -0.3 : 0;
                vel.y = -down;
                accel = 2.5;
                crossTrack = off;
                settled = onGround ? settled + dt : 0;
                if (settled > 0.6) phase = FlightPhase.Landed;
            }
            if (phase == FlightPhase.Landed) { fc.Idle(dt); return; }
            fc.Velocity(s, vel, heading, accel, dt);
        }

        static double Distance(Double3 p, Double3 a, Double3 b)
        {
            Double3 d = b - a, r = p - a; d.y = r.y = 0;
            double t = Num.Clamp(Double3.Dot(r, d) / Math.Max(d.SqrMagnitude, 1), 0, 1);
            return (r - d * t).Magnitude;
        }

        double TurnLead(Double3 d, double v)
        {
            Double3 n = route[leg + 1] - route[leg]; n.y = 0; n = n.Normalized;
            double ang = Math.Acos(Num.Clamp(Double3.Dot(d, n), -1, 1));
            return Math.Min(v * v / (0.92 * TurnAccel) * Math.Tan(0.5 * Math.Min(ang, 2.4)) + v * 1.6, 1000);
        }

        static Double3 Limit(Double3 v, double max) { double m = v.Magnitude; return m > max ? v * (max / m) : v; }
    }
}
