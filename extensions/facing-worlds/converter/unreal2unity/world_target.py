"""Choose one Unity world and refuse to silently change its identity."""
import json
import re
import shutil
from pathlib import Path

PIN='ProjectSettings/FacingWorlds.json'
NEW='Assets/UT99Worlds/CTF-Face.unity'

def checked(project,name):
    path=Path(name)
    if path.is_absolute() or path.drive or '..' in path.parts or path.parts[:1]!=('Assets',) or path.suffix.lower()!='.unity':
        raise ValueError('Expected a .unity scene under this project’s Assets folder: '+str(name))
    resolved=(project/path).resolve()
    if resolved!=project/path or project/'Assets' not in resolved.parents:
        raise ValueError('Linked or external scene path: '+str(path))
    return resolved

def guid(scene):
    meta=Path(str(scene)+'.meta')
    if not meta.is_file() or meta.is_symlink():
        raise ValueError('Scene metadata missing. Restore the matching .unity.meta for '+str(scene))
    found=re.findall(r'^guid:\s*([a-f0-9]{32})\s*$',meta.read_text(encoding='utf-8-sig'),re.M)
    if len(found)!=1: raise ValueError('Invalid Unity scene GUID in '+str(meta))
    return found[0]

def pick(project):
    from tkinter import Tk, filedialog
    root=Tk()
    try:
        root.withdraw()
        root.attributes('-topmost',True)
        name=filedialog.askopenfilename(parent=root,title='Choose the existing VRChat world scene once (keep its Blueprint ID)',
             initialdir=str(project/'Assets'),filetypes=[('Unity scene','*.unity')])
    finally: root.destroy()
    if not name: raise RuntimeError('No world selected. Nothing installed.')
    return Path(name).resolve().relative_to(project).as_posix()

def failed_choice(project,logs):
    if not logs: return None
    for run in sorted(logs.parent.glob('20*-*'),reverse=True):
        if run==logs: continue
        record=run/'installer.log'
        if not record.is_file(): continue
        try:
            lines=record.read_text(encoding='utf-8-sig',errors='replace').splitlines()
            if 'Refreshing active project: '+str(project) not in lines: continue
            if not (run/'failure.txt').is_file(): return None
            names=[x[len('[0/5 complete] World    '):] for x in lines if x.startswith('[0/5 complete] World    ')]
            if len(names)!=1: return None
            path=checked(project,names[0])
            prior=run/'before-world'/path.relative_to(project)
            if prior.is_file() and path.is_file() and guid(prior)==guid(path):
                print('Reusing verified scene selection:',path,flush=True)
                return path
            return None
        except (ValueError,OSError):
            return None
    return None


def select(project,explicit=None,logs=None):
    pin=project/PIN
    if pin.exists():
        data=json.loads(pin.read_text(encoding='utf-8-sig'))
        if not isinstance(data.get('blueprint'),str):
            raise ValueError('Missing world identifier field in '+str(pin))
        path=checked(project,data['path'])
        if not path.is_file() or guid(path)!=data['guid']:
            raise ValueError('Pinned world missing or replaced. Restore its scene and .meta: '+str(path))
        if data['blueprint']:
            with path.open('rb') as stream:
                if stream.read(5)==b'%YAML':
                    keys=[line.split(b':',1)[1].strip().strip(b'"').decode('ascii') for line in stream
                          if line.lstrip().startswith(b'blueprintId:')]
                    if keys and data['blueprint'] not in keys:
                        raise ValueError('World link changed or detached. Restore '+data['blueprint']+' before refreshing.')
        if explicit and checked(project,explicit)!=path: raise ValueError('Another world is already pinned.')
        return path
    if explicit:
        path=checked(project,explicit)
        if not path.is_file(): raise FileNotFoundError(path)
    else:
        selected=failed_choice(project,logs)
        if selected: return selected
        scenes=[p for p in (project/'Assets').rglob('*.unity') if 'Editor' not in p.parts and not any(x.startswith('.') for x in p.relative_to(project).parts)]
        if not scenes:
            path=checked(project,NEW)
            if Path(str(path)+'.meta').exists(): raise ValueError('Restore the missing scene beside its existing metadata: '+str(path))
            return path
        path=checked(project,scenes[0].relative_to(project) if len(scenes)==1 else pick(project))
    guid(path)
    return path

def backup(project,scene,logs):
    for src in (scene,Path(str(scene)+'.meta'),project/PIN,project/'ProjectSettings/FacingWorldsOptions.json'):
        if src.is_file():
            dest=logs/'before-world'/src.relative_to(project)
            dest.parent.mkdir(parents=True,exist_ok=True)
            shutil.copy2(src,dest)

def verify(project,scene,original,logs):
    if not scene.is_file() or not scene.stat().st_size: raise RuntimeError('World scene was not saved.')
    data=json.loads((project/PIN).read_text(encoding='utf-8-sig'))
    if checked(project,data['path'])!=scene or data['guid']!=guid(scene) or (original and data['guid']!=original):
        raise RuntimeError('Scene identity changed. Check before-world and the setup report.')
    blueprint=data['blueprint']
    previous=logs/'before-world'/PIN
    if previous.is_file():
        prior=json.loads(previous.read_text(encoding='utf-8-sig'))['blueprint']
        if prior and blueprint!=prior:
            raise RuntimeError('Saved Blueprint ID changed. Restore the scene from before-world before publishing.')
    if blueprint and not re.fullmatch(r'wrld_[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}',blueprint):
        raise RuntimeError('Unexpected VRChat world identifier.')
    return blueprint
