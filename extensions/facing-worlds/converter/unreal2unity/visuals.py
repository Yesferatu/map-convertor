"""Build separate ready-pose meshes from the installed package. Preserve the original exports."""
from pathlib import Path
import json
import math
import struct
from . import convert, emit, mesh, texture, weapons
from .progress import update


def pose(model, sequence):
    matches = [s for s in model.sequences if s['name'].casefold() == sequence.casefold()]
    if len(matches) != 1 or matches[0]['count'] < 1:
        raise ValueError(f'{model.name}: expected one {sequence} sequence')
    index = matches[0]['start']
    if index < 0 or index >= model.frame_count:
        raise ValueError(f'{model.name}: bad {sequence} frame {index}')
    model.verts = model.frames[index]
    return index


def replace_positions(previous, model, units):
    rows = previous.splitlines()
    new = emit.build_mesh_obj(model, convert.Space(units), model.name).splitlines()
    points = [line for line in new if line.startswith('v ')]
    if (not points or len(points) != sum(line.startswith('v ') for line in rows) or
            [x for x in rows if x.startswith('vt ')] != [x for x in new if x.startswith('vt ')] or
            sorted(x for x in rows if x.startswith('f ')) != sorted(x for x in new if x.startswith('f '))):
        raise ValueError('Installed mesh differs from the original package: '+model.name)
    vertices = iter(points)
    return '\n'.join(next(vertices) if line.startswith('v ') else line for line in rows)+'\n'


def flag_geometry(model, units):
    # Keep the whole cloth submesh, including stationary seams, and leave the rigid pole alone.
    if model.frame_count < 2:
        raise ValueError('newflag needs animation data')
    moving = {i for i, v in enumerate(model.frames[0]) if any(frame[i] != v for frame in model.frames[1:])}
    def indices(face):
        return [model.wedges[w][0] for w in face[:3]]
    flexible = {f[3] for f in model.faces if moving.intersection(indices(f))}
    cloth = [f for f in model.faces if f[3] in flexible]
    if len(cloth) == len(model.faces):
        cloth = [f for f in model.faces if moving.intersection(indices(f))]
    rigid = [f for f in model.faces if f not in cloth]
    if not cloth or not rigid:
        raise ValueError('Unable to separate cloth from the rigid pole of newflag')
    cloth_vertices = {i for f in cloth for i in indices(f)}
    pole_vertices = {i for f in rigid for i in indices(f)}
    pitch, yaw, roll = model.rot_origin
    rot = convert.rotator_matrix(-pitch, yaw, -roll)
    def xyz(vertex):
        return convert.apply_matrix(rot, [(vertex[k]-model.origin[k])*model.scale[k] for k in range(3)])
    def span(frame):
        pole = [xyz(frame[i]) for i in pole_vertices]
        cx, cy = [sum(p[k] for p in pole)/len(pole) for k in (0,1)]
        edge = [xyz(frame[i]) for i in cloth_vertices]
        return max(math.hypot(x-cx,y-cy) for x,y,z in edge)
    index = max(range(len(model.frames)), key=lambda i: span(model.frames[i]))
    model.verts = model.frames[index]
    model.faces = rigid
    staff = emit.build_mesh_obj(model, convert.Space(units), model.name)
    if not any(x.startswith('usemtl ') for x in staff.splitlines()):
        raise ValueError('No flagpole triangles')
    lines = [staff.rstrip(), 'usemtl FW54Cloth']
    seen = set()
    for a,b,c,_ in cloth:
        key = tuple(sorted((a,b,c)))
        if key in seen:
            continue
        seen.add(key)
        for order in ((c,b,a),(a,b,c)):
            lines.append('f '+' '.join(f'{w+1}/{w+1}' for w in order))
    return index, '\n'.join(lines)+'\n'


def motion_data(model, units, rest):
    """Wedge order matches the static OBJ. Store Unity-space positions and UV seams."""
    count, frames = len(model.wedges), len(model.frames)
    if not 0 < count <= 16384 or not 0 < frames <= 4096 or not 0 <= rest < frames:
        raise ValueError('Invalid animation size for '+model.name)
    data = bytearray(struct.pack('<4s4i', b'FWA1', count, frames, rest, len(model.sequences)))
    for seq in model.sequences:
        name = seq['name'].encode('utf8')
        data.extend(struct.pack('<i', len(name))+name)
        data.extend(struct.pack('<iif', seq['start'], seq['count'], seq['rate']))
    for index, u, v in model.wedges:
        data.extend(struct.pack('<ff', u/255, -v/255))
    pitch, yaw, roll = model.rot_origin
    rot = convert.rotator_matrix(-pitch, yaw, -roll)
    space = convert.Space(units)
    for frame in model.frames:
        points = [struct.pack('<fff', *space.point(convert.apply_matrix(rot,
                  [(v[k]-model.origin[k])*model.scale[k] for k in range(3)]))) for v in frame]
        for index, _, _ in model.wedges:
            if not 0 <= index < len(points):
                raise ValueError('Invalid animated wedge in '+model.name)
            data.extend(points[index])
    return bytes(data)


