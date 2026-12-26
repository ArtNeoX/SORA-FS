"""Exports buildings, roads, railways and helipads for SORA Flight Lab.

Two sources, Python standard library only:
  OpenStreetMap  python city_exporter.py osm
  PLATEAU        python city_exporter.py plateau FOLDER_OR_GML [more ...]

PLATEAU has no roads or helipads here, so add a saved or fresh OSM reply with --roads.

Writes a "sora-city" JSON file: metres, x east and z north of the origin, heights above ground.
Unity stands everything on the terrain.
"""
import argparse, json, math, os, re, ssl, sys, urllib.error, urllib.parse, urllib.request
import xml.etree.ElementTree as ET

OVERPASS = "https://overpass-api.de/api/interpreter"
FLOOR = 3.6            # m per storey when only a storey count is mapped
DEFAULT_HEIGHT = 9.0   # m when nothing is mapped
LANE = 3.25            # m
# Width in m when neither width nor lanes is mapped. Other highway values are not exported.
ROADS = {"motorway": 15, "trunk": 14, "primary": 13, "secondary": 11, "tertiary": 8.5, "motorway_link": 6.5, "trunk_link": 6.5,
         "primary_link": 6.5, "secondary_link": 6.5, "tertiary_link": 6, "unclassified": 6, "residential": 5.5, "living_street": 5,
         "service": 4, "pedestrian": 6, "footway": 2.5}


def frame(lat0, lon0):
    """Local east/north metres on the WGS84 ellipsoid, good to centimetres over a few km."""
    a, e2, s = 6378137.0, 6.69437999014e-3, math.sin(math.radians(lat0))
    w = math.sqrt(1 - e2 * s * s)
    east = math.radians(1) * a / w * math.cos(math.radians(lat0))
    north = math.radians(1) * a * (1 - e2) / w ** 3
    return lambda lat, lon: ((lon - lon0) * east, (lat - lat0) * north)


def number(text):
    m = re.match(r"\s*([0-9]+(?:\.[0-9]+)?)\s*(m|ft|')?", str(text or ""))
    if not m:
        return None
    return float(m.group(1)) * (0.3048 if m.group(2) in ("ft", "'") else 1)


def heights(tags):
    top = number(tags.get("height")) or number(tags.get("building:height"))
    if top is None:
        levels = number(tags.get("building:levels"))
        top = levels * FLOOR if levels else None
    low = number(tags.get("min_height"))
    if low is None:
        low = (number(tags.get("building:min_level")) or 0) * FLOOR
    guessed = top is None
    return low, (DEFAULT_HEIGHT if guessed else top), guessed


def area(p):
    return 0.5 * sum(p[i - 1][0] * p[i][1] - p[i][0] * p[i - 1][1] for i in range(len(p)))


def centre(p):
    a = area(p)
    if abs(a) < 1e-6:
        return sum(q[0] for q in p) / len(p), sum(q[1] for q in p) / len(p)
    x = y = 0
    for i in range(len(p)):
        c = p[i - 1][0] * p[i][1] - p[i][0] * p[i - 1][1]
        x += (p[i - 1][0] + p[i][0]) * c
        y += (p[i - 1][1] + p[i][1]) * c
    return x / (6 * a), y / (6 * a)


def inside(p, x, z):
    hit = False
    for i in range(len(p)):
        (ax, az), (bx, bz) = p[i - 1], p[i]
        if (az > z) != (bz > z) and x < (bx - ax) * (z - az) / (bz - az) + ax:
            hit = not hit
    return hit


def clean(p):
    """Drops the closing point, repeated points and points on a straight wall."""
    q = []
    for a in p:
        if not q or math.dist(a, q[-1]) > 0.05:
            q.append(a)
    while len(q) > 1 and math.dist(q[0], q[-1]) <= 0.05:
        q.pop()
    i = 0
    while len(q) > 3 and i < len(q):
        a, b, c = q[i - 1], q[i], q[(i + 1) % len(q)]
        if abs((b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0])) < 0.05 * max(math.dist(a, c), 0.05):
            q.pop(i)
        else:
            i += 1
    return q


