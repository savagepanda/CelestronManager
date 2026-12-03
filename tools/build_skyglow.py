"""Builds src/OpenGoTo.Core/Data/skyglow.bin from the World Atlas of Artificial Night Sky Brightness.

Input (data/raw/atlas, not in git):
  World_Atlas_2015.tif - Falchi et al. 2016, the artificial zenith sky brightness in mcd/m² on a
                         30 arcsecond grid (uncompressed, tiled float32 GeoTIFF, 85°N to 60°S).
  Download World_Atlas_2015.zip from https://doi.org/10.5880/GFZ.1.4.2016.001 and unzip it there.
  Licence: CC BY-NC 4.0, so the file this makes may not be used commercially (THIRD_PARTY_NOTICES.md).

Output: two levels of detail.
  Coarse: the atlas averaged over blocks of FACTOR x FACTOR cells (2 arcminutes), everywhere.
  Detail: the atlas's own 30" cells, kept only for the blocks where they matter: where blending the
          coarse cells would get the sky (artificial light plus the natural sky) wrong by more than
          DETAIL_MAG magnitudes somewhere in the block. That is in and around towns, cities and lit
          roads; dark and evenly lit country needs only the coarse cells.
Every cell is one byte: 0 below FLOOR, else 1 + round(STEPS_PER_DECADE * log10(b / FLOOR)), at most 255.

Rows are stored in bands of BAND_ROWS coarse rows, each compressed on its own, so the app inflates only
the band it needs:
  coarse band: the rows, each cell stored as the difference from the one to its left; zlib.
  detail band: a bitmap of the blocks that have detail (a bit per block, row by row, least significant
               bit first, (width + 7) / 8 bytes a row), then FACTOR x FACTOR bytes for each such block in
               the same order (its cells row by row, each the difference from the block's coarse byte); zlib.

Layout (little-endian):
  "OGSKYGLW" magic, int32 version (2)
  int32 width, int32 height, int32 band_rows        (coarse cells)
  float64 west_lon, float64 north_lat, float64 cell_deg
  float64 floor_mcd, float64 steps_per_decade
  int32 band_count, int32 detail_factor
  2 * band_count + 1 int64 offsets from the start of the file: the coarse bands, then the detail
  bands, then the end of the file
  the bands

Run:  python -P tools/build_skyglow.py                  (needs numpy)
      python -P tools/build_skyglow.py --measure        sizes for several DETAIL_MAG, writes nothing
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
NATURAL_MCD = 0.171       # the natural sky the artificial light adds to
DETAIL_MAG = 0.2          # keep 30" detail where the coarse cells would be off by more than this
MEASURE_MAGS = (0.1, 0.15, 0.2, 0.3, 0.5)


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


def quantize(b: np.ndarray) -> np.ndarray:
    with np.errstate(divide="ignore"):
        q = 1 + np.rint(STEPS_PER_DECADE * np.log10(np.maximum(b, 1e-30) / FLOOR))
    return np.where(b < FLOOR, 0, np.clip(q, 1, 255)).astype(np.uint8)


def dequantize(q: np.ndarray) -> np.ndarray:
    return np.where(q == 0, 0.0, FLOOR * 10 ** ((q.astype(np.float64) - 1) / STEPS_PER_DECADE))


class Atlas:
    def __init__(self):
        (self.width, self.height, self.tw, self.th, self.offsets,
         self.west, self.north, self.cell) = read_tiff_layout(SRC)
        self.tiles_across = -(-self.width // self.tw)
        self.tiles_down = -(-self.height // self.th)
        assert len(self.offsets) == self.tiles_across * self.tiles_down
        if self.th != FACTOR * BAND_ROWS or self.tw % FACTOR or self.width % FACTOR:
            raise SystemExit("A tile row must be one band of BAND_ROWS coarse rows")
        self.data = np.memmap(SRC, dtype=np.uint8, mode="r")  # tiles need not start on 4-byte boundaries
        self.out_w = self.width // FACTOR
        self.out_h = self.tiles_down * BAND_ROWS
        self.peak = 0.0

    def band(self, ty: int) -> np.ndarray:
        """Tile row ty as FACTOR * BAND_ROWS rows of the 30" cells (mcd/m²), padded with darkness."""
        tw, th = self.tw, self.th
        tile_bytes = tw * th * 4
        band = np.empty((th, self.tiles_across * tw), dtype=np.float32)
        for tx in range(self.tiles_across):
            start = self.offsets[ty * self.tiles_across + tx]
            band[:, tx * tw:(tx + 1) * tw] = np.frombuffer(self.data[start:start + tile_bytes], dtype="<f4").reshape(th, tw)
        band = band[:, :self.width]
        band[~np.isfinite(band) | (band < 0)] = 0  # no data (sea far from land): no artificial light
        rows = min(th, self.height - ty * th)
        band[rows:] = 0
        self.peak = max(self.peak, float(band.max()))
        return band


