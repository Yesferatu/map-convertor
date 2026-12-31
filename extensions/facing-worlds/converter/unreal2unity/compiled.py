"""Convert the compiled level model separately from placed actors and movers."""
from collections import defaultdict
import math
import struct
from . import bsp, convert, emit, sky, t3d, unr


def static_model(path, level, warnings):
    with open(path, "rb") as file:
        if file.read(4) != struct.pack("<I", unr.MAGIC):
            return None
        file.seek(0)
        pkg = unr.Package(file.read())
    brushes = {a.text("Brush").lower() for a in level.actors if a.text("Brush")}
    models = [e for e in pkg.exports if pkg.class_name(e) == "Model"
              and pkg.name(e["name"]).lower() not in brushes]
    if not models:
        warnings.append("No separate compiled level model. Using source brushes.")
        return None
    try:
        tree = bsp.parse(pkg, max(models, key=lambda e: e["size"]))
        return split(tree, pkg, level, warnings)
    except (IndexError, struct.error, ValueError, OverflowError, t3d.MapFormatError) as exc:
        warnings.append(f"Compiled geometry unavailable ({exc}). Using source brushes.")
        return None


def split(tree, pkg, level, warnings):
    world = t3d.Actor("Brush", "World", {"CsgOper":"1"})
    by_zone = {}
    zones = []
    for actor in level.by_class("SkyZoneInfo"):
        indexes = [i for i,z in enumerate(tree.zones)
                   if (z["actor_name"] or "").casefold() == actor.name.casefold()]
        if not indexes:
            warnings.append(f"No compiled sky zone for {actor.name}")
            continue
        group = t3d.Actor("Brush", actor.name, {"CsgOper":"1"})
        for i in indexes:
            by_zone[i] = group
        zones.append(dict(name=actor.name, origin=actor.vec("Location"), brushes={id(group)},
                          high_detail=actor.text("bHighDetail").lower()=="true",
                          rotation_rate=actor.rotator("RotationRate")))
    owners = set()
    for node in tree.nodes:
        if node.n_verts < 3:
            continue
        if min(node.surf, node.vert_pool)<0 or node.vert_pool+node.n_verts > len(tree.vertices):
            raise ValueError("Invalid BSP face range")
        tex, flags, base, normal, u, v, _, _, pan_u, pan_v, owner = tree.surfaces[node.surf]
        if flags & sky.HIDDEN_FLAGS:
            continue
        indices = tree.vertices[node.vert_pool:node.vert_pool+node.n_verts]
        if min(base, normal, u, v, *indices)<0:
            raise ValueError("Invalid BSP vector index")
        ring = [tree.points[i] for i in indices]
        n = tree.vectors[normal]
        if emit._dot(emit._newell(ring),n) < 0:
            ring.reverse()
        poly = t3d.Polygon(texture=pkg.object_name(tex) or "",texture_package=pkg.root_package(tex),
            origin=tree.points[base], normal=n, verts=ring, tex_u=tree.vectors[u],
            tex_v=tree.vectors[v], pan_u=pan_u, pan_v=pan_v, flags=flags)
        poly.surface_index = node.surf
        group = by_zone.get(node.zone[1], world)
        if group is not world and owner:
            owners.add(owner)
        group.polygons.append(poly)
    if not world.polygons:
        raise ValueError("No visible world polygons")
    groups = {id(g):g for g in by_zone.values() if g.polygons}
    zones = [z for z in zones if z["brushes"] & groups.keys()]
    model = t3d.Level(actors=[world,*groups.values()])
    model.sky_actors = {}
    if groups:
        for actor in level.actors:
            if actor.cls.lower() == "brush" or "Location" not in actor.props:
                continue
            group = by_zone.get(tree.zone_of(actor.vec("Location")))
            if group and id(group) in groups:
                model.sky_actors[actor.name] = group.name
    return model, zones, set(groups), len(owners)


def floor_height(location, floors, max_drop=96):
    x,y,h = location
    best = None
    for a,b,c in floors:
        dx,dy = x-a[0],y-a[1]
        bx,by = b[0]-a[0],b[1]-a[1]
        cx,cy = c[0]-a[0],c[1]-a[1]
        det = bx*cy-by*cx
        if abs(det) < 1e-6:
            continue
        u,v = (dx*cy-dy*cx)/det,(bx*dy-by*dx)/det
        if min(u,v,1-u-v) < -1e-5:
            continue
        z = a[2]+u*(b[2]-a[2])+v*(c[2]-a[2])
        if 0 <= h-z <= max_drop and (best is None or z>best):
            best = z
    return best


