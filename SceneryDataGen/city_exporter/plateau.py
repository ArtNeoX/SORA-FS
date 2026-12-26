"""Building outlines and heights from Project PLATEAU (MLIT Japan), for tile_exporter.py.

The catalogue at api.plateauview.mlit.go.jp lists one CityGML file per municipality and square of about 1 km.
Each is read as it arrives and only outlines, heights and names are kept, so 3 GB of downloads (40 GB of
CityGML) become a few hundred MB in the cache folder. Files already there are not asked for again.
"""
import gzip, json, math, os, pickle, re, ssl, sys, time, urllib.error, urllib.request
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor, as_completed

from city_exporter import DEFAULT_HEIGHT, area, clean, frame, tls

API = "https://api.plateauview.mlit.go.jp/datacatalog/citygml/m:%s?types=bldg"
STOREY = 3.5          # m, for buildings too new to have been measured
STEP = 4.0            # m between roofs before a building is drawn in steps
VERSION = 1           # raise when read() keeps something else

POS = re.compile(rb"<gml:posList[^>]*>([^<]+)")
MEASURED = re.compile(rb"<bldg:measuredHeight[^>]*>([^<]+)")
STOREYS = re.compile(rb"<bldg:storeysAboveGround[^>]*>([^<]+)")
NAME = re.compile(rb"<gml:name[^>]*>([^<]+)")
OUTLINE = re.compile(rb"<bldg:lod0(?:RoofEdge|FootPrint)>.*?</bldg:lod0", re.S)
EXTERIOR = re.compile(rb"<gml:exterior>.*?</gml:exterior>", re.S)
LOD1 = re.compile(rb"<bldg:lod1Solid>.*?</bldg:lod1Solid>", re.S)
ROOF = re.compile(rb"<bldg:RoofSurface[ >].*?</bldg:RoofSurface>", re.S)
GROUND = re.compile(rb"<bldg:GroundSurface[ >].*?</bldg:GroundSurface>", re.S)


def get(url, tries=4):
    for k in range(tries):
        try:
            r = urllib.request.Request(url, headers={"User-Agent": "city-exporter", "Accept-Encoding": "gzip"})
            with urllib.request.urlopen(r, timeout=120, context=tls()) as f:
                b = f.read()
                return gzip.decompress(b) if f.headers.get("Content-Encoding") == "gzip" else b
        except urllib.error.HTTPError as e:
            if e.code == 404 or k == tries - 1:
                raise
        except (OSError, EOFError, ssl.SSLError):
            if k == tries - 1:
                raise
        time.sleep(2 + 4 * k)


def square(code):
    """South, west, north, east of a third-order grid square."""
    s = int(code[:2]) / 1.5 + int(code[4]) / 12 + int(code[6]) / 120
    w = 100 + int(code[2:4]) + int(code[5]) / 8 + int(code[7]) / 80
    return s, w, s + 1 / 120, w + 1 / 80