def blend_coarse(coarse_mcd: np.ndarray, r0: int) -> np.ndarray:
    """What the app gets at the centre of each 30" cell of band r0 from the coarse cells alone: the same
    blend of the four nearest coarse cells (rows clamped at the map's edges, columns wrapped)."""
    h, w = coarse_mcd.shape
    # A fine cell i is at coarse coordinate (i + 0.5) / FACTOR - 0.5.
    fy = (np.arange(FACTOR * BAND_ROWS) + 0.5) / FACTOR - 0.5 + r0
    y0 = np.floor(fy).astype(int)
    ty = (fy - y0)[:, None]
    rows = (coarse_mcd[np.clip(y0, 0, h - 1)] * (1 - ty) + coarse_mcd[np.clip(y0 + 1, 0, h - 1)] * ty)
    fx = (np.arange(FACTOR * w) + 0.5) / FACTOR - 0.5
    x0 = np.floor(fx).astype(int)
    tx = fx - x0
    return rows[:, x0 % w] * (1 - tx) + rows[:, (x0 + 1) % w] * tx


def main() -> int:
    if not SRC.exists():
        print(f"Missing {SRC.relative_to(ROOT)}: see the docstring.")
        return 1
    measure = "--measure" in sys.argv
    atlas = Atlas()
    out_w, out_h = atlas.out_w, atlas.out_h

    # Pass 1: the coarse cells.
    grid = np.zeros((out_h, out_w), dtype=np.uint8)
    for ty in range(atlas.tiles_down):
        band = atlas.band(ty)
        blocks = band.reshape(BAND_ROWS, FACTOR, out_w, FACTOR).mean(axis=(1, 3))
        grid[ty * BAND_ROWS:(ty + 1) * BAND_ROWS] = quantize(blocks)
        if ty % 20 == 0:
            print(f"  coarse: tile row {ty + 1}/{atlas.tiles_down}", flush=True)
    coarse_mcd = dequantize(grid)

    coarse_bands = []
    for r0 in range(0, out_h, BAND_ROWS):
        rows = grid[r0:r0 + BAND_ROWS]
        filtered = rows.copy()
        filtered[:, 1:] = (rows[:, 1:].astype(np.int16) - rows[:, :-1].astype(np.int16)).astype(np.uint8)
        coarse_bands.append(zlib.compress(filtered.tobytes(), 9))
    coarse_size = sum(len(b) for b in coarse_bands)

    # Pass 2: the detail, where the coarse cells would get the sky wrong.
    mags = MEASURE_MAGS if measure else (DETAIL_MAG,)
    detail_bands = {m: [] for m in mags}
    refined = {m: 0 for m in mags}
    for ty in range(atlas.tiles_down):
        r0 = ty * BAND_ROWS
        q_fine = quantize(atlas.band(ty))
        fine_mcd = dequantize(q_fine)
        error = np.abs(2.5 * np.log10((NATURAL_MCD + fine_mcd) / (NATURAL_MCD + blend_coarse(coarse_mcd, r0))))
        worst = error.reshape(BAND_ROWS, FACTOR, out_w, FACTOR).max(axis=(1, 3))
        cells = q_fine.reshape(BAND_ROWS, FACTOR, out_w, FACTOR).transpose(0, 2, 1, 3)  # (row, col, 4, 4)
        base = grid[r0:r0 + BAND_ROWS]
        for m in mags:
            mask = worst > m
            refined[m] += int(mask.sum())
            bitmap = np.packbits(mask, axis=1, bitorder="little")
            detail = (cells[mask].astype(np.int16) - base[mask][:, None, None]).astype(np.uint8)
            detail_bands[m].append(zlib.compress(bitmap.tobytes() + detail.tobytes(), 9))
        if ty % 20 == 0:
            print(f"  detail: tile row {ty + 1}/{atlas.tiles_down}", flush=True)

    if measure:
        print(f"Coarse 2' cells: {coarse_size / 1e6:.2f} MB")
        for m in mags:
            size = sum(len(b) for b in detail_bands[m])
            print(f"  detail where off by > {m:.2f} mag: {refined[m] / grid.size:.2%} of blocks, "
                  f"+{size / 1e6:.2f} MB, total {(coarse_size + size) / 1e6:.2f} MB")
        return 0

    bands = coarse_bands + detail_bands[DETAIL_MAG]
    header = b"OGSKYGLW" + struct.pack("<iiii", 2, out_w, out_h, BAND_ROWS)
    header += struct.pack("<ddddd", atlas.west, atlas.north, atlas.cell * FACTOR, FLOOR, STEPS_PER_DECADE)
    header += struct.pack("<ii", len(coarse_bands), FACTOR)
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
    print(f"Wrote {OUT.relative_to(ROOT)}: {out_w} x {out_h} cells of {atlas.cell * FACTOR * 60:.2f}', "
          f"30\" detail in {refined[DETAIL_MAG] / grid.size:.1%} of them, {pos / 1e6:.1f} MB, "
          f"brightest {atlas.peak:.1f} mcd/m².")
    return 0


if __name__ == "__main__":
    sys.exit(main())
