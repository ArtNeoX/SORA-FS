using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SoraFlightLab.Evtol;
using UnityEngine;
using UnityEngine.UIElements;

namespace SoraFlightLab.Lab
{
    public sealed partial class LabApp
    {
        StudyData data; SelfOrganizingMap map; List<Metric> columns = new List<Metric>(); int picked = -1, shown; Metric mx, my;
        VisualElement planes, table, tableCard, detail, mapWindow, planeWindow; SomView bigMap; ParetoChart pareto; ProgressBar progress; Button runButton, stopButton; Label mapNote;
        readonly int[] counts = { 0, 8, 8, 0 }; double studyFrom = 315; Task study; CancellationTokenSource studyCancel; int studyDone, studyTotal; string studyStage = "";

        public StudyData Study => data; public bool StudyRunning => study != null;

        void BuildSelectPage(VisualElement p)
        {
            p.AddToClassList("sheet"); ScrollView left = Scroll(Ui.Window(p, "Batch study", "study"), "grow");
            VisualElement g = Ui.Group(left, "Designs to generate", "one"); for (int i = 0; i < 4; i++) { int k = i; Ui.Number(g, ConfigNames[i], "", counts[i], v => counts[k] = (int)Math.Round(v), 2, 0, 0, 40); }
            g = Ui.Group(left, "Flights", "one"); Ui.Number(g, "wind from", "degrees", studyFrom, v => studyFrom = v, 3, 0, 0, 360);
            Ui.Text(g, "Each design is analysed, then flown to the rooftop in several winds, with failures during transition.", "note");
            VisualElement b = Ui.Box(left, "wrap"); runButton = Ui.Button(b, "Run study", () => Try(StartStudy), "main"); stopButton = Ui.Button(b, "Stop", () => studyCancel?.Cancel()); Ui.Button(b, "Study open design", () => Try(() => StartBatch(new List<AircraftDesign> { DesignStore.Clone(Current) }, true)));
            progress = new ProgressBar { lowValue = 0, highValue = 1 }; left.Add(progress); Ui.Show(progress, false); detail = Ui.Box(left, "fixed");

            ScrollView s = Scroll(p, "sheet-scroll"); Ui.Tag(s, "5", "Select"); Ui.Text(s, "Compare designs", "headline"); mapNote = Ui.Text(s, "", "muted");
            VisualElement topRow = Ui.Box(s, "wrap"); mapWindow = Ui.Window(topRow, "Design map", "tile"); bigMap = new SomView(true) { picked = Pick }; bigMap.style.height = 400; mapWindow.Add(bigMap);
            VisualElement pc = Ui.Window(topRow, "Trade-off", "tile"); List<string> names = StudyRow.Metrics.ConvertAll(m => m.label); mx = StudyRow.Find("diskLoading"); my = StudyRow.Find("cruiseLD"); VisualElement axes = Ui.Box(pc, "cols");
            Ui.Choice(axes, "across", names, StudyRow.Metrics.IndexOf(mx), i => { mx = StudyRow.Metrics[i]; DrawSelect(); }); Ui.Choice(axes, "up", names, StudyRow.Metrics.IndexOf(my), i => { my = StudyRow.Metrics[i]; DrawSelect(); });
            pareto = new ParetoChart { picked = Pick }; pareto.style.height = 352; pc.Add(pareto);
            planeWindow = Ui.Window(s, "The map, one quantity at a time. Click one to enlarge it.", "tile full"); planes = Ui.Box(planeWindow, "wrap");
            var wide = new ScrollView(ScrollViewMode.Horizontal); wide.AddToClassList("card"); wide.AddToClassList("table"); s.Add(wide); tableCard = wide; table = Ui.Box(wide, "fixed");
        }

        void RefreshSelect() { if (data == null) Try(() => ShowStudy(Store.LoadStudy("study"))); DrawSelect(); }

