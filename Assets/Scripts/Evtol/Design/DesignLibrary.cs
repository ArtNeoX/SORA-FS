using System;
using System.Collections.Generic;

namespace SoraFlightLab.Evtol
{
    /// Starting points for each configuration, plus parametric variants for a study.
    public static class DesignLibrary
    {
        public static AircraftDesign Create(Configuration c)
        {
            switch (c)
            {
                case Configuration.Multicopter: return Multicopter();
                case Configuration.LiftCruise: return LiftCruise();
                case Configuration.TiltRotor: return TiltRotor();
                default: return TiltWing();
            }
        }

        static Fuselage Cabin(double length, double width, double height) => new Fuselage
        {
            stations = new List<FuselageStation>
            {
                new FuselageStation { z = -0.60 * length, width = 0.12 * width, height = 0.15 * height, yOffset = 0.25 },
                new FuselageStation { z = -0.35 * length, width = 0.50 * width, height = 0.55 * height, yOffset = 0.12 },
                new FuselageStation { z = -0.12 * length, width = width, height = height },
                new FuselageStation { z = 0.15 * length, width = width, height = height },
                new FuselageStation { z = 0.32 * length, width = 0.75 * width, height = 0.70 * height, yOffset = -0.08 },
                new FuselageStation { z = 0.40 * length, width = 0.10 * width, height = 0.12 * height, yOffset = -0.15 },
            }
        };

        static List<BladeStation> Blade(double root, double mid, double tip, double twistRoot, double twistTip) => new List<BladeStation>
        {
            new BladeStation { r = 0.15, chord = root, twistDeg = twistRoot },
            new BladeStation { r = 0.45, chord = mid, twistDeg = twistRoot * 0.5 },
            new BladeStation { r = 0.75, chord = 0.5 * (mid + tip), twistDeg = 0 },
            new BladeStation { r = 1.00, chord = tip, twistDeg = twistTip },
        };

        static void Add(AircraftDesign d, RotorDef r, double kw)
        {
            d.rotors.Add(r);
            d.powertrain.motors.Add(new Motor { rotor = r.name, maxPowerKw = kw });
        }

        static void Tail(AircraftDesign d, double z, double span, double chord, double height, double y)
        {
            d.wings.Add(new WingSurface { name = "Tail", z = z, y = y, incidenceDeg = -1.5, panels = { new WingPanel { span = span, rootChord = chord, tipChord = chord * 0.75, sweepDeg = 5, airfoil = "NACA0012", control = "elevator", flapChord = 0.35 } } });
            d.wings.Add(new WingSurface { name = "Fin", z = z + 0.2, y = 0.35, vertical = true, mirrored = false, panels = { new WingPanel { span = height, rootChord = 1.4, tipChord = 0.9, sweepDeg = 28, airfoil = "NACA0012", control = "rudder", flapChord = 0.35 } } });
        }

        static void Common(AircraftDesign d, double systems)
        {
            d.masses.Add(new MassItem { name = "Avionics and wiring", kg = 0.45 * systems, z = 0.6, y = -0.2 });
            d.masses.Add(new MassItem { name = "Cabin and landing gear", kg = 0.55 * systems, z = 0.1, y = -0.6 });
        }

        public static AircraftDesign Multicopter()
        {
            var d = new AircraftDesign { id = "Multicopter_A", name = "Multicopter A", configuration = Configuration.Multicopter, fuselage = Cabin(5.2, 1.5, 1.6), payloadKg = 220 };
            d.fuselage.extraDragArea = 0.55; // open booms, hubs and skids
            for (int i = 0; i < 8; i++)
            {
                double a = (22.5 + 45 * i) * Num.Deg;
                Add(d, new RotorDef { name = "R" + (i + 1), x = 4.2 * Math.Sin(a), z = 4.2 * Math.Cos(a), y = 1.3, spin = i % 2 == 0 ? 1 : -1, blades = 3, radius = 1.5, maxRpm = 1200, collectiveDeg = 9, stations = Blade(0.20, 0.21, 0.13, 9, -3) }, 65);
            }
            d.powertrain.batteryMassKg = 420; d.powertrain.batteryY = -0.55;
            d.masses.Add(new MassItem { name = "Rotor ring and booms", kg = 130, y = 1.1 });
            Common(d, 180); d.payloadZ = 0.1;
            return d;
        }

