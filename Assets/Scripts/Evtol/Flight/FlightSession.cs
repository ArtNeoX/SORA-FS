using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    /// Stick inputs, all -1 to 1 except lift (0 to 1) and tilt (degrees).
    public struct PilotInput { public double pitch, roll, yaw, climb, lift, push, tiltDeg; }

    public enum ControlMode { Autopilot, FlyByWire, Direct }

    [Serializable] public struct FlightSample
    {
        public float t, x, y, z, qx, qy, qz, qw, airspeed, groundSpeed, climb, pitch, roll, tilt, power, energy, wind, margin, cross, altError;
        public int phase, mode;
    }

    [Serializable] public class FlightResult
    {
        public string scenario = "", failure = "", outcome = "";
        public int seed;
        public double windSpeed;
        public bool success, crashed, landed, autopilotOnly;
        public double duration, energyKwh, distanceKm;
        public double trackingRms, altitudeRms;  // m, on the route legs
        public double landingError, touchdownSpeed;
        public double controlMargin;             // 95th percentile of the most loaded effector, 0 to 1
        public double maxTiltDeg;
        public double recoveryTime = -1;         // s after a failure, -1 without one or never recovered
        public bool failureHappened;
    }

    /// One flight: dynamics, controller, autopilot or pilot, failures, and the recording.
    public sealed class FlightSession
    {
        public readonly FlightModel sim; public readonly FlightController fbw; public readonly Autopilot autopilot;
        public readonly Scenario scenario; public readonly FlightResult result = new FlightResult();
        public readonly List<FlightSample> samples = new List<FlightSample>();
        /// One entry per sample when recordLoads is on. Kept in memory only, not in the log file.
        public readonly List<LoadState> loads = new List<LoadState>(); public bool recordLoads;
        public ControlMode mode = ControlMode.Autopilot;
        public bool done;
        readonly Random rng; readonly bool[] fired; readonly List<float> margins = new List<float>();
        Double3 drift, driftVel, wish; double pilotHeading, sumCross, sumAlt, calm, failTime = -1, frozenSpeed; int nTrack, nAlt, tick; bool levelled;
        bool gnssLost, airspeedLost; double airspeedLostAt; string failedRotor = "";
        public readonly List<string> events = new List<string>();
        public FlightPhase Phase => mode == ControlMode.Autopilot ? autopilot.phase : FlightPhase.Manual;

        public FlightSession(AircraftModel m, Scenario sc, IEnvironment env, double cruiseSpeed, int seed)
        {
            scenario = sc; rng = new Random(seed * 7919 + 17);
            sim = new FlightModel(m, env); fbw = new FlightController(sim);
            autopilot = new Autopilot(sc, fbw, cruiseSpeed);
            pilotHeading = autopilot.InitialHeading;
            sim.PlaceOnPad(sc.start, pilotHeading);
            fired = new bool[sc.failures.Count];
            result.scenario = sc.id; result.seed = seed; result.windSpeed = sc.wind.speed; result.autopilotOnly = true;
            foreach (FailureEvent f in sc.failures) if (f.kind != FailureKind.None) result.failure += (result.failure == "" ? "" : "+") + f.kind;
        }

        public SensedState Sense()
        {
            var s = new SensedState { position = sim.position + drift, velocity = sim.velocity + driftVel, rate = sim.rate, attitude = sim.attitude, airVelocity = sim.airVelocity, airspeed = sim.airspeed };
            if (airspeedLost)
            {
                // The probe freezes; after a second the monitor swaps to GNSS ground speed.
                s.airspeed = sim.time - airspeedLostAt < 1 ? frozenSpeed : Math.Sqrt(s.velocity.x * s.velocity.x + s.velocity.z * s.velocity.z);
                // No flow angles either: assume still air ahead, so the path through the air is the one over the ground.
                Double3 body = s.attitude.Conjugate.Rotate(s.velocity); s.airVelocity = new Double3(0, body.y, body.z);
            }
            return s;
        }

        public void SetMode(ControlMode next)
        {
            if (next == mode) return;
            sim.attitude.ToAttitude(out pilotHeading, out _, out _);
            wish = sim.velocity;
            if (next == ControlMode.Autopilot) autopilot.Resume(Sense(), !sim.onGround); else result.autopilotOnly = false;
            mode = next;
            events.Add(sim.time.ToString("F1", CultureInfo.InvariantCulture) + " s  control: " + next);
        }

        public void Trigger(FailureEvent f)
        {
            string what = f.kind.ToString();
            switch (f.kind)
            {
                case FailureKind.MotorOut:
                    int i = sim.model.design.rotors.FindIndex(r => r.name == f.rotor);
                    if (i < 0) { var lifters = new List<int>(); for (int k = 0; k < sim.motorFailed.Length; k++) if (sim.model.rotors[k].def.IsLifter) lifters.Add(k); i = lifters[rng.Next(lifters.Count)]; }
                    sim.motorFailed[i] = true; failedRotor = sim.model.rotors[i].def.name; what += " " + failedRotor; break;
                case FailureKind.PowerLoss: sim.batteryPowerFraction = f.remainingPower; break;
                case FailureKind.TiltJam: sim.tiltJammed = true; break;
                case FailureKind.GnssLoss: gnssLost = true; double a = rng.NextDouble() * 2 * Math.PI; driftVel = new Double3(Math.Cos(a), 0, Math.Sin(a)) * 0.05; break;
                case FailureKind.AirspeedLoss: airspeedLost = true; airspeedLostAt = sim.time; frozenSpeed = sim.airspeed; break;
                default: return;
            }
            if (failTime < 0) failTime = sim.time;
            result.failureHappened = true; calm = 0;
            events.Add(sim.time.ToString("F1", CultureInfo.InvariantCulture) + " s  failure: " + what);
        }

        void CheckFailures()
        {
            for (int i = 0; i < fired.Length; i++)
            {
                if (fired[i]) continue;
                FailureEvent f = scenario.failures[i]; bool now = false;
                if (f.trigger == FailureTrigger.Time) now = sim.time >= f.at;
                else if (f.trigger == FailureTrigger.Transition)
                {
                    double full = fbw.WingborneSpeed > 0 ? fbw.WingborneSpeed : 25;
                    now = Phase != FlightPhase.Takeoff && Phase != FlightPhase.Ground && sim.airspeed > f.at * full;
                }
                else now = (Phase == FlightPhase.Approach || Phase == FlightPhase.Descent) && sim.position.y - scenario.pad.y < f.at;
                if (now) { fired[i] = true; Trigger(f); }
            }
        }

        public void Step(PilotInput input = default)
        {
            if (done) return;
            const double dt = FlightModel.Dt;
            CheckFailures();
            if (gnssLost)
            {
                // Dead reckoning: the velocity error wanders and position error grows with it.
                driftVel += new Double3(rng.NextDouble() - 0.5, 0, rng.NextDouble() - 0.5) * (0.12 * Math.Sqrt(dt));
                driftVel = driftVel * (1 - dt * 0.02); drift += driftVel * dt;
            }
            SensedState s = Sense();
            if (mode == ControlMode.Autopilot) autopilot.Step(s, sim.onGround, dt);
            else if (mode == ControlMode.FlyByWire)
            {
                // Speed and turn command; letting go holds speed, track and height.
                double top = fbw.WingborneSpeed > 0 ? fbw.WingborneSpeed * 2.2 : 35;
                pilotHeading = Num.Wrap(pilotHeading + input.yaw * 0.5 * dt);
                Double3 f = new Double3(Math.Sin(pilotHeading), 0, Math.Cos(pilotHeading)), r = new Double3(f.z, 0, -f.x);
                double along = Num.Clamp(Double3.Dot(wish, f) + input.pitch * 3 * dt, -6, top);
                if (along > 15) { pilotHeading = Num.Wrap(pilotHeading + input.roll * Num.G * 0.5 / along * dt); f = new Double3(Math.Sin(pilotHeading), 0, Math.Cos(pilotHeading)); }
                wish = f * along;
                Double3 v = wish + (along > 15 ? Double3.Zero : r * (input.roll * 6)); v.y = input.climb * 4;
                if (sim.onGround && input.climb <= 0) fbw.Idle(dt); else fbw.Velocity(s, v, pilotHeading, 3, dt);
            }
            else fbw.Direct(s, input.lift, input.pitch, input.roll, input.yaw, input.push, input.tiltDeg, dt);

            sim.Step(fbw.command);
            Observe(dt);
            if (tick++ % 5 == 0) Record();
        }

        void Observe(double dt)
        {
            FlightPhase p = Phase;
            if (p == FlightPhase.Transition || p == FlightPhase.Cruise || p == FlightPhase.Approach)
            { sumCross += autopilot.crossTrack * autopilot.crossTrack; nTrack++; levelled |= p != FlightPhase.Transition; if (levelled) { sumAlt += autopilot.altitudeError * autopilot.altitudeError; nAlt++; } }
            result.distanceKm += Math.Sqrt(sim.velocity.x * sim.velocity.x + sim.velocity.z * sim.velocity.z) * dt / 1000;
            if (failTime >= 0 && result.recoveryTime < 0)
            {
                // Recovered: attitude within 4 degrees, rates small and climb rate as commanded for 2 s.
                bool ok = fbw.attitudeError < 4 * Num.Deg && sim.rate.Magnitude < 0.15 && Math.Abs(fbw.climbError) < 1.5;
                calm = ok ? calm + dt : 0;
                if (calm >= 2) result.recoveryTime = Math.Max(0, Math.Round(sim.time - failTime - 2, 2));
            }
            bool landed = mode == ControlMode.Autopilot && autopilot.phase == FlightPhase.Landed;
            if (sim.crashed || landed || sim.time > scenario.timeLimit && mode == ControlMode.Autopilot) Finish(landed);
        }

        void Finish(bool landed)
        {
            done = true; Record();
            FlightResult r = result;
            r.landed = landed && !sim.crashed; r.crashed = sim.crashed;
            r.duration = sim.time; r.energyKwh = sim.energyUsed / 3.6e6;
            r.trackingRms = Math.Sqrt(sumCross / Math.Max(nTrack, 1)); r.altitudeRms = Math.Sqrt(sumAlt / Math.Max(nAlt, 1));
            Double3 e = sim.position - scenario.pad; r.landingError = Math.Sqrt(e.x * e.x + e.z * e.z);
            r.touchdownSpeed = sim.touchdownSpeed;
            margins.Sort(); r.controlMargin = margins.Count > 0 ? margins[(int)(0.95 * (margins.Count - 1))] : 0;
            r.success = r.landed && r.landingError < scenario.padRadius && r.touchdownSpeed < 3 && Math.Abs(sim.position.y - scenario.pad.y) < 5;
            r.outcome = r.success ? "Landed on the pad" : r.crashed ? sim.crashReason : r.landed ? "Landed " + r.landingError.ToString("F0", CultureInfo.InvariantCulture) + " m from the pad centre" : "Out of time";
            events.Add(sim.time.ToString("F1", CultureInfo.InvariantCulture) + " s  " + r.outcome);
        }

        void Record()
        {
            sim.attitude.ToAttitude(out _, out double pitch, out double roll);
            Double3 v = sim.velocity, w = sim.env.Wind(sim.position, sim.time);
            if (Phase != FlightPhase.Landed && !sim.onGround) { margins.Add((float)fbw.marginUsed); result.maxTiltDeg = Math.Max(result.maxTiltDeg, Math.Max(Math.Abs(pitch), Math.Abs(roll)) / Num.Deg); }
            if (recordLoads) loads.Add(sim.Loads());
            samples.Add(new FlightSample
            {
                t = (float)sim.time, x = (float)sim.position.x, y = (float)sim.position.y, z = (float)sim.position.z,
                qx = (float)sim.attitude.x, qy = (float)sim.attitude.y, qz = (float)sim.attitude.z, qw = (float)sim.attitude.w,
                airspeed = (float)sim.airspeed, groundSpeed = (float)Math.Sqrt(v.x * v.x + v.z * v.z), climb = (float)v.y,
                pitch = (float)(pitch / Num.Deg), roll = (float)(roll / Num.Deg), tilt = (float)sim.WingTilt(), power = (float)(sim.totalPower / 1000),
                energy = (float)(sim.energyUsed / 3.6e6), wind = (float)w.Magnitude, margin = (float)fbw.marginUsed,
                cross = (float)autopilot.crossTrack, altError = (float)autopilot.altitudeError, phase = (int)Phase, mode = (int)mode
            });
        }

        public void RunToEnd() { while (!done) Step(); }

        const string Header = "t_s,x_east_m,y_up_m,z_north_m,qx,qy,qz,qw,airspeed_ms,groundspeed_ms,climb_ms,pitch_deg,roll_deg,tilt_deg,power_kw,energy_kwh,wind_ms,effector_use,crosstrack_m,altitude_error_m,phase,mode";

        public static string ToCsv(List<FlightSample> samples)
        {
            var b = new StringBuilder(Header).Append('\n');
            foreach (FlightSample s in samples)
            {
                foreach (float f in new[] { s.t, s.x, s.y, s.z, s.qx, s.qy, s.qz, s.qw, s.airspeed, s.groundSpeed, s.climb, s.pitch, s.roll, s.tilt, s.power, s.energy, s.wind, s.margin, s.cross, s.altError })
                    b.Append(f.ToString("G7", CultureInfo.InvariantCulture)).Append(',');
                b.Append(s.phase).Append(',').Append(s.mode).Append('\n');
            }
            return b.ToString();
        }

        public static List<FlightSample> FromCsv(string text)
        {
            var list = new List<FlightSample>(); string[] lines = text.Split('\n');
            if (lines.Length == 0 || lines[0].Trim() != Header) throw new FormatException("Not a SORA Flight Lab flight log.");
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Trim().Length == 0) continue;
                string[] c = lines[i].Split(',');
                if (c.Length != 22) throw new FormatException("Line " + (i + 1) + " of the flight log is incomplete.");
                float F(int k) => float.Parse(c[k], CultureInfo.InvariantCulture);
                list.Add(new FlightSample { t = F(0), x = F(1), y = F(2), z = F(3), qx = F(4), qy = F(5), qz = F(6), qw = F(7), airspeed = F(8), groundSpeed = F(9), climb = F(10), pitch = F(11), roll = F(12), tilt = F(13), power = F(14), energy = F(15), wind = F(16), margin = F(17), cross = F(18), altError = F(19), phase = int.Parse(c[20]), mode = int.Parse(c[21]) });
            }
            return list;
        }
    }
}
