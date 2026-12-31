"""unreal2unity — convert old Unreal Engine maps into Unity-ready assets.

Public API::

    from unreal2unity import convert_file
    result = convert_file("MyLevel.t3d", "out/", uu_per_metre=43.33)

See :mod:`unreal2unity.cli` for the command-line entry point.
"""

from __future__ import annotations

import json
import zlib
import os
import struct
import math
from pathlib import Path
import tempfile
import shutil
from . import compiled

from . import bsp, classes, convert, emit, mesh as mesh_module, sky, sound, t3d, \
    texture, unitypackage, unr

__version__ = "0.9.0"


def read_level(input_path: str):
    """Parse a map into a :class:`~unreal2unity.t3d.Level`.

    Dispatches on *content*, not filename: any file carrying the Unreal package
    magic is read as a binary package (so a ``.ut2`` is reported as unsupported
    rather than silently parsed as empty text), everything else is treated as a
    ``.t3d`` export. Both readers produce the same ``Level`` object.

    Raises :class:`~unreal2unity.t3d.MapFormatError` if the file is neither.
    """
    with open(input_path, "rb") as fh:
        head = fh.read(4)
    if len(head) == 4 and struct.unpack("<I", head)[0] == unr.MAGIC:
        return unr.parse_file(input_path)

    level = t3d.parse_file(input_path)
    if not level.actors:
        raise t3d.MapFormatError(
            f"{os.path.basename(input_path)} is not a readable map: it is not an "
            "Unreal package, and no 'Begin Actor' blocks were found in it. Expected "
            "a UE1/UT99 .unr package or a .t3d text export."
        )
    return level


def convert_file(input_path: str, out_dir: str,
                 uu_per_metre: float = convert.DEFAULT_UU_PER_METRE,
                 with_textures: bool = True, texture_dirs=(),
                 unity_package: bool = True, texture_frames: int = 8,
                 with_sounds: bool = True, sound_dirs=(),
                 with_meshes: bool = True, script_dirs=(), model_categories=None, audio_categories=None,
                 vrchat_conversion: bool = False) -> dict:
    """Parse a ``.t3d`` or ``.unr`` map and write the Unity-ready output.

    Writes ``scene.json`` and ``geometry.obj``, plus — when textures can be
    found — ``geometry.mtl`` and a ``textures/`` folder of PNGs, with UVs baked
    into the mesh. Returns the scene manifest dict.
    """
    if not math.isfinite(uu_per_metre) or uu_per_metre <= 0:
        raise ValueError("Scale must be positive and finite")
    with tempfile.TemporaryDirectory() as staging:
        scene = _convert(input_path, staging, uu_per_metre, with_textures, texture_dirs,
                         unity_package, texture_frames, with_sounds, sound_dirs,
                         with_meshes, script_dirs, model_categories, audio_categories, vrchat_conversion)
        shutil.copytree(staging, out_dir, dirs_exist_ok=True)
        return scene


