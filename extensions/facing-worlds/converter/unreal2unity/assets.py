"""Export the contents of a local Unreal package without running any UnrealScript."""
import argparse
import json
import re
from collections import Counter
from pathlib import Path
from . import classes, convert, emit, mesh, sound, texture


def safe(name):
    part = re.sub(r'[^A-Za-z0-9_()+ @-]', '_', name).strip() or 'Unnamed'
    return '_' + part if re.fullmatch(r'CON|PRN|AUX|NUL|COM\d|LPT\d', part, re.I) else part


def groups(pkg, e):
    names = []
    ref = e["outer"]
    while 0 < ref <= len(pkg.exports) and len(names) < 16:
        names.append(safe(pkg.object_name(ref)))
        ref = pkg.exports[ref-1]["outer"]
    return names[::-1]


MODEL_OPTIONS = {"weapons","pickups","enemies","players","other"}
OPTIONS = MODEL_OPTIONS | {"sound","music","ui","textures"}


def export(path, root, options=None, scale=convert.DEFAULT_UU_PER_METRE, quiet=False, progress=None):
    selected = set(OPTIONS if options is None else options)
    if "pickups" in selected:
        selected.add("weapons")
    pkg = texture.open_package(str(path))
    root = Path(root)
    root.mkdir(parents=True, exist_ok=False)
    inventory = classes.inventory_types([pkg]) if selected & MODEL_OPTIONS else {}
    characters = classes.character_types([pkg]) if selected & MODEL_OPTIONS else {}
    kinds = {name:"weapons" if kind=="weapon" else "pickups" for name,kind in inventory.items()}
    kinds.update(characters)
    mapping = classes.find_actor_meshes([pkg], set(kinds)) if kinds else {}
    roles = {}
    for name,info in mapping.items():
        for model in [info["mesh"],*info.get("views",{}).values()]:
            roles.setdefault(model.lower(),set()).add(kinds[name])
    wanted = {pkg.name(e["name"]) for e in pkg.exports if pkg.class_name(e) in mesh.MESH_CLASSES
              and roles.get(pkg.name(e["name"]).lower(),{"other"}) & selected}
    models = mesh.load_meshes(pkg,wanted) if wanted else {}
    mesh.bind_skins(mapping, models, [pkg])
    skins = {skin.lower() for model in models.values() for skin in mesh.skin_names(model)}
    index = {"package": path.name, "inventory": [], "characters": [], "files": [], "skipped": [],
             "units_per_metre":scale, "selection":sorted(selected)}
    for name,role in sorted(characters.items()):
        if role in selected:
            info = mapping.get(name,{})
            index["characters"].append({"class":name,"category":role,"mesh":info.get("mesh"),
                                         "views":info.get("views",{})})
    targets = set()

    def target(folder, name, suffix):
        stem = folder / safe(name)
        filename = stem.with_suffix(suffix)
        n = 1
        while str(filename).lower() in targets:
            n += 1
            filename = stem.with_name(stem.name + '_' + str(n)).with_suffix(suffix)
        targets.add(str(filename).lower())
        filename.parent.mkdir(exist_ok=True, parents=True)
        index["files"].append(filename.relative_to(root).as_posix())
        return filename

    for name, kind in sorted(inventory.items()):
        if kinds[name] not in selected:
            continue
        info = mapping.get(name, {})
        model = models.get(info.get("mesh"))
        index["inventory"].append({"class": name, "category": kind,
            "mesh": model.name if model and model.faces else None,
            "views":info.get("views",{}), "draw_scale": info.get("draw_scale"), "skin": info.get("skin")})
    images = {}
    for number,e in enumerate(pkg.exports,1):
        if progress and (number%100==0 or number==len(pkg.exports)):
            progress('Checking package entries',number,len(pkg.exports))
        cls, name = pkg.class_name(e), pkg.name(e["name"])
        if cls not in ("Texture", "Sound", "Music", "FireTexture", "WaveTexture"):
            continue
        group = groups(pkg, e)
        if cls.endswith("Texture"):
            ui = (any(g.lower() in {"icons","facepanel","teamsymbols","ammocount","hud","menu"}
                      or "font" in g.lower() for g in group)
                  or path.stem.lower().startswith(("uwindow","utmenu","umenu","utbrowser"))
                  or name.lower().startswith(("hud","crosshair","icon","menu")))
            if ("ui" if ui else "textures") not in selected and name.lower() not in skins:
                continue
            tex = texture.load_textures(pkg, single=e).get(name)
            if tex:
                folder = "Simulated" if tex.approximate else "UI" if ui else "Textures"
                dest = target(root.joinpath(folder, *group), name, ".png")
                texture.write_png(str(dest), tex.width, tex.height, tex.rgba)
                images.setdefault(name.lower(), dest)
                continue
        else:
            if ("sound" if cls=="Sound" else "music") not in selected:
                continue
            clip = sound._read_sound(pkg, e)
            if clip:
                ext, data = clip
                target(root.joinpath("Audio", *group), name, "."+safe(ext)).write_bytes(data)
                continue
        index["skipped"].append([cls, name])
    used = set()
    unresolved = wanted - models.keys()
    for e in pkg.exports:
        if pkg.class_name(e) in mesh.MESH_CLASSES and pkg.name(e["name"]) in unresolved:
            index["skipped"].append(["Unsupported mesh",pkg.name(e["name"])])
    for number,(name,model) in enumerate(sorted(models.items()),1):
        if progress and (number%10==0 or number==len(models)):
            progress('Writing model files',number,len(models))
        if not model.faces:
            index["skipped"].append(["Empty mesh", name])
            continue
        obj = emit.build_mesh_obj(model, convert.Space(scale), name=name)
        target(root/"Models", name, ".obj").write_text("mtllib models.mtl\n"+obj, encoding="utf-8")
        used.update(mesh.skin_names(model))
    if any(f.startswith("Models/") for f in index["files"]):
        materials = ["newmtl untextured","Kd 1 1 1"]
        for name in sorted(used):
            materials.extend(["", "newmtl "+name, "Kd 1 1 1"])
            file = images.get(name.lower())
            if file:
                materials.append("map_Kd ../"+file.relative_to(root).as_posix())
            else:
                index["skipped"].append(["Unresolved skin", name])
        (root/"Models/models.mtl").write_text("\n".join(materials)+"\n", encoding="utf-8")
    deps = Counter((pkg.root_package(-i-1),pkg.name(e["class_name"]))
                   for i,e in enumerate(pkg.imports)
                   if pkg.name(e["class_name"]) in ("Texture","Sound","Music","Mesh","LodMesh"))
    index["external_references"] = [{"package": k[0], "type": k[1], "count": n} for k,n in deps.items()]
    index["counts"] = dict(Counter(f.split('/')[0] for f in index["files"]))
    (root/"catalog.json").write_text(json.dumps(index,indent=2),encoding="utf-8")
    if not quiet:
        print(path.name, index["counts"], "See catalog.json for skipped assets and external packages.")
    return index


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('files', nargs='*', type=Path)
    parser.add_argument('-o', '--out', type=Path)
    args = parser.parse_args()
    if not args.files or not args.out:
        from tkinter import Tk, filedialog
        Tk().withdraw()
        if not args.files:
            args.files = [Path(p) for p in filedialog.askopenfilenames(title="Choose Unreal packages",
                          filetypes=[("Unreal packages","*.u *.utx *.uax *.umx *.unr")])]
        if not args.files:
            return
        if not args.out:
            choice = filedialog.askdirectory(title="Choose output parent folder")
            if not choice:
                return
            args.out = Path(choice)
    failures = 0
    for path in args.files:
        try:
            export(path, args.out/safe(path.stem))
        except Exception as error:
            failures += 1
            print(path, "FAILED", error)
    return int(bool(failures))


if __name__ == "__main__":
    raise SystemExit(main())
