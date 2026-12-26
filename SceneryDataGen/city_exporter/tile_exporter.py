"""Cuts a whole city into tiles SORA Flight Lab loads around the aircraft.

  py -3.13 tile_exporter.py [--pbf FILE] [--bounds SOUTH WEST NORTH EAST]

Reads a regional OpenStreetMap extract (the file the terrain exporter downloads) with fiona, which the
terrain exporter needs as well. The file is read three times at once: buildings, roads and points.
Buildings and their heights come from Project PLATEAU where it has them (--no-plateau leaves it out).

Writes FlightLabData/city/<name>/:
  index.json    the landing place, its helipads and the list of tiles
  tiles/*.bin   buildings, roads and helipads of one tile, metres east and north of the tile's centre
  skyline.bin   the taller buildings of every tile as plain boxes, for the distance
Heights are above the ground; Unity stands everything on the terrain.
"""
import argparse, json, math, os, shutil, struct, sys, tempfile, time
from array import array
from collections import defaultdict
from concurrent.futures import ProcessPoolExecutor

import plateau
from city_exporter import DEFAULT_HEIGHT, LANE, ROADS, area, centre, clean, frame, heights, inside, number, pads

LAT_STEP, LON_STEP = 0.01, 0.0125   # degrees; 1.11 x 1.13 km at Tokyo
PADS = ("helipad", "heliport", "vertiport")
KINDS = {"rail": 1, "footway": 2, "pedestrian": 2}   # anything else is a road, 0
SKYLINE = 25.0                      # m; shorter buildings are left out of the distance
OSMCONF = """closed_ways_are_polygons=aeroway,building,building:part
attribute_name_laundering=no
report_all_tags=yes
[points]
osm_id=yes
attributes=name,name:en,aeroway
other_tags=no
[lines]
osm_id=yes
attributes=highway,railway,tunnel,bridge,layer,lanes,width,area,indoor
other_tags=no
[multipolygons]
osm_id=yes
attributes=type,name,name:en,building,building:part,height,building:height,building:levels,min_height,building:min_level,aeroway
other_tags=no
[multilinestrings]
osm_id=yes
attributes=type
other_tags=no
[other_relations]
osm_id=yes
attributes=type
other_tags=no
"""


def features(pbf, layer, where, bounds, conf):
    import fiona
    south, west, north, east = bounds
    fiona.supported_drivers["OGR_VRT"] = "r"   # built in, but off by default
    # Read directly, a large file ends early without an error, because features of the other layers pile up unread.
    # A query tells GDAL that only this layer is wanted.
    from xml.sax.saxutils import escape
    vrt = os.path.join(os.path.dirname(conf), "layer.vrt")
    with open(vrt, "w", encoding="utf-8") as v:
        v.write('<OGRVRTDataSource><OGRVRTLayer name="%s"><SrcDataSource>%s</SrcDataSource><SrcSQL>%s</SrcSQL></OGRVRTLayer></OGRVRTDataSource>' % (
            layer, escape(os.path.abspath(pbf)), escape("SELECT * FROM %s WHERE %s" % (layer, where))))
    with fiona.Env(OSM_CONFIG_FILE=conf, OSM_MAX_TMPFILE_SIZE="600", CPL_TMPDIR=os.path.dirname(conf)):
        with fiona.open(vrt, layer=layer, encoding="utf-8") as src:
            for f in src.filter(bbox=(west, south, east, north)):
                if f.geometry is not None:
                    yield f.geometry, {k: v for k, v in f.properties.items() if v is not None}


def read_polygons(pbf, bounds, conf, origin):
    """Building outlines, building parts and helipads drawn as areas."""
    to_local, out = frame(*origin), []
    where = '"building" IS NOT NULL OR "building:part" IS NOT NULL OR "aeroway" IN (\'helipad\', \'heliport\', \'vertiport\')'
    for g, tags in features(pbf, "multipolygons", where, bounds, conf):
        polygons = [g.coordinates] if g.type == "Polygon" else g.coordinates
        name = tags.get("name:en") or tags.get("name") or ""
        house, part = tags.get("building"), tags.get("building:part")
        low, top, guess = heights(tags)
        for rings in polygons:
            ring = clean([to_local(p[1], p[0]) for p in rings[0]])
            if len(ring) < 3:
                continue
            if tags.get("aeroway") in PADS:
                out.append((2, 0, 0, False, name, ring, tags["aeroway"]))
            if (house or part) and "no" not in (house, part) and abs(area(ring)) >= 4 and top > low:
                out.append((0 if house else 1, low, top, guess, name, ring, None))
    return out