def join(ways):
    """Joins the outer ways of a multipolygon into closed rings."""
    ways, rings = [list(w) for w in ways if len(w) > 1], []
    while ways:
        ring = ways.pop()
        while ring[0] != ring[-1]:
            for i, w in enumerate(ways):
                if w[0] == ring[-1]: ring += w[1:]
                elif w[-1] == ring[-1]: ring += w[-2::-1]
                else: continue
                ways.pop(i)
                break
            else:
                break
        if ring[0] == ring[-1] and len(ring) > 3:
            rings.append(ring)
    return rings


def from_osm(data, to_local):
    outlines, parts, guessed = [], [], 0
    for e in data["elements"]:
        tags = e.get("tags", {})
        if "building" not in tags and "building:part" not in tags:
            continue
        if e["type"] == "way":
            rings = [[(p["lat"], p["lon"]) for p in e.get("geometry", [])]]
        elif e["type"] == "relation":
            rings = join([[(p["lat"], p["lon"]) for p in m["geometry"]] for m in e.get("members", []) if m.get("role") == "outer" and m.get("geometry")])
        else:
            continue
        low, top, guess = heights(tags)
        for r in rings:
            p = clean([to_local(*q) for q in r])
            if len(p) < 3 or abs(area(p)) < 4 or top <= low:
                continue
            b = dict(name=tags.get("name:en") or tags.get("name") or "", bottom=low, top=top, ring=p, guess=guess)
            (parts if "building:part" in tags and "building" not in tags else outlines).append(b)
    # An outline that has mapped parts is replaced by them; the tallest part keeps its name.
    out = []
    for o in outlines:
        mine = [q for q in parts if inside(o["ring"], *centre(q["ring"]))]
        if not mine or max(q["top"] for q in mine) < 0.5 * o["top"]:
            out.append(o)
            continue
        tall = max(mine, key=lambda q: q["top"])
        tall["name"] = tall["name"] or o["name"]
    out += parts
    return out


def from_osm_lines(data, to_local, half):
    """Roads and surface railways, cut to the square."""
    out = []
    for e in data["elements"]:
        tags = e.get("tags", {})
        kind = "rail" if tags.get("railway") in ("rail", "light_rail", "tram") else tags.get("highway")
        if e["type"] != "way" or (kind != "rail" and kind not in ROADS) or tags.get("tunnel") not in (None, "no") or tags.get("area") == "yes" or tags.get("indoor") == "yes":
            continue
        lanes = number(tags.get("lanes"))
        width = 3.2 if kind == "rail" else number(tags.get("width")) or (lanes * LANE + 1 if lanes else ROADS[kind])
        layer = number(tags.get("layer")) or 0
        level = max(1, min(layer, 4)) if tags.get("bridge") not in (None, "no") else 0
        run = []
        for p in [to_local(q["lat"], q["lon"]) for q in e.get("geometry", [])] + [None]:
            if p is not None and max(map(abs, p)) <= half:
                if not run or math.dist(run[-1], p) > 0.3:
                    run.append(p)
                continue
            if len(run) > 1:
                out.append(dict(kind=kind, width=round(min(width, 40), 1), level=level, x=[round(q[0], 1) for q in run], z=[round(q[1], 1) for q in run]))
            run = []
    return out


def from_osm_pads(data, to_local, half, buildings):
    """Mapped helipads, on the roof they stand on."""
    out = []
    for e in data["elements"]:
        tags = e.get("tags", {})
        if tags.get("aeroway") not in ("helipad", "heliport", "vertiport"):
            continue
        ring = [to_local(p["lat"], p["lon"]) for p in e.get("geometry", [])]
        if e["type"] == "node":
            x, z = to_local(e["lat"], e["lon"])
        elif len(ring) > 3 and ring[0] == ring[-1]:
            x, z = centre(clean(ring))
        else:
            continue
        if max(abs(x), abs(z)) > half or any(math.hypot(x - p["x"], z - p["z"]) < 12 for p in out):
            continue
        size = min(max(math.dist((x, z), q) for q in ring), 13) if ring and tags["aeroway"] != "heliport" else 9.0
        under = [b for b in buildings if inside(b["ring"], x, z)]
        roof = max(under, key=lambda b: b["top"]) if under else None
        name = tags.get("name:en") or tags.get("name") or (roof["name"] + " helipad" if roof and roof["name"] else "Helipad %d" % (len(out) + 1))
        out.append(dict(name=name, kind=tags["aeroway"], x=round(x, 2), y=round(roof["top"], 2) if roof else 0.0, z=round(z, 2), radius=round(max(size, 6.0), 1)))
    return sorted(out, key=lambda p: -p["y"])


