using System;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    /// What the controller believes, which is not always what is true (GNSS or airspeed loss).
    public struct SensedState
    {
        public Double3 position, velocity, rate, airVelocity;
        public Quat attitude;
        public double airspeed;
    }

    /// Fly-by-wire for every configuration.
    ///
    /// A velocity command becomes a wanted acceleration, and that a wanted total force. The wing and
    /// fuselage force measured now is subtracted, and the rotors make up the rest. So transition
    /// needs no per-type modes: as the wing picks up the weight, the lift rotors unload by
    /// themselves and tilting rotors swing forward. Moments and forces are shared out over all rotors
    /// and surfaces by a bounded least squares, which also covers a dead motor.
    public sealed class FlightController
    {
        /// Acceleration asked for per m/s of velocity error.
        public const double VelocityGain = 0.7;
        const double MaxLean = 25 * Num.Deg;
        readonly FlightModel sim; readonly AircraftModel m;
        public readonly ActuatorCommand command;
        readonly double vs, clAlpha, cl0, alphaMax;
        readonly Double3 aileronMoment, elevatorMoment, rudderMoment; // per rad and unit dynamic pressure
        readonly double elevatorLift;
        readonly double[,] b; readonly double[] lo, hi, pref, u, v = new double[5], w = new double[5], res = new double[5];
        readonly bool[] known; readonly double[] failedFor;
        Double3 aeroF, aeroM, extraF, extraM; double tiltLimit = MaxLean, yawAccel = 0.2; double alphaTrim, climbIntegral, betaFilter, tiltTarget; bool wingborne;
        double airPath; public double marginUsed, attitudeError, climbError;
        /// Speed at which the wing can carry everything; 0 without a wing.
        public readonly double WingborneSpeed;
        public bool Wingborne => wingborne;

        public FlightController(FlightModel s)
        {
            sim = s; m = s.model; int n = m.rotors.Length;
            command = new ActuatorCommand(n);
            b = new double[5, n + 3]; lo = new double[n + 3]; hi = new double[n + 3]; pref = new double[n + 3]; u = new double[n + 3];
            known = new bool[n]; failedFor = new double[n];
            if (!m.HasWing) return;
            const double v0 = 60, h = 0.02; double q = 0.5 * 1.225 * v0 * v0;
            WingLoads a = m.UniformFlow(v0, -h, 0, 90, 1.225), c = m.UniformFlow(v0, h, 0, 90, 1.225);
            clAlpha = (c.force.y - a.force.y) / (2 * h * q); cl0 = 0.5 * (c.force.y + a.force.y) / q; // per unit area product
            WingLoads Defl(double x, double y, double z) { m.SetControls(x, y, z); WingLoads r = m.UniformFlow(v0, 0, 0, 90, 1.225); m.SetControls(0, 0, 0); return r; }
            WingLoads z0 = Defl(0, 0, 0);
            aileronMoment = (Defl(0.1, 0, 0).moment - z0.moment) / (0.1 * q);
            WingLoads e = Defl(0, 0.1, 0); elevatorMoment = (e.moment - z0.moment) / (0.1 * q); elevatorLift = (e.force.y - z0.force.y) / (0.1 * q);
            rudderMoment = (Defl(0, 0, 0.1).moment - z0.moment) / (0.1 * q);
            // Incidence limits from the wing model: 85 % of section maximum lift for control, 100 % for Vs.
            double Limit(double loading)
            {
                double x0 = -4 * Num.Deg, x1 = 16 * Num.Deg;
                for (int i = 0; i < 16; i++) { double x = 0.5 * (x0 + x1); if (m.UniformFlow(v0, x, 0, 90, 1.225).maxLoading < loading) x0 = x; else x1 = x; }
                return x0;
            }
            alphaMax = Limit(0.85);
            vs = Math.Sqrt(m.Weight / (0.5 * 1.225 * (cl0 + clAlpha * Limit(1))));
            WingborneSpeed = 1.25 * vs;
        }

        void Failures(double dt)
        {
            // A dead motor shows up as missing thrust; a quarter second to be sure.
            for (int i = 0; i < known.Length; i++)
            {
                failedFor[i] = sim.motorFailed[i] ? failedFor[i] + dt : 0;
                known[i] = failedFor[i] > 0.25;
            }
        }

        /// Fly a velocity (world axes) with a heading wish that applies at low speed.
        /// maxAccel limits the horizontal response.
        public void Velocity(SensedState s, Double3 target, double heading, double maxAccel, double dt)
        {
            Failures(dt);
            double tau = dt / 0.12;
            aeroF += (sim.aeroForce - aeroF) * tau;
            double q = 0.5 * 1.225 * s.airspeed * s.airspeed;
            Double3 surf = aileronMoment * (q * command.aileron) + elevatorMoment * (q * command.elevator) + rudderMoment * (q * command.rudder);
            aeroM += (sim.aeroMoment - surf - aeroM) * tau;

            // What the rotors do beyond thrust and torque: drag and side force in the disc plane and the moments of an
            // uneven inflow. On a rotor flying edge-on or at an angle these are larger than the yaw and pitch it steers with.
            Double3 fr = Double3.Zero, mr = Double3.Zero;
            for (int i = 0; i < m.rotors.Length; i++)
            {
                RotorDef d = m.rotors[i].def; Double3 a = d.Axis(sim.tilt[i]);
                fr += a * sim.thrust[i]; mr += Double3.Cross(d.Position - m.mass.cg, a) * sim.thrust[i] - a * (d.spin * sim.torque[i]);
            }
            extraF += (sim.rotorForce - fr - extraF) * tau; extraM += (sim.rotorMoment - mr - extraM) * tau;

            s.attitude.ToAttitude(out double psi, out double theta, out double phi);
            double mass = m.mass.total, g = Num.G, va = s.airspeed;
            Double3 err = target - s.velocity; climbError = err.y;
            var ah = new Double3(err.x, 0, err.z) * VelocityGain;
            double am = ah.Magnitude; if (am > maxAccel) ah = ah * (maxAccel / am);
            climbIntegral = Num.Clamp(climbIntegral + 0.35 * err.y * dt, -2, 2);
            double ay = Num.Clamp(1.4 * err.y + climbIntegral, -2.5, 2.5);
            Double3 fwd = new Double3(Math.Sin(psi), 0, Math.Cos(psi)), right = new Double3(Math.Cos(psi), 0, -Math.Sin(psi));
            Double3 aeroW = s.attitude.Rotate(aeroF);

            // Share of the weight the wing is asked to carry.
            double share = 0, pitch; bool wing = m.HasWing;
            if (wing)
            {
                // At 1.2 Vs and 85 % of maximum lift the wing still has a fifth more than the weight to stop
                // a sink. A tilt-wing changes over by swinging the whole wing, so it does that later.
                double on = m.tiltWing ? 1.25 : 1.33, off = m.tiltWing ? 1.12 : 1.20;
                if (va > on * vs) wingborne = true; else if (va < off * vs) wingborne = false;
                share = wingborne ? 1 : Num.Lerp(0.70, 1, Num.Smooth(0.75 * vs, 1.2 * vs, va));
            }
            double needF = mass * Double3.Dot(ah, fwd) - Double3.Dot(aeroW, fwd), needR = mass * Double3.Dot(ah, right) - (wingborne ? 0 : Double3.Dot(aeroW, right));
            double vertical = mass * (g + ay);
            if (!wing) pitch = -Num.Clamp(Math.Atan2(needF, vertical), -MaxLean, tiltLimit);
            else
            {
                double hover = Num.Clamp(Math.Atan2(-needF, vertical), 0, 8 * Num.Deg);
                double blend = Num.Smooth(0.35 * vs, 0.85 * vs, va);
                if (m.tiltWing) blend *= Num.Smooth(50, 80, sim.WingTilt());
                double need = share * vertical / Math.Max(Math.Cos(phi), 0.7) / Math.Max(q, 50);
                // The model gives the incidence; a slow trim takes out what it misses (propeller wash, gusts).
                double miss = (need * Math.Max(q, 50) - aeroF.y) / (clAlpha * Math.Max(q, 200));
                alphaTrim = blend > 0.5 ? Num.Clamp(alphaTrim + 0.8 * miss * dt, -7 * Num.Deg, 3 * Num.Deg) : alphaTrim * (1 - dt);
                double alpha = Num.Clamp((need - cl0) / clAlpha + alphaTrim, -8 * Num.Deg, alphaMax);
                // The path through the air, not over the ground. In the downdraft behind a tower they
                // differ by 5 degrees, and the wing would lose that much incidence when it needs it most.
                double path = va > 5 ? Math.Asin(Num.Clamp(s.attitude.Rotate(s.airVelocity).y / va, -0.3, 0.3)) : 0;
                airPath += (path - airPath) * dt / 0.5;
                pitch = Num.Lerp(hover, airPath + alpha, blend);
            }
            double maxRoll = (wingborne ? 32 : 22) * Num.Deg;
            double roll = Num.Clamp(Math.Atan2(needR, vertical), -maxRoll, maxRoll);

            // Heading: free in the hover, into the relative wind once the wing matters.
            double beta = va > 5 ? Math.Asin(Num.Clamp(s.airVelocity.x / va, -0.7, 0.7)) : 0;
            betaFilter += (beta - betaFilter) * dt / 0.4;
            double fast = wing ? Num.Smooth(0.35 * vs, 0.7 * vs, va) : 0;
            double hd = psi + Num.Lerp(Num.Clamp(Num.Wrap(heading - psi), -0.35, 0.35), betaFilter, fast);
            double turn = fast * g * Math.Tan(phi) / Math.Max(va, 10);

            Quat want = Quat.FromAttitude(hd, pitch, roll);
            Double3 e = (s.attitude.Conjugate * want).ToRotationVector();
            attitudeError = Math.Sqrt(e.x * e.x + e.z * e.z);
            // No faster round than the yaw it has left can stop again.
            double yawMax = Math.Min(0.4, Math.Sqrt(yawAccel * Math.Abs(e.y)));
            var rateCmd = new Double3(Num.Clamp(2.2 * e.x, -0.5, 0.5), Num.Clamp(1.0 * e.y, -yawMax, yawMax), Num.Clamp(2.4 * e.z, -0.8, 0.8));
            rateCmd += s.attitude.Conjugate.Rotate(new Double3(0, turn, 0));

            // Total force wanted minus what the air already gives, in body axes.
            Double3 f = s.attitude.Conjugate.Rotate(new Double3(mass * ah.x, vertical, mass * ah.z)) - aeroF - extraF;
            TiltSchedule(f, va, dt);
            Allocate(s, f, rateCmd, 1, q, dt);
        }

        void TiltSchedule(Double3 f, double va, double dt)
        {
            double fy = Math.Max(f.y, 0.04 * m.Weight);
            double want = wingborne ? 90 : Num.Clamp(Math.Atan2(f.z, fy) / Num.Deg, -6, 90);
            tiltTarget += Num.Clamp(want - tiltTarget, -20 * dt, 20 * dt);
            for (int i = 0; i < command.tiltDeg.Length; i++) command.tiltDeg[i] = tiltTarget;
        }

        void Allocate(SensedState s, Double3 f, Double3 rateCmd, double forceWeight, double q, double dt)
        {
            int n = m.rotors.Length;
            Double3 dr = rateCmd - s.rate;
            double ix = m.mass.ixx, iy = m.mass.iyy, iz = m.mass.izz;
            Double3 h = new Double3(ix * s.rate.x, iy * s.rate.y, iz * s.rate.z);
            Double3 mt = new Double3(ix * Num.Clamp(5 * dr.x, -2, 2), iy * Num.Clamp(3 * dr.y, -0.8, 0.8), iz * Num.Clamp(5.5 * dr.z, -2.5, 2.5)) + Double3.Cross(s.rate, h) - aeroM - extraM;
            double wt = m.Weight;
            v[0] = f.y; v[1] = f.z; v[2] = mt.x; v[3] = mt.y; v[4] = mt.z;
            w[0] = forceWeight * (wingborne ? 0.02 : 1) / wt; w[1] = 0.8 * forceWeight / wt; w[2] = 2.5 / wt; w[3] = (m.HasWing ? 0.2 : 0.6) / wt; w[4] = 2.5 / wt;
            double used = 0;
            for (int i = 0; i < n; i++)
            {
                RotorDef d = m.rotors[i].def;
                Double3 a = d.Axis(sim.tilt[i]), arm = d.Position - m.mass.cg;
                double qt = sim.thrust[i] > 50 ? Num.Clamp(sim.torque[i] / sim.thrust[i], 0, 0.4 * d.radius) : 0.08 * d.radius;
                Double3 mo = Double3.Cross(arm, a) - a * (d.spin * qt);
                b[0, i] = a.y; b[1, i] = a.z; b[2, i] = mo.x; b[3, i] = mo.y; b[4, i] = mo.z;
                bool off = known[i] || wingborne && !d.IsPropulsor;
                hi[i] = off ? 0 : sim.maxThrust[i];
                lo[i] = !off && d.IsPropulsor && (!d.tilting || sim.tilt[i] > 70) && d.variablePitch ? -0.12 * hi[i] : 0;
                pref[i] = 0;
            }
            void Surface(int i, Double3 mo, double lift, bool usable = true)
            {
                bool live = usable && m.HasWing && q > 60;
                b[0, i] = lift * q; b[1, i] = 0; b[2, i] = mo.x * q; b[3, i] = mo.y * q; b[4, i] = mo.z * q;
                hi[i] = live ? 0.40 : 0; lo[i] = -hi[i]; pref[i] = 0;
            }
            // On a tilted wing the ailerons yaw instead of roll, so leave them out until it is down.
            Surface(n, aileronMoment, 0, !m.tiltWing || sim.WingTilt() > 75); Surface(n + 1, elevatorMoment, elevatorLift); Surface(n + 2, rudderMoment, 0);
            // Ask for no more yaw than a fifth of the thrust range can give. An unreachable yaw moment
            // would drive every rotor to a limit and cost lift.
            double yaw = 0.35 * Math.Abs(b[3, n + 2]) * (hi[n + 2] > 0 ? 1 : 0);
            for (int i = 0; i < n; i++) yaw += 0.2 * Math.Abs(b[3, i]) * hi[i];
            yawAccel = Num.Clamp((yaw - Math.Abs(aeroM.y + extraM.y)) / iy, 0.02, 2);
            v[3] = Num.Clamp(v[3], -yaw, yaw);
            Linear.BoxLeastSquares(b, v, w, lo, hi, pref, 2e-5, u, res);
            // Rotors at their limit cannot hold a wingless aircraft up and nose-down in fast air: lean less until they can.
            double Short(int r, double scale) => Math.Abs(res[r]) / scale;
            bool strained = Short(0, wt) > 0.05 || Short(2, wt) > 0.10 || Short(4, wt) > 0.10;
            tiltLimit = Num.Clamp(tiltLimit + (strained ? -20 : 4) * Num.Deg * dt, 4 * Num.Deg, MaxLean);
            for (int i = 0; i < n; i++)
            {
                command.thrust[i] = u[i];
                // Thrust along the flight path is performance, not control margin.
                if (hi[i] > 0 && !wingborne && m.rotors[i].def.IsLifter && sim.tilt[i] < 60) used = Math.Max(used, u[i] / hi[i]);
            }
            double k = Math.Min(1, dt / 0.06);
            command.aileron += (u[n] - command.aileron) * k; command.elevator += (u[n + 1] - command.elevator) * k; command.rudder += (u[n + 2] - command.rudder) * k;
            if (q > 60) used = Math.Max(used, Math.Max(Math.Abs(u[n]), Math.Max(Math.Abs(u[n + 1]), Math.Abs(u[n + 2]))) / 0.40);
            marginUsed = used;
        }

        /// Direct mode: the sticks set thrust and moments with rate damping only, and a lever the tilt.
        public void Direct(SensedState s, double lift, double pitch, double roll, double yaw, double push, double tilt, double dt)
        {
            Failures(dt);
            wingborne = false; aeroM = extraF = extraM = Double3.Zero;
            tiltTarget += Num.Clamp(tilt - tiltTarget, -20 * dt, 20 * dt);
            for (int i = 0; i < command.tiltDeg.Length; i++) command.tiltDeg[i] = tiltTarget;
            double t = lift * 1.6 * m.Weight, a = tiltTarget * Num.Deg;
            bool tilting = false; foreach (RotorUnit r in m.rotors) tilting |= r.def.tilting;
            var f = tilting ? new Double3(0, t * Math.Cos(a), t * Math.Sin(a)) : new Double3(0, t, push * 0.35 * m.Weight);
            Allocate(s, f, new Double3(-0.6 * pitch, 0.5 * yaw, -0.9 * roll), 1, 0.5 * 1.225 * s.airspeed * s.airspeed, dt);
        }

        public void Idle(double dt)
        {
            for (int i = 0; i < command.thrust.Length; i++) { command.thrust[i] = 0; command.tiltDeg[i] = tiltTarget = 0; }
            command.aileron = command.elevator = command.rudder = 0; climbIntegral = alphaTrim = airPath = 0; extraF = extraM = Double3.Zero; tiltLimit = MaxLean; wingborne = false;
        }
    }
}
