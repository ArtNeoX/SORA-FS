# SORA Flight Lab: the eVTOL design and flight-test tool

Open `Assets/Scenes/FlightLab.unity` and press Play. The five tabs follow the workflow:
**Design, Analyse, Flight test, Tokyo, Select**. The globe simulator is still in `Flight.unity`; the lab
uses its terrain, runways, trees and time-of-day lighting. Press **M** for forces.

## Code

| Folder | What |
|---|---|
| `Scripts/Evtol/Design` | The aircraft file, mass model, templates, files on disk |
| `Scripts/Evtol/Aero` | Airfoil tables, blade-element momentum rotors, vortex lattice wing, design analysis |
| `Scripts/Evtol/Flight` | 6-DOF model, fly-by-wire controller, autopilot, failures, recording |
| `Scripts/Evtol/City` | Buildings, urban wind solver, turbulence |
| `Scripts/Evtol/Study` | Batch flights, comparison table, Pareto fronts, self-organizing map |
| `Scripts/Lab`, `Lab/` | Interface, charts, 3D views, shaders (no physics) |
| `Scripts/Sim/World/GlobeLabWorld.cs` | Hands the globe terrain to the lab, which cannot reference it directly |

`SoraFlightLab.Evtol` does not depend on the interface and runs on worker threads. A model object
belongs to one thread; a flight depends only on the design, the scenario and the seed.

## Files

Data lives in `FlightLabData/` beside the project (the user's data folder in a build):

    aircraft/<id>/aircraft.json      fuselage, wing panels, mass
    aircraft/<id>/rotors/*.json      rotor definitions and positions
    aircraft/<id>/powertrain.json    battery, motors, the rotors they drive
    aircraft/<id>/results/           analysis.json, metrics.json, flights/*.csv and *.json
    scenarios/*.json                 mission, wind, failures
    study/study.json, study.csv      all designs and their comparison
    city/*.json                      buildings, roads, helipads, from SceneryDataGen/city_exporter

## Conventions

SI units, angles in degrees in files and radians in code. Body axes +x right, +y up, +z forward;
world x east, y up, z north, metres. Positive moments: -x nose up, -z roll right, +y nose
right. Rotor tilt is 0 for thrust up, 90 for thrust forward. Blade twist is relative to 75 % radius.

## Place and terrain

Unity's origin is put on the ground at Chofu Airfield, or at the city for the Tokyo page, and stays
there: missions span under 5 km, so Unity coordinates are the simulation's local metres and the
origin need not float. `LabWorld` samples the drawn terrain into a 25 m `GroundGrid`, which the
flight model, the pads, the city and the camera share. The wind is solved with the city on flat
ground and read at the height above the terrain.

Shinjuku needs bare-ground heights. A surface model such as GLO-30 or GLO-90 has the towers in it.
See Tokyo in `SceneryDataGen/terrain_exporter_v2/README.md`.

## Force view

M shows the loads the simulation itself uses, live, in the replay of a flight made in this session,
and for hover and cruise on the Design page. Files saved on disk hold the motion only.

| Beam | From | Scale |
|---|---|---|
| Green | Lift of each vortex lattice strip; blade element load along the rotor axis | 1 m per kN/m |
| Red | Blade element load against the rotation | 1 m per kN/m |
| Red, on wings | Induced and profile drag of each strip | 1 m per 0.2 kN/m |
| Blue, white | Rotor thrust, weight | 1 m per 4 kN |
| Orange | Fuselage | 1 m per 0.25 kN |

## Models and their limits

- **Rotors:** annular blade-element momentum theory with Prandtl tip loss for analysis, uniform
  inflow in flight, induced power factor 1.15. Generic airfoil polars, not measured tables. No rotor to rotor
  interference and no vortex-ring model.
- **Wings:** vortex lattice, stall and profile drag from section polars.
  The propeller wash acts only on tilting wings.
- **Wind:** a Röckle-type wake model made mass consistent on a 10 m grid, solved once per wind
  direction and scaled with wind speed. Mean flow plus synthetic turbulence, not a CFD solution.
- **Mass:** conceptual-design areal and specific masses. Set a fixed take-off mass to override.
- **Failures:** power loss leaves 35 % of the battery's power by default. The fallback after sensor
  loss is modelled as a switch of source with an error, not as a full estimator.

`Cruise L/D` is weight times speed over shaft power, so it includes propeller losses. The airframe
L/D is listed on the Analyse page.

## Checks

`Tests/EditMode/Evtol` compares the rotor with the Caradonna-Tung hover rotor, the lattice with the Helmbold
slope and the whole analysis with NASA's turboelectric lift+cruise vehicle, and flies every template.
The tolerances in the tests are the honest size of the disagreement:

| Case | Lab | Reference |
|---|---|---|
| Caradonna-Tung CT, 8 deg | 0.0052 | about 0.0046 |
| Lift slope, aspect ratio 5 | 3.95 | 4.25 (Helmbold) |
| NASA lift+cruise figure of merit | 0.66 | 0.70 |
| NASA lift+cruise L/De | 8.6 | 7.2 |
