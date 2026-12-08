"""Генератор растровых флагов для WPF (build/tools/make-flags.py).

WPF не умеет SVG и рендерит эмодзи-флаги как буквы («GB»), поэтому флаги
растеризуются один раз и кладутся в src/VpnClient.App/Assets/Flags как PNG.

Источник: lipis/flag-icons, flags/4x3/*.svg (MIT). Скачанные SVG — недоверенные
данные: лежат в отдельном пустом каталоге, скрипт запускается с `python -I`
и получает пути аргументами.

  python -I make-flags.py sheet   <svg-dir> <work-dir> <codes...>   # HTML-сетка
  msedge --headless ... --screenshot=<work-dir>/sheet.png file://<work-dir>/sheet.html
  python -I make-flags.py extract <sheet.png> <out-dir> <codes...>  # PNG 96x72
"""
import sys
import pathlib

COLUMNS = 8
CELL_W = 240
CELL_H = 180
OUT_W = 96
OUT_H = 72


def sheet(svg_dir: pathlib.Path, work_dir: pathlib.Path, codes: list[str]) -> None:
    work_dir.mkdir(parents=True, exist_ok=True)
    rows = -(-len(codes) // COLUMNS)
    imgs = "\n".join(
        f'<img src="{(svg_dir / f"{code}.svg").as_uri()}">' for code in codes
    )
    html = f"""<!doctype html><html><head><meta charset="utf-8"><style>
html,body{{margin:0;padding:0;background:transparent}}
#grid{{display:grid;grid-template-columns:repeat({COLUMNS},{CELL_W}px);grid-auto-rows:{CELL_H}px}}
#grid img{{width:{CELL_W}px;height:{CELL_H}px;display:block}}
</style></head><body><div id="grid">
{imgs}
</div></body></html>"""
    (work_dir / "sheet.html").write_text(html, encoding="utf-8")
    print(f"sheet: {work_dir / 'sheet.html'}")
    print(f"window-size: {COLUMNS * CELL_W},{rows * CELL_H}")


def extract(sheet_png: pathlib.Path, out_dir: pathlib.Path, codes: list[str]) -> None:
    from PIL import Image

    out_dir.mkdir(parents=True, exist_ok=True)
    image = Image.open(sheet_png).convert("RGBA")
    expected = (COLUMNS * CELL_W, -(-len(codes) // COLUMNS) * CELL_H)
    if image.size != expected:
        raise SystemExit(f"unexpected sheet size {image.size}, expected {expected}")

    for index, code in enumerate(codes):
        col, row = index % COLUMNS, index // COLUMNS
        cell = image.crop((col * CELL_W, row * CELL_H, (col + 1) * CELL_W, (row + 1) * CELL_H))
        opaque = [px for px in cell.getdata() if px[3] > 200]
        if len(opaque) < cell.size[0] * cell.size[1] // 2:
            raise SystemExit(f"flag '{code}' looks empty: {len(opaque)} opaque px")
        if len({px[:3] for px in opaque[::97]}) < 2:
            raise SystemExit(f"flag '{code}' looks blank (single color)")
        cell.resize((OUT_W, OUT_H), Image.LANCZOS).save(out_dir / f"{code}.png", optimize=True)

    print(f"extracted {len(codes)} flags to {out_dir}")


def main(argv: list[str]) -> None:
    if len(argv) >= 4 and argv[1] in {"sheet", "extract"}:
        action, a, b, codes = argv[1], pathlib.Path(argv[2]), pathlib.Path(argv[3]), argv[4:]
        (sheet if action == "sheet" else extract)(a, b, codes)
        return
    raise SystemExit(__doc__)


if __name__ == "__main__":
    main(sys.argv)
