"""Repair an installed Face export without replacing the project's shared library."""
import json
import shutil
import tempfile
from pathlib import Path
from . import flags, resume, visuals, weapons
from .progress import update

BASE=Path('Common/WeaponBaseline/Botpack')


def check_destination(tree,dest):
    if dest.is_symlink() or dest.resolve()!=dest or tree not in dest.parents:
        raise RuntimeError('Linked asset preserved: '+str(dest))
    if not dest.exists() and Path(str(dest)+'.meta').exists():
        raise RuntimeError('Orphan metadata preserved: '+str(dest))


def plan_generated(tree,stage):
    for src in sorted((stage/BASE).rglob('*')):
        if not src.is_file(): continue
        dest=tree/src.relative_to(stage)
        check_destination(tree,dest)
        if dest.exists():
            if resume.digest(src)==resume.digest(dest): continue
            if src.suffix in ('.mtl','.obj') and src.read_bytes().replace(b'\r\n',b'\n')==dest.read_bytes().replace(b'\r\n',b'\n'):
                continue
            if src.parent!=stage/BASE or src.name not in ('weapon-baseline.json','catalog.json'):
                raise RuntimeError('Different existing weapon asset preserved: '+str(dest))
            old=resume.read(dest)
            new=resume.read(src)
            if old==new: continue
            if src.name=='catalog.json':
                if not isinstance(old.get('inventory'),list) or old.get('package','').casefold()!='botpack.u':
                    raise ValueError('Unrecognized weapon catalog preserved: '+str(dest))
                if old.get('units_per_metre')!=new['units_per_metre']:
                    raise ValueError('Different weapon units preserved: '+str(dest))
                # Keep added fields and custom entries. Only repair the three mesh references.
                for weapon in weapons.WEAPONS:
                    match=[v for v in old['inventory'] if v['class'].casefold()==weapon.casefold()]
                    current=next(v for v in new['inventory'] if v['class'].casefold()==weapon.casefold())
                    if len(match)>1: raise ValueError('Multiple catalog rows for '+weapon)
                    if not match:
                        old['inventory'].append(current)
                        continue
                    views=match[0].setdefault('views',{})
                    for key in ('PlayerViewMesh','PickupViewMesh','ThirdPersonMesh'):
                        if views.get(key) and views[key].casefold()!=current['views'][key].casefold():
                            raise ValueError('Conflicting '+weapon+' '+key+' in '+str(dest))
                        views[key]=current['views'][key]
                new=old
            else:
                if not isinstance(old.get('weapons'),list) or not isinstance(old.get('missing'),list) or not all(
                        w.get('name') in weapons.WEAPONS for w in old['weapons']):
                    raise ValueError('Unrecognized weapon report preserved: '+str(dest))
                if not old['missing'] and all(w.get('defaults',{}).get('PlayerViewMesh') for w in old['weapons']):
                    continue
                new={**old,**new}
            if new==resume.read(dest): continue
            src.write_text(json.dumps(new,indent=2),encoding='utf-8')
        yield dest,src


def check_bindings(tree,scene):
    for entry in scene.get('common_assets',[]):
        rel=Path(entry['path'])
        if rel.anchor or '..' in rel.parts or rel.parts[:1]!=('Common',):
            raise ValueError('Invalid map binding: '+str(rel))
        check_destination(tree,tree/rel)
        resume.required(tree/rel)


def repair(project,source,logs,adopt):
    tree=project/'Assets/Unreal2Unity'
    path,scene=resume.map_file(tree)
    check_destination(tree,path)
    original=resume.digest(path)
    check_bindings(tree,scene)
    update(1,'Repairing the installed CTF-Face manifest. Keeping the shared asset index.')
    with tempfile.TemporaryDirectory(prefix='Face-repair-',dir=project) as folder:
        stage=Path(folder)
        manifest=stage/path.relative_to(tree)
        manifest.parent.mkdir(parents=True)
        shutil.copyfile(path,manifest)
        package=source/'System/Botpack.u'
        if not package.is_file():
            packages=[p for p in (source/'System').glob('*') if p.name.casefold()=='botpack.u']
            if len(packages)!=1: raise FileNotFoundError('Original Botpack.u missing at '+str(package))
            package=packages[0]
        changes=[]
        try:
            resume.validate_weapons(tree)
            baseline=tree
        except (ValueError,KeyError,FileNotFoundError):
            baseline=None
        if baseline:
            try:
                flags.resolve(source,package,stage,asset_tree=tree)
            except ValueError as exc:
                if not str(exc).startswith('Unresolved '): raise
                baseline=None
        if not baseline:
            update(1,'Preparing missing weapon and flag assets from Botpack.u')
            if weapons.export(package,stage/BASE,progress=lambda msg,i,n:update(1,msg,i,n)):
                shutil.copy2(stage/BASE/'weapon-baseline.json',logs/'failed-weapon-baseline.json')
                raise ValueError('Incomplete weapon data. See '+str(logs/'failed-weapon-baseline.json'))
            baseline=stage
            flags.resolve(source,package,stage)
            changes.extend(plan_generated(tree,stage))
            resume.validate_weapons(stage)
        repaired=resume.read(manifest)
        resume.validate_flags(baseline,repaired,manifest)
        for old,new in zip(scene['decorations'],repaired['decorations']):
            if old['class'].casefold()!='flagbase': continue
            previous=old.get('flag_texture')
            if previous and previous!=new['flag_texture']:
                raise ValueError('Existing flag texture differs for '+old['name']+'. Preserved '+str(previous))
            old['flag_texture']=new['flag_texture']
        if scene!=repaired: raise RuntimeError('Unexpected changes outside flag bindings.')
        if scene!=resume.read(path): changes.append((path,manifest))
        if not changes: raise ValueError('No safe repair found for '+str(path))
        for dest,payload in visuals.prepare(source,baseline).items():
            rel=dest.relative_to(baseline)
            actual=tree/rel
            check_destination(tree,actual)
            if actual.exists():
                if actual.read_bytes()!=payload: raise RuntimeError('Different existing pose preserved: '+str(actual))
            else:
                out=stage/rel
                out.parent.mkdir(parents=True,exist_ok=True)
                out.write_bytes(payload)
                changes.append((actual,out))
        if resume.digest(path)!=original: raise RuntimeError('The installed map changed during repair. No changes applied.')
        result=resume.upgrade(project,source,logs,adopt=adopt,repairs=changes)
        print('Repaired installed Face assets. Retained Common/index.json and existing Unity metadata.',flush=True)
        return result
