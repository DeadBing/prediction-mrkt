#!/usr/bin/env python3
"""Builds the embedded country boundary dataset used to attribute earthquake epicentres.

Usage:

    python3 scripts/build_polygons.py <admin-0-countries.geojson> <output.json.gz> <version>

The input is a Natural Earth Admin 0 countries GeoJSON (public domain). The shipped dataset was built
from the 1:10m file. The recorded ``source`` string is derived from the input file name (``10m`` vs
``50m``), so a regeneration from a different resolution updates provenance automatically. The script
keeps only the countries in ``WANTED``, rounds coordinates to ``PRECISION``
decimals (about 11 m), drops consecutively repeated points, strips the repeated closing point of each
ring because the reader closes rings implicitly, preserves holes, and precomputes a bounding box per
polygon and per country for the reader's grid index.

Regenerating the embedded dataset:

1. Run this script and write the output over
   ``src/backend/PredictionMarket.Infrastructure/Automation/Geography/natural-earth-10m-countries-v1.json.gz``,
   or add a new file and update both the ``EmbeddedResource`` entry in
   ``PredictionMarket.Infrastructure.csproj`` and ``NaturalCountryLocator.EmbeddedResourceName``.
2. Pass a new ``version``. That string becomes ``geoVersion``: it is stored on every observation,
   ingestion window and occurrence, and is written into the published market rules.
3. Ship it before enabling the family, or expect stalled occurrences. Resolution refuses to run when
   the running binary's ``geoVersion`` differs from the one a market was published with, so markets
   published against the old dataset keep resolving only on a binary that still ships that dataset.

Adding a country to ``WANTED`` also needs a row in ``natural_earthquake_countries``; a configured
country the dataset cannot classify never produces a market. The script fails closed when a wanted
country is missing from the input or yields no usable polygon.
"""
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
# Derived from the input file name so the recorded provenance matches the geometry that was actually read.
_input_name = sys.argv[1].lower()
_scale = "1:10m" if "10m" in _input_name else "1:50m" if "50m" in _input_name else "Admin 0"
SOURCE_LABEL = f"Natural Earth {_scale} Admin 0 Countries (public domain)"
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
    "source": SOURCE_LABEL,
    "precision": PRECISION,
    "countries": countries,
}
payload = json.dumps(document, separators=(",", ":"), sort_keys=False).encode()
with gzip.GzipFile(sys.argv[2], "wb", compresslevel=9, mtime=0) as handle:
    handle.write(payload)
print(f"countries={len(countries)} polygons={sum(len(c['p']) for c in countries)} points={total_points}")
print(f"json={len(payload)} bytes gz={len(open(sys.argv[2], 'rb').read())} bytes")
