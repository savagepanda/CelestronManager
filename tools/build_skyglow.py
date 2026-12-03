"""Builds src/OpenGoTo.Core/Data/skyglow.bin from the World Atlas of Artificial Night Sky Brightness.

Input (data/raw/atlas, not in git):
  World_Atlas_2015.tif - Falchi et al. 2016, the artificial zenith sky brightness in mcd/m² on a
                         30 arcsecond grid (uncompressed, tiled float32 GeoTIFF, 85°N to 60°S).
  Download World_Atlas_2015.zip from https://doi.org/10.5880/GFZ.1.4.2016.001 and unzip it there.
  Licence: CC BY-NC 4.0, so the file this makes may not be used commercially (THIRD_PARTY_NOTICES.md).

Output: the atlas averaged over blocks of FACTOR x FACTOR cells (linear brightness), one byte a cell:
  0 below FLOOR, else 1 + round(STEPS_PER_DECADE * log10(b / FLOOR)), at most 255.
Rows are stored in bands of BAND_ROWS, each compressed on its own (zlib, after a left-neighbour
difference filter), so the app inflates only the band it needs.

Layout (little-endian):
  "OGSKYGLW" magic, int32 version (1)
  int32 width, int32 height, int32 band_rows
  float64 west_lon, float64 north_lat, float64 cell_deg
  float64 floor_mcd, float64 steps_per_decade
  int32 band_count, then band_count+1 int64 offsets (from the start of the file; the last is the end)
  the bands

Run:  python -P tools/build_skyglow.py      (needs numpy)
"""
from __future__ import annotations

import pathlib
import struct
import sys
import zlib

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parent.parent
SRC = ROOT / "data" / "raw" / "atlas" / "World_Atlas_2015.tif"
OUT = ROOT / "src" / "OpenGoTo.Core" / "Data" / "skyglow.bin"

FACTOR = 4                # 4 x 30" = 2 arcminutes, about 3.7 km north-south
FLOOR = 0.005             # mcd/m²: 3% of the natural sky (0.171), 0.03 magnitudes
STEPS_PER_DECADE = 48.0   # 0.05 magnitudes a step
BAND_ROWS = 32


def read_tiff_layout(path: pathlib.Path):
    """Width, height, tile size, tile offsets and georeferencing of a classic little-endian TIFF."""
    with path.open("rb") as f:
        head = f.read(8)
        if head[:2] != b"II" or struct.unpack("<H", head[2:4])[0] != 42:
            raise SystemExit("Expected a classic little-endian TIFF")
        (ifd,) = struct.unpack("<I", head[4:8])
        f.seek(ifd)
        (count,) = struct.unpack("<H", f.read(2))
        entries = [struct.unpack("<HHII", f.read(12)) for _ in range(count)]
        sizes = {1: 1, 2: 1, 3: 2, 4: 4, 11: 4, 12: 8, 16: 8}
        fmt = {1: "B", 2: "c", 3: "H", 4: "I", 11: "f", 12: "d"}
        tags = {}
        for tag, typ, n, value in entries:
            nbytes = sizes.get(typ, 1) * n
            if nbytes <= 4:
                raw = struct.pack("<I", value)[:nbytes]
            else:
                f.seek(value)
                raw = f.read(nbytes)
            if typ in fmt and typ != 2:
                tags[tag] = struct.unpack("<" + fmt[typ] * n, raw)
            else:
                tags[tag] = raw
    width, height = tags[256][0], tags[257][0]
    if tags[259][0] != 1 or tags[258][0] != 32 or tags[339][0] != 3:
        raise SystemExit("Expected uncompressed 32-bit float data")
    tile_w, tile_h = tags[322][0], tags[323][0]
    offsets = tags[324]
    scale = tags[33550]
    tie = tags[33922]
    return width, height, tile_w, tile_h, offsets, tie[3], tie[4], scale[0]


def main() -> int:
    if not SRC.exists():
        print(f"Missing {SRC.relative_to(ROOT)}: see the docstring.")
        return 1
    width, height, tw, th, offsets, west, north, cell = read_tiff_layout(SRC)
    tiles_across = -(-width // tw)
    tiles_down = -(-height // th)
    assert len(offsets) == tiles_across * tiles_down
    if th % FACTOR or tw % FACTOR:
        raise SystemExit("FACTOR must divide the tile size")

    out_w = width // FACTOR
    out_h = -(-height // FACTOR)
    grid = np.zeros((out_h, out_w), dtype=np.uint8)
    peak = 0.0
    data = np.memmap(SRC, dtype=np.uint8, mode="r")  # tiles need not start on 4-byte boundaries
    tile_bytes = tw * th * 4
    for ty in range(tiles_down):
        band = np.empty((th, tiles_across * tw), dtype=np.float32)
        for tx in range(tiles_across):
            start = offsets[ty * tiles_across + tx]
            band[:, tx * tw:(tx + 1) * tw] = np.frombuffer(data[start:start + tile_bytes], dtype="<f4").reshape(th, tw)
        band = band[:, :width]
        rows = min(th, height - ty * th)
        band = band[:rows]
        band[~np.isfinite(band) | (band < 0)] = 0  # no data (sea far from land): no artificial light
        peak = max(peak, float(band.max()))
        pad = (-rows) % FACTOR
        if pad:
            band = np.vstack([band, np.zeros((pad, width), dtype=np.float32)])
        blocks = band.reshape(band.shape[0] // FACTOR, FACTOR, out_w, FACTOR).mean(axis=(1, 3))
        with np.errstate(divide="ignore"):
            q = 1 + np.rint(STEPS_PER_DECADE * np.log10(np.maximum(blocks, 1e-30) / FLOOR))
        q = np.where(blocks < FLOOR, 0, np.clip(q, 1, 255)).astype(np.uint8)
        r0 = ty * th // FACTOR
        grid[r0:r0 + q.shape[0]] = q
        if ty % 20 == 0:
            print(f"  tile row {ty + 1}/{tiles_down}", flush=True)

    bands = []
    for r0 in range(0, out_h, BAND_ROWS):
        rows = grid[r0:r0 + BAND_ROWS]
        filtered = rows.copy()
        filtered[:, 1:] = (rows[:, 1:].astype(np.int16) - rows[:, :-1].astype(np.int16)).astype(np.uint8)
        bands.append(zlib.compress(filtered.tobytes(), 9))

    header = b"OGSKYGLW" + struct.pack("<iiii", 1, out_w, out_h, BAND_ROWS)
    header += struct.pack("<ddddd", west, north, cell * FACTOR, FLOOR, STEPS_PER_DECADE)
    header += struct.pack("<i", len(bands))
    pos = len(header) + 8 * (len(bands) + 1)
    offsets_out = []
    for b in bands:
        offsets_out.append(pos)
        pos += len(b)
    offsets_out.append(pos)
    OUT.parent.mkdir(parents=True, exist_ok=True)
    with OUT.open("wb") as f:
        f.write(header)
        f.write(struct.pack(f"<{len(offsets_out)}q", *offsets_out))
        for b in bands:
            f.write(b)
    lit = np.count_nonzero(grid) / grid.size
    print(f"Wrote {OUT.relative_to(ROOT)}: {out_w} x {out_h} cells of {cell * FACTOR * 60:.2f}', "
          f"{pos / 1e6:.1f} MB, {lit:.0%} above the floor, brightest {peak:.1f} mcd/m².")
    return 0


if __name__ == "__main__":
    sys.exit(main())
