# City exporter

Writes the city file SORA Flight Lab reads for the Tokyo missions: buildings, roads, railways and
helipads. Without it the lab uses a synthetic district with Shinjuku-like tower heights, and says so
on screen. Needs only Python's standard library.

OpenStreetMap, 3 km square around west Shinjuku (one request, some tens of MB from overpass-api.de):

    python city_exporter.py osm

PLATEAU has measured building heights. Download the Shinjuku-ku CityGML from the PLATEAU open-data
portal, unpack it, then add roads and helipads from OpenStreetMap:

    python city_exporter.py plateau path/to/udx/bldg --roads

| Option | Default | |
|---|---|---|
| `--lat --lon` | 35.6896 139.6922 | centre |
| `--half` | 1500 | half side of the square, m |
| `--wind-half` | 600 | half side of the middle square whose wind is solved, m |
| `--name`, `--out` | | shown on screen; default `FlightLabData/city/shinjuku.json` |

- **Heights** are above the ground. Unity stands the city on the terrain, so nothing here needs an
  elevation model. OSM buildings without a mapped height or storey count get 9 m; the script prints
  how many.
- **Pads:** every mapped `aeroway=helipad`, `heliport` or `vertiport`, on the roof it stands on, plus
  the tallest roofs in the middle with room for a pad. Edit the `vertiports` list to move them.
- **Roads** use the mapped width, else lanes, else a typical width for the road type. Tunnels are
  left out. Bridges are drawn 6 m up per OSM layer; the aircraft does not collide with them.

Credit the source where you publish results: OpenStreetMap contributors (ODbL) or Project PLATEAU.