def from_gml(paths, to_local):
    """PLATEAU CityGML: LOD0 outline and measured height of each building."""
    files = []
    for p in paths:
        if os.path.isdir(p):
            files += [os.path.join(d, f) for d, _, fs in os.walk(p) for f in fs if f.endswith(".gml") and "bldg" in f]
        elif os.path.isfile(p):
            files.append(p)
        else:
            sys.exit("Not found: %s\nGive the folder where you unpacked the PLATEAU CityGML files." % p)
    if not files:
        sys.exit("No *_bldg_*.gml files found.")
    local, out = lambda e: e.tag.rsplit("}", 1)[-1], []
    for f in files:
        print("reading", f)
        for _, e in ET.iterparse(f):
            if local(e) != "Building":
                continue
            h, name, outline = None, "", None
            for c in e.iter():
                t = local(c)
                if t == "measuredHeight": h = number(c.text)
                elif t == "name" and not name: name = (c.text or "").strip()
                elif t in ("lod0RoofEdge", "lod0FootPrint") and outline is None:
                    pos = next((q for q in c.iter() if local(q) == "posList" and q.text), None)
                    if pos is not None:
                        v = [float(s) for s in pos.text.split()]
                        outline = clean([to_local(v[i], v[i + 1]) for i in range(0, len(v) - 2, 3)])
            if outline and len(outline) > 2 and abs(area(outline)) > 4:
                out.append(dict(name=name, bottom=0.0, top=h if h and h > 0 else DEFAULT_HEIGHT, ring=outline, guess=not (h and h > 0)))
            e.clear()
    return out


def pads(buildings, half, taken=(), radius=9.0, count=4):
    """Tallest roofs near the middle with room for a pad."""
    out = []
    for b in sorted(buildings, key=lambda q: -q["top"]):
        x, z = centre(b["ring"])
        if math.hypot(x, z) > 0.6 * half or not all(inside(b["ring"], x + (radius + 2) * math.cos(i * math.pi / 8), z + (radius + 2) * math.sin(i * math.pi / 8)) for i in range(16)):
            continue
        # Nothing taller may stand on the pad.
        if any(o is not b and o["top"] > b["top"] - 0.1 and inside(o["ring"], x, z) for o in buildings) or any(math.hypot(x - p["x"], z - p["z"]) < 60 for p in list(out) + list(taken)):
            continue
        out.append(dict(name=b["name"] + " roof" if b["name"] else "Roof %d" % (len(out) + 1), kind="vertiport", x=round(x, 2), y=round(b["top"], 2), z=round(z, 2), radius=radius))
        if len(out) == count:
            break
    return out


def tls():
    """Full certificate checks against the root certificates of Windows only.

    By default Python also loads the intermediate certificates Windows has saved. An expired one there
    is used in place of the valid one the server sends: "certificate has expired".
    """
    if sys.platform != "win32":
        return ssl.create_default_context()
    server = ssl.Purpose.SERVER_AUTH.oid
    roots = {c for c, kind, trust in ssl.enum_certificates("ROOT") if kind == "x509_asn" and (trust is True or server in trust)}
    return ssl.create_default_context(cadata=b"".join(roots))


def overpass(o, to_local, wanted):
    ex, nx = to_local(o.lat + 1, o.lon + 1)
    box = "(%f,%f,%f,%f)" % (o.lat - o.half / nx, o.lon - o.half / ex, o.lat + o.half / nx, o.lon + o.half / ex)
    q = "[out:json][timeout:170];(%s);out geom;" % "".join(w + box + ";" for w in wanted)
    print("asking", OVERPASS, "(one request, this can take a minute or two)")
    r = urllib.request.Request(OVERPASS, urllib.parse.urlencode({"data": q}).encode(), {"User-Agent": "city-exporter/1.1"})
    try:
        with urllib.request.urlopen(r, timeout=200, context=tls()) as f:
            data = json.load(f)
    except urllib.error.HTTPError as e:
        busy = "The server is busy. Try again in a few minutes." if e.code in (429, 502, 503, 504) else "The server refused the request."
        sys.exit("%s (HTTP %d %s)" % (busy, e.code, e.reason))
    except (urllib.error.URLError, TimeoutError) as e:
        sys.exit("Could not reach %s: %s" % (OVERPASS, getattr(e, "reason", e)))
    # Overpass reports a timeout or a full server in a remark, with whatever it had so far.
    if data.get("remark"):
        sys.exit("The Overpass server stopped early: %s\nTry again later or with a smaller --half." % data["remark"])
    return data