def read_lines(pbf, bounds, conf, origin):
    """Roads and surface railways."""
    to_local, out = frame(*origin), []
    for g, t in features(pbf, "lines", '"highway" IS NOT NULL OR "railway" IN (\'rail\', \'light_rail\', \'tram\')', bounds, conf):
        kind = "rail" if t.get("railway") in ("rail", "light_rail", "tram") else t.get("highway")
        if (kind != "rail" and kind not in ROADS) or t.get("tunnel") not in (None, "no") or t.get("area") == "yes" or t.get("indoor") == "yes":
            continue
        lanes = number(t.get("lanes"))
        width = 3.2 if kind == "rail" else number(t.get("width")) or (lanes * LANE + 1 if lanes else ROADS[kind])
        level = max(1, min(number(t.get("layer")) or 0, 4)) if t.get("bridge") not in (None, "no") else 0
        run = []
        for p in g.coordinates:
            q = to_local(p[1], p[0])
            if not run or math.dist(run[-1], q) > 0.3:
                run.append(q)
        if len(run) > 1:
            out.append((KINDS.get(kind, 0), min(width, 40), level, run))
    return out


def read_points(pbf, bounds, conf, origin):
    to_local, out = frame(*origin), []
    for g, t in features(pbf, "points", '"aeroway" IN (\'helipad\', \'heliport\', \'vertiport\')', bounds, conf):
        out.append((to_local(g.coordinates[1], g.coordinates[0]), t.get("name:en") or t.get("name") or "", t["aeroway"]))
    return out


class Model:
    """A PLATEAU building or one step of it. Read like the dicts of the others; there are millions, so it is small."""
    __slots__ = ("bottom", "top", "guess", "name", "corners")

    def __init__(self, bottom, top, guess, name, ring):
        self.bottom, self.top, self.guess, self.name = bottom, top, guess, name
        self.corners = array("f", [c for p in ring for c in p])

    def __getitem__(self, key):
        if key != "ring":
            return getattr(self, key)
        return list(zip(self.corners[0::2], self.corners[1::2]))


class Buckets:
    """Buildings by 100 m square, to find what stands at a place."""
    def __init__(self, items):
        self.d = defaultdict(list)
        for b in items:
            xs, zs = [p[0] for p in b["ring"]], [p[1] for p in b["ring"]]
            for i in range(math.floor(min(xs) / 100), math.floor(max(xs) / 100) + 1):
                for j in range(math.floor(min(zs) / 100), math.floor(max(zs) / 100) + 1):
                    self.d[i, j].append(b)

    def at(self, x, z):
        return [b for b in self.d.get((math.floor(x / 100), math.floor(z / 100)), ()) if inside(b["ring"], x, z)]


