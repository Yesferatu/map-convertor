"""Non-destructive Windows orchestration of the existing world installer."""
import argparse
import json
import time
import shutil
import os
import subprocess
import sys
import traceback
from pathlib import Path
from datetime import datetime
from .install_world import install
from . import hud_resources, local_audio, visuals, scene_setup, world_target, resume, migration
from .batch_checks import check_log, UdonImportError

from .resume import BUILD, managed_source, upgrade
from .progress import update
from .project_lock import single_update, wait_for_project
BASE = Path.home()/'Development'
ACTIVE_PROJECT = None

def choose_project():
    from tkinter import Tk, filedialog
    window = Tk()
    window.withdraw()
    try:
        chosen = filedialog.askdirectory(title='Select the existing VRChat Worlds project containing Assets')
    finally:
        window.destroy()
    if not chosen:
        raise ValueError('Project selection cancelled.')
    return Path(chosen)

EXPECTED_UNITY = '2022.3.22f1'

def valid_game(p):
    return (p/'System'/'Botpack.u').is_file() and (p/'Maps').is_dir()

def game_path(explicit):
    if explicit:
        if not valid_game(explicit): raise ValueError('Invalid UT99 directory: '+str(explicit))
        return explicit
    roots = [BASE, Path(r'C:\Games'), Path(r'D:\Games'), Path(r'C:\UnrealTournament'), Path(r'D:\UnrealTournament')]
    for drive in ('C:', 'D:', 'E:'):
        for suffix in (r'\Program Files (x86)\Steam\steamapps\common\Unreal Tournament', r'\SteamLibrary\steamapps\common\Unreal Tournament', r'\GOG Games\Unreal Tournament GOTY'):
            roots.append(Path(drive+suffix))
    candidates=[]
    for root in roots:
        for p in [root]+([x for x in root.iterdir() if x.is_dir()] if root.is_dir() else []):
            if valid_game(p) and p.resolve() not in candidates: candidates.append(p.resolve())
    if len(candidates)==1: return candidates[0]
    from tkinter import Tk, filedialog
    window=Tk(); window.withdraw()
    value=filedialog.askdirectory(title='Locate original Unreal Tournament installation (one-time)')
    window.destroy()
    if not value or not valid_game(Path(value)): raise ValueError('Original UT99 installation not found.')
    return Path(value)

def tail(log, limit=16384):
    if not log or not log.exists():
        return ''
    try:
        with log.open('rb') as f:
            f.seek(max(0,log.stat().st_size-limit))
            return f.read().decode('utf-8',errors='replace')
    except OSError:
        return ''


def run(command, log, timeout=3600, unity_log=None, stage=0):
    command = [str(x) for x in command]
    print('Running:', subprocess.list2cmdline(command), flush=True)
    with log.open('w', encoding='utf-8') as out:
        process = subprocess.Popen(command, stdout=out, stderr=subprocess.STDOUT)
        start = time.monotonic()
        next_tick=start+5
        while process.poll() is None:
            if time.monotonic()-start > timeout:
                if os.name == 'nt':
                    subprocess.run(['taskkill','/PID',str(process.pid),'/T','/F'], capture_output=True, timeout=30)
                else: process.kill()
                process.wait(timeout=30)
                raise RuntimeError('Command timed out. See '+str(unity_log or log))
            time.sleep(2)
            if time.monotonic()>=next_tick:
                next_tick=time.monotonic()+6
                lines=tail(unity_log or log,4096).strip().splitlines()
                recent=lines[-1].strip()[:180] if lines else 'Waiting for output'
                path=unity_log or log
                try:
                    stamp=f'{max(0,int(time.time()-path.stat().st_mtime))}s since last log write'
                except OSError:
                    stamp='Waiting for log'
                details=tail(log.parent/'setup-report.txt').strip().splitlines() if stage==3 else []
                if details and len(details)<=len(scene_setup.STEPS):
                    update(stage,details[-1]+'  |  '+stamp,len(details),len(scene_setup.STEPS))
                else:
                    update(stage,f'{path.name}  |  {stamp}  |  {recent}')
    if process.returncode:
        print(tail(log),flush=True)
        if unity_log:
            print(tail(unity_log),flush=True)
    if unity_log:
        check_log(unity_log,process.returncode)
    elif process.returncode:
        raise RuntimeError(f'Command failed ({process.returncode}). See {log}')