BUILDINGS = ['way["building"]', 'relation["building"]', 'way["building:part"]']
LINES = ['way["highway"]', 'way["railway"~"^(rail|light_rail|tram)$"]', 'nwr["aeroway"~"^(helipad|heliport|vertiport)$"]']


def main():
    root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("source", choices=["osm", "plateau"])
    a.add_argument("files", nargs="*", help="PLATEAU: CityGML files or folders. OSM: a saved Overpass reply, or nothing to download")
    a.add_argument("--lat", type=float, default=35.692274)
    a.add_argument("--lon", type=float, default=139.728374)
    a.add_argument("--half", type=float, default=1500, help="half the side of the square, m")
    a.add_argument("--wind-half", type=float, default=600, help="half the side of the middle square whose wind is solved, m")
    a.add_argument("--roads", nargs="?", const="", metavar="SAVED", help="with plateau: roads and helipads from OSM, downloaded or from a saved reply")
    a.add_argument("--name", default="Ichigaya")
    a.add_argument("--out", default=os.path.join(root, "FlightLabData", "city", "tokyo.json"))
    o = a.parse_args()
    to_local = frame(o.lat, o.lon)
    if o.source == "osm":
        if o.files:
            with open(o.files[0], encoding="utf-8") as f:
                data = json.load(f)
        else:
            data = overpass(o, to_local, BUILDINGS + LINES)
        found, source = from_osm(data, to_local), "OpenStreetMap contributors (ODbL)"
    else:
        if not o.files:
            sys.exit("Give the PLATEAU CityGML files or folder.")
        found, source = from_gml(o.files, to_local), "Project PLATEAU, MLIT Japan"
        data = {"elements": []}
        if o.roads is not None:
            source += "; roads: OpenStreetMap contributors (ODbL)"
            if o.roads:
                with open(o.roads, encoding="utf-8") as f:
                    data = json.load(f)
            else:
                data = overpass(o, to_local, LINES)
    keep = [b for b in found if max(map(abs, centre(b["ring"]))) <= o.half]
    if not keep:
        sys.exit("No buildings inside the square.")
    lines = from_osm_lines(data, to_local, o.half)
    mapped = from_osm_pads(data, to_local, o.half, keep)
    v = mapped + pads(keep, o.wind_half, mapped)
    # Missions go to the first pad: the one nearest the centre.
    v.sort(key=lambda p: math.hypot(p["x"], p["z"]))
    city = dict(format="sora-city", name=o.name, source=source, originLat=o.lat, originLon=o.lon, halfSize=o.half, windHalf=min(o.wind_half, o.half),
                buildings=[dict(name=b["name"], bottom=round(b["bottom"], 2), height=round(b["top"] - b["bottom"], 2), x=[round(p[0], 2) for p in b["ring"]], z=[round(p[1], 2) for p in b["ring"]]) for b in keep], vertiports=v, roads=lines)
    os.makedirs(os.path.dirname(os.path.abspath(o.out)), exist_ok=True)
    with open(o.out, "w", encoding="utf-8") as f:
        json.dump(city, f, ensure_ascii=False)
    print("%d buildings, %d with an assumed height, tallest %.0f m, %d roads and tracks, %d mapped helipads, %d roof pads -> %s" % (len(keep), sum(b["guess"] for b in keep), max(b["top"] for b in keep), len(lines), len(mapped), len(v) - len(mapped), o.out))
    if not v:
        print("No roof has room for a pad; add one to \"vertiports\" by hand.")


if __name__ == "__main__":
    main()
