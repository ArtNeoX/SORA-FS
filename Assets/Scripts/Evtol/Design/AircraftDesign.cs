using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    // The aircraft file. Plain serialisable data, SI units, angles in degrees.
    // Body axes: +x right, +y up, +z forward, any convenient origin (usually the nose station of
    // the wing). The folder layout is in DesignStore and in Evtol/README.md.

    public enum Configuration { Multicopter, LiftCruise, TiltRotor, TiltWing }

    [Serializable] public class FuselageStation { public double z, width, height, yOffset; }

    [Serializable] public class Fuselage
    {
        public List<FuselageStation> stations = new List<FuselageStation>();
        public double formFactor = 1.35;     // on turbulent skin friction
        public double extraDragArea = 0.30;  // m^2: gear, gaps, cooling, interference
    }

    [Serializable] public class WingPanel
    {
        public double span = 3;              // m along the panel, one side
        public double rootChord = 1.4, tipChord = 1.1;
        public double sweepDeg, dihedralDeg; // quarter-chord sweep
        public double twistRootDeg, twistTipDeg;
        public string airfoil = "NACA4415";
        public string control = "";          // "", "aileron", "elevator", "rudder"
        public double flapChord = 0.25;      // control chord over panel chord
    }

    [Serializable] public class WingSurface
    {
        public string name = "Wing";
        public double x, y, z;               // root quarter chord
        public double incidenceDeg;
        public bool mirrored = true;         // false: one side only, e.g. a fin
        public bool vertical;                // panels go up instead of out
        public bool tilts;                   // tilt-wing: rotates with the rotors, about the quarter chord
        public List<WingPanel> panels = new List<WingPanel>();
    }

    [Serializable] public class BladeStation { public double r, chord, twistDeg; }

    [Serializable] public class RotorDef
    {
        public string name = "Rotor";
        public double x, y, z;
        public int spin = 1;                 // +1 or -1 about the thrust axis
        public int blades = 3;
        public double radius = 1.5, rootCutout = 0.18;
        public string airfoil = "ROTOR12";
        public List<BladeStation> stations = new List<BladeStation>(); // r is r/R; twist relative to 75 % radius
        public double collectiveDeg = 10;    // pitch at 75 % radius when fixed
        public bool variablePitch;           // governed rpm + collective, otherwise fixed pitch + rpm
        public double maxRpm = 1300, cruiseRpm = 900;
        public double tiltDeg;               // 0 thrust up, 90 thrust forward
        public bool tilting;                 // tiltDeg is then the hover position
        public double tiltMaxDeg = 95, tiltRateDegPerSec = 15;

        public bool IsLifter => tilting || tiltDeg < 45;
        public bool IsPropulsor => tilting || tiltDeg >= 45;

        public void Section(double x, out double chord, out double twist)
        {
            if (stations.Count == 0) { chord = 0.1 * radius; twist = 0; return; }
            int i = 0;
            while (i < stations.Count - 2 && x > stations[i + 1].r) i++;
            BladeStation a = stations[i], b = stations[Math.Min(i + 1, stations.Count - 1)];
            double t = b.r > a.r ? Num.Clamp((x - a.r) / (b.r - a.r), 0, 1) : 0;
            chord = Num.Lerp(a.chord, b.chord, t);
            twist = Num.Lerp(a.twistDeg, b.twistDeg, t);
        }

        public double Solidity
        {
            get
            {
                double s = 0; const int n = 20;
                for (int i = 0; i < n; i++) { double x = rootCutout + (1 - rootCutout) * (i + 0.5) / n; Section(x, out double c, out _); s += c * (1 - rootCutout) / n; }
                return blades * s / (Math.PI * radius);
            }
        }

        public Double3 Axis(double tilt) => new Double3(0, Math.Cos(tilt * Num.Deg), Math.Sin(tilt * Num.Deg));
        public Double3 Position => new Double3(x, y, z);
    }

    [Serializable] public class Motor
    {
        public string rotor;                 // rotor this motor drives, by name
        public double maxPowerKw = 120;
        public double efficiency = 0.93;     // motor and controller
    }

    [Serializable] public class Powertrain
    {
        public double batteryMassKg = 700;
        public double specificEnergyWhKg = 260;
        public double usableFraction = 0.80;
        public double maxSpecificPowerWKg = 1600;
        public double batteryX, batteryY, batteryZ;
        public List<Motor> motors = new List<Motor>();
        public double EnergyJ => batteryMassKg * specificEnergyWhKg * 3600;
        public double MaxPowerW => batteryMassKg * maxSpecificPowerWKg;
    }

    [Serializable] public class MassItem { public string name; public double kg, x, y, z; }

    [Serializable] public class AircraftDesign
    {
        public int formatVersion = 1;
        public string id = "Untitled", name = "Untitled", notes = "";
        public Configuration configuration;
        public Fuselage fuselage = new Fuselage();
        public List<WingSurface> wings = new List<WingSurface>();
        public List<MassItem> masses = new List<MassItem>(); // systems, booms, seats
        public double payloadKg = 400, payloadX, payloadY, payloadZ;
        public double mtowOverrideKg;        // > 0 scales the empty mass to reach this take-off mass
        public double gearHeight = 1.3;      // origin to the ground contact plane
        public double gearHalfTrack = 1.2, gearHalfBase = 1.8;
        [NonSerialized] public List<RotorDef> rotors = new List<RotorDef>(); // rotors/*.json
        [NonSerialized] public Powertrain powertrain = new Powertrain();     // powertrain.json

        public Motor MotorFor(RotorDef r) => powertrain.motors.Find(m => m.rotor == r.name);
        public bool HasWing => wings.Exists(w => !w.vertical && w.name == "Wing");
        public WingSurface MainWing => wings.Find(w => !w.vertical && w.name == "Wing");

        /// Problems that make the design impossible to analyse, in words for the user.
        public List<string> Validate()
        {
            var e = new List<string>();
            if (rotors.Count == 0) e.Add("The design has no rotors.");
            if (fuselage.stations.Count < 2) e.Add("The fuselage needs at least two stations.");
            for (int i = 1; i < fuselage.stations.Count; i++)
                if (fuselage.stations[i].z <= fuselage.stations[i - 1].z) e.Add("Fuselage stations must run from tail to nose with increasing z.");
            var names = new HashSet<string>();
            foreach (RotorDef r in rotors)
            {
                if (!names.Add(r.name)) e.Add("Two rotors are called " + r.name + ".");
                if (r.radius <= 0.05 || r.blades < 1 || r.maxRpm <= 0) e.Add(r.name + ": radius, blade count and rpm must be positive.");
                if (r.rootCutout <= 0 || r.rootCutout >= 0.9) e.Add(r.name + ": root cutout must be between 0 and 0.9.");
                if (Math.Abs(r.spin) != 1) e.Add(r.name + ": spin must be +1 or -1.");
                if (!Airfoil.Exists(r.airfoil)) e.Add(r.name + ": unknown airfoil " + r.airfoil + ".");
                Motor m = MotorFor(r);
                if (m == null) e.Add(r.name + " has no motor."); else if (m.maxPowerKw <= 0) e.Add(r.name + ": motor power must be positive.");
            }
            if (!rotors.Exists(r => r.IsLifter)) e.Add("No rotor points up, so the design cannot hover.");
            foreach (WingSurface w in wings)
            {
                if (w.panels.Count == 0) e.Add(w.name + " has no panels.");
                foreach (WingPanel p in w.panels)
                {
                    if (p.span <= 0 || p.rootChord <= 0 || p.tipChord <= 0) e.Add(w.name + ": panel span and chords must be positive.");
                    if (!Airfoil.Exists(p.airfoil)) e.Add(w.name + ": unknown airfoil " + p.airfoil + ".");
                }
            }
            if (powertrain.batteryMassKg <= 0) e.Add("The battery needs a positive mass.");
            return e;
        }
    }
}
