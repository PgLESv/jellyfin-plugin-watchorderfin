"""Prepends a release to manifest.json: add_manifest_version.py <version> <targetAbi> <sourceUrl> <md5> <changelog>."""
import json
import sys
from datetime import datetime, timezone

version, target_abi, source_url, checksum, changelog = sys.argv[1:6]
with open("manifest.json", encoding="utf-8") as f:
    manifest = json.load(f)

versions = [v for v in manifest[0]["versions"] if v["version"] != version]  # re-running a tag replaces it
versions.insert(0, {
    "version": version,
    "changelog": changelog,
    "targetAbi": target_abi,
    "sourceUrl": source_url,
    "checksum": checksum,
    "timestamp": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
})
manifest[0]["versions"] = versions

with open("manifest.json", "w", encoding="utf-8") as f:
    json.dump(manifest, f, indent=2, ensure_ascii=False)
    f.write("\n")
