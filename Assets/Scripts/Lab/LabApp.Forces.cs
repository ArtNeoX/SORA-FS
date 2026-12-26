using System.Threading.Tasks;
using SoraFlightLab.Evtol;
using UnityEngine;
using UnityEngine.UIElements;

namespace SoraFlightLab.Lab
{
    /// The force view, switched with M on every page that shows the aircraft.
    public sealed partial class LabApp
    {
        ForceView forces; RotorSound sound; bool forcesOn, cruiseLoads;
        sealed class DesignLoads { public LoadState state; public AircraftModel model; public int version; public bool cruise; }
        DesignLoads designLoads; Task<DesignLoads> loading;
        readonly VisualElement[] legends = new VisualElement[5];
        public bool ForcesShown => forcesOn;

        public void ShowForces(bool on) { forcesOn = on; forceButton.EnableInClassList("on", on); if (!on) forces.Hide(); foreach (VisualElement l in legends) if (l != null) Ui.Show(l, on); if (on && Flying && replay != null && replayLoads == null) Say(NoLoads); }

        void ForceLegend(VisualElement parent, int page)
        {
            VisualElement c = legends[page] = Ui.Box(parent, "card legend"); c.pickingMode = PickingMode.Ignore; Ui.Text(c, "Forces", "legend-h");
            void Row(Color k, string t, string scale) { VisualElement r = Ui.Box(c, "row"); Ui.Box(r, "swatch").style.backgroundColor = k; Ui.Text(r, t, "legend-k"); Ui.Text(r, scale, "legend-v"); }
            Row(ForceView.Lift, "Lift, wing strips and blade elements", "1 m = 1 kN/m"); Row(ForceView.Drag, "Drag, blade elements", "1 m = 1 kN/m"); Row(ForceView.Drag, "Drag, wing strips", "1 m = 0.2 kN/m"); Row(ForceView.Thrust, "Rotor thrust", "1 m = 4 kN"); Row(ForceView.Parasitic, "Fuselage", "1 m = 0.25 kN"); Row(new Color(0.75f, 0.76f, 0.8f), "Weight (white)", "1 m = 4 kN");
            Ui.Show(c, false);
        }

        void DrawForces()
        {
            if (!forcesOn) return;
            if (Flying)
            {
                LoadState s = null; if (replay != null) { if (replayLoads != null) s = replayLoads[SampleIndex(replay, replayTime)]; } else if (flight != null && flight.samples.Count > 0) s = flight.sim.Loads();
                AircraftModel m = flight?.sim.model; if (s == null || m == null) { forces.Hide(); return; } forces.Show(s, m, aircraft, view); return;
            }
            if (loading != null && loading.IsCompleted) { if (loading.Status == TaskStatus.RanToCompletion) designLoads = loading.Result; else Say(loading.Exception.GetBaseException().Message, true); loading = null; }
            bool fresh = designLoads != null && designLoads.version == version && designLoads.cruise == cruiseLoads;
            if (!fresh && loading == null && Analysis != null && dirtyAt < 0 && analysing == null)
            {
                if (cruiseLoads && !Analysis.canCruise) { cruiseLoads = false; Say("This design has no cruise speed yet.", true); return; }
                AircraftDesign d = DesignStore.Clone(Current); AnalysisResult a = Analysis; int v = version; bool c = cruiseLoads;
                loading = Task.Run(() => { var m = new AircraftModel(d); return new DesignLoads { state = DesignAnalysis.Loads(m, a, c, out _), model = m, version = v, cruise = c }; });
            }
            if (fresh) forces.Show(designLoads.state, designLoads.model, aircraft, view); else forces.Hide();
        }
    }
}
