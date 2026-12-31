"""Check a completed export and upgrade only known installer-managed scripts."""
from pathlib import Path
import hashlib
import json
import shutil
import tempfile
from . import game, weapons, unitypackage
from .progress import update

BUILD = 'FacingWorlds-Unity2022-5.10'
BASELINE591 = 'FacingWorlds-Unity2022-5.9.1'
BASELINE59 = 'FacingWorlds-Unity2022-5.9'
BASELINE581 = 'FacingWorlds-Unity2022-5.8.1'
BASELINE58 = 'FacingWorlds-Unity2022-5.8'
BASELINE57 = 'FacingWorlds-Unity2022-5.7'
BASELINE56 = 'FacingWorlds-Unity2022-5.6'
BASELINE55 = 'FacingWorlds-Unity2022-5.5'
BASELINE54 = 'FacingWorlds-Unity2022-5.4'
BASELINE53 = 'FacingWorlds-Unity2022-5.3'
BASELINE52 = 'FacingWorlds-Unity2022-5.2'
NEW_FILES = ('Common/Brass510.wav', 'Common/Audio59/Step.wav', 'Common/Audio59/Jump.wav', 'Common/Audio59/Land.wav', 'Common/Audio59/Hurt.wav', 'Common/Audio59/Death.wav', 'Common/Audio59/Spawn.wav', 'Common/Audio59/Weapon.wav', 'Common/Audio59/Ammo.wav', 'Common/Audio59/Health.wav', 'Common/Audio59/Armor.wav', 'Common/Audio59/Power.wav', 'Common/Audio59/Switch.wav', 'Common/Audio59/Empty.wav', 'Common/Audio59/Travel.wav', 'Common/Audio59/Blast.wav', 'Common/Audio59/Impact.wav', 'Common/Audio59/Taken.wav', 'Common/Audio59/Return.wav', 'Common/Audio59/Score.wav', 'Common/Audio59/Pistol.wav', 'Common/Audio59/Auto.wav', 'Common/Audio59/Pulse.wav', 'Common/Audio59/Launch.wav', 'Common/Audio59/Charge.wav', 'Common/Audio59/Load.wav', 'Common/Audio59/Blade.wav') + ('Editor/FacingMotionImporter.cs','UT99Motion.shader','UT99Scope.shader','Common/Runtime/UT99Match.cs','UT99PortalEnergy.shader','Common/Runtime/UT99ArenaEntry.cs','Editor/FacingWorldImporter.cs')
BASELINE5 = 'FacingWorlds-Unity2022-5'
PREVIOUS = 'FacingWorlds-Unity2022-4'
TREE = Path('Copy-to-Assets/Unreal2Unity')


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def required(path):
    if not path.is_file() or path.stat().st_size == 0:
        raise ValueError('Missing or empty file: '+str(path))
    return path


def map_file(tree):
    maps = [p for p in (tree/'Maps').rglob('scene.json') if p.parent.name.casefold() in ('ctf-face_vrchat','ctf-face')]
    if len(maps) != 1 or maps[0].parent.name.casefold() not in ('ctf-face_vrchat','ctf-face'):
        raise ValueError('Expected one CTF-Face VRChat scene under '+str(tree/'Maps'))
    scene = read(maps[0])
    if not scene.get('vrchat_conversion') or scene['meta']['source'].casefold() != 'ctf-face.unr':
        raise ValueError('Wrong source map or conversion mode in '+str(maps[0]))
    required(maps[0].parent/'geometry.obj')
    if scene.get('bsp_mesh'):
        required(maps[0].parent/'geometry.bytes')
    required(tree/'Common/index.json')
    return maps[0], scene


def find_export(source, output, paths):
    selected = [p for p in paths if p.suffix.lower()!='.unr' or p.stem.casefold()=='ctf-face']
    expected = sorted((task,p.relative_to(source).as_posix()) for task,p in game.tasks(selected,set(game.CATEGORIES)))
    for report_file in sorted(output.glob('UT99-*/report.json'),key=lambda p:p.stat().st_mtime_ns,reverse=True):
        try:
            report = read(report_file)
            if (report['status']!='Finished' or report['results'].get('failed',0)
                    or report['common']['map_count']!=1 or not report['vrchat_conversion']
                    or sorted((r['task'],r['source']) for r in report['files']) != expected
                    or any(r.get('status')=='failed' for r in report['files'])):
                continue
            run=report_file.parent
            tree=run/TREE
            required(tree.with_suffix('.meta'))
            map_file(tree)
            entries=read(tree/'Common/index.json')['assets']
            if not entries or len(entries)!=report['common']['unique_assets']:
                raise ValueError('Incomplete common asset index')
            for i, entry in enumerate(entries):
                rel=Path(entry['path'])
                if rel.anchor or '..' in rel.parts or rel.parts[0]!='Common':
                    raise ValueError('Unexpected path in asset index')
                if (tree/rel).stat().st_size != entry['bytes']:
                    raise ValueError('Asset size mismatch: '+str(rel))
                if i%500 == 0:
                    update(1,'Checking shared files',i,len(entries))
            return run, report
        except (ValueError,TypeError,KeyError,OSError,IndexError,AttributeError) as exc:
            print('Skipping incomplete export',report_file,exc,flush=True)
    return None


def validate_assets(tree):
    path,scene=map_file(tree)
    validate_flags(tree,scene,path)
    validate_weapons(tree)
    update(1,'Verified weapon views and both flag textures',len(weapons.WEAPONS),len(weapons.WEAPONS))
    print('Map verified:',path,flush=True)