def write_mesh(path, model, zones, space, textures, level, scene, class_meshes, meshes):
    groups = defaultdict(bytearray)
    distance = defaultdict(float)
    floors = []
    world = model.actors[0]
    counts = scene["meta"]["counts"]
    counts.update(world_triangles=0, sky_triangles=0)
    for group in model.actors:
        background = group is not world
        if background and (not zones or id(group) not in zones[0]["brushes"]):
            continue
        origin = zones[0]["origin"] if background else (0,0,0)
        for p in group.polygons:
            tex = textures.get(p.texture)
            uv = emit.polygon_uvs(p,tex.width if tex else 256,tex.height if tex else 256)
            fire = (not background and tex and tex.source_class == "FireTexture"
                    and p.flags & 4 and p.flags & 8 and abs(p.normal[2]) < .25)
            key = (background, emit.material_name(p.texture),p.flags & 0x40074e,
                   p.surface_index if fire else -1)
            normal = space.direction(p.normal)
            for k in range(2,len(p.verts)):
                ids = [0,k-1,k]
                tri = [p.verts[i] for i in ids]
                sign = emit._dot(emit._newell(tri), p.normal)
                if abs(sign) < .0001:
                    continue
                if sign < 0:
                    ids.reverse()
                if not background and p.normal[2]>.5 and not p.flags & 8:
                    floors.append(tri)
                counts["sky_triangles" if background else "world_triangles"] += 1
                for i in ids:
                    pos = space.point(tuple(a-b for a,b in zip(p.verts[i],origin)))
                    if background:
                        distance[key] += math.sqrt(emit._dot(pos,pos))
                    vertex = (*pos,*normal,*uv[i])
                    if not all(math.isfinite(a) for a in vertex):
                        raise ValueError("Nonfinite BSP vertex")
                    groups[key].extend(struct.pack("<8f",*vertex))
    counts["sky_decorations"] = 0
    if zones:
        for actor in level.actors:
            if model.sky_actors.get(actor.name) != zones[0]["name"]:
                continue
            info = class_meshes.get(actor.cls)
            if not info or info["mesh"] not in meshes or actor.text("bHidden").lower()=="true":
                continue
            item = meshes[info["mesh"]]
            pitch,yaw,roll = item.rot_origin
            local = convert.rotator_matrix(-pitch,yaw,-roll)
            pitch,yaw,roll = actor.rotator()
            rotation = convert.rotator_matrix(-pitch,yaw,-roll)
            scale = actor.num("DrawScale",info["draw_scale"])
            offset = tuple(x-y for x,y in zip(actor.vec("Location"),zones[0]["origin"]))
            vertices = []
            for vertex in item.verts:
                point = tuple((x-p)*s*scale for x,p,s in zip(vertex,item.origin,item.scale))
                point = convert.apply_matrix(rotation,convert.apply_matrix(local,point))
                vertices.append(space.point(tuple(x+y for x,y in zip(offset,point))))
            for a,b,c,material in item.faces:
                flags = item.materials[material][0] if 0<=material<len(item.materials) else 0
                if flags & sky.HIDDEN_FLAGS:
                    continue
                name = emit.material_name(item.texture_for(material))
                key = (True,name,flags & 0x40074e,-1)
                wedges = [item.wedges[i] for i in (a,b,c)]
                tri = [vertices[i] for i,_,_ in wedges]
                n = emit._newell(tri)
                length = math.sqrt(emit._dot(n,n))
                if length<1e-9:
                    continue
                for pos,(_,u,v) in zip(tri,wedges):
                    distance[key] += math.sqrt(emit._dot(pos,pos))
                    groups[key].extend(struct.pack("<8f", *pos, *(x/length for x in n),u/255,-v/255))
                counts["sky_triangles"] += 1
            counts["sky_decorations"] += 1
    if not counts["world_triangles"]:
        raise ValueError("No world triangles to import")
    def order(key):
        bg,name,flags,idx = key
        return bg, bool(flags & (4|8)), -distance[key]/len(groups[key]), name, flags, idx
    with open(path,"wb") as out:
        out.write(struct.pack("<4sI",b"BSP1",len(groups)))
        for key in sorted(groups,key=order):
            bg,name,flags,idx = key
            text = name.encode("utf-8")
            out.write(struct.pack("<H",len(text)))
            out.write(text)
            out.write(struct.pack("<?iii",bg,flags,idx,len(groups[key])//32))
            out.write(groups[key])
    scene["bsp_mesh"] = "geometry.bytes"
    grounded = 0
    for a,entry in zip(level.by_class("PlayerStart"),scene["player_starts"]):
        loc = a.vec("Location")
        z = floor_height(loc,floors)
        entry.update(name=a.name,team=int(a.num("TeamNumber")),yaw=a.rotator()[1]*360/65536,
                     original_pos=entry["pos"],grounded=z is not None)
        if z is None:
            scene["meta"]["warnings"].append(f"{a.name} has no solid floor within 96 UU. Kept original height.")
        else:
            grounded += 1
            entry["pos"] = space.point((loc[0],loc[1],z))
            entry["pos"][1] += .03
    counts["grounded_starts"] = grounded
