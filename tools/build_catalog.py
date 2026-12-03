"""Builds src/OpenGoTo.Core/Data/catalog.csv from the raw catalog downloads.

Inputs (data/raw):
  NGC.csv, addendum.csv  - OpenNGC (https://github.com/mattiaverga/OpenNGC), CC-BY-SA-4.0
  bsc5.tsv               - Yale Bright Star Catalogue 5th ed. (VizieR V/50)

Output columns (semicolon separated, J2000 coordinates):
  Id;Name;Kind;RaHours;DecDeg;Mag;Const;Aliases;SizeArcmin
Aliases is a '|' separated list of extra searchable names. SizeArcmin is the deep-sky object's
major axis (OpenNGC MajAx), empty when unknown and for stars.

Run:  python -I tools/build_catalog.py
"""
from __future__ import annotations

import csv
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
RAW = ROOT / "data" / "raw"
OUT = ROOT / "src" / "OpenGoTo.Core" / "Data" / "catalog.csv"

STAR_MAG_LIMIT = 3.5

GREEK = {
    "Alp": "α", "Bet": "β", "Gam": "γ", "Del": "δ", "Eps": "ε", "Zet": "ζ", "Eta": "η", "The": "θ",
    "Iot": "ι", "Kap": "κ", "Lam": "λ", "Mu": "μ", "Nu": "ν", "Xi": "ξ", "Omi": "ο", "Pi": "π",
    "Rho": "ρ", "Sig": "σ", "Tau": "τ", "Ups": "υ", "Phi": "φ", "Chi": "χ", "Psi": "ψ", "Ome": "ω",
}
GREEK_FULL = {
    "Alp": "alpha", "Bet": "beta", "Gam": "gamma", "Del": "delta", "Eps": "epsilon", "Zet": "zeta",
    "Eta": "eta", "The": "theta", "Iot": "iota", "Kap": "kappa", "Lam": "lambda", "Mu": "mu", "Nu": "nu",
    "Xi": "xi", "Omi": "omicron", "Pi": "pi", "Rho": "rho", "Sig": "sigma", "Tau": "tau",
    "Ups": "upsilon", "Phi": "phi", "Chi": "chi", "Psi": "psi", "Ome": "omega",
}

# Bayer designation (as normalised from the BSC "Name" column) -> proper name.
PROPER_NAMES = {
    "Alp And": "Alpheratz", "Bet Cas": "Caph", "Gam Peg": "Algenib", "Alp Cas": "Schedar",
    "Bet Cet": "Diphda", "Gam Cas": "Navi", "Bet And": "Mirach", "Alp UMi": "Polaris",
    "Alp Eri": "Achernar", "Gam1And": "Almach", "Gam And": "Almach", "Alp Ari": "Hamal",
    "Bet Ari": "Sheratan", "Alp Cet": "Menkar", "Bet Per": "Algol", "Alp Per": "Mirfak",
    "Eta Tau": "Alcyone", "Alp Tau": "Aldebaran", "Bet Ori": "Rigel", "Alp Aur": "Capella",
    "Gam Ori": "Bellatrix", "Bet Tau": "Elnath", "Del Ori": "Mintaka", "Eps Ori": "Alnilam",
    "Zet Ori": "Alnitak", "Kap Ori": "Saiph", "Alp Ori": "Betelgeuse", "Alp Col": "Phact",
    "Bet Aur": "Menkalinan", "Bet CMa": "Mirzam", "Alp Car": "Canopus", "Gam Gem": "Alhena",
    "Alp CMa": "Sirius", "Eps CMa": "Adhara", "Del CMa": "Wezen", "Eta CMa": "Aludra",
    "Alp Gem": "Castor", "Alp CMi": "Procyon", "Bet Gem": "Pollux", "Zet Pup": "Naos",
    "Eps Car": "Avior", "Lam Vel": "Suhail", "Bet Car": "Miaplacidus", "Alp Hya": "Alphard",
    "Alp Leo": "Regulus", "Gam1Leo": "Algieba", "Gam Leo": "Algieba", "Bet UMa": "Merak",
    "Alp UMa": "Dubhe", "Del Leo": "Zosma", "Bet Leo": "Denebola", "Gam UMa": "Phecda",
    "Del UMa": "Megrez", "Gam Crv": "Gienah", "Alp1Cru": "Acrux", "Alp Cru": "Acrux",
    "Gam Cru": "Gacrux", "Bet Cru": "Mimosa", "Eps UMa": "Alioth", "Alp2CVn": "Cor Caroli",
    "Alp CVn": "Cor Caroli", "Zet UMa": "Mizar", "Alp Vir": "Spica", "Eta UMa": "Alkaid",
    "Bet Cen": "Hadar", "The Cen": "Menkent", "Alp Boo": "Arcturus", "Alp1Cen": "Rigil Kentaurus",
    "Alp Cen": "Rigil Kentaurus", "Alp2Lib": "Zubenelgenubi", "Bet UMi": "Kochab",
    "Gam UMi": "Pherkad", "Bet Lib": "Zubeneschamali", "Alp CrB": "Alphecca",
    "Alp Ser": "Unukalhai", "Del Sco": "Dschubba", "Bet1Sco": "Acrab", "Bet Sco": "Acrab",
    "Alp Sco": "Antares", "Alp TrA": "Atria", "Eta Oph": "Sabik", "Bet Dra": "Rastaban",
    "Alp1Her": "Rasalgethi", "Alp Her": "Rasalgethi", "Lam Sco": "Shaula", "Alp Oph": "Rasalhague",
    "The Sco": "Sargas", "Gam Dra": "Eltanin", "Eps Sgr": "Kaus Australis", "Del Sgr": "Kaus Media",
    "Lam Sgr": "Kaus Borealis", "Alp Lyr": "Vega", "Sig Sgr": "Nunki", "Zet Sgr": "Ascella",
    "Bet1Cyg": "Albireo", "Bet Cyg": "Albireo", "Alp Aql": "Altair", "Gam Aql": "Tarazed",
    "Alp Pav": "Peacock", "Gam Cyg": "Sadr", "Alp Cyg": "Deneb", "Eps Cyg": "Aljanah",
    "Alp Cep": "Alderamin", "Eps Peg": "Enif", "Alp Gru": "Alnair", "Alp PsA": "Fomalhaut",
    "Bet Peg": "Scheat", "Alp Peg": "Markab", "Eps Boo": "Izar", "Alp Lep": "Arneb",
    "Bet Eri": "Cursa", "Bet Lyr": "Sheliak", "Gam Lyr": "Sulafat", "Alp Lyn": "Alsciaukat",
}