def validate_flags(tree,scene,path):
    flags=[a.get('flag_texture') for a in scene['decorations'] if a['class'].casefold()=='flagbase']
    if any(not isinstance(f,str) or not f.strip() for f in flags):
        raise ValueError('Missing flag_texture on a FlagBase in '+str(path))
    if len(flags)!=2 or len({f.casefold() for f in flags})!=2:
        raise ValueError('Expected two distinct team flag textures in '+str(path))
    for flag in flags:
        if not flag.startswith('Assets/Unreal2Unity/') or '..' in Path(flag).parts:
            raise ValueError('Invalid flag texture path: '+flag)
        file=tree/flag[len('Assets/Unreal2Unity/'):]
        if tree.resolve() not in file.resolve().parents or file.suffix.casefold()!='.png':
            raise ValueError('Unexpected flag texture path: '+flag)
        required(file)


def validate_weapons(tree):
    directory=tree/'Common/WeaponBaseline/Botpack'
    report=read(directory/'weapon-baseline.json')
    if report['missing']:
        raise ValueError('Weapon validation failed: '+str(report['missing']))
    catalog=read(directory/'catalog.json')
    required(directory/'Models/models.mtl')
    for i,name in enumerate(weapons.WEAPONS):
        update(1,'Validating '+name,i,len(weapons.WEAPONS))
        rows=[w for w in report['weapons'] if w['name'].casefold()==name.casefold()]
        entries=[w for w in catalog['inventory'] if w['class'].casefold()==name.casefold()]
        if len(rows)!=1 or len(entries)!=1:
            raise ValueError('Missing or ambiguous weapon: '+name)
        for key in ('PlayerViewMesh','PickupViewMesh','ThirdPersonMesh'):
            model=rows[0]['defaults'].get(key)
            if not model or Path(model).name!=model or entries[0]['views'].get(key)!=model:
                raise ValueError('Missing or inconsistent '+name+' '+key)
            required(directory/'Models'/(model+'.obj'))
    return report


def digest(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()


def managed_source(project):
    receipt=project/'UT99-installer-assets-ready.txt'
    if receipt.is_file():
        lines=receipt.read_text(encoding='utf-8-sig').splitlines()
        if len(lines)==2 and lines[0] in (BUILD,BASELINE591,BASELINE59,BASELINE581,BASELINE58,BASELINE57,BASELINE56,BASELINE55,BASELINE54,BASELINE53,BASELINE52,BASELINE5,PREVIOUS) and lines[1]:
            return Path(lines[1])
    return None


def upgrade(project,source,logs,adopt=False,repairs=()):
    receipt=project/'UT99-installer-assets-ready.txt'
    tree=project/'Assets/Unreal2Unity'
    original=managed_source(project)
    if (original is None and (not adopt or receipt.exists())) or (original is not None and original.resolve()!=source.resolve()):
        raise RuntimeError('Cannot verify installer ownership and source for '+str(tree))
    if not repairs: validate_assets(tree)
    prior=[read(Path(__file__).parent/('baseline'+n+'.json')) for n in ('4','5','52','53','54','55','56','57','58','581','59','591')]
    legacy=read(Path(__file__).parent/'legacy-importers.json')
    files=dict(unitypackage.importer_files())
    changes=list(repairs)
    managed=dict.fromkeys([key for version in prior for key in version]+list(NEW_FILES))
    for key in (files if adopt else managed):
        dest=tree/key
        if dest.is_symlink() or tree.resolve() not in dest.resolve().parents:
            raise RuntimeError('Unexpected linked path: '+str(dest))
        if (key in NEW_FILES or adopt) and not dest.exists():
            if dest.with_suffix(dest.suffix+'.meta').exists():
                raise RuntimeError('Orphan metadata preserved: '+str(dest))
            changes.append((dest,files[key]))
            continue
        old=digest(required(dest))
        if old==digest(files[key]):
            continue
        if not any(old==version.get(key) for version in prior) and old not in legacy.get(key,[]):
            raise RuntimeError('Locally edited file preserved. Cannot auto-update '+str(dest))
        changes.append((dest,files[key]))
    if not changes and receipt.is_file() and receipt.read_text(encoding='utf-8-sig').splitlines()[0]==BUILD:
        print('Verified installed Baseline 5.10 files.',flush=True)
        return
    backup=logs/'before-update'
    backup.mkdir()
    with tempfile.TemporaryDirectory(prefix='Face5-update-',dir=project) as folder:
        root=Path(folder)
        new=root/'receipt'
        new.write_text(BUILD+'\n'+str(source.resolve()),encoding='utf-8')
        changes.append((receipt,new))
        additions={dest for dest,_ in changes if not dest.exists()}
        for dest,_ in changes:
            if dest in additions:
                dest.parent.mkdir(exist_ok=True,parents=True)
                continue
            saved=backup/dest.relative_to(project)
            saved.parent.mkdir(parents=True,exist_ok=True)
            shutil.copy2(dest,saved)
        applied=[]
        try:
            for i,(dest,src) in enumerate(changes):
                if dest==receipt and repairs:
                    validate_assets(tree)
                update(1,'Updating '+dest.name,i,len(changes))
                if (project/'Temp/UnityLockfile').exists():
                    raise RuntimeError('Close Unity and retry.')
                saved=backup/dest.relative_to(project)
                if (dest in additions and dest.exists()) or (dest not in additions and digest(dest)!=digest(saved)):
                    raise RuntimeError('File changed during update: '+str(dest))
                temp=root/'pending'
                shutil.copyfile(src,temp)
                temp.replace(dest)
                applied.append(dest)
        except BaseException:
            for dest in reversed(applied):
                if dest in additions:
                    dest.unlink()
                else:
                    shutil.copy2(backup/dest.relative_to(project),dest)
            raise
    print('Applied update. Backup:',backup,flush=True)
    return True
