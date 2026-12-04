"""Writes manifest.json for a release: its version and each server download's platform, size and SHA-256.

release.yml signs it (manifest.sig) with the update signing key; the server checks that signature
before it installs an update (src/OpenGoTo.Server/UpdateInstaller.cs).

    python tools/update-manifest.py dist 0.2.0
"""
import hashlib
import json
import os
import re
import sys


def main() -> None:
    folder, version = sys.argv[1], sys.argv[2].lstrip("v")
    if not re.fullmatch(r"\d+(\.\d+){1,3}", version):
        sys.exit(f"Not a release version: {version}")
    files = []
    for name in sorted(os.listdir(folder)):
        m = re.fullmatch(r"opengoto-server-(.+?)\.(zip|tar\.gz)", name)
        if not m:
            continue
        with open(os.path.join(folder, name), "rb") as f:
            data = f.read()
        files.append({"name": name, "rid": m.group(1), "size": len(data), "sha256": hashlib.sha256(data).hexdigest()})
    if not files:
        sys.exit(f"No server downloads in {folder}")
    manifest = {"product": "opengoto-server", "version": version, "files": files}
    with open(os.path.join(folder, "manifest.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(manifest, f, indent=2)
        f.write("\n")
    print(f"manifest.json: {version}, {len(files)} downloads")


if __name__ == "__main__":
    main()
