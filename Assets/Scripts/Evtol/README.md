# SORA Flight Lab: the eVTOL design and flight-test tool

Open `Assets/Scenes/FlightLab.unity` and press Play. The five tabs follow the workflow:
**Design, Analyse, Flight test, Tokyo, Select**. The globe simulator is still in `Flight.unity`; the lab
uses its terrain, runways, trees and time-of-day lighting. Press **M** for forces.

How to design, compare and read the data: [engineering manual](../../../Docs/engineering-manual.md).

## Code

| Folder | What |
|---|---|
| `Scripts/Evtol/Design` | The aircraft file, mass model, templates, files on disk |
| `Scripts/Evtol/Aero` | Airfoil tables, blade-element rotors (`RotorBet`) and wings (`WingBet`), design analysis |
| `Scripts/Evtol/Flight` | 6-DOF model, fly-by-wire controller, autopilot, failures, recording |
| `Scripts/Evtol/City` | Buildings, city tiles, urban wind solver, turbulence |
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
    city/tokyo_tiles/                the whole city in tiles (PLATEAU and OpenStreetMap), from SceneryDataGen/city_exporter/tile_exporter.py
    city/*.json                      or one district, from city_exporter.py; the newest export is used

## Conventions

SI units, angles in degrees in files and radians in code. Body axes +x right, +y up, +z forward;
world x east, y up, z north, metres. Positive moments: -x nose up, -z roll right, +y nose
right. Rotor tilt is 0 for thrust up, 90 for thrust forward. Blade twist is relative to 75 % radius.

## Place and terrain

| Mission | From | To |
|---|---|---|
| Flight test | Tokyo Heliport, 35.635929, 139.839466 | 12 km circuit, back to the next pad |
| Tokyo, and the study | Toyosu, 35.650481, 139.789756 | A roof at the city file's origin; without a file, 35.692274, 139.728374 (Ichigaya) |

The constants are at the top of `LabApp.cs` and in `CityData`.

**The city** is read in tiles of about 1 km. `CityStream` draws every building and road within 3 km of the camera, and
buildings of 25 m and more as plain boxes beyond that. `CityModel` reads the same files for collisions, as a flight
reaches them, up to the edge of the sampled ground (5 km from the heliport, 7 km from the city pad). Past that edge
buildings are only scenery. Routes keep 45 m above every building within 150 m of them, and the aircraft climbs
straight up until the way ahead is clear: 166 m at Toyosu.

Unity's origin is put on the ground at the heliport, or at the city for the Tokyo page, and stays
there: missions stay within 8 km, so Unity coordinates are the simulation's local metres and the
origin need not float. `LabWorld` samples the drawn terrain into a 25 m `GroundGrid`, which the
flight model, the pads, the city and the camera share. The wind is solved with the city on flat
ground and read at the height above the terrain.

Central Tokyo needs bare-ground heights. A surface model such as GLO-30 or GLO-90 has the towers in it.
See Tokyo in `SceneryDataGen/terrain_exporter_v2/README.md`.

## Design room, drawings and city density

The Design page has its own camera, which sees only the aircraft (layer 30) on plain grey. Front, side and top are
orthographic and square to the body axes. A drawing for each view is kept with its ruler in
`aircraft/<id>/reference` (`ReferenceSheet`: metres in the plane of the view, from the design origin). Saving
under a new name copies it. The **Browse...** button works in the editor only; the path field works anywhere.

**Settings** holds the city density and building shadows. They change only what is drawn: collisions and
wind use every building. Measured from the Toyosu pad on an RTX 3050 at 1828 x 641:

| Density | Shadows on | Shadows off |
|---|---|---|
| Full: every building within 3 km | 58 fps | 111 fps |
| Medium (default) | 107 fps | 109 fps |
| Low | 110 fps | 109 fps |
| Skyline only | 110 fps | 107 fps |

## Moving parts and sound

Ailerons, elevator and rudder turn on their hinges by the deflection the simulation flies with. `RotorSound` plays
`Assets/Audio/PROP.wav` once for the lifting rotors and once for the pushers: pitch from the blade-passing frequency,
level from thrust and tip speed. A replay moves and sounds like the flight only while its loads are in
memory; recordings loaded from disk are still and silent.

## Force view

M shows the loads the simulation itself uses, live, in the replay of a flight made in this session,
and for hover and cruise on the Design page. Files saved on disk hold the motion only.

| Beam | From | Scale |
|---|---|---|
| Green | Lift of each wing blade element; rotor blade element load along the rotor axis | 1 m per kN/m |
| Red | Rotor blade element load against the rotation | 1 m per kN/m |
| Red, on wings | Induced and profile drag of each strip | 1 m per 0.2 kN/m |
| Blue, white | Rotor thrust, weight | 1 m per 4 kN |
| Orange | Fuselage | 1 m per 0.25 kN |

## Models and their limits

- **Rotors:** annular blade-element momentum theory with Prandtl tip loss for analysis, uniform
  inflow in flight, induced power factor 1.15. Generic airfoil polars, not measured tables. No rotor to rotor
  interference and no vortex-ring model.
- **Stations:** 24 along a blade in the analysis and 12 in flight; about 16 along each half wing.
- **Wings:** blade element theory, like the rotors. Each strip reads the same section polars as the
  blades, stall included, and its induced velocity comes from momentum theory, slice by slice along
  the span (Glauert's formula). Strip theory without that has no induced drag, and at aspect ratio 5
  it lifts 40 % too much. A surface behind another meets its downwash. Left out: upwash ahead of a wing, the
  sidewash on the fin and end plates. The propeller wash acts only on tilting wings.
- **Autopilot:** it flies a curve through each corner with the nose along the track, and flies its cruise speed through
  the air, not over the ground. Slip stays under 15 degrees in the calm template circuits; strong wind around buildings gives more.
- **Thrust sharing:** `Linear.BoxLeastSquares` finds the exact best split within the rotor limits. The controller also allows for the
  drag and pitching moment of rotors in fast air, and a wingless aircraft leans less when its rotors run out of
  thrust. Without these an aircraft with canted rotors pitched over in transition.
- **Handover to the wing:** the lift rotors stop above 1.33 times stall speed and return below 1.20
  (1.25 and 1.12 for a tilt-wing).
- **Wind:** a Röckle-type wake model made mass consistent on a 10 m grid, solved once per wind
  direction and scaled with wind speed. Mean flow plus synthetic turbulence, not a CFD solution.
- **Mass:** conceptual-design areal and specific masses. Set a fixed take-off mass to override.
- **Failures:** power loss leaves 35 % of the battery's power by default. The fallback after sensor
  loss is modelled as a switch of source with an error, not as a full estimator. After an airspeed failure
  the controller uses ground speed, so in wind it misjudges its airspeed: at 4 m/s the lift+cruise template
  landed hard in both flights tried.
- **Tilt-wing after a failure:** in the last study, flown with an earlier autopilot, the template landed in all 15 wind flights but passed none of the 6 with a
  motor or power failure. It touched down at 4.0 to 7.7 m/s against a limit of 3 m/s.

`Cruise L/D` is weight times speed over shaft power, so it includes propeller losses. The airframe
L/D is listed on the Analyse page.

## Checks

`Tests/EditMode/Evtol` compares the rotor with the Caradonna-Tung hover rotor, the wing with the Helmbold
slope and with exact lifting line results for an elliptic wing (slope, induced drag, roll damping), and the whole analysis with NASA's turboelectric lift+cruise vehicle, and flies every template.
The tolerances in the tests are the honest size of the disagreement:

| Case | Lab | Reference |
|---|---|---|
| Caradonna-Tung CT, 8 deg | 0.0052 | about 0.0046 |
| Lift slope, aspect ratio 5 | 4.25 | 4.25 (Helmbold) |
| The same, swept 45 deg | 3.28 | 3.36 (Helmbold) |
| NASA lift+cruise figure of merit | 0.66 | 0.70 |
| NASA lift+cruise L/De | 8.6 | 7.2 |
