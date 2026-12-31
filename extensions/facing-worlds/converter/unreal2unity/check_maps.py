"""Batch check .unr files and optionally keep each conversion."""
import argparse
import json
from pathlib import Path
import tempfile
from . import convert_file, _safe_name


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("maps", type=Path, nargs="?")
    parser.add_argument("-o", "--out", type=Path)
    parser.add_argument("--keep", action="store_true", help="Keep converted maps and Unity packages")
    args = parser.parse_args()
    if not args.maps or not args.out:
        from tkinter import Tk, filedialog
        Tk().withdraw()
        for attr, label in (("maps","Select UT Maps folder"),("out","Select report destination")):
            if not getattr(args,attr):
                folder = filedialog.askdirectory(title=label)
                if not folder:
                    return 0
                setattr(args,attr,Path(folder))
    paths = sorted(p for p in args.maps.iterdir() if p.is_file() and p.suffix.lower()==".unr")
    if not paths:
        parser.error("No UNR maps found")
    args.out.mkdir(parents=True, exist_ok=True)
    run = Path(tempfile.mkdtemp(prefix="MapCheck-",dir=args.out))
    print("Report folder",run,flush=True)
    failures = 0
    rows = []
    for i,path in enumerate(paths,1):
        row = {"map":path.name}
        try:
            with tempfile.TemporaryDirectory() as scratch:
                dest = run / f"{i:04d}-{_safe_name(path.stem)}" if args.keep else scratch
                result = convert_file(str(path),str(dest),unity_package=args.keep)
                meta = result["meta"]
                row.update({k:meta[k] for k in ("geometry_source","counts","textures_missing",
                           "sounds_missing","missing_pickup_classes","warnings") if k in meta})
                row["status"] = "review" if (meta["geometry_source"]!="BSP" or meta["warnings"]
                    or meta.get("textures_missing") or meta.get("sounds_missing")) else "converted"
        except Exception as error:
            failures += 1
            row.update(status="failed",error=f"{type(error).__name__} {error}")
        rows.append(row)
        print(f"{i}/{len(paths)}",path.name,row["status"],row.get("error",""),flush=True)
        (run/"report.json").write_text(json.dumps(rows,indent=2),encoding="utf-8")
    print("Failures",failures,"Review",sum(r["status"]=="review" for r in rows))
    return int(bool(failures))


if __name__ == "__main__":
    raise SystemExit(main())
