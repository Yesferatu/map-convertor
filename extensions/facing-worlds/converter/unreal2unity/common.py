"""One Unity import tree per batch with shared content and local map placements."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import tempfile
from . import unitypackage as up, map_key

BASE = 'Assets/Unreal2Unity/'
MEDIA = {'.png':'Textures','.obj':'Models','.ogg':'Audio','.wav':'Audio',
         '.it':'Music','.xm':'Music','.s3m':'Music','.mod':'Music','.mp3':'Music',
         '.aif':'Audio','.aiff':'Audio','.flac':'Audio','.mid':'Music','.midi':'Music',
         '.bin':'Audio','.smp':'Audio','.opus':'Audio','.voc':'Audio'}


def save(p, data):
    p.parent.mkdir(parents=True,exist_ok=True)
    p.write_text(json.dumps(data,indent=2),encoding='utf8')


def model(data):
    # Resolve skins per usage in Unity. The material slot names are part of mesh identity.
    lines = data.decode('utf8').splitlines()
    lines = [x for x in lines if not x.startswith(('mtllib ','o ','#'))]
    return ('mtllib slots.mtl\no Mesh\n'+'\n'.join(lines)+'\n').encode()


class SharedBatch:
    def __init__(self, run, packages):
        self.run = Path(run)
        self.root = self.run/'Copy-to-Assets'/'Unreal2Unity'
        self.root.mkdir(parents=True,exist_ok=False)
        self.packages = packages
        self.index = {}
        self.refs = []
        self.maps = []
        self.avoided = 0
        self.used = set()
        self.scripts = list(up.importer_files())
        required={'Common/Items/'+k+'.json' for k in ('Ammo','Armor','Health','Powerups','Weapons')}
        required.update('Common/Runtime/UT99'+k+'.cs' for k in ('Ammo','Pickup','Player','Powerups','TestStation','Vitals'))
        required.update('Editor/Unreal2Unity'+k+'Importer.cs' for k in ('','Common','Interaction','Pickup','VRChat','Bsp','Catalog'))
        required.update(('Unreal2UnityPortal.cs','DirectionalSky.shader'))
        missing=required-{k for k,_ in self.scripts}
        if missing:
            raise FileNotFoundError('Extract the entire converter ZIP. Missing: '+', '.join(sorted(missing)))
        for key,file in self.scripts:
            target = self.root/key
            target.parent.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(file,target)
        if packages:
            (self.run/'Packages').mkdir()

    def share(self, file, kind):
        data = file.read_bytes()
        ext = file.suffix.lower()
        if ext=='.obj':
            data = model(data)
        digest = hashlib.sha256(data).hexdigest()
        key = (ext,digest)
        if key in self.index:
            self.avoided += len(data)
            entry=self.index[key]
            entry['references']+=1
            return entry['path']
        stem = re.sub('[^a-zA-Z0-9_-]','_',file.stem)[:36]
        if stem.upper() in {"CON","AUX","NUL","PRN"} or re.fullmatch(r"(COM|LPT)[1-9]",stem,re.I):
            stem = "_"+stem
        bucket = 'Common/'+kind+'/'+digest[:20]+'/'
        rel = bucket+stem+ext
        path = self.root/rel
        path.parent.mkdir(parents=True,exist_ok=True)
        path.write_bytes(data)
        if ext=='.obj':
            names = dict.fromkeys(l[7:].strip() for l in data.decode().splitlines() if l.startswith('usemtl '))
            (path.parent/'slots.mtl').write_text(''.join('newmtl '+n+'\nKd 1 1 1\n' for n in names),encoding='utf8')
        self.index[key]=dict(path=rel,sha256=digest,bytes=len(data),references=1)
        return rel

    def add(self, src, row):
        is_map = row['task']=='Maps'
        filename = 'scene.json' if is_map else 'catalog.json'
        if (src/filename).is_symlink(): raise ValueError('Unexpected linked manifest')
        data = json.loads((src/filename).read_text(encoding='utf-8-sig'))
        if is_map:
            if data.get('common_assets') is not None:
                raise ValueError('Already a shared map. Use the existing Copy-to-Assets folder.')
            stem = map_key(Path(data['meta']['source']).stem)+('_VRChat' if data.get('vrchat_conversion') else '')
            rel = 'Maps/'+stem
            original=rel
            n=1
            while rel.casefold() in self.used:
                n+=1
                rel=original+'_'+str(n)
            if 'vrchat' in data['meta']:
                data['meta']['vrchat']['unity_folder']=BASE+rel
                row['vrchat']=data['meta']['vrchat']
        else:
            rel='Common/Catalogs/'+src.parent.name+'/'+src.name
        self.used.add(rel.casefold())
        target=self.root/rel
        target.mkdir(parents=True,exist_ok=False)
        lookup={}
        mtls=[]
        for f in sorted(src.rglob('*')):
            if not f.is_file() or f.name==filename: continue
            if f.is_symlink() or src.resolve() not in f.resolve().parents:
                raise ValueError('Unexpected link inside export')
            local=f.relative_to(src).as_posix()
            ext=f.suffix.lower()
            if ext in ('.unitypackage','.meta') or f.name.startswith('.'): continue
            if ext=='.mtl':
                mtls.append((f,local))
                continue
            if is_map and (local=='geometry.bytes' or (ext=='.obj' and not f.name.startswith('mesh_'))):
                (target/local).parent.mkdir(parents=True,exist_ok=True)
                shutil.copyfile(f,target/local)
                continue
            if ext not in MEDIA:
                raise ValueError('Unsupported shared file: '+local)
            kind=MEDIA[ext]
            if local.startswith('UI/'):kind='UI'
            if local.startswith('fire/'):kind='Fire'
            lookup[local]=self.share(f,kind)
        for f,local in mtls:
            dest=target/local
            dest.parent.mkdir(parents=True,exist_ok=True)
            lines=[]
            for line in f.read_text(encoding='utf8').splitlines():
                if line.startswith('map_Kd ') and is_map:
                    texture=lookup.get(line[7:].strip())
                    if texture:
                        line='map_Kd '+Path(os.path.relpath(self.root/texture,dest.parent)).as_posix()
                lines.append(line)
            dest.write_text('\n'.join(lines)+'\n',encoding='utf8')
        data['common_assets']=[dict(key=k,path=v) for k,v in sorted(lookup.items())]
        data['common_version']=1
        self.refs.extend(lookup.values())
        if is_map:
            for obj in data.get('pickups',[])+data.get('decorations',[])+data.get('effects',[]):
                if obj.get('file') and obj['file'] not in lookup:
                    raise ValueError('Missing model '+obj['file'])
            self.maps.append(rel)
            data['meta']['counts'].pop('package_assets',None)
            data.pop('unity_package',None)
            if row.get('map_details'): row['map_details'].pop('package_assets',None)
            row.pop('unity_package',None)
        save(target/filename,data)
        row['common_references']=len(lookup)
        if self.packages and is_map:
            b=up.Builder()
            b.add_tree(BASE+rel,str(target))
            package='Packages/'+target.name+'.unitypackage'
            b.write(str(self.run/package))
            row['unity_package']=package
        row['output']=target.relative_to(self.run).as_posix()
        return target

    def finish(self):
        missing=[r for r in set(self.refs) if not (self.root/r).is_file()]
        if missing: raise IOError('Missing Common asset '+missing[0])
        summary=dict(unique_assets=len(self.index),reused=len(self.refs)-len(self.index),
                     bytes_avoided=self.avoided,map_count=len(self.maps),root='Copy-to-Assets/Unreal2Unity')
        save(self.root/'Common/index.json',dict(summary=summary,assets=list(self.index.values())))
        if self.packages:
            b=up.Builder()
            b.add_tree(BASE+'Common',str(self.root/'Common'))
            for key,file in self.scripts:
                if not key.startswith('Common/'): b.add_file(BASE+key,str(file))
            b.write(str(self.run/'Packages/Common.unitypackage'))
        for f in sorted(self.root.rglob('*'))+[self.root]:
            path='Assets/'+f.relative_to(self.root.parent).as_posix()
            f.with_name(f.name+'.meta').write_bytes(up._meta(up.guid_for(path),f.is_dir(),path))
        (self.run/'INSTALL.txt').write_text(
            'Facing Worlds 5.8.1 uses this folder as an export cache. Keep its contents together.\n'
            'Run Install Facing Worlds 5.8.1.cmd for installation or a release update.\n'
            'Use Tools > Facing Worlds > Refresh world for the installed scene.\n'
            'Review report.json for failed or incomplete files.\n'+
            ('Alternative: import Packages/Common.unitypackage once, then each desired map package from this same run.\n' if self.packages else ''),encoding='utf8')
        return summary


def migrate(report_file, output, packages=False):
    report_file=Path(report_file).resolve()
    base=report_file.parent
    report=json.loads(report_file.read_text(encoding='utf-8-sig'))
    if report.get('common') or report.get('status')!='Finished':
        raise ValueError('Choose a finished original batch report, not an existing shared export.')
    rows=[r for r in report['files'] if r.get('output') and r.get('status') in ('ok','review')]
    if not any(r.get('task')=='Maps' for r in rows):raise ValueError('No converted maps in report.')
    output=Path(output).resolve()
    if output==base or base in output.parents or any((p/'ProjectSettings/ProjectVersion.txt').exists() for p in [output,*output.parents]):
        raise ValueError('Choose an output outside the original run and outside your Unity project.')
    output.mkdir(exist_ok=True,parents=True)
    run=Path(tempfile.mkdtemp(prefix='UT99-Common-',dir=output))
    batch=SharedBatch(run,packages)
    for i,row in enumerate(rows):
        src=(base/row['output']).resolve()
        if base not in src.parents or not src.is_dir(): raise ValueError('Missing or external export '+str(src))
        print(i+1,'/',len(rows),row['source'],flush=True)
        batch.add(src,row)
    for row in report['files']:
        if row.get('status') not in ('ok','review'):
            row.pop('output',None)
            row.pop('unity_package',None)
    report['common']=batch.finish()
    save(run/'report.json',report)
    return run


if __name__=='__main__':
    import tkinter as tk
    from tkinter import filedialog
    window=tk.Tk()
    window.withdraw()
    file=filedialog.askopenfilename(title='Select the completed original UT99 export report.json',filetypes=[('JSON report','*.json')])
    if file:
        run=migrate(file,Path(file).resolve().parent.parent)
        stats=json.loads((run/'report.json').read_text(encoding='utf8'))['common']
        print('Maps:',stats['map_count'],'  Unique assets:',stats['unique_assets'],'  Copies avoided:',stats['reused'])
        print('Ready:',run)
        if os.name=='nt':os.startfile(run)
