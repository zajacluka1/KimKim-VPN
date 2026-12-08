"""Stage-1 spike: convert v2nodes share links into sing-box proxy-mode configs.

Reads spike/samples.json (one sample link per unique scheme/transport/security
combo), converts each link to a sing-box outbound, and writes a runnable
proxy-mode config (mixed inbound on 127.0.0.1:23334) per format into
spike/configs/. This script is the seed of the future C# ConfigurationParsing
layer - field mapping intentionally mirrors sing-box 1.14 outbound schema.
"""
import base64
import json
import pathlib
import urllib.parse

ROOT = pathlib.Path(__file__).parent
CONFIGS = ROOT / "configs"
CONFIGS.mkdir(exist_ok=True)

PROXY_PORT = 23334


def b64pad(s: str) -> str:
    return s + "=" * (-len(s) % 4)


def ws_transport(path: str | None, host: str | None) -> dict:
    ws: dict = {"type": "ws"}
    if path:
        ws["path"] = path
    if host:
        ws["headers"] = {"Host": host}
    return ws


def tls_block(link_tls: str, host: str, params: dict) -> dict | None:
    if link_tls not in ("tls", "reality"):
        return None
    tls: dict = {"enabled": True}
    sni = params.get("sni") or host
    if sni:
        tls["server_name"] = sni
    if params.get("alpn"):
        tls["alpn"] = [a.strip() for a in params["alpn"].split(",") if a.strip()]
    if params.get("fp"):
        tls["utls"] = {"enabled": True, "fingerprint": params["fp"]}
    if link_tls == "reality":
        reality: dict = {"enabled": True}
        if params.get("pbk"):
            reality["public_key"] = params["pbk"]
        if params.get("sid"):
            reality["short_id"] = params["sid"]
        tls["reality"] = reality
    return tls


def parse_ss(link: str) -> dict:
    parsed = urllib.parse.urlsplit(link)
    userinfo = urllib.parse.unquote(parsed.username or "")
    try:
        method, password = userinfo.split(":", 1)
    except ValueError:
        decoded = base64.b64decode(b64pad(userinfo)).decode("utf-8")
        method, password = decoded.split(":", 1)
    return {
        "type": "shadowsocks",
        "server": parsed.hostname,
        "server_port": parsed.port,
        "method": method,
        "password": password,
    }


def parse_vmess(link: str) -> dict:
    parsed = urllib.parse.urlsplit(link)
    obj = json.loads(base64.b64decode(b64pad(parsed.netloc)).decode("utf-8"))
    out: dict = {
        "type": "vmess",
        "server": obj.get("add"),
        "server_port": int(obj.get("port")),
        "uuid": obj.get("id"),
        "security": obj.get("scy") or "auto",
    }
    try:
        out["alter_id"] = int(obj.get("aid") or 0)
    except (TypeError, ValueError):
        out["alter_id"] = 0
    net = (obj.get("net") or "tcp").lower()
    if net == "ws":
        out["transport"] = ws_transport(obj.get("path"), obj.get("host"))
    elif net == "grpc":
        out["transport"] = {"type": "grpc", "service_name": obj.get("path") or ""}
    # net == "tcp" -> no transport block
    tls = obj.get("tls") or ""
    if tls == "tls":
        block = {"enabled": True}
        if obj.get("sni"):
            block["server_name"] = obj["sni"]
        if obj.get("alpn"):
            block["alpn"] = [a for a in obj["alpn"].split(",") if a]
        if obj.get("fp"):
            block["utls"] = {"enabled": True, "fingerprint": obj["fp"]}
        out["tls"] = block
    return out


def parse_vless(link: str) -> dict:
    parsed = urllib.parse.urlsplit(link)
    params = {k: v[0] for k, v in urllib.parse.parse_qs(parsed.query).items()}
    out: dict = {
        "type": "vless",
        "server": parsed.hostname,
        "server_port": parsed.port,
        "uuid": parsed.username,
    }
    if params.get("flow"):
        out["flow"] = params["flow"]
    ttype = (params.get("type") or "tcp").lower()
    if ttype == "ws":
        out["transport"] = ws_transport(params.get("path"), params.get("host"))
    elif ttype == "grpc":
        out["transport"] = {"type": "grpc", "service_name": params.get("serviceName") or ""}
    security = (params.get("security") or "none").lower()
    tls = tls_block(security, parsed.hostname or "", params)
    if tls:
        out["tls"] = tls
    return out


def parse_trojan(link: str) -> dict:
    parsed = urllib.parse.urlsplit(link)
    params = {k: v[0] for k, v in urllib.parse.parse_qs(parsed.query).items()}
    out: dict = {
        "type": "trojan",
        "server": parsed.hostname,
        "server_port": parsed.port,
        "password": urllib.parse.unquote(parsed.username or ""),
    }
    ttype = (params.get("type") or "tcp").lower()
    if ttype == "ws":
        out["transport"] = ws_transport(params.get("path"), params.get("host"))
    security = (params.get("security") or "tls").lower()  # trojan is TLS-wrapped by design
    tls = tls_block(security, parsed.hostname or "", params)
    if tls:
        out["tls"] = tls
    return out


PARSERS = {
    "ss": parse_ss,
    "vmess": parse_vmess,
    "vless": parse_vless,
    "trojan": parse_trojan,
}


def build_config(outbound: dict) -> dict:
    return {
        "log": {"level": "warn", "timestamp": True},
        "inbounds": [
            {"type": "mixed", "tag": "in", "listen": "127.0.0.1", "listen_port": PROXY_PORT}
        ],
        "outbounds": [outbound, {"type": "direct", "tag": "direct"}],
        "route": {"final": outbound.get("tag") or "proxy"},
    }


def main() -> None:
    samples = json.loads((ROOT / "samples.json").read_text(encoding="utf-8"))
    manifest = []
    for fmt_key, entry in sorted(samples.items()):
        link = entry["link"]
        scheme = urllib.parse.urlsplit(link).scheme
        parser = PARSERS.get(scheme)
        if not parser:
            print(f"SKIP {fmt_key}: no parser for {scheme}")
            continue
        outbound = parser(link)
        outbound["tag"] = "proxy"
        config = build_config(outbound)
        safe_name = fmt_key.replace(":", "-")
        path = CONFIGS / f"{safe_name}.json"
        path.write_text(json.dumps(config, indent=2, ensure_ascii=False), encoding="utf-8")
        manifest.append({"format": fmt_key, "country": entry["country"], "config": str(path.name)})
        print(f"OK   {fmt_key:28s} -> {path.name}")
    (ROOT / "configs-manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