def _convert(input_path, out_dir, uu_per_metre, with_textures, texture_dirs,
             unity_package, texture_frames, with_sounds, sound_dirs, with_meshes, script_dirs,
             model_categories, audio_categories, vrchat_conversion):
    level = read_level(input_path)
    warnings = []
    result = compiled.static_model(input_path, level, warnings)
    if result:
        static_level, zones, sky_ids, sky_count = result
    else:
        static_level = level
        zones, sky_ids = sky.split(level, emit.brush_world_bounds(level))
        sky_count = len(sky_ids)
    roots = [Path(input_path).resolve().parent] + [Path(p).resolve() for p in texture_dirs]
    texture_dirs, script_dirs, sound_dirs = list(texture_dirs), list(script_dirs), list(sound_dirs)
    for folder in roots:
        root = folder.parent if folder.name.lower() in ("maps","textures","system") else folder
        for dirs, names in [(texture_dirs, ("Textures","System")), (script_dirs, ("System",)),
                            (sound_dirs, ("Sounds","Music","System"))]:
            for name in names:
                path = str(root/name)
                if os.path.isdir(path) and path not in dirs:
                    dirs.append(path)
    texture_level = t3d.Level(actors=level.actors + (static_level.actors if result else []))
    space = convert.Space(uu_per_metre)

    textures, missing = {}, {}
    if with_textures:
        try:
            textures, missing = texture.collect_for_level(
                texture_level, input_path, extra_dirs=texture_dirs,
                frames=max(1, texture_frames))
        except (OSError, t3d.MapFormatError) as exc:
            warnings.append(f"Texture extraction failed ({exc})")

    sounds, sound_missing = {}, {}
    if with_sounds:
        try:
            sounds, sound_missing = sound.collect_for_level(
                level, input_path, extra_dirs=sound_dirs)
        except (OSError, t3d.MapFormatError) as exc:
            warnings.append(f"Sound extraction failed ({exc})")

    song = sound.level_song(level)
    if audio_categories is not None:
        songs = {sound.audio_reference(a.text("Song")).split(".")[-1].lower() for a in level.actors if a.text("Song")}
        sounds = {k:v for k,v in sounds.items() if ("music" if v.is_music or k.lower() in songs else "sound") in audio_categories}
        sound_missing = {k:[n for n in names if ("music" if n.lower() in songs else "sound") in audio_categories]
                         for k,names in sound_missing.items()}
        sound_missing = {k:v for k,v in sound_missing.items() if v}
    class_meshes, meshes = {}, {}
    if with_meshes:
        try:
            class_meshes, meshes = mesh_module.collect_for_level(
                level, input_path, extra_dirs=script_dirs)
        except (OSError, t3d.MapFormatError) as exc:
            warnings.append(f"Mesh extraction failed ({exc})")

    if model_categories is not None:
        class_meshes = {name:info for name,info in class_meshes.items()
                        if info["category"] in model_categories}
        selected_models = {info["mesh"] for info in class_meshes.values()}
        meshes = {name:m for name,m in meshes.items() if name in selected_models}
    skin_names = set()
    for model in meshes.values():
        skin_names.update(mesh_module.skin_names(model))
    for actor in level.actors:
        info = class_meshes.get(actor.cls)
        if info:
            raw = actor.text("Skin") or info.get("skin", "")
            name = raw.strip().strip("'\"").rsplit(".", 1)[-1].strip("'\"")
            if name:
                skin_names.add(name)
    if with_textures and skin_names:
        available = texture.find_package_files(script_dirs + texture_dirs)
        for package in sorted({model.package.lower() for model in meshes.values()}):
            path = available.get(package)
            wanted = skin_names - textures.keys()
            if path and wanted:
                textures.update(texture.load_textures(texture.open_package(path), wanted=wanted,
                                                      frames=max(1,texture_frames)))
        unresolved = skin_names - textures.keys()
        if unresolved:
            texture._search_by_name(available, unresolved, textures)
            unresolved -= textures.keys()
        if unresolved:
            missing["(mesh skins)"] = sorted(unresolved)
    for name in list(textures) + [s.filename for s in sounds.values()]:
        if any(c in name for c in '/\\:\x00') or name in ('.','..'):
            raise ValueError(f"Invalid asset filename {name!r}")
    os.makedirs(out_dir, exist_ok=True)

    # Material *names*, not texture names: untextured faces emit `usemtl
    # untextured`, and a usemtl with no matching newmtl makes Unity drop every
    # material on the mesh. Extra newmtl entries are harmless; missing ones are not.
    used = {emit.material_name(p.texture)
            for a in texture_level.actors for p in a.polygons} | skin_names
    have_textures = bool(textures)
    mtl = "geometry.mtl" if have_textures else ""

    # UT builds the sky as a real room off to one side of the level; keeping it
    # in the main mesh drowns the map in a giant box. Split it out.
    # UT picks one sky for the whole level by detail level, not per zone; put
    # that one first so it becomes skybox.obj and the importer uses it.
    chosen = sky.select_sky(zones)
    if chosen:
        zones = [zones[chosen]] + [z for i, z in enumerate(zones) if i != chosen]

    obj = emit.build_obj(static_level, space,
                         textures=textures if have_textures else None,
                         mtl_name=mtl, exclude=sky_ids,
                         drop_flags=sky.HIDDEN_FLAGS)

    # Movers carry their own brushwork and must not be welded into the level
    # mesh — each needs to move independently.
    mover_meshes = []
    for index, actor in enumerate(a for a in level.actors if emit.is_mover(a)):
        if not actor.polygons:
            continue
        filename = f"mover_{_safe_name(actor.name)}.obj"
        mover_meshes.append((actor.name, filename, emit.build_obj(
            level, space, textures=textures if have_textures else None,
            mtl_name=mtl, only={id(actor)},
            drop_flags=sky.SKY_HIDDEN_FLAGS,
            offset=actor.vec("Location"), name=f"Mover_{actor.name}")))

    sky_meshes = []
    for i, zone in enumerate(zones):
        filename = "skybox.obj" if i == 0 else f"skybox_{i}.obj"
        sky_meshes.append((filename, zone, emit.build_obj(
            static_level, space, textures=textures if have_textures else None,
            mtl_name=mtl, only=zone["brushes"],
            drop_flags=sky.SKY_HIDDEN_FLAGS,
            offset=zone["origin"], name=f"Sky_{zone['name']}")))

    scene = emit.build_scene(level, space, os.path.basename(input_path), __version__)
    scene["meta"]["warnings"] = warnings
    scene["meta"]["geometry_source"] = "BSP" if result else "Brushes"
    if result:
        compiled.write_mesh(os.path.join(out_dir,"geometry.bytes"),static_level,zones,
                            space,textures,level,scene,class_meshes,meshes)
        scene["lights"] = [light for light in scene["lights"] if light["name"] not in static_level.sky_actors
                           and light["raw"]["brightness"]>0]
        scene["meta"]["counts"]["lights"] = len(scene["lights"])
    scene["zones"] = _zones_for(input_path, level, space)
    movers = emit.build_movers(level, space)
    by_name = {name: filename for name, filename, _ in mover_meshes}
    for entry in movers:
        entry["mesh"] = by_name.get(entry["name"], "")
    scene["movers"] = [m for m in movers if m["mesh"]]
    scene["surface_flags"] = emit.surface_flags(texture_level)
    scene["triggers"] = emit.build_triggers(level, space)
    decorations = emit.build_decorations(level, space, class_meshes)
    if result:
        decorations = [d for d in decorations if d["name"] not in static_level.sky_actors]
    used_meshes = {d["mesh"] for d in decorations if d["mesh"] in meshes}
    for entry in decorations:
        entry["file"] = (f"mesh_{_safe_name(entry['mesh'])}.obj"
                         if entry["mesh"] in meshes else "")
    actor_by_name = {a.name:a for a in level.actors}
    pickups = {a["name"]:a for a in scene["pickups"]}
    scene["effects"] = [{"name":a.name, "class":a.cls, "pos":space.point(a.vec("Location")),
                         "texture":a.text("Texture"),"draw_scale":a.num("DrawScale",1)}
                        for a in level.actors if a.cls.lower() in ("torchflame","flame","lightning")
                        or a.text("DrawType").lower() in ("1","dt_sprite")]
    for d in decorations:
        a = actor_by_name[d["name"]]
        if result:
            d.update(yaw=a.rotator()[1]*360/65536,pitch=-d["pitch"],roll=-d["roll"])
        if d["name"] in pickups or class_meshes[a.cls].get("inventory"):
            pickups[d["name"]] = d
    scene["pickups"] = list(pickups.values())
    for item in scene["pickups"]:
        item["category"] = class_meshes.get(item["class"], {}).get("category", "")
    scene["decorations"] = [d for d in decorations if d["file"] and d["name"] not in pickups
                            and actor_by_name[d["name"]].text("DrawType").lower() not in ("1","dt_sprite")]
    scene["meta"]["counts"].update(pickups=len(pickups),pickup_models=sum(bool(p.get("file")) for p in pickups.values()),
        effects=len(scene["effects"]))
    scene["meta"]["missing_pickup_classes"] = sorted({p["class"] for p in pickups.values() if not p.get("file")})
    if scene["meta"]["missing_pickup_classes"] and with_meshes and (
            model_categories is None or {"weapons","pickups"} <= set(model_categories)):
        warnings.append("No pickup mesh for " + ", ".join(scene["meta"]["missing_pickup_classes"]))
    scene["actors"] = [{"name":a.name,"class":a.cls,"pos":space.point(a.vec("Location")),
                        "props":a.props} for a in level.actors if a.cls.lower() != "brush"]
    for a,t in zip(level.by_class("Teleporter","VisibleTeleporter"),scene["teleporters"]):
        t.update(name=a.name, yaw=a.rotator()[1]*360/65536,
                 disabled=a.text("bEnabled").lower() in ("false","0"),
                 radius=a.num("CollisionRadius") / uu_per_metre,
                 height=2*a.num("CollisionHeight") / uu_per_metre)
    scene["meta"]["counts"]["decorations"] = len(scene["decorations"])
    scene["meta"]["counts"]["decoration_meshes"] = len({d["mesh"] for d in scene["decorations"]})
    scene["ambient_sounds"] = emit.build_ambient_sounds(level, space, sounds)
    scene["meta"]["counts"]["sounds"] = len(sounds)
    if result and scene["effects"]:
        scene["meta"]["effect_markers"] = sorted({e["class"] for e in scene["effects"]})
    music = sorted(s.filename for s in sounds.values() if s.is_music)
    if music:
        scene["music"] = music
    scene["skip_bgm"] = not with_sounds or (audio_categories is not None and "music" not in audio_categories)
    if song and not scene["skip_bgm"]:
        track = next((v for k,v in sounds.items() if k.casefold() == song.casefold()), None)
        scene["bgm"] = {"song":song, "file":track.filename if track else ""}
        if not track:
            warnings.append(f"Background music {song} was referenced but not found. Check the UT Music folder.")
    if sound_missing:
        scene["meta"]["sounds_missing"] = {k: v for k, v in sorted(sound_missing.items())}
    scene["meta"]["counts"]["triggers"] = len(scene["triggers"])
    scene["navigation"] = emit.build_navigation(level, space)
    scene["meta"]["counts"]["nav_nodes"] = len(scene["navigation"]["nodes"])
    scene["meta"]["counts"]["movers"] = len(scene["movers"])
    scene["materials"] = sorted(used)
    # Masked textures use palette index 0 as transparent, so Unity needs alpha
    # clipping on those materials. Only the converter knows which they are.
    scene["masked_textures"] = sorted(n for n, t in textures.items() if t.masked)
    scene["animated_textures"] = emit_animation = texture.animation_manifest(textures)
    scripted = sorted(n for n, t in textures.items()
                      if t.source_class == "ScriptedTexture")
    if scripted:
        # Placeholders: UnrealScript drew these at runtime. In Unity they map
        # onto a RenderTexture that game code renders into.
        scene["meta"]["textures_scripted"] = scripted
    approximated = sorted(n for n, t in textures.items() if t.approximate)
    if approximated:
        # Simulated, not extracted — never let these pass as recovered data.
        scene["meta"]["textures_approximated"] = approximated
    scene["meta"]["counts"]["animated_textures"] = len(emit_animation)
    scene["sky"] = [
        {"name": zone["name"], "mesh": filename,
         "high_detail": zone.get("high_detail", False),
         "primary": index == 0, "rotation_rate":zone.get("rotation_rate",[0,0,0]),
         "origin": [round(c, 3) for c in space.point(zone["origin"])]}
        for index, (filename, zone, _) in enumerate(sky_meshes)
    ]
    scene["meta"]["counts"]["sky_brushes"] = sky_count
    scene["meta"]["counts"]["brushes"] = max(0,scene["meta"]["counts"]["brushes"] - sky_count)
    scene["meta"]["counts"]["textures"] = len(textures)
    scene["meta"]["textures_missing"] = {k: v for k, v in sorted(missing.items())}
    if have_textures:
        scene["materials_file"] = "geometry.mtl"
        scene["textures"] = "textures/"

    map_name = map_key(Path(input_path).stem)
    scene["vrchat_conversion"] = bool(vrchat_conversion)
    if vrchat_conversion:
        map_name += "_VRChat"
        starts = scene["player_starts"]
        grounded = sum(bool(s.get("grounded")) for s in starts)
        scene["meta"]["vrchat"] = {
            "spawn_candidates": grounded,
            "manual_starts": len(starts)-grounded,
            "unity_folder": "Assets/Unreal2Unity/" + map_name,
            "static_movers": len(scene["movers"]),
            "teleporter_markers": len(scene["teleporters"]),
            "local_routes": sum(not t["disabled"] and bool(t["url"].strip()) and
                sum(other is not t and other["tag"].strip().casefold()==t["url"].strip().casefold()
                    for other in scene["teleporters"]) == 1 for t in scene["teleporters"]),
            "pickup_candidates": scene["meta"]["counts"]["pickup_models"],
            "bgm": scene.get("bgm"),
        }
        if not grounded:
            warnings.append("VRChat needs a manual spawn. No floor-tested start is available.")
        if not result and zones:
            warnings.append("VRChat skips the legacy camera sky. Set a Unity skybox manually.")
    with open(os.path.join(out_dir, "scene.json"), "w", encoding="utf-8") as fh:
        json.dump(scene, fh, indent=2)
    with open(os.path.join(out_dir, "geometry.obj"), "w", encoding="utf-8") as fh:
        fh.write(obj)
    for filename, _zone, mesh in sky_meshes:
        with open(os.path.join(out_dir, filename), "w", encoding="utf-8") as fh:
            fh.write(mesh)
    for _name, filename, mesh in mover_meshes:
        with open(os.path.join(out_dir, filename), "w", encoding="utf-8") as fh:
            fh.write(mesh)
    if have_textures:
        with open(os.path.join(out_dir, "geometry.mtl"), "w", encoding="utf-8") as fh:
            fh.write(emit.build_mtl(textures, used))
        texture.export_textures(textures, os.path.join(out_dir, "textures"))
        if result:
            for tex in textures.values():
                if tex.source_class == "FireTexture" and tex.animated:
                    os.makedirs(os.path.join(out_dir,"fire"), exist_ok=True)
                    texture.write_png(os.path.join(out_dir,"fire",tex.name+".png"),
                                      tex.width,tex.height*len(tex.frames),b"".join(tex.frames))

    for name in sorted(used_meshes):
        with open(os.path.join(out_dir, f"mesh_{_safe_name(name)}.obj"),
                  "w", encoding="utf-8") as fh:
            if have_textures:
                fh.write("mtllib geometry.mtl\n")
            fh.write(emit.build_mesh_obj(meshes[name], space, name=name))

    if sounds:
        sound.export_sounds(sounds, os.path.join(out_dir, "sounds"))

    if unity_package:
        package_path = os.path.join(out_dir, f"{map_name}.unitypackage")
        # Built from out_dir, so it must not sweep up a previous run's package.
        if os.path.exists(package_path):
            os.remove(package_path)
        _, count, missing = unitypackage.build_for_output(
            out_dir, map_name, package_path)
        scene["unity_package"] = os.path.basename(package_path)
        scene["meta"]["counts"]["package_assets"] = count
        if missing:
            scene["meta"]["package_scripts_missing"] = missing

    return scene