        void ShowStudy(StudyData d)
        {
            data = d; map = null; picked = -1; shown = 0; if (d == null) return;
            // Only columns with values that differ say anything about the designs.
            columns = StudyRow.Metrics.FindAll(m => { double lo = double.MaxValue, hi = double.MinValue; int n = 0; foreach (StudyRow r in d.rows) { double v = m.get(r); if (!Num.Finite(v)) continue; n++; lo = Math.Min(lo, v); hi = Math.Max(hi, v); } return n >= 3 && hi - lo > 1e-9; });
            if (d.rows.Count < 4 || columns.Count < 2) return;
            var rows = new List<double[]>(); foreach (StudyRow r in d.rows) rows.Add(columns.ConvertAll(m => m.get(r)).ToArray());
            int side = Math.Max(4, (int)Math.Round(Math.Sqrt(5 * Math.Sqrt(d.rows.Count)))) + 1; map = new SelfOrganizingMap(rows, side + 1, side);
        }

        public void Pick(int row) { picked = row; DrawSelect(); }

        void DrawSelect()
        {
            detail.Clear(); planes.Clear(); table.Clear(); stopButton.SetEnabled(study != null); runButton.SetEnabled(study == null);
            if (data == null || data.rows.Count == 0) { mapNote.text = "No study yet. Set the number of designs and press Run study."; pareto.Set(new List<StudyRow>(), mx, my, -1); Ui.Show(mapWindow, false); Ui.Show(planeWindow, false); Ui.Show(tableCard, false); return; }
            mapNote.text = data.name + ": " + data.rows.Count + " designs. " + data.scenario + (map == null ? " A map needs at least four designs." : " Each cell is a type of design; similar designs sit close together."); Ui.Show(mapWindow, map != null); Ui.Show(planeWindow, map != null); Ui.Show(tableCard, true);
            if (map != null)
            {
                string Name(int c) => c == columns.Count ? "Distance between cells" : columns[c].label + (columns[c].unit == "" ? "" : " (" + columns[c].unit + ")"); Func<int, double> Value(int c) => c == columns.Count ? (Func<int, double>)(q => map.uMatrix[q]) : q => map.Value(q, c);
                shown = Math.Min(shown, columns.Count); bigMap.Set(map, data.rows, Name(shown), Value(shown), picked);
                for (int c = 0; c <= columns.Count; c++) { int k = c; var v = new SomView(false); v.AddToClassList("small"); v.clicked = () => { shown = k; bigMap.Set(map, data.rows, Name(k), Value(k), picked); }; planes.Add(v); v.Set(map, data.rows, Name(k), Value(k), picked); }
            }
            pareto.Set(data.rows, mx, my, picked);
            VisualElement h = Ui.Box(table, "th"); Cell(h, "Design", true); foreach (Metric m in StudyRow.Metrics) Cell(h, m.label + (m.unit == "" ? "" : " (" + m.unit + ")"), false);
            for (int i = 0; i < data.rows.Count; i++)
            {
                int k = i; StudyRow r = data.rows[i]; VisualElement t = Ui.Box(table, "tr"); t.EnableInClassList("on", i == picked); Cell(t, r.designName, true); foreach (Metric m in StudyRow.Metrics) Cell(t, m.Text(r), false); t.RegisterCallback<ClickEvent>(_ => Pick(k));
            }
            if (picked < 0) { Ui.Text(detail, "Click a design in the map, the chart or the table.", "note"); return; }
            StudyRow s = data.rows[picked]; VisualElement g = Ui.Group(detail, s.designName, "one"), b = Ui.Box(g, "wrap");
            Ui.Button(b, "Open in designer", () => OpenPicked(LabPage.Design), "main"); Ui.Button(b, "Fly in Tokyo", () => OpenPicked(LabPage.Tokyo)); foreach (Metric m in StudyRow.Metrics) Ui.Pair(g, m.label, m.Text(s) + (m.unit == "" ? "" : " " + m.unit));
        }

