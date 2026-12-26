# Engineering manual

How to take an eVTOL from an idea to a comparison you can defend, using SORA Flight Lab.
For file formats, conventions and the models themselves, see the [lab README](../Assets/Scripts/Evtol/README.md).

- [Quick start](#quick-start)
- [1. Write the requirements first](#1-write-the-requirements-first)
- [2. Start a design](#2-start-a-design)
- [3. Size it, in this order](#3-size-it-in-this-order)
- [4. Read the analysis](#4-read-the-analysis)
- [5. Fly it](#5-fly-it)
- [6. Compare designs](#6-compare-designs)
- [7. Worked example](#7-worked-example)
- [8. Get the data out](#8-get-the-data-out)
- [9. What not to trust](#9-what-not-to-trust)

## Quick start

1. Open `Assets/Scenes/FlightLab.unity` and press Play.
2. **Design**: pick a template under **New...**, type a new **name**, press **Save**.
3. Change one thing. Watch **Live results** on the right.
4. **Analyse**: see why the numbers moved.
5. **Tokyo**: set the wind, press **Run to end**, then scrub through the recording.
6. **Select**: press **Study open design**. The design is flown 21 times and joins the comparison table.

![The Design page](images/design.jpg)

*Design page: editor on the left, live results on the right, forces (M) in the middle.*

## 1. Write the requirements first

Decide what counts as good before you see any results. Otherwise you will pick the requirement that
suits the design you already like. Write down three kinds:

| Kind | Example |
|---|---|
| **Must**: pass or fail | Carries 400 kg. Range at least 150 km. Hovers after losing any one motor, with 20 % to spare |
| **Goal**: one number to improve | Least energy per 30 km trip |
| **Condition**: where it must work | Lands on the rooftop in 9 m/s wind |

Keep to one goal. With two goals you have a trade-off, and the Select page is made for that.

## 2. Start a design

There is no blank aircraft. Start from the template closest to your idea and change it.

| Template | Take-off mass | Hover power | Best at | Watch |
|---|---|---|---|---|
| Multicopter | 1,289 kg (220 kg payload) | 184 kW | Hover, simplicity | Cruise L/D of 5.6 |
| Lift+cruise | 2,359 kg | 474 kW | Simple hover and cruise systems | Idle lift rotors in cruise |
| Tilt-rotor | 2,310 kg | 492 kW | Top speed, 122 m/s | One motor out leaves 5 % |
| Tilt-wing | 2,280 kg | 588 kW | Cruise L/D of 9.8 | Cannot hover after losing a wing motor; strays from its path |

**Name it and press Save before you change it.** Saving under a new name makes a new design and leaves
the old one alone. The new name counts only once you have pressed **Save**. Two things overwrite files
without asking:

- Finishing a flight or pressing **Study open design** saves the open design. If you typed a new name
  but did not press **Save**, your changes go into the **old** design.
- **Run study** writes its generated designs again (`LiftCruise_V01` and so on). Rename one you want
  to keep.

**Undo** goes back 60 edits.

### Editing

- Click the arrow above or below a digit to change that digit, or scroll over it. Click the number
  itself to type one, then press Enter.
- **Copy to similar rotors** gives every rotor of the same kind this one's size, speed and blades. It
  does not copy position or motor power.
- Drag to turn the view, scroll to zoom. **Hover** and **Cruise** choose which loads M shows.

### Trace a drawing

To copy a real aircraft, lay its drawings under yours:

1. **Design > Reference**, choose Front, Side or Top, then **Browse...** for a PNG or JPG.
2. Drag the ruler's two ends onto something you know the size of, such as the span.
3. Type its **true length** and press **Scale drawing**. If the line should be level, press **Straighten**.
4. Drag the drawing until it sits on the aircraft, then change the aircraft until the two match.

Drag a corner to scale it by hand and the round handle to turn it. Without a drawing, the ruler
measures your aircraft. The front, side and top views have no perspective, so a size reads the same
anywhere in the view. Drawings are kept in the design's `reference` folder. Check that you have the right to
share a drawing before you commit it.

## 3. Size it, in this order

Each step depends on the ones before it, so going back is normal. Two or three passes are typical.

| Step | Tab | Set | Until |
|---|---|---|---|
| 1 | Aircraft | Payload | It matches the requirement |
| 2 | Rotors | Radius, then maximum speed | **Hover margin, one motor out** meets the requirement |
| 3 | Power | Motor power | The Thrust tab shows speed and power limits close together |
| 4 | Power | Battery mass | **Range** meets the requirement, without excess |
| 5 | Wings | Span, then chord | **Stall speed** and **Energy per 30 km trip** are acceptable |
| 6 | Power, Mass | Battery and item positions | The centre of gravity sits midway between the lift rotors |
| 7 | Blades | Chord and twist | **Figure of merit** stops improving |

### Which knob does what

One change at a time to the lift+cruise template. Read a row as "if I do this, I pay with that".

| Change | One motor out | Range | Energy per trip | Take-off mass |
|---|---|---|---|---|
| *Template* | *12 %* | *177 km* | *34.6 kWh* | *2,359 kg* |
| Lift rotor radius 1.45 to 1.35 m | -2 % | 180 km | 34.9 kWh | 2,352 kg |
| Lift rotor radius 1.45 to 1.55 m | 25 % | 174 km | 34.4 kWh | 2,368 kg |
| Battery 780 to 900 kg | 5 % | 195 km | 36.7 kWh | 2,479 kg |
| Battery 780 to 600 kg | 25 % | 146 km | 31.5 kWh | 2,179 kg |
| Wing span +15 % | 10 % | 194 km | 32.8 kWh | 2,405 kg |
| Wing span -15 % | 14 % | 157 km | 37.2 kWh | 2,318 kg |
| Lift motors 115 to 165 kW | 9 % | 171 km | 35.9 kWh | 2,439 kg |

(The radius rows keep the blade tip speed and proportions.)

The last row is the one to learn from: **bigger motors made the hover margin worse.** The Thrust tab
says why.

![The Thrust tab](images/thrust.png)

Rotor L1 gives its greatest thrust, 4,429 N, at 104 kW and 1,480 rpm. That is its maximum speed, but
less than the 115 kW of its motor. The rotor is **speed limited**, so more motor only adds weight.

- At maximum rpm, below motor power: add radius, blade chord, pitch or rpm.
- At motor power, below maximum rpm: add motor power, or radius.

Check that before buying power. Check the altitude you need too, with **Point to check**.

## 4. Read the analysis

![Live results](images/live-results.png)

| Result | Meaning | Look for |
|---|---|---|
| Disk loading | Weight over total lift rotor area | Lower means less hover power, noise and downwash |
| Hover power | Electric power to hover | Below the battery's peak power, with room to spare |
| Hover figure of merit | Ideal over real hover power | About 0.7. Much lower: wrong pitch or chord |
| Hover margin, one motor out | Spare lift after the worst single failure, trimmed | Green from 5 %, red below 0 |
| Best-range speed | Speed with the least energy per kilometre | See the note below |
| Stall speed | Slowest wing-borne flight | Lower means a shorter transition |
| Cruise L/D | Weight times speed over shaft power | Includes propeller losses, so it is lower than the airframe L/D |
| Energy per 30 km trip | 30 km of cruise plus 90 s of hover | The fairest single number for efficiency |
| Range | Usable battery, less 10 % reserve and 90 s of hover | The requirement, not more |
| Static margin | Pitch stability, in percent of chord | Warned below 2 %. The templates are very stable, at 50 % and more, which costs trim drag |

Best-range speed is searched in 5 m/s steps, starting at 1.2 times stall speed. If it reads exactly
1.2 times stall, the true optimum is slower than is safe to fly. Maximum speed has the same steps, so
ignore differences below 5 m/s.

![The Analyse page](images/analyse.jpg)

- **Power required**: the lowest point gives endurance. A steep right side means drag, not weight, limits speed.
- **Transition corridor**: blue cells are speeds and angles where level flight is possible. You need
  an unbroken blue path from hover to cruise. The wider it is, the more gust or pilot error it forgives.
- **Span loading**: should fall smoothly to the tips.
- **Section lift**: where the curve is highest, the wing stalls first. If that is over the ailerons,
  add negative tip twist.
- **Rotors in hover**: rotors that work much harder than others mean the centre of gravity is off centre.
- **Mass and inertia**: the full weight breakdown. Look here first when mass surprises you.

### Check it by hand

Do this for every design you intend to defend. It takes two minutes and catches most mistakes.
For the lift+cruise template, with weight W = 2,359 x 9.81 = 23,140 N and air density 1.225 kg/m³:

- **Hover power** = W x sqrt(disk loading / (2 x density)) / figure of merit / motor efficiency
  = 23,140 x sqrt(438 / 2.45) / 0.70 / 0.93 = **475 kW**. The lab says 474.
- **Energy for cruise** = 780 kg x 0.26 kWh/kg x 0.80 usable x 0.90 after reserve, less 90 s of hover
  = 146.0 - 11.8 = **134.2 kWh**.
- **Range** = energy x L/D x motor efficiency / W
  = 134.2 x 3.6 million x 9.12 x 0.93 / 23,140 = **177 km**. The lab says 177.

## 5. Fly it

The analysis says whether steady flight is possible. Flying says whether the aircraft can get from
one steady state to the next, in wind, with something broken.

Work up in this order, and stop at the first failure to understand it:

1. **Flight test**, no wind, **Autopilot**, **Run to end**. A 12 km circuit from Tokyo Heliport.
2. **Tokyo**, 6 m/s, then 9, then 12. From Toyosu to a roof in Ichigaya, 7 km.
   It starts with a vertical climb of 166 m to clear the towers, so hover power counts for more here.
3. The same wind with a different **gust seed**. A design that passes one seed may have been lucky.
4. **Failure** tab: **Motor out**, **In transition**. This is usually the hardest moment.
5. Fly it yourself. W/S speed, A/D roll, Q/E yaw, R/F climb. A gamepad works too.

![A finished Tokyo flight](images/tokyo.jpg)

### Read a recording

Click or drag in any chart to move the replay to that moment. Press M to see the forces there; this
works for flights made in this session, because saved recordings hold motion only.

A flight counts as a success if it lands within the pad radius (9 m unless the city file says
otherwise), on the roof, below 3 m/s. "Landed 0 m from the pad centre" in red therefore means it hit
the pad too hard.

| You see | It means | Try |
|---|---|---|
| Control range used stays near 100 % | No authority left; the next gust wins | More rotor thrust, or lift rotors further apart |
| Large tracking error, low control range | The controller is the limit, not the hardware | Do not resize the aircraft for this |
| Height falls while control range is low | The controller is not using what it has | [Trace it](#when-the-tool-is-wrong) before changing the aircraft |
| Power spikes in transition | Lift rotors and pusher both working hard | Lower stall speed, or more pusher power |
| Hard landing after a power loss | Not enough power left to stop the descent | Lower disk loading |

## 6. Compare designs

### Make the comparison fair

- **Change one idea at a time.** If two things changed, you cannot say which one helped.
- **Compare at equal payload, and both above the range requirement.** A design with a small battery
  always looks efficient.
- **Use the same wind and the same seeds.** Study flights always do, so differences come from the
  designs and not from the weather.

### Two ways to fill the table

| Button | What it does | Use it for |
|---|---|---|
| **Run study** | Generates variants of the templates, flies each 21 times, and **replaces** the table | Exploring what is possible |
| **Study open design** | Flies the open design 21 times and **adds** it to the table | Testing your own design against the rest |

The 21 flights are 3 gust seeds in each of 0, 3, 6, 9 and 12 m/s, plus 3 motor failures and 3 power
losses during transition in 4 m/s. The same counts always generate the same variants.

If you want both, press **Run study** first and add your own designs after.

### Read the Select page

![The Select page](images/select.png)

**Trade-off chart.** Choose one quantity for each axis. The line joins the designs that nothing else
beats on both axes together. A design off the line is worse than some other design at both, so you
need a third reason to choose it. Useful pairs:

- Hover margin is not a column here, so filter on it first, from the Design page.
- **Energy per 30 km trip** against **Control range used**: efficiency or reserve in wind.
- **Range** against **Payload**: the classic trade.
- **Disk loading** against **Success after failure**: does lighter loading buy safety?

**Design map.** Each cell is a type of design, and similar designs sit close together. The position
has no other meaning; there are no axes.

![The map, one quantity at a time](images/planes.png)

Compare the small maps with each other. Two that look alike rise and fall together. Two that look like
negatives are in conflict, and you will have to choose. Light **Distance between cells** marks a
border between families of designs.

**Table.** Every number. Click a row to open that design or fly it in Tokyo.

![The comparison table](images/table.png)

### How sure are you?

Few flights prove little. These are the true success rates that fit what you saw, with 95 % confidence:

| You saw | The true rate could be |
|---|---|
| 2 of 3 | 9 % to 99 % |
| 3 of 3 | 29 % to 100 % |
| 5 of 6 | 36 % to 99 % |

So **Success after failure** of 83 % against 67 % is one flight's difference, not a result. **Max wind**
is also decided by single flights: it is the strongest wind in which at least 2 of 3 landed, with no
weaker wind failing. The study stops at 12 m/s, so 12 means "at least 12". In the study shown here every
design reached it, so that column does not rank them, and the map leaves it out. To separate two close designs, fly both by hand with more gust seeds.

The analysis numbers have no such scatter, but they have a systematic error, 10 to 20 % in the cases
checked. It should be similar for similar aircraft. Trust a 5 % difference between two lift+cruise designs more than a
5 % difference between a lift+cruise and a tilt-rotor.

## 7. Worked example

**Brief.** 400 kg payload, at least 150 km range, at least 20 % hover margin with one motor out,
rooftop landing in 9 m/s. Goal: least energy per trip.

Choose **New...**, **Lift+cruise**, name it `Example B`, **Save**.

| | One motor out | Range | Energy per trip | Decision |
|---|---|---|---|---|
| Start | 12 % | 177 km | 34.6 kWh | Margin fails; range has 27 km to spare |
| Lift motors to 165 kW | 9 % | 171 km | 35.9 kWh | Worse. The rotors are speed limited. **Undo** |
| Radius 1.55 m, outer rotors at 5.40 m | 25 % | 175 km | 34.3 kWh | Margin fixed |
| Battery 700 kg | 31 % | 162 km | 32.9 kWh | Spend the spare range |
| Wing panel 2 span 3.50 m | 30 % | 171 km | 31.8 kWh | Better cruise |
| Battery 640 kg | 34 % | 160 km | 30.9 kWh | Spend the range again |
| Lift motors 100 kW | 24 % | 162 km | **30.5 kWh** | Trade spare margin for weight |

How to enter it:

1. **Rotors**, L1: radius 1.55, then **Copy to similar rotors**. Neighbouring rotors were 3.1 m apart
   and would now touch, so set **lateral** to -5.40 on L1 and L5, and to 5.40 on L4 and L8.
2. **Power**: battery mass, and motors L1 to L8. Leave the Pusher alone.
3. **Wings**, Wing, Panel 2: span.

Energy per trip is down 12 %, and every requirement so far is met. Now press **Study open design**,
for `LiftCruise_A` and then for `Example B`:

| 21 flights each | Start | Example B |
|---|---|---|
| Max wind for rooftop landing | 12 m/s | 12 m/s |
| Control range used | 79 % | 75 % |
| Tracking error | 4.7 m | 2.8 m |
| Success after failure | 5 of 6 | 5 of 6 |

**Conclusion.** Example B meets every requirement and uses 12 % less energy. The start design fails one,
the hover margin. In wind and after failures the two are **not distinguishable**: both land in the
strongest wind flown, and both fail the same case, an early power loss that ends in a hard landing. So
do not claim that Example B is safer. Claim the energy and the margin.

What to do next: that shared hard landing. Lower disk loading did not cure it here (438 against
362 N/m²), so look at the recording before spending more weight on rotors.

### When the tool is wrong

The first time this example was flown, Example B managed only 6 m/s of wind against 12 for the start
design. It looked like a clear rejection. The recording said otherwise:

1. All five building strikes, over both designs, were about 245 m before the pad, behind the same tower.
2. The aircraft sank 15 to 40 m below its path before the lift rotors carried **anything**.
3. Control range used was only 10 to 30 % until the last few seconds.

An aircraft that crashes with most of its control unused is not too weak. The fault was in the flight
controller. It set the nose from the climb rate over the ground, not through the air, so sinking air
behind a tower took about 5 degrees of incidence from the wing. With that corrected, both designs landed
in all 15 wind flights, and the "worse" design turned out to be the better one.

The habit to keep: when a result surprises you, open the recording and ask **what ran out**. If nothing
did, suspect the tool, and trace it before you change the aircraft.

## 8. Get the data out

Everything is plain text in `FlightLabData/`:

| File | Contents |
|---|---|
| `study/study.csv` | One row per design. Opens in Excel |
| `aircraft/<name>/results/analysis.json` | All analysis results, including the curves |
| `aircraft/<name>/results/flights/*.csv` | A recording: position, speeds, power, control use, wind |
| `aircraft/<name>/results/flights/*.json` | That flight's outcome |

List the designs of a study that meet a requirement, best first:

```python
import csv

rows = list(csv.DictReader(open("FlightLabData/study/study.csv", encoding="utf-8")))
good = [r for r in rows if float(r["range"]) >= 150 and float(r["payload"]) >= 400]
for r in sorted(good, key=lambda r: float(r["tripEnergy"])):
    print(f'{r["design"]:16} {float(r["tripEnergy"]):5.1f} kWh {float(r["range"]):5.0f} km')
```

Design files are kept in git, so commit a design when you reach a decision, and say why in the message.
Recordings are not kept in git.

## 9. What not to trust

This is a tool for concept design. It ranks ideas; it does not certify them.

**It does not check**

- Rotors touching each other, the wing or the cabin. Look from **Top** and leave a gap.
- Structural strength or flutter. Wing weight rises only gently with span, so **long wings look better
  than they are**. Keep span within what the pad and a real structure allow.
- Noise, motor and battery temperature, or battery wear.

**It simplifies**

- Rotors do not disturb each other or the wing.
- Wings and rotors are both blade elements with momentum theory. A wing does not feel the surfaces
  behind it, and the fin does not feel the wing.
- Airfoil data is generic, not measured.
- Wind around buildings is an average flow with added turbulence.

**It has been compared with published cases** (see the lab README). Cruise L/D came out about 20 %
higher than NASA's figure for a similar aircraft. Before quoting an absolute number, say so.

Until you run the city exporter, the Tokyo district is invented. Its wind results are good for
comparing designs, but say nothing about the real Ichigaya.

The study tables and the worked example were flown on an earlier, shorter Tokyo route, with half as many
blade and wing stations and an earlier autopilot. The design numbers hold; run the study again before comparing flown results with new ones.
