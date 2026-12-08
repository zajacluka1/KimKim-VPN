"""Stage-1 spike: multi-sample config generation.

For each unique scheme/transport/security format, picks up to N random links
from the decoded fixtures and generates one proxy-mode config per link, so the
connectivity test can measure a per-format success rate instead of a single
server's fate.
"""
import collections
import json
import pathlib
import random

from analyze_subs import link_features
from link2singbox import PARSERS, build_config

SAMPLES_PER_FORMAT = 5
random.seed(42)

ROOT = pathlib.Path(__file__).parent
OUT = ROOT / "configs-multi"
OUT.mkdir(exist_ok=True)

groups: dict[tuple, list[tuple[str, str]]] = collections.defaultdict(list)
for path in sorted((ROOT / "fixtures" / "decoded").glob("*.txt")):
    for line in path.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line:
            continue
        feat = link_features(line)
        if feat["scheme"] not in PARSERS:
            continue
        groups[(feat["scheme"], feat["transport"], feat["security"])].append((path.stem, line))


manifest = []
for (scheme, transport, security), items in sorted(groups.items()):
    for i, (cc, link) in enumerate(random.sample(items, min(SAMPLES_PER_FORMAT, len(items)))):
        outbound = PARSERS[scheme](link)
        outbound["tag"] = "proxy"
        name = f"{scheme}-{transport}-{security}-{cc}-{i}.json"
        (OUT / name).write_text(json.dumps(build_config(outbound), indent=2), encoding="utf-8")
        manifest.append({"format": f"{scheme}:{transport}:{security}", "country": cc, "file": name})

(ROOT / "configs-multi-manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
print(f"generated {len(manifest)} configs across {len(groups)} formats")
