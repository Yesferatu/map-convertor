"""Scan one UT installation and process selected data, one package at a time."""
from collections import Counter
from datetime import datetime
from pathlib import Path
import json
import math
import tempfile
import shutil
from . import assets, convert_file, convert, _safe_name, map_key


CATEGORIES = {
    "maps":"Maps", "weapons":"Weapons", "pickups":"All Pickups",
    "sound":"Sound", "enemies":"Enemy Models", "players":"Player Models",
    "ui":"UI Graphics", "textures":"Textures", "music":"Music", "other":"Other Models"
}
TYPES = {".unr":"Maps",".u":"System",".utx":"Textures",".uax":"Sounds",".umx":"Music"}


def scan(root):
    root = Path(root).resolve()
    if not root.is_dir():
        raise ValueError("Choose the Unreal Tournament installation folder.")
    folders = {p.name.lower():p for p in root.iterdir() if p.is_dir()}
    paths = []
    for ext,folder in TYPES.items():
        directory = folders.get(folder.lower())
        if directory is None:
            continue
        for path in directory.rglob("*"):
            if path.suffix.lower()!=ext or not path.is_file() or root not in path.resolve().parents:
                continue
            paths.append(path)
    if not paths:
        raise ValueError("No UT99 packages found. Choose the parent of Maps, System and Textures.")
    return sorted(paths,key=lambda p:str(p).casefold())


def tasks(paths, selected):
    files = []
    for path in paths:
        ext = path.suffix.lower()
        if ((ext in (".u",".unr") and selected & assets.OPTIONS)
            or (ext==".utx" and (selected & {"ui","textures"} or
                ("skin" in path.stem.casefold() and selected & {"players","enemies"})))
            or (ext==".uax" and "sound" in selected)
            or (ext==".umx" and "music" in selected)):
            files.append(("Library",path))
    if "maps" in selected:
        files.extend(("Maps",p) for p in paths if p.suffix.lower()==".unr")
    return files