def valid_project(project):
    if not all((project/x).is_dir() for x in ('Assets','Packages','ProjectSettings')): return False
    if not (project/'ProjectSettings/ProjectVersion.txt').is_file(): return False
    for name in ('manifest.json','vpm-manifest.json'):
        try:
            data=json.loads((project/'Packages'/name).read_text(encoding='utf-8-sig'))
            if any('com.vrchat.worlds' in data.get(k,{}) for k in ('dependencies','locked')): return True
        except (OSError,ValueError,TypeError): pass
    return False

def unity_path(project, explicit):
    version=next(x.split(':',1)[1].strip() for x in (project/'ProjectSettings/ProjectVersion.txt').read_text(encoding='utf-8-sig').splitlines() if x.startswith('m_EditorVersion:'))
    paths=[explicit] if explicit else [Path(os.environ.get('ProgramFiles',r'C:\Program Files'))/'Unity/Hub/Editor'/version/'Editor/Unity.exe',BASE/'Unity/Hub/Editor'/version/'Editor/Unity.exe']
    if not explicit:
        try:
            hub=json.loads((Path(os.environ.get('APPDATA',''))/'UnityHub/editors.json').read_text(encoding='utf-8-sig'))
            for entry in hub if isinstance(hub,list) else hub.values():
                if isinstance(entry,dict) and entry.get('version')==version and entry.get('location'):
                    location=Path(entry['location']); paths.extend([location,location/'Editor/Unity.exe',location/'Unity.exe'])
        except (OSError,ValueError,TypeError): pass
    for p in paths:
        if p and p.is_file(): return p
    raise RuntimeError('Unity '+version+' not found. Install it through Creator Companion or pass --unity.')

def project_version(project):
    return next(x.split(':',1)[1].strip() for x in (project/'ProjectSettings/ProjectVersion.txt').read_text(encoding='utf-8-sig').splitlines() if x.startswith('m_EditorVersion:'))

