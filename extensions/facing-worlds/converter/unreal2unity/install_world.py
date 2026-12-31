"""Consolidated clean-project installation; never deletes existing assets."""
import argparse
import json
import shutil
import sys
import tempfile
import traceback
from pathlib import Path
from . import game, weapons, flags, resume, unitypackage as up
from .progress import update



def fill_missing(project, staged):
    """Add only missing export data. The script upgrade has its own hash and rollback checks."""
    target=project/'Assets/Unreal2Unity'
    scripts=dict(up.importer_files())
    pending=[]
    for src in staged.rglob('*'):
        if not src.is_file(): continue
        rel=src.relative_to(staged)
        dest=target/rel
        if dest.is_symlink() or target not in dest.resolve().parents:
            raise RuntimeError('Linked file preserved: '+str(dest))
        if rel.as_posix()=='Common/index.json' and dest.is_file():
            if not isinstance(resume.read(dest).get('assets'),list):
                raise ValueError('Invalid existing shared index preserved: '+str(dest))
            continue
        if rel.as_posix() in scripts or (src.suffix=='.meta' and
               (rel.with_suffix('').as_posix() in scripts or dest.exists() or dest.with_suffix('').exists())):
            continue
        if dest.exists():
            if not dest.is_file() or resume.digest(dest)!=resume.digest(src):
                raise RuntimeError('Existing export differs. Preserved '+str(dest))
        else:
            if Path(str(dest)+'.meta').exists():
                raise RuntimeError('Existing metadata preserved for '+str(dest))
            pending.append((src,dest))
    created=[]
    try:
        for src,dest in pending:
            if (project/'Temp/UnityLockfile').exists(): raise RuntimeError('Close Unity before installing missing assets.')
            dest.parent.mkdir(parents=True,exist_ok=True)
            with src.open('rb') as source, dest.open('xb') as out:
                created.append(dest)
                shutil.copyfileobj(source,out)
        resume.validate_assets(target)
    except BaseException:
        for path in reversed(created): path.unlink()
        raise
    print('Added missing export files:',len(created),flush=True)


def install(source, project, output, *, fill=False):
    source, project, output = map(lambda p: Path(p).resolve(), (source, project, output))
    for folder in ('Assets', 'Packages', 'ProjectSettings'):
        if not (project / folder).is_dir():
            raise ValueError('Select a VRChat Worlds project root: missing ' + folder)
    manifests = [project / 'Packages' / n for n in ('manifest.json', 'vpm-manifest.json')]
    if not any(p.is_file() and 'com.vrchat.worlds' in p.read_text(encoding='utf-8-sig') for p in manifests):
        raise ValueError('VRChat Worlds SDK not listed. Create a Worlds project in Creator Companion first.')
    target = project / 'Assets' / 'Unreal2Unity'
    if fill and (not target.is_dir() or target.resolve()!=target): raise ValueError('Missing or linked asset tree.')
    if not fill and (target.exists() or target.with_suffix('.meta').exists()):
        raise FileExistsError('Existing Unreal2Unity installation found. Use the 5.9.1 launcher to refresh the existing world.')
    if project == output or project in output.parents:
        raise ValueError('Choose an export folder outside the Unity project.')
    paths = game.scan(source)
    botpacks = [p for p in paths if p.name.lower() == 'botpack.u']
    if len(botpacks) != 1 or not any(p.suffix.lower() == '.unr' for p in paths):
        raise ValueError('Expected one Botpack.u and at least one map in the original game installation.')
    output.mkdir(parents=True, exist_ok=True)
    recovered=resume.find_export(source,output,paths)
    if recovered:
        run,report=recovered
        print('Reusing completed extraction:',run,flush=True)
    else:
        update(1,'Extracting map and shared assets')
        run,report=game.extract(source,output,set(game.CATEGORIES),unity=False,
            vrchat_conversion=True,common=True,only_map='CTF-Face',
            progress=lambda i,n,msg: update(1,msg,i,n))
        run=Path(run)
    tree = run / 'Copy-to-Assets' / 'Unreal2Unity'
    if report['status'] != 'Finished' or not report.get('common', {}).get('map_count'):
        raise RuntimeError('Map extraction did not complete: ' + str(run / 'report.json'))
    if report['results'].get('failed', 0):
        raise RuntimeError('Extraction failures; no project files installed. See ' + str(run / 'report.json'))
    resume.map_file(tree)
    if fill and (not target.is_dir() or target.resolve()!=target): raise ValueError('Missing or linked asset tree.')
    if not fill and (target.exists() or target.with_suffix('.meta').exists()):
        raise FileExistsError('Destination changed during extraction; installation stopped.')
    with tempfile.TemporaryDirectory(prefix='UT99-install-',dir=project) as staging:
        staged=Path(staging)/'Unreal2Unity'
        update(1,'Counting shared files')
        excluded=tree/'Common/WeaponBaseline'
        count=sum(1 for p in tree.rglob('*') if p.is_file() and excluded not in p.parents)
        copied=0
        def copy(src,dst):
            nonlocal copied
            shutil.copy2(src,dst)
            copied+=1
            if copied%250==0 or copied==count:
                update(1,'Copying shared files',copied,count)
            return dst
        shutil.copytree(tree,staged,copy_function=copy,
            ignore=lambda folder,names: ['WeaponBaseline'] if Path(folder)==excluded.parent else [])
        baseline=staged/'Common/WeaponBaseline/Botpack'
        update(1,'Exporting and validating weapon models')
        if weapons.export(botpacks[0],baseline,progress=lambda msg,i,n: update(1,msg,i,n)):
            diag=Path(tempfile.mkdtemp(prefix='Weapon-diagnostics-',dir=output))
            shutil.copy2(baseline/'weapon-baseline.json',diag)
            raise RuntimeError('Unresolved weapons. See '+str(diag/'weapon-baseline.json'))
        # Refresh bundled scripts even when reusing an older extraction.
        for key, file in up.importer_files():
            dest=staged/key
            dest.parent.mkdir(parents=True,exist_ok=True)
            shutil.copy2(file,dest)
        update(1,'Resolving red and blue flag textures')
        flags.resolve(source,botpacks[0],staged)
        resume.validate_assets(staged)
        shutil.copy2(tree.with_suffix('.meta'), Path(staging) / 'Unreal2Unity.meta')
        if fill:
            fill_missing(project,staged)
        else:
            if (project/'Temp/UnityLockfile').exists(): raise RuntimeError('Close Unity and retry.')
            staged.rename(target)
            (Path(staging) / 'Unreal2Unity.meta').rename(target.with_suffix('.meta'))
    print('Installed assets:', target)
    print('Extraction report:', run / 'report.json')



def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--game', type=Path)
    parser.add_argument('--project', type=Path)
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    if not all((args.game, args.project, args.output)):
        from tkinter import Tk, filedialog
        root = Tk(); root.withdraw()
        for key, title in [('game','Select original Unreal Tournament folder'), ('project','Select CLEAN VRChat Worlds project'), ('output','Select export workspace outside Unity')]:
            if getattr(args,key) is None:
                value = filedialog.askdirectory(title=title)
                if not value: return 1
                setattr(args,key,Path(value))
        root.destroy()
    try:
        install(args.game,args.project,args.output)
    except Exception:
        traceback.print_exc()
        return 1
    return 0

if __name__ == '__main__':
    sys.exit(main())