        public static AircraftDesign LiftCruise()
        {
            var d = new AircraftDesign { id = "LiftCruise_A", name = "Lift + cruise A", configuration = Configuration.LiftCruise, fuselage = Cabin(7.2, 1.55, 1.65), payloadKg = 400 };
            d.wings.Add(new WingSurface
            {
                name = "Wing", y = 0.85, z = 0.25, incidenceDeg = 2.5,
                panels =
                {
                    new WingPanel { span = 3.6, rootChord = 1.45, tipChord = 1.35, dihedralDeg = 1 },
                    new WingPanel { span = 2.9, rootChord = 1.35, tipChord = 0.95, dihedralDeg = 3, sweepDeg = 2, twistTipDeg = -2.5, control = "aileron" },
                }
            });
            Tail(d, -5.2, 2.1, 1.05, 1.7, 1.9);
            int[] spin = { 1, -1, -1, 1, -1, 1, 1, -1 };
            double[] xs = { -5.2, -2.1, 2.1, 5.2 };
            for (int i = 0; i < 8; i++)
                Add(d, new RotorDef { name = "L" + (i + 1), x = xs[i % 4], y = 1.15, z = i < 4 ? 2.35 : -2.25, spin = spin[i], blades = 3, radius = 1.45, maxRpm = 1480, collectiveDeg = 9, stations = Blade(0.23, 0.24, 0.16, 9, -3) }, 115);
            Add(d, new RotorDef { name = "Pusher", z = -4.6, y = 0.2, tiltDeg = 90, blades = 5, radius = 1.25, variablePitch = true, maxRpm = 1700, cruiseRpm = 1250, stations = Blade(0.17, 0.20, 0.11, 24, -7) }, 320);
            d.powertrain.batteryMassKg = 780; d.powertrain.batteryY = -0.5; d.powertrain.batteryZ = 0.85;
            d.masses.Add(new MassItem { name = "Rotor booms", kg = 110, y = 0.9, z = 0.1 });
            Common(d, 260); d.payloadZ = 0.55; d.gearHalfBase = 2;
            return d;
        }

        public static AircraftDesign TiltRotor()
        {
            var d = new AircraftDesign { id = "TiltRotor_A", name = "Tilt-rotor A", configuration = Configuration.TiltRotor, fuselage = Cabin(7.0, 1.5, 1.6), payloadKg = 400 };
            d.wings.Add(new WingSurface
            {
                name = "Wing", y = 0.8, z = 0.0, incidenceDeg = 2.5,
                panels =
                {
                    new WingPanel { span = 3.0, rootChord = 1.45, tipChord = 1.35, dihedralDeg = 1 },
                    new WingPanel { span = 2.8, rootChord = 1.35, tipChord = 0.95, dihedralDeg = 3, twistTipDeg = -2.5, control = "aileron" },
                }
            });
            Tail(d, -5.0, 2.1, 1.05, 1.7, 1.9);
            int[] spin = { 1, -1, -1, 1, 1, -1 };
            double[] x = { -5.4, -2.2, 2.2, 5.4, -2.3, 2.3 }, z = { 1.1, 2.1, 2.1, 1.1, -2.9, -2.9 };
            for (int i = 0; i < 6; i++)
                Add(d, new RotorDef { name = "T" + (i + 1), x = x[i], y = i < 4 ? 1.0 : 1.25, z = z[i], spin = spin[i], tilting = true, blades = 5, radius = 1.5, variablePitch = true, maxRpm = 1080, cruiseRpm = 620, stations = Blade(0.20, 0.21, 0.13, 20, -6) }, 170);
            d.powertrain.batteryMassKg = 760; d.powertrain.batteryY = -0.5; d.powertrain.batteryZ = 0.55;
            d.masses.Add(new MassItem { name = "Rotor booms", kg = 85, y = 0.9, z = 0.0 });
            Common(d, 260); d.payloadZ = 0.45; d.gearHalfBase = 2;
            return d;
        }

        public static AircraftDesign TiltWing()
        {
            var d = new AircraftDesign { id = "TiltWing_A", name = "Tilt-wing A", configuration = Configuration.TiltWing, fuselage = Cabin(7.0, 1.5, 1.6), payloadKg = 400 };
            d.wings.Add(new WingSurface
            {
                name = "Wing", y = 0.9, z = 0.45, incidenceDeg = 2, tilts = true,
                panels =
                {
                    new WingPanel { span = 2.9, rootChord = 1.30, tipChord = 1.30 },
                    new WingPanel { span = 2.8, rootChord = 1.30, tipChord = 1.05, twistTipDeg = -1.5, control = "aileron", flapChord = 0.3 },
                }
            });
            Tail(d, -4.9, 2.3, 1.15, 1.7, 1.9);
            int[] spin = { 1, -1, 1, -1 };
            double[] xs = { -4.6, -1.95, 1.95, 4.6 };
            for (int i = 0; i < 4; i++)
                Add(d, new RotorDef { name = "W" + (i + 1), x = xs[i], y = 0.9, z = 1.0, spin = spin[i], tilting = true, blades = 5, radius = 1.3, variablePitch = true, maxRpm = 1350, cruiseRpm = 800, tiltRateDegPerSec = 10, stations = Blade(0.20, 0.22, 0.14, 20, -6) }, 260);
            for (int i = 0; i < 2; i++)
                Add(d, new RotorDef { name = "A" + (i + 1), x = i == 0 ? -1.7 : 1.7, y = 1.3, z = -4.2, spin = i == 0 ? -1 : 1, blades = 4, radius = 1.05, maxRpm = 2150, collectiveDeg = 10, stations = Blade(0.18, 0.20, 0.13, 9, -3) }, 120);
            d.powertrain.batteryMassKg = 760; d.powertrain.batteryY = -0.5; d.powertrain.batteryZ = 0.6;
            d.masses.Add(new MassItem { name = "Tail booms", kg = 45, y = 1, z = -3.4 });
            Common(d, 260); d.payloadZ = 0.5; d.gearHalfBase = 2;
            return d;
        }