def add_plateau(paths, houses, bounds, origin):
    """PLATEAU's buildings, plus those of OpenStreetMap that PLATEAU lacks or that are mapped in more detail.

    Heights are the usual roof level. The highest point PLATEAU also gives can be a mast or a crane, so it
    only decides between the two sources when the roof level is far below it.
    """
    to_local, where = frame(*origin), Buckets(houses)
    detail = defaultdict(list)         # outlines with parts at mapped heights, by outline
    for b in houses:
        if b.get("of") is not None:
            detail[id(b["of"])].append(b)
    outlines = {k: v[0]["of"] for k, v in detail.items() if len(v) > 2 and sum(not q["guess"] for q in v) > len(v) / 2}
    shapes = Buckets(outlines.values())
    tall = defaultdict(list)           # mapped tall buildings by the 100 m square of their middle
    for b in houses:
        if not b["guess"] and b["top"] >= 30:
            x, z = centre(b["ring"])
            tall[math.floor(x / 100), math.floor(z / 100)].append((x, z, b))
    replaced, made, stood, seen, late = set(), [], 0, set(), set()
    south, west, north, east = bounds
    for path in paths:
        for rings, top, high, name, shape in plateau.buildings(path):
            key = hash(tuple(rings[0][:4]))
            if key in seen:            # a square on a border is listed whole by each municipality
                continue
            seen.add(key)
            for k, ring in enumerate(rings):
                p = clean([to_local(*q) for q in ring])
                if len(p) < 3 or abs(area(p)) < 4 or not (south <= ring[0][0] < north and west <= ring[0][1] < east):
                    continue
                x, z = centre(p)
                if not inside(p, x, z):
                    x, z = (p[0][0] + p[1][0]) / 2, (p[0][1] + p[1][1]) / 2
                mine = where.at(x, z)
                # A landmark mapped piece by piece stays, if its height agrees.
                fine = next((o for o in shapes.at(x, z) if not high or 0.75 * high < max(q["top"] for q in detail[id(o)]) < 1.3 * high), None)
                if fine is not None:
                    stood += 1
                    continue
                size = abs(area(p))    # a shed beside a tower must not take the tower's height
                known = [b for b in mine if not b["guess"] and size > 0.4 * abs(area(b["ring"]))]
                h, guess = top, False
                if h is None:
                    h, guess = (max(b["top"] for b in known), False) if known else (DEFAULT_HEIGHT if size > 25 else 3.5, True)
                elif high and h < 0.7 * high and not shape and known:
                    h = min(max(h, max(b["top"] for b in known)), high)
                if not name:
                    name = next((b["name"] for b in mine if b["name"]), "")
                for b in mine:
                    replaced.add(id(b))
                drawn = max([h] + [t for _, t in shape]) if k == 0 else h
                if high and high > 60 and drawn < 0.7 * high:
                    # PLATEAU's model stops far below its highest point. Masts apart, it is a tower drawn only in
                    # part (Tokyo Tower); where OpenStreetMap has the rest, its pieces are used.
                    xs, zs = [q[0] for q in p], [q[1] for q in p]
                    rest = [b for i in range(math.floor(min(xs) / 100), math.floor(max(xs) / 100) + 1) for j in range(math.floor(min(zs) / 100), math.floor(max(zs) / 100) + 1)
                            for u, v, b in tall.get((i, j), ()) if inside(p, u, v)]
                    if rest and 1.2 * drawn < max(b["top"] for b in rest) < 1.3 * high:
                        late.update(map(id, rest))
                        shape = []
                made.append(Model(0.0, h, guess, name if k == 0 else "", p))
                if k == 0:
                    for r, t in shape:
                        q = clean([to_local(*c) for c in r])
                        if len(q) > 2 and t > h:
                            made.append(Model(max(h - 3, 1), t, False, name, q))   # sunk in, for sloping ground
    # Towers finished after PLATEAU's survey: mapped far taller than anything it has there.
    new = [b for b in houses if not b["guess"] and b["top"] >= 60 and b["bottom"] < 1]
    if new:
        middles = defaultdict(list)
        for m in made:
            x, z = centre(m["ring"])
            middles[math.floor(x / 100), math.floor(z / 100)].append((x, z, m))
        gone, models = set(), Buckets(made)
        for b in new:
            xs, zs = [p[0] for p in b["ring"]], [p[1] for p in b["ring"]]
            here = [m for i in range(math.floor(min(xs) / 100), math.floor(max(xs) / 100) + 1) for j in range(math.floor(min(zs) / 100), math.floor(max(zs) / 100) + 1)
                    for x, z, m in middles[i, j] if inside(b["ring"], x, z)]
            under = here + models.at(*centre(b["ring"]))      # a lower building around the tower stays, as its podium
            if under and max(m.top for m in under) < 0.5 * b["top"]:
                gone.update(map(id, here))
                late.add(id(b))
        made = [m for m in made if id(m) not in gone]
    kept_parts = {id(q) for k in outlines for q in detail[k]}
    models, out = Buckets(made), made
    lone = 0
    for b in houses:
        if id(b) in kept_parts:
            if not any(m.top > 1.3 * b["top"] and m.top > 30 for m in models.at(*centre(b["ring"]))):
                out.append(b)
        elif id(b) in late or id(b) not in replaced and not models.at(*centre(b["ring"])):
            out.append(b)
            lone += 1
    return out, stood, lone


