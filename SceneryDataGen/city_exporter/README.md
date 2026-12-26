# City exporter

Writes the city SORA Flight Lab flies in: buildings, roads, railways and helipads. Without it the lab uses a
synthetic district with Shinjuku-like tower heights, and says so on screen.

| Script | Area | Needs |
|---|---|---|
| `tile_exporter.py` | A whole city, loaded in tiles around the aircraft | Python 3.13 with fiona and shapely, and a regional OpenStreetMap file |
| `city_exporter.py` | One small square, loaded at once | Python's standard library |

The lab shows whichever export is newest. Open the Tokyo page after an export; it is taken up by itself. The
flight starts 7 km from the pad, so choose the "Landing area" camera to look around the pad.

## A whole city: tile_exporter.py

    py -3.13 tile_exporter.py

Cuts 35.50 to 35.77 N, 139.625 to 140.0375 E (Nerima to Funabashi, Haneda included) out of the Kanto file in
`G:/TerrainSources/osm`, which the terrain exporter downloads with `--download` (534 MB). Buildings and
their heights come from Project PLATEAU, which the first run downloads (891 files, 2.7 GB; 450 MB are kept). After
that it takes 8 minutes and writes about 130 MB: 1.87 million buildings in 658 tiles.

| Option | Default | |
|---|---|---|
| `--bounds` | 35.505 139.625 35.766 140.028 | south, west, north, east; widened to whole tiles |
| `--lat --lon` | 35.692274 139.728374 | landing place |
| `--half`, `--wind-half` | 1500, 600 | landing district and wind square, as below |
| `--no-plateau` | | OpenStreetMap buildings only |
| `--plateau-cache` | `G:/TerrainSources/plateau` | where PLATEAU's outlines and heights are kept |
| `--pbf`, `--out` | | the regional file; `FlightLabData/city/tokyo_tiles` |

- **Near the camera** (3 km) the lab draws every building and road. Beyond that it draws buildings of 25 m and
  more as plain boxes.
- **Heights:** 93 % of the buildings have a surveyed or mapped one; the rest get 9 m. PLATEAU gives the usual roof
  level. Where it also has the roof's shape, towers stand on their podiums in steps.
- **OpenStreetMap's buildings are used** where PLATEAU has none, for landmarks mapped piece by piece (Skytree, Tokyo
  Tower), and for towers newer than PLATEAU's survey.
- **Flights** collide with every building within reach of the mission, near or far.

## One district: city_exporter.py

OpenStreetMap, 3 km square around the landing point in Ichigaya (one request, some tens of MB from overpass-api.de):

    python city_exporter.py osm

PLATEAU has measured building heights. Download the Shinjuku-ku CityGML from the PLATEAU open-data
portal, unpack it, then add roads and helipads from OpenStreetMap:

    python city_exporter.py plateau path/to/udx/bldg --roads

| Option | Default | |
|---|---|---|
| `--lat --lon` | 35.692274 139.728374 | centre |
| `--half` | 1500 | half side of the square, m |
| `--wind-half` | 600 | half side of the middle square whose wind is solved, m |
| `--name`, `--out` | | shown on screen; default `FlightLabData/city/tokyo.json` |

- **Heights** are above the ground. Unity stands the city on the terrain, so nothing here needs an
  elevation model. OSM buildings without a mapped height or storey count get 9 m; the script prints
  how many.
- **Pads:** every mapped `aeroway=helipad`, `heliport` or `vertiport`, on the roof it stands on, plus
  the tallest roofs in the middle with room for a pad. The mission lands on the one
  nearest the centre unless you pick another. Edit the `vertiports` list to move them.
- **Roads** use the mapped width, else lanes, else a typical width for the road type. Tunnels are
  left out. Bridges are drawn 6 m up per OSM layer; the aircraft does not collide with them.

Credit the source where you publish results: OpenStreetMap contributors (ODbL) or Project PLATEAU.
