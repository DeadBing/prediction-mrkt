#!/usr/bin/env python3
"""Extracts the MVP earthquake countries from Natural Earth 1:50m into a compact, versioned dataset."""
import json
import gzip
import sys

WANTED = {
    "JP": "Japan",
    "ID": "Indonesia",
    "CL": "Chile",
    "MX": "Mexico",
    "TR": "Turkey",
    "PH": "Philippines",
    "US": "United States",
    "PE": "Peru",
    "CN": "China",
    "IR": "Iran",
    "GR": "Greece",
    "IT": "Italy",
    "NZ": "New Zealand",
    "EC": "Ecuador",
    "IN": "India",
    "NP": "Nepal",
}
PRECISION = 4

source = json.load(open(sys.argv[1]))
by_code = {}
for feature in source["features"]:
    properties = feature["properties"]
    code = properties.get("ISO_A2")
    if code in (None, "-99", ""):
        code = properties.get("ISO_A2_EH")
    if code not in WANTED:
        continue
    by_code.setdefault(code, []).append(feature)

missing = sorted(set(WANTED) - set(by_code))
if missing:
    raise SystemExit(f"missing countries: {missing}")


def flatten(ring):
    out = []
    previous = None
    for point in ring:
        longitude = round(float(point[0]), PRECISION)
        latitude = round(float(point[1]), PRECISION)
        if (longitude, latitude) == previous:
            continue
        previous = (longitude, latitude)
        out.append(longitude)
        out.append(latitude)
    # A closed ring repeats its first point; the reader closes it implicitly.
    if len(out) >= 4 and out[0] == out[-2] and out[1] == out[-1]:
        out = out[:-2]
    return out


countries = []
total_points = 0
for code in sorted(WANTED):
    polygons = []
    for feature in by_code[code]:
        geometry = feature["geometry"]
        raw = geometry["coordinates"] if geometry["type"] == "MultiPolygon" else [geometry["coordinates"]]
        for polygon in raw:
            outer = flatten(polygon[0])
            if len(outer) < 6:
                continue
            holes = [flatten(hole) for hole in polygon[1:]]
            holes = [hole for hole in holes if len(hole) >= 6]
            longitudes = outer[0::2]
            latitudes = outer[1::2]
            polygons.append({
                "b": [min(longitudes), min(latitudes), max(longitudes), max(latitudes)],
                "o": outer,
                **({"h": holes} if holes else {}),
            })
            total_points += len(outer) // 2 + sum(len(hole) // 2 for hole in holes)
    if not polygons:
        raise SystemExit(f"no usable polygon for {code}")
    longitudes = [value for polygon in polygons for value in polygon["b"][0::2]]
    latitudes = [value for polygon in polygons for value in polygon["b"][1::2]]
    countries.append({
        "code": code,
        "name": WANTED[code],
        "b": [min(longitudes), min(latitudes), max(longitudes), max(latitudes)],
        "p": polygons,
    })

document = {
    "version": sys.argv[3],
    "source": "Natural Earth 1:50m Admin 0 Countries (public domain)",
    "precision": PRECISION,
    "countries": countries,
}
payload = json.dumps(document, separators=(",", ":"), sort_keys=False).encode()
with gzip.GzipFile(sys.argv[2], "wb", compresslevel=9, mtime=0) as handle:
    handle.write(payload)
print(f"countries={len(countries)} polygons={sum(len(c['p']) for c in countries)} points={total_points}")
print(f"json={len(payload)} bytes gz={len(open(sys.argv[2], 'rb').read())} bytes")