def merge_parts(outlines, parts):
    """An outline that has mapped parts is replaced by them, as in city_exporter; the tallest keeps its name."""
    own, where = defaultdict(list), Buckets(outlines)
    for p in parts:
        for o in where.at(*centre(p["ring"])):
            own[id(o)].append(p)
    out = []
    for o in outlines:
        mine = own.get(id(o))
        if not mine or max(q["top"] for q in mine) < 0.5 * o["top"]:
            out.append(o)
            continue
        tall = max(mine, key=lambda q: q["top"])
        tall["name"] = tall["name"] or o["name"]
        for q in mine:
            q["of"] = o
    return out + parts


def helipads(polygons, points, where):
    """Mapped helipads, on the roof they stand on."""
    out, near = [], defaultdict(list)
    found = [(centre(r), max(math.dist(centre(r), q) for q in r) if kind != "heliport" else 9.0, name, kind) for _, _, _, _, name, r, kind in polygons]
    found += [(p, 9.0, name, kind) for p, name, kind in points]
    for (x, z), size, name, kind in found:
        cell = (math.floor(x / 50), math.floor(z / 50))
        if any(math.hypot(x - p["x"], z - p["z"]) < 12 for i in (-1, 0, 1) for j in (-1, 0, 1) for p in near[cell[0] + i, cell[1] + j]):
            continue
        under = where.at(x, z)
        roof = max(under, key=lambda b: b["top"]) if under else None
        name = name or (roof["name"] + " helipad" if roof and roof["name"] else "Helipad %d" % (len(out) + 1))
        p = dict(name=name, kind=kind, x=x, y=roof["top"] if roof else 0.0, z=z, radius=max(min(size, 13), 6.0))
        near[cell].append(p)
        out.append(p)
    return out


def box(ring):
    """A rectangle along the longest wall with the footprint's area: centre, half sizes, direction."""
    i = max(range(len(ring)), key=lambda k: math.dist(ring[k - 1], ring[k]))
    (ax, az), (bx, bz) = ring[i - 1], ring[i]
    d = math.dist(ring[i - 1], ring[i])
    cx, cz = (bx - ax) / d, (bz - az) / d
    u = [p[0] * cx + p[1] * cz for p in ring]
    v = [p[1] * cx - p[0] * cz for p in ring]
    hu, hv, mu, mv = (max(u) - min(u)) / 2, (max(v) - min(v)) / 2, (max(u) + min(u)) / 2, (max(v) + min(v)) / 2
    k = math.sqrt(min(1, abs(area(ring)) / max(4 * hu * hv, 1e-6)))
    return mu * cx - mv * cz, mu * cz + mv * cx, hu * k, hv * k, cx, cz


def main():
    root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("--pbf", default="G:/TerrainSources/osm/kanto-latest.osm.pbf")
    a.add_argument("--bounds", type=float, nargs=4, default=[35.505, 139.625, 35.766, 140.028], metavar=("SOUTH", "WEST", "NORTH", "EAST"))
    a.add_argument("--lat", type=float, default=35.692274, help="landing place")
    a.add_argument("--lon", type=float, default=139.728374)
    a.add_argument("--half", type=float, default=1500, help="half the side of the landing district, whose helipads are offered, m")
    a.add_argument("--wind-half", type=float, default=600, help="half the side of the square whose wind is solved, m")
    a.add_argument("--no-plateau", action="store_true", help="OpenStreetMap only")
    a.add_argument("--plateau-cache", default="G:/TerrainSources/plateau", help="where PLATEAU's outlines and heights are kept")
    a.add_argument("--name", default="Tokyo")
    a.add_argument("--out", default=os.path.join(root, "FlightLabData", "city", "tokyo_tiles"))
    o = a.parse_args()
    if not os.path.isfile(o.pbf):
        sys.exit("Not found: %s\nThe terrain exporter downloads it (--download), or get it from download.geofabrik.de." % o.pbf)
    # Whole tiles only.
    i0, i1 = math.floor(o.bounds[0] / LAT_STEP + 1e-6), math.ceil(o.bounds[2] / LAT_STEP - 1e-6)
    j0, j1 = math.floor(o.bounds[1] / LON_STEP + 1e-6), math.ceil(o.bounds[3] / LON_STEP - 1e-6)
    bounds, t0 = (i0 * LAT_STEP, j0 * LON_STEP, i1 * LAT_STEP, j1 * LON_STEP), time.time()
    if not (bounds[0] < o.lat < bounds[2] and bounds[1] < o.lon < bounds[3]):
        sys.exit("The landing place is outside the bounds.")
    origin = (o.lat, o.lon)
    say = lambda text: print("%4.0f s  %s" % (time.time() - t0, text), flush=True)
    say("reading %s, a few minutes" % o.pbf)
    tmp = tempfile.mkdtemp(prefix="tile_exporter_")
    try:
        jobs = []
        with ProcessPoolExecutor(3) as pool:
            for k, f in enumerate((read_polygons, read_lines, read_points)):
                d = os.path.join(tmp, str(k))
                os.mkdir(d)
                conf = os.path.join(d, "osmconf.ini")
                with open(conf, "w") as c:
                    c.write(OSMCONF)
                jobs.append(pool.submit(f, o.pbf, bounds, conf, origin))
            polygons, lines, points = (j.result() for j in jobs)
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    say("%d polygons, %d roads and tracks" % (len(polygons), len(lines)))
    paths = [] if o.no_plateau else plateau.fetch(bounds, o.plateau_cache, say)
    write(o, bounds, polygons, lines, points, paths, say)