# OpenNGC splits Serpens into its two halves; use the IAU abbreviation for both.
CONSTELLATION_FIXES = {"Se1": "Ser", "Se2": "Ser"}

# BSC stars brighter than the limit that have no Bayer designation, so no constellation in the
# Name column. Constellations from their positions.
STAR_CONSTELLATIONS = {"3659": "Car", "3803": "Vel", "4050": "Car", "4140": "Car", "6630": "Sco"}

# HR 5958 is T Coronae Borealis, a recurrent nova: the BSC gives its 1946 outburst magnitude (2.0),
# but it normally sits near magnitude 10, so it is not a bright star.
EXCLUDED_STARS = {"5958"}

# OpenNGC type code -> app object kind.
NGC_KINDS = {
    "G": "Galaxy", "GPair": "Galaxy", "GTrpl": "Galaxy", "GGroup": "Galaxy",
    "OCl": "OpenCluster", "GCl": "GlobularCluster", "Cl+N": "ClusterNebula",
    "PN": "PlanetaryNebula", "HII": "Nebula", "EmN": "Nebula", "RfN": "Nebula", "Neb": "Nebula",
    "SNR": "SupernovaRemnant", "DrkN": "DarkNebula", "*Ass": "StarCloud",
    "*": "Star", "**": "DoubleStar", "Nova": "Star", "Other": "Other",
}


IAU_CONSTELLATIONS = set(
    "And Ant Aps Aqr Aql Ara Ari Aur Boo Cae Cam Cnc CVn CMa CMi Cap Car Cas Cen Cep Cet Cha Cir Col Com "
    "CrA CrB Crv Crt Cru Cyg Del Dor Dra Equ Eri For Gem Gru Her Hor Hya Hyi Ind Lac Leo LMi Lep Lib Lup "
    "Lyn Lyr Men Mic Mon Mus Nor Oct Oph Ori Pav Peg Per Phe Pic Psc PsA Pup Pyx Ret Sge Sgr Sco Scl Sct "
    "Ser Sex Tau Tel Tri TrA Tuc UMa UMi Vel Vir Vol Vul".split())


def sexa_to_float(text: str, sep: str) -> float:
    text = text.strip()
    sign = -1.0 if text.startswith("-") else 1.0
    parts = [float(p) for p in text.lstrip("+-").split(sep)]
    while len(parts) < 3:
        parts.append(0.0)
    return sign * (parts[0] + parts[1] / 60.0 + parts[2] / 3600.0)


def fmt(x: float, digits: int) -> str:
    return f"{x:.{digits}f}"


def read_ngc(path: pathlib.Path):
    with path.open(encoding="utf-8", newline="") as f:
        yield from csv.DictReader(f, delimiter=";")


def strip_zeros(designation: str) -> str:
    # NGC0224 -> NGC 224, IC0001 -> IC 1, NGC0224A -> NGC 224A
    m = re.fullmatch(r"(NGC|IC)0*(\d+)(.*)", designation)
    if m:
        return f"{m.group(1)} {m.group(2)}{m.group(3)}"
    return designation