        public void OpenPicked(LabPage p) => Try(() => { AircraftDesign d = Store.Load(data.rows[picked].designId); Go(p); Open(d); });

        public void StartStudy()
        {
            var designs = new List<AircraftDesign>(); for (int c = 0; c < 4; c++) if (counts[c] > 0) designs.AddRange(DesignLibrary.Variants((Configuration)c, counts[c], 11 + c));
            if (designs.Count == 0) throw new ArgumentException("Set at least one design count above zero."); foreach (AircraftDesign d in designs) Store.Save(d); StartBatch(designs, false);
        }

        Scenario studyScenario; List<StudyRow> pending; List<AnalysisResult> pendingAnalysis; bool merge;

        void StartBatch(List<AircraftDesign> designs, bool mergeRows)
        {
            if (study != null) throw new ArgumentException("A study is already running."); foreach (AircraftDesign d in designs) { List<string> e = d.Validate(); if (e.Count > 0) throw new ArgumentException(d.name + ": " + e[0]); }
            if (mergeRows) Store.Save(designs[0]);
            merge = mergeRows; studyCancel = new CancellationTokenSource(); CancellationToken cancel = studyCancel.Token; pending = new List<StudyRow>(); pendingAnalysis = new List<AnalysisResult>(); List<StudyRow> rows = pending; List<AnalysisResult> results = pendingAnalysis;
            var plan = new BatchPlan(); double from = studyFrom; NeedCity(); CityModel c = cities[1], flat = flatModel; Scenario sc = Scenario.Rooftop(cities[1], 0, from, 0, grounds[1], CityStart); GroundGrid ground = sc.PlacePads(grounds[1]); studyScenario = sc; studyDone = 0; studyTotal = designs.Count; studyStage = "Analysing";
            study = Task.Run(() =>
            {
                var a = new AnalysisResult[designs.Count];
                Parallel.For(0, designs.Count, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) }, i => { a[i] = DesignAnalysis.Run(designs[i], 0, false); Interlocked.Increment(ref studyDone); });
                for (int i = 0; i < a.Length; i++) { rows.Add(StudyRow.From(designs[i], a[i])); results.Add(a[i]); }
                studyStage = "Solving wind"; var f = new UrbanWindField(flat, from, sc.wind.shearExponent); studyDone = 0; studyStage = "Flying";
                BatchRunner.Run(designs, rows, sc, c, f, plan, (d, n) => { studyTotal = n; studyDone = d; }, cancel, 0, ground);
            });
            Ui.Show(progress, true); DrawSelect();
        }

        void UpdateStudy()
        {
            if (study == null) return; progress.value = (float)studyDone / Math.Max(studyTotal, 1); progress.title = studyStage + " " + studyDone + " / " + studyTotal; if (!study.IsCompleted) return;
            Task t = study; study = null; Ui.Show(progress, false);
            if (t.IsCanceled || t.Exception?.GetBaseException() is OperationCanceledException) Say("Study stopped.");
            else if (t.IsFaulted) Say(t.Exception.GetBaseException().Message, true);
            else Try(() =>
            {
                StudyData d = merge && data != null ? data : new StudyData(); d.name = "Rooftop study"; d.scenario = "Flown to " + cityData.vertiports[0].name + " in " + cityData.name + ", wind from " + studyFrom.ToString("F0") + " deg.";
                foreach (StudyRow r in pending) { int i = d.rows.FindIndex(q => q.designId == r.designId); if (i >= 0) d.rows[i] = r; else d.rows.Add(r); Store.SaveMetrics(r); }
                for (int i = 0; i < pending.Count; i++) Store.SaveAnalysis(pending[i].designId, pendingAnalysis[i]);
                Store.SaveScenario(studyScenario); Store.SaveStudy(d); ShowStudy(d); Say("Study saved to study/study.json and study.csv.");
            });
            if (Page == LabPage.Select) DrawSelect();
        }
    }
}