def extract(root, output, options, scale=convert.DEFAULT_UU_PER_METRE, unity=True,
            map_textures=True, progress=None, cancel=None, vrchat_conversion=False, common=True, only_map=None):
    root, output = Path(root).resolve(), Path(output).resolve()
    selected = set(options)
    if "pickups" in selected:
        selected.add("weapons")
    if not selected or selected-set(CATEGORIES):
        raise ValueError("Choose at least one extraction category.")
    if not math.isfinite(scale) or scale<=0:
        raise ValueError("Scale must be positive and finite.")
    if output==root or root in output.parents:
        raise ValueError("Choose an output folder outside the game installation.")
    paths = scan(root)
    if only_map:
        paths = [p for p in paths if p.suffix.lower() != ".unr" or p.stem.casefold() == only_map.casefold()]
        if not any(p.suffix.lower() == ".unr" for p in paths):
            raise ValueError("Map not found: " + only_map)
    jobs = tasks(paths,selected)
    if not jobs:
        raise ValueError("No files matched the selected categories.")
    output.mkdir(exist_ok=True,parents=True)
    run = Path(tempfile.mkdtemp(prefix=datetime.now().strftime("UT99-%Y%m%d-%H%M%S-"),dir=output))
    from .common import SharedBatch
    shared = SharedBatch(run,unity) if common and "maps" in selected else None
    rows = []
    totals = Counter()
    statuses = Counter()
    report = dict(categories=[CATEGORIES[k] for k in CATEGORIES if k in selected],total=len(jobs),
                  status="Running",files=rows,counts=totals,results=statuses)
    report["vrchat_conversion"] = bool(vrchat_conversion and "maps" in selected)
    report["source_counts"] = dict(Counter(TYPES[p.suffix.lower()] for p in paths))
    if "maps" in selected and not any(p.suffix.lower()==".unr" for p in paths):
        report["warning"] = "No UNR files in Maps"
    scripts = sorted({str(p.parent) for p in paths if p.suffix.lower()==".u"})
    folders = sorted({str(p.parent) for p in paths if p.suffix.lower() in (".u",".utx")})
    sounds = sorted({str(p.parent) for p in paths if p.suffix.lower() in (".uax",".umx",".u")})
    models = selected & assets.MODEL_OPTIONS
    used = set()
    def save():
        temp = run/"report.tmp"
        temp.write_text(json.dumps(report,indent=2),encoding="utf-8")
        temp.replace(run/"report.json")
    save()
    for i,(task,path) in enumerate(jobs):
        if cancel and cancel.is_set():
            break
        if progress:
            progress(i,len(jobs),f"{task}   {path.name}")
        target = run/task
        if task=="Library":
            target = target/TYPES[path.suffix.lower()]
        stem = map_key(path.stem) if task == "Maps" else _safe_name(path.stem)
        dest = target/stem
        number = 1
        while str(dest).casefold() in used:
            number += 1
            dest = target/(stem+"_"+str(number))
        used.add(str(dest).casefold())
        row = {"source":path.relative_to(root).as_posix(),"task":task,"status":"ok"}
        try:
            if task=="Library":
                options = selected & assets.OPTIONS
                if (path.suffix.lower()==".utx" and "skin" in path.stem.casefold()
                        and options & {"players","enemies"}):
                    options = options | {"textures"}
                catalog = assets.export(path,dest,options,scale,quiet=True)
                counts = catalog["counts"]
                if not counts and not catalog["skipped"] and not catalog["inventory"] and not catalog["characters"]:
                    (dest/"catalog.json").unlink()
                    dest.rmdir()
                    row["status"]="no matching assets"
                if catalog["skipped"]:
                    row["status"]="review"
                    row["skipped"]=catalog["skipped"]
                for key in ("inventory","characters"):
                    if catalog[key]:
                        row[key]=len([v for v in catalog[key] if v["mesh"]])
            else:
                scene = convert_file(str(path),str(dest),uu_per_metre=scale,unity_package=unity and not shared,
                    with_textures=map_textures,texture_dirs=folders,with_meshes=bool(models),
                    script_dirs=scripts,with_sounds="sound" in selected or "music" in selected,
                    sound_dirs=sounds,model_categories=models, audio_categories=selected,
                    vrchat_conversion=vrchat_conversion)
                meta = scene["meta"]
                counts = {"Maps":1}
                row["geometry_source"]=meta["geometry_source"]
                row["map_details"]=meta["counts"]
                if "vrchat" in meta:
                    row["vrchat"] = meta["vrchat"]
                if scene.get("unity_package"):
                    row["unity_package"] = scene["unity_package"]
                for key in ("warnings","textures_missing","sounds_missing","missing_pickup_classes"):
                    if key=="missing_pickup_classes" and not {"weapons","pickups"} <= selected:
                        row["marker_only_classes"]=meta.get(key,[])
                        continue
                    if meta.get(key):
                        row[key]=meta[key]
                        row["status"]="review"
            if shared and dest.exists() and row["status"]!="no matching assets":
                new_dest = shared.add(dest,row)
                shutil.rmtree(dest)
                dest = new_dest
            row["counts"]=counts
            totals.update(counts)
        except Exception as exc:
            row.update(status="failed",error=f"{type(exc).__name__} {exc}")
        if dest.exists():
            row["output"]=dest.relative_to(run).as_posix()
        rows.append(row)
        statuses[row["status"]]+=1
        save()
        if progress:
            detail = row.get("error") or "  ".join(f"{k} {v}" for k,v in row.get("counts",{}).items())
            progress(i+1,len(jobs),f"{path.name}   {row['status']}   {detail}")
    if shared:
        if progress:
            progress(len(rows),len(jobs),"Writing Common library and checking map references...")
        report["common"]=shared.finish()
    report["status"] = "Cancelled" if len(rows)<len(jobs) else "Finished"
    save()
    return str(run), report
