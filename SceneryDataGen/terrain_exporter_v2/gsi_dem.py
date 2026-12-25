"""Bare-ground elevation of Japan for terrain_exporter.py, from the GSI elevation tiles.

    py -3.13 gsi_dem.py --lat 35 --lon 139 --out G:/TerrainSources/gsi/dem10b_+35+139.tif

Why: Copernicus GLO-30 is a surface model. In a city its "ground" includes the buildings, so
towers become hills. GSI's DEM10B (dem_png tiles, 10 m) is the ground itself.

Writes one GeoTIFF in EPSG:4326 covering the 1 degree cell plus a small margin, half an arc
second per pixel. terrain_exporter.py lets the finer source win, so GLO-30 only fills what GSI
does not cover. Tiles are kept beside the output, so a stopped download carries on.

Source to credit: Geospatial Information Authority of Japan (GSI tiles),
https://maps.gsi.go.jp/development/ichiran.html
"""
import argparse, math, os, sys, time, urllib.error, urllib.request
from concurrent.futures import ThreadPoolExecutor

import numpy as np
import rasterio
from PIL import Image
from rasterio.transform import from_origin

URL = "https://cyberjapandata.gsi.go.jp/xyz/dem_png/%d/%d/%d.png"
ZOOM, SIZE = 14, 256
NODATA = -9999.0


def pixel(lat, lon):
    """Web Mercator pixel coordinates at ZOOM; lat may be an array."""
    n = SIZE * 2 ** ZOOM
    s = np.radians(lat)
    return (np.asarray(lon) + 180) / 360 * n, (1 - np.arcsinh(np.tan(s)) / math.pi) / 2 * n


def decode(path):
    """GSI encoding: x = R 2^16 + G 2^8 + B, centimetres, two's complement, 2^23 = no data."""
    rgb = np.asarray(Image.open(path).convert("RGB")).astype(np.int64)
    x = rgb[..., 0] * 65536 + rgb[..., 1] * 256 + rgb[..., 2]
    return np.where(x == 1 << 23, np.nan, np.where(x > 1 << 23, x - (1 << 24), x) * 0.01).astype(np.float32)


def fetch(folder, x, y):
    path = os.path.join(folder, "%d_%d_%d.png" % (ZOOM, x, y))
    if os.path.exists(path) or os.path.exists(path + ".none"):
        return
    for attempt in range(4):
        try:
            r = urllib.request.Request(URL % (ZOOM, x, y), headers={"User-Agent": "terrain-exporter/2"})
            with urllib.request.urlopen(r, timeout=60) as f:
                data = f.read()
            with open(path + ".part", "wb") as f:
                f.write(data)
            os.replace(path + ".part", path)
            return
        except urllib.error.HTTPError as e:
            if e.code == 404:  # open sea
                open(path + ".none", "w").close()
                return
            if attempt == 3:
                raise
        except OSError:
            if attempt == 3:
                raise
        time.sleep(2 ** attempt)


def mosaic(folder, tx, ty, w, h):
    """w x h tiles from (tx, ty) as one array; missing tiles are no data."""
    a = np.full((h * SIZE, w * SIZE), np.nan, np.float32)
    for j in range(h):
        for i in range(w):
            p = os.path.join(folder, "%d_%d_%d.png" % (ZOOM, tx + i, ty + j))
            if os.path.exists(p):
                a[j * SIZE:(j + 1) * SIZE, i * SIZE:(i + 1) * SIZE] = decode(p)
    return a


def bilinear(a, u, v):
    """Samples with no-data neighbours use the ones that are left."""
    i, j = np.floor(u).astype(int), np.floor(v).astype(int)
    fu, fv = u - i, v - j
    total, weight = 0.0, 0.0
    for dj, wj in ((0, 1 - fv), (1, fv)):
        for di, wi in ((0, 1 - fu), (1, fu)):
            q = a[np.ix_(np.clip(j + dj, 0, a.shape[0] - 1), np.clip(i + di, 0, a.shape[1] - 1))]
            w = np.outer(wj, wi) * ~np.isnan(q)
            total, weight = total + np.nan_to_num(q) * w, weight + w
    with np.errstate(invalid="ignore", divide="ignore"):
        return np.where(weight > 0.25, total / weight, NODATA).astype(np.float32)


def main():
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("--lat", type=int, default=35, help="south edge of the 1 degree cell")
    a.add_argument("--lon", type=int, default=139, help="west edge of the 1 degree cell")
    a.add_argument("--out", required=True)
    a.add_argument("--per-deg", type=int, default=7200)
    a.add_argument("--margin", type=float, default=0.02)
    a.add_argument("--no-download", action="store_true", help="use only tiles that are already there")
    o = a.parse_args()
    folder = os.path.splitext(os.path.abspath(o.out))[0] + "_tiles"
    os.makedirs(folder, exist_ok=True)
    d, west, north = 1 / o.per_deg, o.lon - o.margin, o.lat + 1 + o.margin
    n = round((1 + 2 * o.margin) * o.per_deg)
    (x0, x1), _ = pixel(0.0, [west, west + n * d])
    _, (y0, y1) = pixel(np.array([north, north - n * d]), 0.0)
    tx0, tx1, ty0, ty1 = int(x0 // SIZE), int(x1 // SIZE), int(y0 // SIZE), int(y1 // SIZE)
    jobs = [(x, y) for y in range(ty0, ty1 + 1) for x in range(tx0, tx1 + 1)]
    if not o.no_download:
        print("%d tiles of 256 x 256 from GSI into %s" % (len(jobs), folder))
        with ThreadPoolExecutor(4) as pool:
            for k, _ in enumerate(pool.map(lambda j: fetch(folder, *j), jobs), 1):
                if k % 50 == 0 or k == len(jobs):
                    print("\r%d / %d" % (k, len(jobs)), end="", flush=True)
        print()
    lon = west + (np.arange(n) + 0.5) * d
    profile = dict(driver="GTiff", width=n, height=n, count=1, dtype="float32", crs="EPSG:4326", transform=from_origin(west, north, d, d), nodata=NODATA, compress="deflate", predictor=3, tiled=True)
    good = 0
    with rasterio.open(o.out + ".part", "w", **profile) as f:
        for row in range(0, n, 256):  # strips, so memory stays small
            lat = north - (np.arange(row, min(row + 256, n)) + 0.5) * d
            u, _ = pixel(0.0, lon)
            _, v = pixel(lat, 0.0)
            u, v = u - 0.5, v - 0.5
            top, bottom = max(int(v.min() // SIZE), ty0), min(int((v.max() + 1) // SIZE), ty1)
            z = bilinear(mosaic(folder, tx0, top, tx1 - tx0 + 1, bottom - top + 1), u - tx0 * SIZE, v - top * SIZE)
            good += int((z != NODATA).sum())
            f.write(z, 1, window=((row, row + len(lat)), (0, n)))
    if not good:
        os.remove(o.out + ".part")
        sys.exit("No elevation data in this cell.")
    os.replace(o.out + ".part", o.out)
    print("%s: %d x %d, %.0f %% of the cell has data" % (o.out, n, n, 100 * good / n / n))


if __name__ == "__main__":
    main()