def deep_sky_rows():
    rows = []
    seen_messier = set()
    for path in (RAW / "NGC.csv", RAW / "addendum.csv"):
        for r in read_ngc(path):
            kind = NGC_KINDS.get(r["Type"])
            if kind is None or not r["RA"] or not r["Dec"]:
                continue  # Dup, NonEx, or missing coordinates
            ra = sexa_to_float(r["RA"], ":")
            dec = sexa_to_float(r["Dec"], ":")
            mag_text = r["V-Mag"] or r["B-Mag"]
            mag = fmt(float(mag_text), 2) if mag_text else ""
            designation = strip_zeros(r["Name"])
            aliases = [designation]
            messier = r["M"].strip()
            if r["Name"] == "NGC5866" and not messier:
                messier = "102"  # M 102 is not flagged by OpenNGC; NGC 5866 is the usual identification
            if messier:
                mid = f"M {int(messier)}"
                if mid in seen_messier:
                    continue
                seen_messier.add(mid)
                aliases.insert(0, mid)
            for col in ("NGC", "IC"):
                for other in filter(None, (s.strip() for s in r[col].split(","))):
                    aliases.append(f"{col} {other.lstrip('0')}")
            common = [c.strip() for c in r["Common names"].split(",") if c.strip()]
            ident = aliases[0]
            name = common[0] if common else ident
            all_aliases = []
            for a in aliases + common:
                if a not in all_aliases:
                    all_aliases.append(a)
            const = CONSTELLATION_FIXES.get(r["Const"], r["Const"])
            size = fmt(float(r["MajAx"]), 2) if r["MajAx"].strip() else ""
            rows.append([ident, name, kind, fmt(ra, 6), fmt(dec, 5), mag, const, "|".join(all_aliases), size])
    return rows, seen_messier


def star_rows():
    rows = []
    used_names = set()
    lines = [l.rstrip() for l in (RAW / "bsc5.tsv").read_text(encoding="utf-8").splitlines() if l.strip() and not l.startswith("#")]
    header = lines[0].split("\t")
    def vmag_of(line: str) -> float:
        try:
            return float(dict(zip(header, line.split("\t"))).get("Vmag", ""))
        except ValueError:
            return 99.0

    # Brightest first, so the brighter component of a multiple star gets the plain proper name.
    for line in sorted(lines[3:], key=vmag_of):
        cols = dict(zip(header, line.split("\t")))
        try:
            vmag = float(cols.get("Vmag", ""))
        except ValueError:
            continue
        if vmag > STAR_MAG_LIMIT or not cols.get("RAJ2000", "").strip():
            continue
        hr = cols["HR"].strip()
        if hr in EXCLUDED_STARS:
            continue
        raw_name = cols["Name"].strip()
        bayer = re.sub(r"^\d+", "", raw_name)  # drop Flamsteed number
        const = bayer[-3:] if len(bayer) >= 3 else STAR_CONSTELLATIONS.get(hr, "")
        proper = PROPER_NAMES.get(bayer)
        m = re.match(r"([A-Z][a-z]{1,2})\s*(\d?)\s*([A-Z][A-Za-z]{2})$", bayer)
        pretty = None
        full = None
        if m and m.group(1) in GREEK:
            sup = m.group(2)
            pretty = f"{GREEK[m.group(1)]}{sup} {m.group(3)}"
            full = f"{GREEK_FULL[m.group(1)]} {m.group(3)}"
        name = proper or pretty or (raw_name if raw_name else f"HR {hr}")
        if name in used_names:  # e.g. the two components of Castor
            name = f"{name} ({pretty or 'HR ' + hr})"
        used_names.add(name)
        aliases = [f"HR {hr}"]
        for a in (pretty, full, bayer, raw_name):
            if a and a not in aliases and a != name:
                aliases.append(a)
        ra = sexa_to_float(cols["RAJ2000"], " ")
        dec = sexa_to_float(cols["DEJ2000"], " ")
        rows.append([f"HR {hr}", name, "Star", fmt(ra, 6), fmt(dec, 5), fmt(vmag, 2), const, "|".join(aliases), ""])
    rows.sort(key=lambda r: float(r[3]))
    return rows


def main() -> int:
    dso, messier = deep_sky_rows()
    stars = star_rows()
    unknown = sorted({r[6] for r in stars + dso} - IAU_CONSTELLATIONS)
    if unknown:
        print("WARNING: non-IAU constellation codes:", unknown)
    missing = sorted(set(f"M {i}" for i in range(1, 111)) - messier, key=lambda s: int(s[2:]))
    if missing:
        print("WARNING: Messier objects missing:", ", ".join(missing))
    named = sum(1 for s in stars if not s[1].startswith(("HR", *GREEK.values())))
    OUT.parent.mkdir(parents=True, exist_ok=True)
    with OUT.open("w", encoding="utf-8", newline="") as f:
        f.write("# Generated by tools/build_catalog.py. J2000 coordinates.\n")
        f.write("# Deep-sky data: OpenNGC by Mattia Verga, CC-BY-SA-4.0 (https://github.com/mattiaverga/OpenNGC)\n")
        f.write("# Star data: Yale Bright Star Catalogue, 5th rev. ed. (Hoffleit & Warren 1991), via VizieR V/50\n")
        f.write("Id;Name;Kind;RaHours;DecDeg;Mag;Const;Aliases;SizeArcmin\n")
        for row in stars + dso:
            f.write(";".join(c.replace(";", ",") for c in row) + "\n")
    print(f"Wrote {OUT.relative_to(ROOT)}: {len(stars)} stars ({named} with proper names), "
          f"{len(dso)} deep-sky objects, {len(messier)} Messier.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