def _zones_for(input_path, level, space):
    """Zone descriptions in Unity coordinates, or [] when there is no BSP.

    Zones live in the level's BSP, so only a binary package has them — a .t3d
    export carries no BSP at all.
    """
    try:
        with open(input_path, "rb") as fh:
            head = fh.read(4)
        if len(head) != 4 or struct.unpack("<I", head)[0] != unr.MAGIC:
            return []
        with open(input_path, "rb") as fh:
            pkg = unr.Package(fh.read())
    except (OSError, t3d.MapFormatError):
        return []

    tree = bsp.parse_level(pkg)
    if not tree:
        return []

    boxes = emit.brush_world_bounds(level)
    if not boxes:
        return []
    xs = [c for lo, hi in boxes.values() for c in (lo[0], hi[0])]
    ys = [c for lo, hi in boxes.values() for c in (lo[1], hi[1])]
    zs = [c for lo, hi in boxes.values() for c in (lo[2], hi[2])]
    world = ((min(xs), min(ys), min(zs)), (max(xs), max(ys), max(zs)))

    described = bsp.describe_zones(tree, level, world)
    for entry in described:
        volumes = entry.pop("volumes", None)
        if not volumes:
            continue
        # An Unreal-space AABB stays axis-aligned through the axis swap, but the
        # corners change roles, so recompute min/max after converting.
        converted = []
        for lo, hi in volumes:
            a = space.point(lo)
            b = space.point(hi)
            low = [round(min(a[i], b[i]), 3) for i in range(3)]
            high = [round(max(a[i], b[i]), 3) for i in range(3)]
            converted.append({
                "center": [round((low[i] + high[i]) / 2, 3) for i in range(3)],
                "size": [round(high[i] - low[i], 3) for i in range(3)],
            })
        entry["volumes"] = converted
    return described


def map_key(stem: str) -> str:
    """Preserve simple map names and distinguish stems that lose punctuation."""
    key = _safe_name(stem)
    if key == stem:
        return key
    return f"{key}_{zlib.crc32(stem.encode('utf-8')):08x}"


def _safe_name(name: str) -> str:
    """A filesystem- and Unity-friendly folder name for a map.

    UT map names contain characters Unity will not accept in an asset path
    (``CTF-Face]III[`` being the obvious one).
    """
    cleaned = "".join(c if (c.isalnum() or c in "-_") else "_" for c in name)
    return cleaned.strip("_") or "UnrealMap"


__all__ = ["convert_file", "read_level", "convert", "emit", "sky", "t3d",
           "texture", "unr", "__version__"]