def write(o, bounds, polygons, lines, points, paths, say):
    to_local = frame(o.lat, o.lon)
    ex, nz = to_local(o.lat + 1, o.lon + 1)      # metres per degree of the flat frame used so far
    made = {0: [], 1: [], 2: []}
    for p in polygons:
        made[p[0]].append(p if p[0] == 2 else dict(bottom=p[1], top=p[2], guess=p[3], name=p[4], ring=p[5]))
    polygons.clear()
    houses = merge_parts(made[0], made[1])
    source = "OpenStreetMap contributors (ODbL)"
    if paths:
        before = len(houses)
        houses, stood, lone = add_plateau(paths, houses, bounds, (o.lat, o.lon))
        source = "Project PLATEAU, MLIT Japan; " + source
        say("%d buildings and steps with PLATEAU (%d without); OpenStreetMap kept for %d that PLATEAU lacks and %d mapped in detail" % (len(houses), before, lone, stood))
    if not houses:
        sys.exit("No buildings inside the bounds.")
    where = Buckets(houses)
    mapped = helipads(made[2], points, where)
    say("%d buildings, %d mapped helipads" % (len(houses), len(mapped)))

    # The landing district: helipads and roofs the mission offers, nearest first.
    keep = [b for b in houses if max(map(abs, centre(b["ring"]))) <= o.half]
    near = [p for p in mapped if max(abs(p["x"]), abs(p["z"])) <= o.half]
    roofs = pads(keep, o.wind_half, near)
    offered = sorted(near + roofs, key=lambda p: math.hypot(p["x"], p["z"]))

    south, west, north, east = bounds
    rows, cols = round((north - south) / LAT_STEP), round((east - west) / LON_STEP)
    tiles = defaultdict(lambda: dict(b=[], r=[], p=[]))

    def tile_of(x, z):
        i, j = math.floor((z / nz + o.lat - south) / LAT_STEP), math.floor((x / ex + o.lon - west) / LON_STEP)
        return (i, j) if 0 <= i < rows and 0 <= j < cols else None

    for b in houses:
        t = tile_of(*centre(b["ring"]))
        if t: tiles[t]["b"].append(b)
    for p in mapped + roofs:
        t = tile_of(p["x"], p["z"])
        if t: tiles[t]["p"].append(p)
    for kind, width, level, run in lines:
        # A road is shared out piece by piece, by the tile of each piece's middle.
        now, piece = None, []
        for i in range(1, len(run)):
            t = tile_of((run[i - 1][0] + run[i][0]) / 2, (run[i - 1][1] + run[i][1]) / 2)
            if t != now:
                if now and len(piece) > 1: tiles[now]["r"].append((kind, width, level, piece))
                now, piece = t, [run[i - 1]]
            piece.append(run[i])
        if now and len(piece) > 1: tiles[now]["r"].append((kind, width, level, piece))

    new = o.out + ".new"
    shutil.rmtree(new, ignore_errors=True)
    os.makedirs(os.path.join(new, "tiles"))
    index, boxes = [], 0
    with open(os.path.join(new, "skyline.bin"), "wb") as sky:
        for (i, j), t in sorted(tiles.items()):
            lat, lon = south + (i + 0.5) * LAT_STEP, west + (j + 0.5) * LON_STEP
            te, tn = frame(lat, lon)(lat + 1, lon + 1)

            def own(p):
                return (p[0] / ex + o.lon - lon) * te, (p[1] / nz + o.lat - lat) * tn

            rings = [[own(p) for p in b["ring"]] for b in t["b"]]
            roads = [[own(p) for p in r[3]] for r in t["r"]]
            spots = [own((p["x"], p["z"])) for p in t["p"]]
            flat = lambda sets: array("f", [c for s in sets for p in s for c in p])
            with open(os.path.join(new, "tiles", "%d_%d.bin" % (i, j)), "wb") as f:
                f.write(b"SCT1" + struct.pack("<3i", len(rings), len(roads), len(spots)))
                for part in (array("f", [b["bottom"] for b in t["b"]]), array("f", [b["top"] for b in t["b"]]), array("H", [len(r) for r in rings]), flat(rings),
                             array("B", [r[0] for r in t["r"]]), array("f", [r[1] for r in t["r"]]), array("f", [r[2] for r in t["r"]]), array("H", [len(r) for r in roads]), flat(roads),
                             flat([spots]), array("f", [p["y"] for p in t["p"]]), array("f", [p["radius"] for p in t["p"]])):
                    part.tofile(f)
            tall = [(b, r) for b, r in zip(t["b"], rings) if b["top"] >= SKYLINE]
            sky.write(struct.pack("<i", len(tall)))
            for b, r in tall:
                sky.write(struct.pack("<8f", *box(r), 0.0 if isinstance(b, Model) else b["bottom"], b["top"]))
            boxes += len(tall)
            # Reach of the buildings, so a place near an edge finds those that belong to the next tile.
            xs, zs = [p[0] for r in rings for p in r] or [0], [p[1] for r in rings for p in r] or [0]
            index.append(dict(row=i, col=j, lat=round(lat, 7), lon=round(lon, 7), buildings=len(rings), tall=len(tall), top=round(max([b["top"] for b in t["b"]] or [0]), 1),
                              minX=round(min(xs) - 0.1, 1), maxX=round(max(xs) + 0.1, 1), minZ=round(min(zs) - 0.1, 1), maxZ=round(max(zs) + 0.1, 1)))
    city = dict(format="sora-city-tiles", name=o.name, source=source, originLat=o.lat, originLon=o.lon, halfSize=o.half, windHalf=min(o.wind_half, o.half),
                vertiports=[dict(p, x=round(p["x"], 2), y=round(p["y"], 2), z=round(p["z"], 2), radius=round(p["radius"], 1)) for p in offered], tiles=index)
    with open(os.path.join(new, "index.json"), "w", encoding="utf-8") as f:
        json.dump(city, f, ensure_ascii=False)
    # Only a finished export replaces the last one.
    old = o.out + ".old"
    shutil.rmtree(old, ignore_errors=True)
    if os.path.isdir(o.out):
        if not os.path.isfile(os.path.join(o.out, "index.json")):
            sys.exit("%s exists and is not a tile export; the new one is in %s." % (o.out, new))
        os.rename(o.out, old)
    os.rename(new, o.out)
    shutil.rmtree(old, ignore_errors=True)
    size = sum(os.path.getsize(os.path.join(d, f)) for d, _, fs in os.walk(o.out) for f in fs)
    say("%d tiles, %.0f MB; %d buildings (%d %% with an assumed height), tallest %.0f m, %d in the skyline -> %s" % (
        len(index), size / 1e6, len(houses), round(100 * sum(b["guess"] for b in houses) / len(houses)), max(b["top"] for b in houses), boxes, o.out))
    if not offered:
        print("No helipad or roof near the landing place; add one to \"vertiports\" in index.json.")


if __name__ == "__main__":
    main()