def generate(directory, package):
    report = json.loads((directory/'weapon-baseline.json').read_text(encoding='utf-8-sig'))
    units = float(json.loads((directory/'catalog.json').read_text(encoding='utf-8-sig'))['units_per_metre'])
    if not math.isfinite(units) or units <= 0:
        raise ValueError('Invalid model scale')
    pkg = texture.open_package(str(package))
    exports = {pkg.name(e['name']).casefold():e for e in pkg.exports if pkg.class_name(e) in mesh.MESH_CLASSES}
    def animation(name):
        if name.casefold() not in exports:
            raise ValueError('Missing animated model in Botpack.u: '+name)
        return mesh.parse(pkg, exports[name.casefold()], keep_frames=True)
    output = {}
    models = directory/'Models'
    for i, name in enumerate(weapons.WEAPONS):
        row = next(r for r in report['weapons'] if r['name'].casefold() == name.casefold())
        ref = row['defaults']['PlayerViewMesh']
        model = animation(ref)
        frame = pose(model, 'Still')
        output['FW59_'+name+'.bytes'] = motion_data(model, units, frame)
        update(1, f'{name} / {ref} ready pose {frame}', i, len(weapons.WEAPONS))
        if name == 'Enforcer':
            if frame != 0:
                raise ValueError('Unexpected Enforcer ready pose')
            continue
        output['FW54_'+ref+'.obj'] = replace_positions((models/(ref+'.obj')).read_text(encoding='utf-8'),model,units)
    rocket = next(r for r in report['weapons'] if r['name'].casefold() == 'ut_eightball')
    for key in ('ProjectileClass','AltProjectileClass'):
        effect = rocket[key]
        if not 0 < float(effect['DrawScale']) <= 1 or Path(effect['Mesh']).name != effect['Mesh']:
            raise ValueError('Invalid projectile data for '+key)
        if not (models/(effect['Mesh']+'.obj')).is_file():
            raise ValueError('Missing projectile mesh '+effect['Mesh'])
    ref = rocket['ProjectileClass']['Mesh']
    model = animation(ref)
    frame = pose(model, rocket['ProjectileClass']['AnimSequence'])
    output['FW54_'+ref+'.obj'] = replace_positions((models/(ref+'.obj')).read_text(encoding='utf-8'),model,units)
    flag_model = animation('newflag')
    index, flag = flag_geometry(flag_model,units)
    output['FW59_Flag.bytes'] = motion_data(flag_model, units, index)
    output['FW54_Flag.bytes'] = flag
    update(1, f'Rocket flight pose {frame}, scale {rocket["ProjectileClass"]["DrawScale"]:.4f}, flag pose {index}',len(weapons.WEAPONS),len(weapons.WEAPONS))
    return output


def prepare(source, tree):
    directory = tree/'Common/WeaponBaseline/Botpack'
    package = source/'System/Botpack.u'
    if not package.is_file():
        matches = [p for p in source.rglob('*.u') if p.name.casefold()=='botpack.u'] if source.is_dir() else []
        if len(matches)!=1:
            raise FileNotFoundError('Restore the original Botpack.u at '+str(package)+' and retry.')
        package=matches[0]
    models = directory/'Models'
    if models.is_symlink() or tree.resolve() not in models.resolve().parents:
        raise ValueError('Unexpected models directory '+str(models))
    return {models/k:(v if isinstance(v, bytes) else v.encode('utf-8')) for k,v in generate(directory,package).items()}


def install_additions(project, data):
    pending={}
    for dest,payload in data.items():
        if dest.is_symlink() or project.resolve() not in dest.resolve().parents:
            raise RuntimeError('Unexpected asset path '+str(dest))
        if dest.exists():
            if dest.read_bytes()!=payload:
                raise RuntimeError('Different existing pose file preserved: '+str(dest))
        elif dest.with_suffix(dest.suffix+'.meta').exists():
            raise RuntimeError('Orphan metadata preserved: '+str(dest))
        else:
            pending[dest]=payload
    created=[]
    try:
        for dest,payload in pending.items():
            if (project/'Temp/UnityLockfile').exists():
                raise RuntimeError('Close Unity before installing the pose files.')
            dest.parent.mkdir(parents=True, exist_ok=True)
            with dest.open('xb') as f:
                created.append(dest)
                f.write(payload)
    except BaseException:
        for dest in created:
            dest.unlink()
        raise
    print('Verified supplemental assets:',len(data),'Added:',len(created),flush=True)
