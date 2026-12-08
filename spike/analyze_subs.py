"""Stage-1 spike: decode v2nodes subscriptions and inventory link formats.

Reads spike/fixtures/sub-*.txt (raw subscription bodies), base64-decodes them,
writes decoded share-link lists to spike/fixtures/decoded/, and prints a
format inventory: scheme x transport x security, per country and total.
"""
import base64
import collections
import json
import pathlib
import re
import urllib.parse

FIXTURES = pathlib.Path(__file__).parent / "fixtures"
DECODED = FIXTURES / "decoded"
DECODED.mkdir(parents=True, exist_ok=True)

SCHEME_RE = re.compile(r"^([a-z0-9]+)://", re.IGNORECASE)


def try_decode(text: str) -> tuple[str, str]:
    """Return (mode, decoded_text) where mode is 'plain' or 'base64'."""
    stripped = "".join(text.split())
    if "://" in text.splitlines()[0] if text.strip() else False:
        return "plain", text
    # v2ray-style subscription: whole body is base64 (possibly url-safe) of a
    # newline-separated list of share links
    padded = stripped + "=" * (-len(stripped) % 4)
    for decoder in (base64.urlsafe_b64decode, base64.b64decode):
        try:
            decoded = decoder(padded.encode("ascii")).decode("utf-8")
            if "://" in decoded:
                return "base64", decoded
        except (ValueError, UnicodeDecodeError):
            continue
    return "plain", text


def link_features(link: str) -> dict:
    parsed = urllib.parse.urlsplit(link)
    scheme = parsed.scheme.lower()
    query = urllib.parse.parse_qs(parsed.query)
    if scheme in ("vmess",):
        # vmess://<base64 JSON>
        try:
            raw = base64.b64decode(parsed.netloc + "=" * (-len(parsed.netloc) % 4)).decode("utf-8")
            obj = json.loads(raw)
            return {
                "scheme": scheme,
                "transport": str(obj.get("net", "")).lower() or "tcp",
                "security": str(obj.get("tls", "")).lower() or "none",
                "host": obj.get("add", ""),
                "port": str(obj.get("port", "")),
                "extra": "path=" + str(obj.get("path", "")) if obj.get("path") else "",
            }
        except Exception as exc:  # noqa: BLE001 - spike code, report and move on
            return {"scheme": scheme, "transport": "?", "security": "?", "host": "", "port": "", "extra": f"parse-error:{type(exc).__name__}"}
    transport = query.get("type", ["tcp"])[0].lower()
    security = query.get("security", ["none"])[0].lower()
    extras = []
    for marker in ("path", "serviceName", "headerType", "flow", "fp", "pbk", "sid", "sni"):
        if marker in query:
            extras.append(marker)
    return {
        "scheme": scheme,
        "transport": transport,
        "security": security,
        "host": parsed.hostname or "",
        "port": str(parsed.port or ""),
        "extra": ",".join(extras),
    }


def main() -> None:
    per_country = {}
    combined = collections.Counter()
    samples = {}
    duplicates = collections.Counter()

    for path in sorted(FIXTURES.glob("sub-*.txt")):
        cc = path.stem.removeprefix("sub-")
        raw = path.read_text(encoding="utf-8", errors="replace")
        mode, decoded = try_decode(raw)
        (DECODED / f"{cc}.txt").write_text(decoded, encoding="utf-8")

        links = [ln.strip() for ln in decoded.splitlines() if ln.strip()]
        counts = collections.Counter()
        for link in links:
            if not SCHEME_RE.match(link):
                counts[("<invalid>", "", "")] += 1
                continue
            feat = link_features(link)
            key = (feat["scheme"], feat["transport"], feat["security"])
            counts[key] += 1
            combined[key] += 1
            duplicates[link] += 1
            samples.setdefault(key, (cc, link))
        per_country[cc] = {"mode": mode, "total": len(links), "counts": counts}

    print("=== per country ===")
    for cc, info in per_country.items():
        print(f"[{cc}] mode={info['mode']} links={info['total']}")
        for (scheme, transport, security), n in sorted(info["counts"].items()):
            print(f"    {scheme:10s} {transport:8s} {security:8s} x{n}")

    print("\n=== combined (scheme / transport / security) ===")
    for (scheme, transport, security), n in sorted(combined.items(), key=lambda kv: -kv[1]):
        print(f"{scheme:10s} {transport:8s} {security:8s} x{n}")

    dup_total = sum(n - 1 for n in duplicates.values() if n > 1)
    print(f"\nduplicate links across all files: {dup_total}")

    print("\n=== one sample per unique format ===")
    out = pathlib.Path(__file__).parent / "samples.json"
    payload = {
        ":".join(key): {"country": cc, "link": link} for key, (cc, link) in sorted(samples.items())
    }
    out.write_text(json.dumps(payload, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"written: {out}")


if __name__ == "__main__":
    main()
