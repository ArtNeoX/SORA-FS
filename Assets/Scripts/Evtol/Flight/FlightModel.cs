using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    public sealed class ActuatorCommand
    {
        public readonly double[] thrust, tiltDeg;
        public double aileron, elevator, rudder;
        public ActuatorCommand(int rotors) { thrust = new double[rotors]; tiltDeg = new double[rotors]; }
    }

    /// Six degree of freedom flight dynamics of one design at a fixed step. Loads come from the same
    /// blade element code as the analysis, with the wind sampled at every rotor hub
    /// and every wing strip. Local frame: x east, y up, z north, flat ground at y = 0.
    /// It has no Unity objects in it, so batch runs use it on worker threads.
    public sealed class FlightModel
    {
        public const double Dt = 0.01;
        public readonly AircraftModel model;
        public readonly IEnvironment env;

        public Double3 position, velocity, rate;  // CG position; rate in body axes
        public Quat attitude = Quat.Identity;
        public double time, energyUsed;
        public readonly double[] omega, collective, inflow, tilt, thrust, torque, power, maxThrust, staticThrust;
        public readonly bool[] motorFailed;
        public bool tiltJammed;
        public double batteryPowerFraction = 1;
        public Double3 aeroForce, aeroMoment;     // wing and fuselage, body axes
        public Double3 rotorForce, rotorMoment;   // all rotors with their in-plane loads, body axes
        public Double3 fuselageForce; readonly Double3[] hubAir; // for LoadState
        public double Rho => rho; public double Sound => sound;
        public Double3 acceleration;              // world, gravity included
        public Double3 airVelocity;               // body velocity through the air at the CG
        public double airspeed, totalPower, wingLoading;
        public double aileron, elevator, rudder;  // rad, as flown in the last step
        public bool onGround, crashed; public string crashReason = "";
        public double touchdownSpeed;
        readonly Double3[] stripWind, gear; readonly double[] topThrust, topInflow; // of fixed-pitch rotors at top speed
        readonly double[] inertia;
        readonly double rho, sound;
        double powerScale = 1;
        int step;

        public FlightModel(AircraftModel m, IEnvironment e, double altitude = 50)
        {
            model = m; env = e; rho = Atmosphere.Density(altitude); sound = Atmosphere.SpeedOfSound(altitude);
            int n = m.rotors.Length;
            omega = new double[n]; collective = new double[n]; inflow = new double[n]; tilt = new double[n]; thrust = new double[n];
            torque = new double[n]; power = new double[n]; maxThrust = new double[n]; staticThrust = new double[n]; motorFailed = new bool[n]; inertia = new double[n]; topThrust = new double[n]; topInflow = new double[n]; hubAir = new Double3[n];
            stripWind = new Double3[m.wing.strips.Count];
            for (int i = 0; i < n; i++)
            {
                RotorUnit u = m.rotors[i];
                tilt[i] = u.def.tiltDeg;
                inertia[i] = 7.5 * u.def.Solidity * u.bet.Area * u.def.radius * u.def.radius / 3 + 0.3;
                topThrust[i] = staticThrust[i] = maxThrust[i] = u.MaxThrust(false, 0, 0, rho, sound);
                topInflow[i] = RotorBet.Kappa * Math.Sqrt(staticThrust[i] / (2 * rho * u.bet.Area));
                collective[i] = u.def.variablePitch ? 4 * Num.Deg : u.def.collectiveDeg * Num.Deg;
            }
            AircraftDesign d = m.design; Double3 cg = m.mass.cg;
            gear = new[]
            {
                new Double3(-d.gearHalfTrack, -d.gearHeight, d.gearHalfBase) - cg, new Double3(d.gearHalfTrack, -d.gearHeight, d.gearHalfBase) - cg,
                new Double3(-d.gearHalfTrack, -d.gearHeight, -d.gearHalfBase) - cg, new Double3(d.gearHalfTrack, -d.gearHeight, -d.gearHalfBase) - cg
            };
        }

        public double GearHeight => model.design.gearHeight + model.mass.cg.y;

        public void PlaceOnPad(Double3 pad, double heading)
        {
            position = pad + new Double3(0, GearHeight - 0.02, 0);
            attitude = Quat.FromAttitude(heading, 0, 0);
            velocity = rate = Double3.Zero;
        }

        public void Step(ActuatorCommand c)
        {
            const double dt = Dt;
            Quat inv = attitude.Conjugate;
            Double3 vb = inv.Rotate(velocity), wcg = inv.Rotate(env.Wind(position, time));
            airVelocity = vb - wcg;
            airspeed = airVelocity.Magnitude;
            Double3 force = Double3.Zero, moment = Double3.Zero;
            totalPower = 0;

            for (int i = 0; i < omega.Length; i++)
            {
                RotorUnit u = model.rotors[i]; RotorDef d = u.def;
                if (d.tilting && !tiltJammed)
                {
                    double lim = d.tiltRateDegPerSec * dt;
                    tilt[i] += Num.Clamp(c.tiltDeg[i] - tilt[i], -lim, lim);
                    tilt[i] = Num.Clamp(tilt[i], -8, d.tiltMaxDeg);
                }
                Double3 axis = d.Axis(tilt[i]), arm = d.Position - model.mass.cg;
                Double3 wind = inv.Rotate(env.Wind(position + attitude.Rotate(arm), time));
                Double3 hub = vb + Double3.Cross(rate, arm) - wind;
                hubAir[i] = hub;
                double vn = Double3.Dot(hub, axis);
                Double3 plane = hub - axis * vn;
                double vt = plane.Magnitude;
                Double3 e1 = vt > 1e-6 ? plane / vt : new Double3(1, 0, 0), e2 = Double3.Cross(axis, e1);
                if (omega[i] < 5 && c.thrust[i] < 1) { thrust[i] = torque[i] = power[i] = 0; inflow[i] *= 0.95; omega[i] = 0; LimitThrust(i, vn, vt); continue; }

                RotorLoads l = u.bet.Evaluate(Math.Max(omega[i], 5), collective[i], vn, vt, d.spin, inflow[i], rho, sound);
                // Dynamic inflow (uniform Pitt-Peters): apparent mass 8/3 rho R^3 against momentum.
                double vm = inflow[i] / RotorBet.Kappa, mdot = rho * u.bet.Area * Math.Sqrt(vt * vt + (vn + vm) * (vn + vm));
                double mass = 8.0 / 3 * rho * d.radius * d.radius * d.radius;
                inflow[i] = RotorBet.Kappa * (vm + dt * l.thrust / mass) / (1 + dt * 2 * mdot / mass);

                thrust[i] = l.thrust; torque[i] = l.torque; power[i] = Math.Max(l.power, 0);
                Double3 f = axis * l.thrust - e1 * l.hForce + e2 * l.sideForce;
                force += f;
                moment += Double3.Cross(arm, f) - axis * (d.spin * l.torque) + e1 * l.momentAlong + e2 * l.momentAcross;
                Drive(i, c.thrust[i], l, dt);
                LimitThrust(i, vn, vt);
                totalPower += power[i] / u.efficiency;
            }
            rotorForce = force; rotorMoment = moment;
            totalPower += 3000; // avionics and cooling
            energyUsed += totalPower * dt;
            double available = model.design.powertrain.MaxPowerW * batteryPowerFraction;
            if (energyUsed > model.design.powertrain.EnergyJ * model.design.powertrain.usableFraction) available = 0;
            powerScale = Num.Clamp(powerScale + Num.Clamp((available - totalPower) / Math.Max(available, 1e4), -2, 2) * dt * 10, 0.02, 1);
            if (available <= 0) powerScale = 0;

            // Wing: gusts strip by strip at 50 Hz, body motion every step.
            WingLoads w = default;
            if (stripWind.Length > 0)
            {
                double tw = model.tiltWing ? (90 - WingTilt()) * Num.Deg : 0;
                for (int i = 0; i < stripWind.Length; i++)
                {
                    WingStrip s = model.wing.strips[i];
                    Double3 arm = WingBet.StripPosition(s, tw) - model.mass.cg;
                    if ((step + i) % 2 == 0 || step == 0) stripWind[i] = env.Wind(position + attitude.Rotate(arm), time);
                    Double3 air = inv.Rotate(stripWind[i]) - vb - Double3.Cross(rate, arm);
                    if (s.tilts) air -= Slipstream(s);
                    model.stripAir[i] = air;
                }
                aileron = c.aileron; elevator = c.elevator; rudder = c.rudder; model.SetControls(aileron, elevator, rudder);
                w = model.wing.Evaluate(model.stripAir, model.delta, tw, rho, model.mass.cg);
            }
            bool parked = true;
            for (int i = 0; i < omega.Length; i++) if (!model.rotors[i].def.IsPropulsor && omega[i] > 5) parked = false;
            Double3 ff = model.FuselageForce(airVelocity * -1, rho, parked);
            fuselageForce = ff; aeroForce = w.force + ff; aeroMoment = w.moment + Double3.Cross(model.mass.fuselageCentre - model.mass.cg, ff);
            wingLoading = w.maxLoading;
            force += aeroForce; moment += aeroMoment;

            Ground(inv, vb, ref force, ref moment, dt);

            double kg = model.mass.total;
            acceleration = attitude.Rotate(force) / kg - new Double3(0, Num.G, 0);
            velocity += acceleration * dt;
            position += velocity * dt;
            double ix = model.mass.ixx, iy = model.mass.iyy, iz = model.mass.izz;
            Double3 h = new Double3(ix * rate.x, iy * rate.y, iz * rate.z), m = moment - Double3.Cross(rate, h);
            rate += new Double3(m.x / ix, m.y / iy, m.z / iz) * dt;
            attitude = (attitude * new Quat(rate.x * dt / 2, rate.y * dt / 2, rate.z * dt / 2, 1)).Normalized;
            time += dt; step++;

            if (!crashed)
            {
                if (!Num.Finite(position.y) || rate.Magnitude > 12) Crash("Loss of control");
                else if (env.Collides(position, 2.0)) Crash("Hit a building");
            }
        }

        /// Everything the force view needs, copied so a replay can show it later.
        public LoadState Loads()
        {
            var s = new LoadState(omega.Length, stripWind.Length) { rho = rho, sound = sound, fuselage = fuselageForce, aileron = (float)aileron, elevator = (float)elevator, rudder = (float)rudder, wingTilt = model.tiltWing ? (90 - WingTilt()) * Num.Deg : 0 };
            for (int i = 0; i < omega.Length; i++) { s.omega[i] = (float)omega[i]; s.collective[i] = (float)collective[i]; s.inflow[i] = (float)inflow[i]; s.tilt[i] = (float)tilt[i]; s.thrust[i] = (float)thrust[i]; s.hub[i] = hubAir[i]; }
            Array.Copy(model.wing.stripLift, s.lift, s.lift.Length); Array.Copy(model.wing.stripDrag, s.drag, s.drag.Length);
            return s;
        }

        public double WingTilt()
        {
            for (int i = 0; i < tilt.Length; i++) if (model.rotors[i].def.tilting) return tilt[i];
            return 90;
        }

        /// Wash of the rotors mounted on a tilting wing, 1.6 v at the wing a fraction of a radius behind.
        Double3 Slipstream(WingStrip s)
        {
            for (int i = 0; i < tilt.Length; i++)
            {
                RotorDef d = model.rotors[i].def;
                if (d.tilting && Math.Abs(s.quarter.x - d.x) < 0.9 * d.radius) return d.Axis(tilt[i]) * (1.6 * Math.Max(inflow[i], 0));
            }
            return Double3.Zero;
        }

        /// Motor and blade pitch toward a thrust command, within the motor's power.
        void Drive(int i, double command, RotorLoads l, double dt)
        {
            RotorUnit u = model.rotors[i];
            double limit = motorFailed[i] ? 0 : u.maxPower * powerScale, target;
            if (u.def.variablePitch)
            {
                double cruise = u.def.tilting ? Num.Smooth(55, 85, tilt[i]) : Num.Smooth(15, 35, airspeed);
                target = Num.Lerp(u.MaxOmega, u.CruiseOmega, cruise);
                double tip = omega[i] * u.def.radius;
                double slope = Math.Max(0.5 * rho * u.bet.Area * u.def.Solidity * 5.9 * tip * tip / 3, 500);
                double want = 8 * (command - l.thrust) / slope;
                if (l.power > limit) want = Math.Min(want, -4 * (l.power - limit) / Math.Max(u.maxPower, 1));
                collective[i] += Num.Clamp(want, -0.7, 0.7) * dt;
                Double3 a = u.def.Axis(tilt[i]);
                RotorUnit.PitchRange(omega[i], u.def.radius, Double3.Dot(airVelocity, a), out double lo, out double hi);
                collective[i] = Num.Clamp(collective[i], lo, hi);
            }
            else
            {
                // The speed for the missing thrust at the hover rate, so it settles on the command in any inflow.
                double k = staticThrust[i] / (u.MaxOmega * u.MaxOmega);
                target = command < 1 && model.HasWing ? 0 : Num.Clamp(Math.Sqrt(Math.Max(omega[i] * omega[i] + (Math.Max(command, 0) - l.thrust) / k, 0)), 0, u.MaxOmega);
            }
            double accel = (target - omega[i]) / 0.10;
            double top = (limit / Math.Max(omega[i], 5) - l.torque) / inertia[i];
            omega[i] = Math.Max(0, omega[i] + Math.Min(accel, motorFailed[i] ? Math.Min(top, -0.3 * omega[i]) : top) * dt);
        }

        void LimitThrust(int i, double vn, double vt)
        {
            RotorUnit u = model.rotors[i];
            double t = staticThrust[i];
            if (!u.def.variablePitch)
            {
                // Air coming down through a fixed-pitch rotor takes incidence off the blades: at top speed it makes
                // less than in the hover. Worked out ten times a second, one rotor after the other.
                if ((step + i) % 10 == 0)
                {
                    // Sinking only adds thrust, and momentum theory has no steady answer there: count it as hovering.
                    double into = Math.Max(vn, 0), top = u.bet.Evaluate(u.MaxOmega, collective[i], into, vt, u.def.spin, topInflow[i], rho, sound).thrust, vm = topInflow[i] / RotorBet.Kappa;
                    topInflow[i] = 0.75 * topInflow[i] + 0.25 * RotorBet.Kappa * Math.Max(top, 0) / (2 * rho * u.bet.Area * Math.Max(Math.Sqrt(vt * vt + (into + vm) * (into + vm)), 1));
                    topThrust[i] = Num.Clamp(top, 0.05 * staticThrust[i], 1.3 * staticThrust[i]);
                }
                t = topThrust[i];
            }
            if (vn > 1) t = Math.Min(t, 0.80 * u.maxPower * powerScale / (vn + Math.Max(inflow[i], 1)));
            maxThrust[i] = t * Math.Pow(Math.Max(powerScale, 1e-3), 2.0 / 3);
        }

        void Ground(Quat inv, Double3 vb, ref Double3 force, ref Double3 moment, double dt)
        {
            onGround = false;
            if (position.y - env.SurfaceBelow(position) > 8) return;
            double k = model.Weight / 4 / 0.08, damp = 2 * 0.7 * Math.Sqrt(k * model.mass.total / 4);
            foreach (Double3 g in gear)
            {
                Double3 p = position + attitude.Rotate(g);
                double depth = env.SurfaceBelow(p) - p.y;
                if (depth <= 0 || depth > 3) continue;
                Double3 v = attitude.Rotate(vb + Double3.Cross(rate, g));
                if (!onGround && depth < 0.05 && -v.y > 0.05) touchdownSpeed = Math.Max(touchdownSpeed, -v.y);
                onGround = true;
                if (-v.y > 6) Crash("Hard landing");
                double n = Math.Max(0, k * depth - damp * v.y);
                double s = Math.Sqrt(v.x * v.x + v.z * v.z), fr = 0.6 * n * Math.Min(1, s / 0.3);
                Double3 f = new Double3(0, n, 0);
                if (s > 1e-6) f -= new Double3(v.x / s, 0, v.z / s) * fr;
                Double3 fb = inv.Rotate(f);
                force += fb; moment += Double3.Cross(g, fb);
            }
            if (onGround && attitude.Rotate(new Double3(0, 1, 0)).y < 0.6) Crash("Rolled over");
            if (position.y < env.SurfaceBelow(position) - 0.5) Crash("Hit the ground");
        }

        void Crash(string why) { if (!crashed) { crashed = true; crashReason = why; } }
    }
}
