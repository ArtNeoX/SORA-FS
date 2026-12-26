using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SoraFlightLab.Evtol
{
    /// The one place that touches files. Layout under the root folder:
    ///   aircraft/&lt;id&gt;/aircraft.json      fuselage, wing panels, mass
    ///   aircraft/&lt;id&gt;/rotors/&lt;name&gt;.json  rotor definitions and positions
    ///   aircraft/&lt;id&gt;/powertrain.json    battery, motors, rotors they drive
    ///   aircraft/&lt;id&gt;/results/           analysis.json, metrics.json, flights/*.csv + *.json
    ///   aircraft/&lt;id&gt;/reference/         reference.json and the drawings it places over the views
    ///   scenarios/*.json                 missions, wind, failures
    ///   study/*.json, *.csv              all designs and their comparison
    ///   city/*.json, city/*/             exported buildings, in one file or in tiles
    public sealed class DesignStore
    {
        public readonly string root;
        public DesignStore(string rootFolder) { root = rootFolder; Directory.CreateDirectory(Path.Combine(root, "aircraft")); }

        string Folder(string id) => Path.Combine(root, "aircraft", CheckId(id));
        string Results(string id) { string f = Path.Combine(Folder(id), "results"); Directory.CreateDirectory(Path.Combine(f, "flights")); return f; }

        /// Ids become folder names, so they may not contain separators or lead elsewhere.
        public static string CheckId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("The name is empty.");
            foreach (char c in id) if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '+')) throw new ArgumentException("'" + id + "' may only contain letters, digits, _ - and +.");
            return id;
        }

        public static string MakeId(string name)
        {
            var b = new System.Text.StringBuilder();
            foreach (char c in name.Trim()) b.Append(char.IsLetterOrDigit(c) || c == '-' || c == '+' ? c : '_');
            return b.Length == 0 ? "Untitled" : b.ToString();
        }

        /// Written beside the target first, so a crash never leaves half a file.
        static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp"; File.WriteAllText(tmp, text);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        static T Read<T>(string path)
        {
            try { T v = JsonUtility.FromJson<T>(File.ReadAllText(path)); if (v == null) throw new FormatException("empty file"); return v; }
            catch (Exception e) when (!(e is IOException)) { throw new FormatException(path + ": " + e.Message); }
        }

        public List<string> DesignIds()
        {
            var l = new List<string>();
            foreach (string d in Directory.GetDirectories(Path.Combine(root, "aircraft"))) if (File.Exists(Path.Combine(d, "aircraft.json"))) l.Add(Path.GetFileName(d));
            l.Sort(StringComparer.OrdinalIgnoreCase); return l;
        }

        public void Save(AircraftDesign d)
        {
            string f = Folder(d.id), r = Path.Combine(f, "rotors");
            Write(Path.Combine(f, "aircraft.json"), JsonUtility.ToJson(d, true));
            Write(Path.Combine(f, "powertrain.json"), JsonUtility.ToJson(d.powertrain, true));
            Directory.CreateDirectory(r);
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < d.rotors.Count; i++)
            {
                // The number keeps the order of the list.
                string file = Path.Combine(r, (i + 1).ToString("00") + "_" + CheckId(d.rotors[i].name) + ".json");
                Write(file, JsonUtility.ToJson(d.rotors[i], true)); keep.Add(Path.GetFullPath(file));
            }
            foreach (string old in Directory.GetFiles(r, "*.json")) if (!keep.Contains(Path.GetFullPath(old))) File.Delete(old);
        }

        public AircraftDesign Load(string id)
        {
            string f = Folder(id);
            AircraftDesign d = Read<AircraftDesign>(Path.Combine(f, "aircraft.json"));
            d.id = id; d.powertrain = Read<Powertrain>(Path.Combine(f, "powertrain.json")); d.rotors = new List<RotorDef>();
            string r = Path.Combine(f, "rotors");
            if (Directory.Exists(r)) { string[] files = Directory.GetFiles(r, "*.json"); Array.Sort(files, StringComparer.OrdinalIgnoreCase); foreach (string file in files) d.rotors.Add(Read<RotorDef>(file)); }
            return d;
        }

        // ---- reference drawings ---------------------------------------------------------------

        public string ReferenceFile(string id, string file) => Path.Combine(Folder(id), "reference", Path.GetFileName(file));
        public ReferenceSet LoadReference(string id) { string p = ReferenceFile(id, "reference.json"); return File.Exists(p) ? Read<ReferenceSet>(p) : new ReferenceSet(); }
        public void SaveReference(string id, ReferenceSet s) => Write(ReferenceFile(id, "reference.json"), JsonUtility.ToJson(s, true));

        /// Copies a drawing beside the design, so that the design folder stays complete. Returns its file name there.
        public string ImportReference(string id, int view, string path)
        {
            path = path.Trim().Trim('"'); if (!File.Exists(path)) throw new ArgumentException("There is no file " + path);
            string kind = Path.GetExtension(path).ToLowerInvariant(); if (kind != ".png" && kind != ".jpg" && kind != ".jpeg") throw new ArgumentException("Only PNG and JPG drawings can be used. Export a PDF page as PNG first.");
            string to = ReferenceFile(id, ReferenceSet.Names[view] + kind); Directory.CreateDirectory(Path.GetDirectoryName(to));
            if (Path.GetFullPath(to) != Path.GetFullPath(path)) File.Copy(path, to, true); return Path.GetFileName(to);
        }

        /// A design saved under a new name keeps its drawings.
        public void CopyReference(string from, string to)
        {
            string a = Path.Combine(Folder(from), "reference"), b = Path.Combine(Folder(to), "reference"); if (from == to || !Directory.Exists(a) || Directory.Exists(b)) return;
            Directory.CreateDirectory(b); foreach (string f in Directory.GetFiles(a)) File.Copy(f, Path.Combine(b, Path.GetFileName(f)));
        }

        /// A deep copy, through the same JSON as the files.
        public static AircraftDesign Clone(AircraftDesign d)
        {
            AircraftDesign c = JsonUtility.FromJson<AircraftDesign>(JsonUtility.ToJson(d));
            c.powertrain = JsonUtility.FromJson<Powertrain>(JsonUtility.ToJson(d.powertrain)); c.rotors = new List<RotorDef>();
            foreach (RotorDef r in d.rotors) c.rotors.Add(JsonUtility.FromJson<RotorDef>(JsonUtility.ToJson(r)));
            return c;
        }

        public void SaveAnalysis(string id, AnalysisResult a) => Write(Path.Combine(Results(id), "analysis.json"), JsonUtility.ToJson(a, true));
        public void SaveMetrics(StudyRow r) => Write(Path.Combine(Results(r.designId), "metrics.json"), JsonUtility.ToJson(r, true));

        public string SaveFlight(string id, FlightSession s)
        {
            string name = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + MakeId(s.scenario.id), f = Path.Combine(Results(id), "flights");
            Write(Path.Combine(f, name + ".csv"), FlightSession.ToCsv(s.samples));
            Write(Path.Combine(f, name + ".json"), JsonUtility.ToJson(s.result, true));
            return Path.Combine(f, name + ".csv");
        }

        public List<string> Flights(string id)
        {
            string f = Path.Combine(Folder(id), "results", "flights"); var l = new List<string>();
            if (Directory.Exists(f)) l.AddRange(Directory.GetFiles(f, "*.csv"));
            l.Sort(StringComparer.Ordinal); l.Reverse(); return l;
        }

        public static List<FlightSample> LoadFlight(string path) => FlightSession.FromCsv(File.ReadAllText(path));

        public void SaveScenario(Scenario s) => Write(Path.Combine(root, "scenarios", CheckId(s.id) + ".json"), JsonUtility.ToJson(s, true));
        public List<Scenario> Scenarios()
        {
            var l = new List<Scenario>(); string f = Path.Combine(root, "scenarios");
            if (Directory.Exists(f)) foreach (string p in Directory.GetFiles(f, "*.json")) l.Add(Read<Scenario>(p));
            return l;
        }

        public void SaveStudy(StudyData s)
        {
            string f = Path.Combine(root, "study");
            Write(Path.Combine(f, CheckId(s.id) + ".json"), JsonUtility.ToJson(s, true));
            var b = new System.Text.StringBuilder("design,configuration,flights");
            foreach (Metric m in StudyRow.Metrics) b.Append(',').Append(m.key);
            foreach (StudyRow r in s.rows)
            {
                b.Append('\n').Append(r.designId).Append(',').Append(r.configuration).Append(',').Append(r.flights);
                foreach (Metric m in StudyRow.Metrics) { double v = m.get(r); b.Append(',').Append(Num.Finite(v) ? v.ToString("G6", System.Globalization.CultureInfo.InvariantCulture) : ""); }
            }
            Write(Path.Combine(f, s.id + ".csv"), b.ToString());
        }

        public StudyData LoadStudy(string id) { string p = Path.Combine(root, "study", CheckId(id) + ".json"); return File.Exists(p) ? Read<StudyData>(p) : null; }

        /// Changes when a city file is written, added or removed.
        public long CityStamp()
        {
            string f = Path.Combine(root, "city"); long n = 0;
            if (Directory.Exists(f)) foreach (string p in Directory.GetFiles(f, "*.json", SearchOption.AllDirectories)) n = unchecked(n * 31 + File.GetLastWriteTimeUtc(p).Ticks);
            return n;
        }

        /// The tiled city in the newest city/*/index.json, unless a plain city file is newer still.
        public CityTiles LoadCityTiles()
        {
            string f = Path.Combine(root, "city"), best = null; DateTime at = DateTime.MinValue; if (!Directory.Exists(f)) return null;
            foreach (string d in Directory.GetDirectories(f))
            {
                string p = Path.Combine(d, "index.json"); if (d.EndsWith(".new") || d.EndsWith(".old") || !File.Exists(p)) continue;
                if (File.GetLastWriteTimeUtc(p) > at) { best = d; at = File.GetLastWriteTimeUtc(p); }
            }
            if (best == null) return null; foreach (string p in Directory.GetFiles(f, "*.json")) if (File.GetLastWriteTimeUtc(p) > at) return null;
            CityIndex i = Read<CityIndex>(Path.Combine(best, "index.json")); if (i.format != "sora-city-tiles" || i.vertiports.Count == 0) throw new FormatException(best + " has no landing pads or is not a tiled city."); return new CityTiles(i, best);
        }

        /// The first exported city, or the synthetic district when there is none. Missions use the first pad, so
        /// the one nearest the place the city was exported for comes first.
        public CityData LoadCity()
        {
            string f = Path.Combine(root, "city");
            if (Directory.Exists(f))
                foreach (string p in Directory.GetFiles(f, "*.json"))
                {
                    CityData c = Read<CityData>(p);
                    if (c.format != "sora-city") continue;
                    if (c.vertiports.Count == 0) AddVertiport(c);
                    c.vertiports.Sort((a, b) => (a.x * a.x + a.z * a.z).CompareTo(b.x * b.x + b.z * b.z));
                    return c;
                }
            return CityModel.Synthetic();
        }

        /// Tallest roof near the origin that has room for a pad.
        static void AddVertiport(CityData c)
        {
            Building best = null; double bx = 0, bz = 0;
            foreach (Building b in c.buildings)
            {
                if (b.x.Count < 3) continue; b.Bounds();
                double x = 0.5 * (b.minX + b.maxX), z = 0.5 * (b.minZ + b.maxZ);
                if (Math.Sqrt(x * x + z * z) > 0.6 * c.halfSize || best != null && b.Top <= best.Top) continue;
                bool room = true; for (int i = 0; i < 12; i++) room &= b.Contains(x + 11 * Math.Cos(i * Math.PI / 6), z + 11 * Math.Sin(i * Math.PI / 6));
                if (room) { best = b; bx = x; bz = z; }
            }
            if (best == null) throw new FormatException("No building in " + c.name + " has a roof big enough for a vertiport.");
            c.vertiports.Add(new Vertiport { name = string.IsNullOrEmpty(best.name) ? "Rooftop" : best.name, x = bx, y = best.Top, z = bz });
        }
    }
}