def files(bounds):
    """Catalogue entries of the building files that touch the bounds, the newest year of each municipality."""
    south, west, north, east = bounds
    codes = set()
    for i in range(math.floor(south * 12), math.floor(north * 12) + 1):
        for j in range(math.floor(west * 8), math.floor(east * 8) + 1):
            codes.add("%d%d%d%d" % (i // 8, j // 8 - 100, i % 8, j % 8))

    def ask(code):
        try:
            return json.loads(get(API % code))["cities"]
        except urllib.error.HTTPError as e:
            if e.code == 404:          # no municipality there has a model
                return []
            raise
    out = {}
    with ThreadPoolExecutor(4) as pool:
        for cities in pool.map(ask, sorted(codes)):
            for c in cities:
                for f in c["files"].get("bldg", []):
                    s, w, n, e = square(f["code"][:8])
                    if n > south and s < north and e > west and w < east:
                        out[f["url"]] = dict(url=f["url"], code=f["code"], city=c["cityCode"], cityName=c["cityName"], year=c["year"])
    return sorted(out.values(), key=lambda f: (f["city"], f["code"]))


def points(text):
    v = [float(s) for s in text.split()]
    return v[0::3], v[1::3], v[2::3]


def steps(block, outline, to_local, low):
    """Roofs of a detailed model as flat steps: the height of the lowest, and (outline, height) of those above it."""
    import shapely
    roofs = []
    for r in ROOF.findall(block):
        for e in EXTERIOR.findall(r):
            m = POS.search(e)
            if not m:
                continue
            la, lo, z = points(m.group(1))
            if len(la) < 4:
                continue
            p = shapely.Polygon([to_local(a, b) for a, b in zip(la, lo)])
            if p.area > 0.5:
                roofs.append((sum(z[:-1]) / (len(z) - 1) - low, p if p.is_valid else p.buffer(0)))
    if not roofs:
        return None
    roofs.sort(key=lambda r: -r[0])
    groups = []                        # [height x area, area, polygons]
    for h, p in roofs:
        if groups and groups[-1][0] / groups[-1][1] - h < STEP * 0.75:
            g = groups[-1]
            g[0] += h * p.area
            g[1] += p.area
            g[2].append(p)
        else:
            groups.append([h * p.area, p.area, [p]])
    whole = abs(area(outline))
    big = [g for g in groups if g[1] > max(12, 0.04 * whole)]
    if not big:
        return None
    base = max(big[-1][0] / big[-1][1], 2.0)
    out = []
    for g in big[:-1]:
        h = g[0] / g[1]
        if h - base < STEP:
            continue
        u = shapely.unary_union([p.buffer(0.15, join_style="mitre") for p in g[2]]).buffer(-0.15, join_style="mitre").simplify(0.4)
        for p in getattr(u, "geoms", [u]):
            if p.geom_type == "Polygon" and p.area > 12:
                ring = clean(list(p.exterior.coords))
                if len(ring) > 2:
                    out.append((ring, h))
    out.sort(key=lambda r: -abs(area(r[0])))
    return base, out[:12]


def read(gml):
    """Buildings of one file: (rings of lat/lon, roof height or None, highest point or None, name, steps as [(ring, height)])."""
    out, at = [], 0
    while True:
        a = gml.find(b"<bldg:Building ", at)
        if a < 0:
            return out
        b = gml.find(b"</bldg:Building>", a)
        if b < 0:
            raise ValueError("the file ends inside a building")
        block, at = gml[a:b], b
        edge, solid = OUTLINE.search(block), LOD1.search(block)
        if not edge:
            continue
        m, s, n = MEASURED.search(block), STOREYS.search(block), NAME.search(block)
        high = float(m.group(1)) if m else 0
        storeys = float(s.group(1)) if s else 0
        name = n.group(1).decode("utf-8", "replace").strip() if n else ""
        low = top = None
        if solid:
            z = [q for p in POS.findall(solid.group(0)) for q in points(p)[2]]
            low, top = min(z), max(z) - min(z)
        if high <= 0:                  # not measured; the block model then has a made-up 3 m
            high, top = None, storeys * STOREY if 0 < storeys < 200 else None
        elif not top or top < 2:
            top = high
        rings = []
        for e in EXTERIOR.findall(edge.group(0)):
            p = POS.search(e)
            if p:
                la, lo, _ = points(p.group(1))
                rings.append((la, lo))
        if not rings:
            continue
        shape = None
        if high and high > 12 and len(rings) == 1 and b"<bldg:RoofSurface" in block:
            la, lo = rings[0]
            to_local = frame(la[0], lo[0])
            g = GROUND.search(block)
            foot = min(points(POS.search(g.group(0)).group(1))[2]) if g and POS.search(g.group(0)) else low
            ring = clean([to_local(p, q) for p, q in zip(la, lo)])
            if len(ring) > 2 and foot is not None:
                shape = steps(block, ring, to_local, foot)
            if shape:
                ex, nz = to_local(la[0] + 1, lo[0] + 1)
                top = shape[0]
                shape = [([(la[0] + z / nz, lo[0] + x / ex) for x, z in r], h) for r, h in shape[1]]
        out.append(([list(zip(la, lo)) for la, lo in rings], top, high, name, shape or []))


def one(job):
    url, path = job
    found = read(get(url))
    with open(path + ".part", "wb") as f:
        pickle.dump(found, f, protocol=pickle.HIGHEST_PROTOCOL)
    os.replace(path + ".part", path)
    return len(found)


def fetch(bounds, cache, say, workers=5):
    """Makes sure every file the bounds need is in the cache; returns their paths."""
    os.makedirs(cache, exist_ok=True)
    wanted = files(bounds)
    if not wanted:
        return []
    paths = [os.path.join(cache, "%s_%s_%s.v%d" % (f["city"], f["year"], f["code"], VERSION)) for f in wanted]
    jobs = [(f["url"], p) for f, p in zip(wanted, paths) if not os.path.isfile(p)]
    say("PLATEAU: %d files from %d municipalities, %d to download" % (len(wanted), len({f["city"] for f in wanted}), len(jobs)))
    failed = []
    if jobs:
        with ProcessPoolExecutor(workers) as pool:
            runs = {pool.submit(one, j): j for j in jobs}
            for k, r in enumerate(as_completed(runs)):
                try:
                    r.result()
                except Exception as e:
                    failed.append("%s: %s" % (runs[r][0].rsplit("/", 1)[-1], e))
                if (k + 1) % 50 == 0 or k + 1 == len(jobs):
                    say("PLATEAU: %d of %d" % (k + 1, len(jobs)))
    if failed:
        sys.exit("%d PLATEAU files failed; run again to fetch the rest.\n%s" % (len(failed), "\n".join(failed[:10])))
    return paths


def buildings(path):
    with open(path, "rb") as f:        # written by one() above
        return pickle.load(f)