def main():
    p=argparse.ArgumentParser(description='Refresh a single VRChat world in place')
    p.add_argument('--project',type=Path,default=ACTIVE_PROJECT)
    p.add_argument('--game',type=Path)
    p.add_argument('--output',type=Path,default=BASE/'UT99-Face-Exports')
    p.add_argument('--unity',type=Path)
    p.add_argument('--scene',help='First setup only, project-relative Assets/...unity')
    p.add_argument('--prepare',action='store_true',help='Force Unity program preparation')
    a=p.parse_args()
    logs=BASE/'UT99-Installer-Logs'/datetime.now().strftime('%Y%m%d-%H%M%S-%f')
    logs.mkdir(parents=True)
    update(0,'Checking the active VRChat world',logs=logs)
    print('Logs:',logs,flush=True)
    try:
        options=scene_setup.configure(logs)
        project=(a.project or choose_project()).resolve()
        if not valid_project(project) or project_version(project)!=EXPECTED_UNITY:
            raise RuntimeError('Expected an existing Unity '+EXPECTED_UNITY+' VRChat Worlds project at '+str(project))
        if not (project/'Packages/com.vrchat.worlds/package.json').is_file() and not any((project/'Library/PackageCache').glob('com.vrchat.worlds@*/package.json')):
            raise RuntimeError('Restore Worlds dependencies in Creator Companion for '+str(project)+'. Packages and settings were left alone.')
        editor=unity_path(project,a.unity)
        print('Refreshing active project:',project,flush=True)
        with single_update(project):
            target=project/'Assets/Unreal2Unity'
            if target.resolve()!=target or target.is_symlink(): raise ValueError('Linked project asset tree preserved.')
            def can_recover():
                return valid_project(project) and project_version(project)==EXPECTED_UNITY
            wait_for_project(project,logs,can_recover)
            scene=world_target.select(project,a.scene,logs)
            scene_path=scene.relative_to(project).as_posix()
            original=world_target.guid(scene) if scene.exists() else ''
            world_target.backup(project,scene,logs)
            update(0,'World    '+scene_path)
            update(1,'Checking map and weapons')
            receipt=project/'UT99-installer-assets-ready.txt'
            source=managed_source(project)
            if receipt.exists() and not source: raise RuntimeError('Unknown installer receipt preserved: '+str(receipt))
            if source and a.game and source.resolve()!=a.game.resolve(): raise ValueError('Game folder differs from the recorded source.')
            if not source: source=game_path(a.game)
            if target.exists():
                adopt=not receipt.exists()
                if adopt: print('Checking existing assets against known versions before adoption.',flush=True)
                try:
                    resume.validate_assets(target)
                except (FileNotFoundError,ValueError,KeyError) as exc:
                    print('Installed asset check:',exc,flush=True)
                    has_face=any(p.parent.name.casefold() in ('ctf-face_vrchat','ctf-face') for p in (target/'Maps').rglob('scene.json'))
                    if has_face:
                        changed=migration.repair(project,source,logs,adopt)
                        poses={}
                    elif adopt:
                        install(source,project,a.output,fill=True)
                        poses=visuals.prepare(source,target)
                        changed=upgrade(project,source,logs,adopt=True)
                    else:
                        raise
                else:
                    poses=visuals.prepare(source,target)
                    changed=upgrade(project,source,logs,adopt=adopt)
            else:
                if receipt.exists(): raise RuntimeError('Managed asset folder missing. Restore '+str(target))
                install(source,project,a.output)
                receipt.write_text(BUILD+'\n'+str(source.resolve()),encoding='utf-8')
                poses=visuals.prepare(source,target)
                changed=True
            poses.update(local_audio.prepare(source,target))
            if poses: visuals.install_additions(project,poses)
            quick=not changed and not a.prepare and (project/world_target.PIN).is_file() and (project/'Library/ScriptAssemblies').is_dir()
            marker=project/'UT99-assembly-result.txt'
            scene_file=project/'UT99-generated-scene.txt'
            wait_for_project(project,logs,can_recover,2)
            update(2,'Checking local TextMesh Pro resources for the HUD')
            (project/'Assets/SerializedUdonPrograms').mkdir(exist_ok=True)
            if not hud_resources.prepare(project,project):
                quick=False
                update(2,'Letting Unity resolve the project packages')
                unity_log=logs/'ResolvePackages.unity.log'
                run([editor,'-batchmode','-quit','-projectPath',project,'-logFile',unity_log],
                    logs/'ResolvePackages.process.log',unity_log=unity_log,stage=2)
                wait_for_project(project,logs,can_recover,2)
                if not hud_resources.prepare(project,project):
                    raise RuntimeError('Missing TextMesh Pro essential resources in the Unity package cache. See '+str(unity_log))
            for stage,method in enumerate(('PrepareBatch','BuildBatch'),2):
                if quick and method=='PrepareBatch':
                    update(2,'Reusing installed programs. Unity will verify compiled assets.')
                    continue
                for attempt in range(2):
                    wait_for_project(project,logs,can_recover,stage)
                    name=method+('.retry' if attempt else '')
                    unity_log=logs/(name+'.unity.log')
                    setup_args=['-ut99Setup',options,'-ut99Scene',scene_path,'-ut99Guid',original or 'new'] if method=='BuildBatch' else []
                    update(stage,'Refreshing the scene, sky, teleporters and gameplay' if setup_args else 'Preparing Unity and Udon programs')
                    if marker.exists(): marker.unlink()
                    if method=='BuildBatch' and scene_file.exists(): scene_file.unlink()
                    try:
                        run([editor,'-batchmode','-quit','-projectPath',project,'-executeMethod',
                             'Unreal2Unity.Unreal2UnityWorldInstaller.'+method,'-ut99Map','CTF-Face',*setup_args,'-logFile',unity_log],
                             logs/(name+'.process.log'),unity_log=unity_log,stage=stage)
                    except UdonImportError as exc:
                        if attempt or method!='PrepareBatch':
                            raise
                        print(str(exc),flush=True)
                        update(stage,'Unity interrupted Udon import. Retrying preparation once in a new editor process.')
                        continue
                    if not marker.is_file() or marker.read_text(encoding='utf-8-sig').strip()!='OK':
                        raise RuntimeError('Unity did not confirm '+method+'. See '+str(unity_log))
                    break
            update(4,'Verifying the generated scene and starting Unity')
            if scene_file.read_text(encoding='utf-8-sig').strip()!=scene_path:
                raise RuntimeError('Unexpected scene. See the setup log.')
            blueprint=world_target.verify(project,scene,original,logs)
            print('VRChat Blueprint ID:',blueprint or 'Unlinked. Check the SDK before publishing.',flush=True)
            reviews=scene_setup.verify_report(logs,scene,scene_path)
            subprocess.Popen([str(editor),'-projectPath',str(project),'-openfile',str(scene)])
            update(5,'Opening '+scene_path+'    |    '+(blueprint or 'No Blueprint ID attached')+('    |    Check setup-report.txt' if reviews else ''))
            print('Saved scene:',scene,flush=True)
            print("Refresh in Unity with Tools > Facing Worlds > Refresh world:",project,flush=True)
            return 0
    except Exception:
        detail=traceback.format_exc()
        (logs/'failure.txt').write_text(detail,encoding='utf-8')
        print(detail,flush=True)
        print('Logs:',logs,flush=True)
        return 1

if __name__=='__main__': sys.exit(main())
