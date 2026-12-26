using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SoraFlightLab.Evtol
{
    /// What a column of the comparison is, and which way is better.
    public sealed class Metric
    {
        public string key, label, unit, group;
        public int better;                       // +1 higher, -1 lower, 0 a design parameter
        public Func<StudyRow, double> get;
        public string Text(StudyRow r)
        {
            double v = get(r);
            return !Num.Finite(v) ? "–" : Math.Abs(v) >= 100 ? v.ToString("F0") : Math.Abs(v) >= 10 ? v.ToString("F1") : v.ToString("F2");
        }
    }

    /// One design in the comparison. Everything flown is -1 until its batch has run.
    [Serializable] public class StudyRow
    {
        public string designId = "", designName = "", configuration = "";
        // parameters
        public double liftRotorRadius, wingSpan, wingArea, batteryKg, motorKw, payloadKg, rotorCount;
        // aerodynamics and performance
        public double cruiseLD, stallSpeed, hoverPowerKw, diskLoading, maxSpeed, rangeKm, enduranceMin, tripEnergyKwh, mtowKg, oneMotorOut;
        // flown
        public double trackingRms = -1, landingError = -1, controlMargin = -1, missionEnergyKwh = -1;
        public double windEnvelope = -1, failureSuccess = -1, recoveryTime = -1, windSuccess = -1;
        public int flights, failureFlights;
        public bool Flown => flights > 0;

        public static StudyRow From(AircraftDesign d, AnalysisResult a)
        {
            RotorDef lift = d.rotors.Find(r => r.IsLifter); double kw = 0, span = 0, area = 0;
            foreach (Motor m in d.powertrain.motors) kw += m.maxPowerKw;
            if (d.MainWing != null) foreach (WingPanel p in d.MainWing.panels) { span += 2 * p.span * Math.Cos(p.dihedralDeg * Num.Deg); area += p.span * (p.rootChord + p.tipChord); }
            return new StudyRow
            {
                designId = d.id, designName = d.name, configuration = d.configuration.ToString(), liftRotorRadius = lift.radius, wingSpan = span, wingArea = area,
                batteryKg = d.powertrain.batteryMassKg, motorKw = kw, payloadKg = d.payloadKg, rotorCount = d.rotors.Count,
                cruiseLD = a.cruiseLD, stallSpeed = Math.Max(a.stallSpeed, 0), hoverPowerKw = a.hoverPowerKw, diskLoading = a.diskLoading, maxSpeed = a.maxSpeed,
                rangeKm = a.rangeKm, enduranceMin = a.enduranceMin, tripEnergyKwh = a.energyPerTripKwh, mtowKg = a.mtowKg, oneMotorOut = a.oneMotorOutMargin
            };
        }

        static double Flight(double v) => v < 0 ? double.NaN : v;

        public static readonly List<Metric> Metrics = new List<Metric>
        {
            M("cruiseLD", "Cruise L/D (W V / P)", "", "Aerodynamics", 1, r => r.cruiseLD),
            M("stallSpeed", "Stall speed", "m/s", "Aerodynamics", -1, r => r.stallSpeed),
            M("hoverPower", "Hover power", "kW", "Aerodynamics", -1, r => r.hoverPowerKw),
            M("diskLoading", "Disk loading", "N/m²", "Aerodynamics", -1, r => r.diskLoading),
            M("maxSpeed", "Max cruise speed", "m/s", "Performance", 1, r => r.maxSpeed),
            M("range", "Range", "km", "Performance", 1, r => r.rangeKm),
            M("endurance", "Endurance", "min", "Performance", 1, r => r.enduranceMin),
            M("payload", "Payload", "kg", "Performance", 1, r => r.payloadKg),
            M("tripEnergy", "Energy per 30 km trip", "kWh", "Performance", -1, r => r.tripEnergyKwh),
            M("tracking", "Tracking error", "m", "Flight test", -1, r => Flight(r.trackingRms)),
            M("landing", "Landing dispersion", "m", "Flight test", -1, r => Flight(r.landingError)),
            M("margin", "Control range used", "%", "Flight test", -1, r => Flight(r.controlMargin < 0 ? -1 : 100 * r.controlMargin)),
            M("missionEnergy", "Mission energy", "kWh", "Flight test", -1, r => Flight(r.missionEnergyKwh)),
            M("wind", "Max wind for rooftop landing", "m/s", "Wind", 1, r => Flight(r.windEnvelope)),
            M("failure", "Success after failure", "%", "Failures", 1, r => Flight(r.failureSuccess < 0 ? -1 : 100 * r.failureSuccess)),
            M("recovery", "Recovery time", "s", "Failures", -1, r => Flight(r.recoveryTime)),
            M("mtow", "Take-off mass", "kg", "Design", 0, r => r.mtowKg),
            M("radius", "Lift rotor radius", "m", "Design", 0, r => r.liftRotorRadius),
            M("span", "Wing span", "m", "Design", 0, r => r.wingSpan),
            M("area", "Wing area", "m²", "Design", 0, r => r.wingArea),
            M("battery", "Battery mass", "kg", "Design", 0, r => r.batteryKg),
            M("motor", "Installed motor power", "kW", "Design", 0, r => r.motorKw),
        };

        static Metric M(string k, string l, string u, string g, int b, Func<StudyRow, double> f) => new Metric { key = k, label = l, unit = u, group = g, better = b, get = f };
        public static Metric Find(string key) => Metrics.Find(m => m.key == key);
    }

    [Serializable] public class StudyData
    {
        public string id = "study", name = "Study", scenario = "";
        public List<StudyRow> rows = new List<StudyRow>();
    }

    /// What to fly for each design.
    public sealed class BatchPlan
    {
        public double[] winds = { 0, 3, 6, 9, 12 };
        public int seedsPerWind = 3, failureSeeds = 3;
        public double failureWind = 4, passRate = 0.66;
        public FailureKind[] failures = { FailureKind.MotorOut, FailureKind.PowerLoss };
        public int FlightsPerDesign => winds.Length * seedsPerWind + failures.Length * failureSeeds;
    }

    /// Repeats a mission with varied wind, gusts and failure timing, on worker threads. Every flight
    /// builds its own model, and its random numbers depend only on its seed, so a batch gives the
    /// same numbers on any machine and any number of threads.
    public static class BatchRunner
    {
        sealed class Job { public int row; public double wind; public FailureKind kind; public int seed; public FlightResult result; }

        public static List<FlightResult> Run(IReadOnlyList<AircraftDesign> designs, IList<StudyRow> rows, Scenario scenario, CityModel city, UrbanWindField field,
            BatchPlan plan, Action<int, int> progress, CancellationToken cancel, int threads = 0, GroundGrid ground = null)
        {
            var jobs = new List<Job>();
            for (int i = 0; i < designs.Count; i++)
            {
                foreach (double w in plan.winds) for (int s = 0; s < plan.seedsPerWind; s++) jobs.Add(new Job { row = i, wind = w, seed = s + 1 });
                foreach (FailureKind k in plan.failures) for (int s = 0; s < plan.failureSeeds; s++) jobs.Add(new Job { row = i, wind = plan.failureWind, kind = k, seed = 100 + s });
            }
            int done = 0;
            var o = new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = threads > 0 ? threads : Math.Max(1, Environment.ProcessorCount - 2) };
            Parallel.ForEach(jobs, o, j =>
            {
                j.result = Fly(designs[j.row], rows[j.row], scenario, city, ground ?? city?.ground, field, j.wind, j.kind, j.seed, plan.failureSeeds);
                progress?.Invoke(Interlocked.Increment(ref done), jobs.Count);
            });
            var all = new List<FlightResult>();
            for (int i = 0; i < designs.Count; i++) Summarise(rows[i], jobs.FindAll(j => j.row == i), plan);
            foreach (Job j in jobs) all.Add(j.result);
            return all;
        }

        static FlightResult Fly(AircraftDesign d, StudyRow row, Scenario baseline, CityModel city, GroundGrid ground, UrbanWindField field, double wind, FailureKind kind, int seed, int spread)
        {
            Scenario sc = baseline.Clone(); sc.wind.speed = wind; sc.failures.Clear();
            // Timing sweeps the transition: 35 to 95 % of the wing-borne speed.
            if (kind != FailureKind.None) sc.failures.Add(new FailureEvent { kind = kind, trigger = FailureTrigger.Transition, at = 0.35 + 0.60 * ((seed - 100) + 0.5) / spread });
            var env = new FlightEnvironment(sc.wind, sc.city ? city : null, sc.city ? field : null, seed, ground);
            var s = new FlightSession(new AircraftModel(d, AircraftModel.FlightStations, 8), sc, env, CruiseSpeed(row), seed);
            s.RunToEnd();
            return s.result;
        }

        /// Best-range speed for the mission: weight, L/D and hover figures are already in the row.
        static double CruiseSpeed(StudyRow r) => r.stallSpeed > 0 ? 1.4 * r.stallSpeed : 0.65 * r.maxSpeed;

        static void Summarise(StudyRow row, List<Job> jobs, BatchPlan plan)
        {
            double Mean(List<Job> l, Func<FlightResult, double> f) { if (l.Count == 0) return -1; double s = 0; foreach (Job j in l) s += f(j.result); return s / l.Count; }
            List<Job> clean = jobs.FindAll(j => j.kind == FailureKind.None), ok = clean.FindAll(j => j.result.success), fail = jobs.FindAll(j => j.kind != FailureKind.None);
            row.flights = jobs.Count; row.failureFlights = fail.Count;
            row.trackingRms = Mean(ok, r => r.trackingRms); row.landingError = Mean(ok, r => r.landingError);
            row.controlMargin = Mean(ok, r => r.controlMargin); row.missionEnergyKwh = Mean(ok, r => r.energyKwh);
            row.windSuccess = clean.Count > 0 ? (double)ok.Count / clean.Count : -1;
            // Strongest wind reached without a weaker one failing.
            row.windEnvelope = 0;
            foreach (double w in plan.winds)
            {
                List<Job> at = clean.FindAll(j => j.wind == w); int good = at.FindAll(j => j.result.success).Count;
                if (good < plan.passRate * at.Count) break;
                row.windEnvelope = w;
            }
            List<Job> hit = fail.FindAll(j => j.result.failureHappened), rec = hit.FindAll(j => j.result.recoveryTime >= 0);
            row.failureSuccess = hit.Count > 0 ? (double)hit.FindAll(j => j.result.success).Count / hit.Count : -1;
            row.recoveryTime = Mean(rec, r => r.recoveryTime);
        }
    }

    public static class Pareto
    {
        /// Front index of every row for the given metrics: 0 is not beaten by any other row.
        public static int[] Fronts(IList<StudyRow> rows, IList<Metric> metrics)
        {
            int n = rows.Count; var front = new int[n]; for (int i = 0; i < n; i++) front[i] = -1;
            bool Valid(int i) { foreach (Metric m in metrics) if (!Num.Finite(m.get(rows[i]))) return false; return true; }
            bool Beats(int a, int b)
            {
                bool strict = false;
                foreach (Metric m in metrics)
                {
                    int s = m.better == 0 ? 1 : m.better; double x = s * m.get(rows[a]), y = s * m.get(rows[b]);
                    if (x < y) return false; if (x > y) strict = true;
                }
                return strict;
            }
            for (int level = 0, left = n; left > 0; level++)
            {
                var now = new List<int>();
                for (int i = 0; i < n; i++)
                {
                    if (front[i] >= 0 || !Valid(i)) continue;
                    bool beaten = false;
                    for (int j = 0; j < n && !beaten; j++) if (j != i && front[j] < 0 && Valid(j)) beaten = Beats(j, i);
                    if (!beaten) now.Add(i);
                }
                if (now.Count == 0) break;
                foreach (int i in now) front[i] = level;
                left -= now.Count;
            }
            return front; // rows with a missing value stay at -1
        }
    }

    /// Self-organizing map on a hexagonal grid, batch trained from a principal component start, so
    /// the same table always gives the same map. Missing values are left out of the distances.
    public sealed class SelfOrganizingMap
    {
        public readonly int width, height, dims;
        public readonly double[][] weights;          // standardised, node = x + width * y
        public readonly double[] mean, deviation;
        public readonly int[] bestNode;              // per row
        public readonly double[] uMatrix;            // mean distance to the neighbours
        public double quantisationError, topographicError;

        public static double X(int x, int y) => x + ((y & 1) == 1 ? 0.5 : 0);
        public static double Y(int y) => y * 0.8660254;

        public SelfOrganizingMap(IList<double[]> rows, int w, int h, int epochs = 60)
        {
            if (rows.Count < 3) throw new ArgumentException("A map needs at least three designs.");
            width = w; height = h; dims = rows[0].Length; int n = rows.Count, nodes = w * h;
            mean = new double[dims]; deviation = new double[dims];
            var data = new double[n][];
            for (int k = 0; k < dims; k++)
            {
                double s = 0, s2 = 0; int c = 0;
                foreach (double[] r in rows) if (Num.Finite(r[k])) { s += r[k]; c++; }
                mean[k] = c > 0 ? s / c : 0;
                foreach (double[] r in rows) if (Num.Finite(r[k])) s2 += (r[k] - mean[k]) * (r[k] - mean[k]);
                deviation[k] = c > 1 && s2 > 1e-18 ? Math.Sqrt(s2 / (c - 1)) : 1;
            }
            for (int i = 0; i < n; i++) { data[i] = new double[dims]; for (int k = 0; k < dims; k++) data[i][k] = (rows[i][k] - mean[k]) / deviation[k]; }

            Component(data, null, out double[] p1, out double l1); Component(data, p1, out double[] p2, out double l2);
            weights = new double[nodes][];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                double a = 2 * (X(x, y) / (w - 0.5) - 0.5) * Math.Sqrt(l1) * 1.5, b = 2 * ((double)y / Math.Max(h - 1, 1) - 0.5) * Math.Sqrt(l2) * 1.5;
                var v = new double[dims]; for (int k = 0; k < dims; k++) v[k] = a * p1[k] + b * p2[k];
                weights[x + w * y] = v;
            }
            bestNode = new int[n];
            double r0 = Math.Max(w, h) / 2.0, rEnd = 0.7;
            for (int e = 0; e < epochs; e++)
            {
                double radius = r0 * Math.Pow(rEnd / r0, (double)e / (epochs - 1));
                for (int i = 0; i < n; i++) bestNode[i] = Nearest(data[i], -1);
                for (int q = 0; q < nodes; q++)
                {
                    var num = new double[dims]; var den = new double[dims];
                    for (int i = 0; i < n; i++)
                    {
                        double g = Math.Exp(-GridDistance2(q, bestNode[i]) / (2 * radius * radius));
                        for (int k = 0; k < dims; k++) if (Num.Finite(data[i][k])) { num[k] += g * data[i][k]; den[k] += g; }
                    }
                    for (int k = 0; k < dims; k++) if (den[k] > 1e-12) weights[q][k] = num[k] / den[k];
                }
            }
            for (int i = 0; i < n; i++)
            {
                bestNode[i] = Nearest(data[i], -1);
                quantisationError += Math.Sqrt(Distance2(data[i], weights[bestNode[i]])) / n;
                if (GridDistance2(bestNode[i], Nearest(data[i], bestNode[i])) > 1.01) topographicError += 1.0 / n;
            }
            uMatrix = new double[nodes];
            for (int q = 0; q < nodes; q++)
            {
                int c = 0;
                for (int o = 0; o < nodes; o++) if (o != q && GridDistance2(q, o) < 1.01) { uMatrix[q] += Math.Sqrt(Distance2(weights[q], weights[o])); c++; }
                uMatrix[q] /= Math.Max(c, 1);
            }
        }

        /// Value of a column at a node, in its own units: the component plane.
        public double Value(int node, int column) => weights[node][column] * deviation[column] + mean[column];

        double GridDistance2(int a, int b)
        {
            double dx = X(a % width, a / width) - X(b % width, b / width), dy = Y(a / width) - Y(b / width);
            return dx * dx + dy * dy;
        }

        static double Distance2(double[] a, double[] w)
        {
            double s = 0; int c = 0;
            for (int k = 0; k < a.Length; k++) if (Num.Finite(a[k])) { double d = a[k] - w[k]; s += d * d; c++; }
            return c == 0 ? 0 : s * a.Length / c;
        }

        int Nearest(double[] v, int skip)
        {
            int best = skip == 0 ? 1 : 0; double d = double.MaxValue;
            for (int q = 0; q < weights.Length; q++) { if (q == skip) continue; double e = Distance2(v, weights[q]); if (e < d) { d = e; best = q; } }
            return best;
        }

        static void Component(double[][] data, double[] removed, out double[] p, out double variance)
        {
            int dims = data[0].Length; p = new double[dims]; for (int k = 0; k < dims; k++) p[k] = 1 + 0.37 * k % 1.0 + (removed != null && (k & 1) == 1 ? -2 : 0);
            variance = 0;
            for (int it = 0; it < 200; it++)
            {
                if (removed != null) { double o = 0; for (int k = 0; k < dims; k++) o += p[k] * removed[k]; for (int k = 0; k < dims; k++) p[k] -= o * removed[k]; }
                double len = 0; foreach (double x in p) len += x * x; len = Math.Sqrt(len);
                if (len < 1e-12) { p = new double[dims]; variance = 0; return; }
                for (int k = 0; k < dims; k++) p[k] /= len;
                var next = new double[dims];
                foreach (double[] r in data) { double t = 0; for (int k = 0; k < dims; k++) if (Num.Finite(r[k])) t += r[k] * p[k]; for (int k = 0; k < dims; k++) if (Num.Finite(r[k])) next[k] += t * r[k]; }
                variance = 0; for (int k = 0; k < dims; k++) variance += next[k] * p[k]; variance /= Math.Max(data.Length - 1, 1);
                if (it < 199) p = next;
            }
        }
    }
}