        /// NASA's turboelectric Lift+Cruise concept (Silva, Johnson, Antcliff and Patterson 2018,
        /// AIAA 2018-3847, table 3), for validation. Rotor radius, count, solidity, tip speed and
        /// gross weight are published; the blade shape, wing and layout here are assumptions.
        public static AircraftDesign NasaLiftCruise()
        {
            AircraftDesign d = LiftCruise();
            d.id = "NASA_LiftCruise"; d.name = "NASA Lift+Cruise (reference)";
            d.notes = "Radius, rotor count, solidity, tip speed and gross weight from AIAA 2018-3847; the rest is assumed.";
            d.mtowOverrideKg = 6013 * 0.45359237; d.payloadKg = 1200 * 0.45359237;
            d.fuselage = Cabin(8.5, 1.75, 1.85);
            double[] xs = { -5.7, -2.4, 2.4, 5.7 };
            for (int i = 0; i < 8; i++)
            {
                RotorDef r = d.rotors[i];
                r.x = xs[i % 4]; r.z = i < 4 ? 2.6 : -2.5; r.radius = 1.524; r.blades = 2; r.collectiveDeg = 9;
                r.maxRpm = 1400;
                r.stations = Blade(0.47, 0.47, 0.47, 9, -3);
                d.powertrain.motors[i].maxPowerKw = 115;
            }
            d.fuselage.extraDragArea = 0.55; // brings the total to the published D/q of 13.9 ft^2
            WingSurface w = d.MainWing;
            w.panels[0].span = 3.9; w.panels[1].span = 3.4;
            return d;
        }

        /// A spread of designs around a template: disk loading, span, chord, battery, motor size and
        /// cruise rotor vary by Latin hypercube, so each parameter covers its range evenly.
        public static List<AircraftDesign> Variants(Configuration c, int count, int seed)
        {
            var rng = new Random(seed);
            const int dims = 6;
            var perm = new int[dims][];
            for (int k = 0; k < dims; k++)
            {
                perm[k] = new int[count];
                for (int i = 0; i < count; i++) perm[k][i] = i;
                for (int i = count - 1; i > 0; i--) { int j = rng.Next(i + 1), t = perm[k][i]; perm[k][i] = perm[k][j]; perm[k][j] = t; }
            }
            var list = new List<AircraftDesign>();
            for (int i = 0; i < count; i++)
            {
                double U(int k, double lo, double hi) => lo + (hi - lo) * (perm[k][i] + rng.NextDouble()) / count;
                AircraftDesign d = Create(c);
                string stem = c == Configuration.LiftCruise ? "LiftCruise" : c.ToString();
                d.id = stem + "_V" + (i + 1).ToString("00"); d.name = d.id.Replace('_', ' ');
                double radius = U(0, 0.90, 1.08), span = U(1, 0.88, 1.15), chord = U(2, 0.88, 1.15), battery = U(3, 0.80, 1.20), motor = U(4, 0.85, 1.25), payload = U(5, 0.8, 1.15);
                foreach (RotorDef r in d.rotors)
                {
                    if (r.IsLifter) { r.radius *= radius; r.maxRpm /= radius; r.cruiseRpm /= radius; foreach (BladeStation b in r.stations) b.chord *= radius; }
                    r.x *= c == Configuration.Multicopter ? 1.08 : 1 + 0.6 * (Math.Max(span, radius) - 1);
                    if (c == Configuration.Multicopter) r.z *= 1.08;
                }
                foreach (Motor m in d.powertrain.motors) m.maxPowerKw *= motor;
                if (d.MainWing != null) foreach (WingPanel p in d.MainWing.panels) { p.span *= span; p.rootChord *= chord; p.tipChord *= chord; }
                d.powertrain.batteryMassKg *= battery; d.payloadKg = Math.Round(d.payloadKg * payload);
                list.Add(d);
            }
            return list;
        }
    }
}
