import json
from pathlib import Path
import os
import sys
import subprocess
import pytest
from unreal2unity import auto_install, game, progress, resume, weapons, unitypackage

ROOT=Path(__file__).resolve().parents[1]


def write(p,data):
    p.parent.mkdir(parents=True,exist_ok=True)
    p.write_text(data if isinstance(data,str) else json.dumps(data),encoding='utf-8')


def fixture_tree(tree):
    directory=tree/'Common/WeaponBaseline/Botpack'
    flags=[]
    for name in ('red','blue'):
        write(directory/(name+'.png'),'texture fixture')
        flags.append({'class':'FlagBase','flag_texture':'Assets/Unreal2Unity/Common/WeaponBaseline/Botpack/'+name+'.png'})
    maps=tree/'Maps/CTF-Face_VRChat'
    write(maps/'scene.json',dict(vrchat_conversion=True,meta=dict(source='CTF-Face.unr'),decorations=flags))
    write(maps/'geometry.obj','test')
    write(tree/'Common/index.json',dict(assets=[{'path':'Common/a','bytes':1}]))
    write(tree/'Common/a','a')
    write(tree.with_suffix('.meta'),'metadata')
    write(directory/'Models/models.mtl','test')
    rows=[]
    inventory=[]
    for name in weapons.WEAPONS:
        views=dict(PlayerViewMesh='AutoMR' if name=='Enforcer' else name,ThirdPersonMesh=name+'Third',PickupViewMesh=name+'Pick')
        rows.append(dict(name=name,defaults=views))
        inventory.append({'class':name,'views':views})
        for model in views.values():
            write(directory/'Models'/(model+'.obj'),'test')
    write(directory/'weapon-baseline.json',dict(weapons=rows,missing=[]))
    write(directory/'catalog.json',dict(inventory=inventory))


def installed(project,ref,source):
    write(project/'Packages/vpm-manifest.json',{'dependencies':{'com.vrchat.worlds':{}}})
    write(project/'Packages/com.vrchat.worlds/package.json',{})
    write(project/'Assets/TextMesh Pro/Resources/TMP Settings.asset','fixture')
    write(project/'ProjectSettings/ProjectVersion.txt','m_EditorVersion: 2022.3.22f1')
    write(project/'UT99-environment-source.txt',str(ref.resolve()))
    write(project/'UT99-installer-assets-ready.txt',resume.PREVIOUS+'\n'+str(source.resolve()))
    tree=project/'Assets/Unreal2Unity'
    fixture_tree(tree)
    for name,file in unitypackage.importer_files():
        if name in resume.read(ROOT/'unreal2unity/baseline4.json'):
            write(tree/name,file.read_text(encoding='utf-8'))
    return tree


def test_dynamic_recovery(tmp_path):
    root=tmp_path/'game'
    for f in ('System/Botpack.u','Maps/CTF-Face.unr','Maps/Other.unr'):
        write(root/f,'test')
    paths=game.scan(root)
    jobs=game.tasks([p for p in paths if p.stem!='Other'],set(game.CATEGORIES))
    run=tmp_path/'UT99-othername'
    fixture_tree(run/resume.TREE)
    report=dict(status='Finished',results={},common=dict(map_count=1,unique_assets=1),vrchat_conversion=True,
                files=[dict(task=t,source=p.relative_to(root).as_posix()) for t,p in jobs])
    write(run/'report.json',report)
    write(tmp_path/'UT99-broken/report.json','{')
    assert resume.find_export(root,tmp_path,paths)[0]==run
    (run/resume.TREE/'Common/a').unlink()
    assert resume.find_export(root,tmp_path,paths) is None


@pytest.mark.parametrize('problem',['enforcer','flag','duplicates','geometry'])
def test_strict_asset_checks(tmp_path,problem):
    tree=tmp_path/'tree'
    fixture_tree(tree)
    folder=tree/'Common/WeaponBaseline/Botpack'
    if problem=='enforcer': (folder/'Models/AutoMR.obj').write_bytes(b'')
    if problem=='flag': (folder/'red.png').unlink()
    if problem=='duplicates': write(tree/'Maps/CTF-Face/scene.json',{})
    if problem=='geometry': (tree/'Maps/CTF-Face_VRChat/geometry.obj').unlink()
    with pytest.raises(ValueError): resume.validate_assets(tree)


def test_locally_edited_preserved(tmp_path):
    project=tmp_path/'project'
    tree=installed(project,tmp_path/'ref',tmp_path/'game')
    changed=tree/'Common/Runtime/UT99Player.cs'
    write(changed,'my local edits')
    with pytest.raises(RuntimeError,match='Locally edited'):
        resume.upgrade(project,tmp_path/'game',tmp_path)
    assert changed.read_text()=='my local edits'
    assert (project/'UT99-installer-assets-ready.txt').read_text().startswith(resume.PREVIOUS)


def test_progress_counts(monkeypatch,capsys):
    monkeypatch.setenv('FACE5_MONITOR','1')
    progress.update(1,'Copying',12,34)
    s=capsys.readouterr().out
    assert s.startswith(progress.PREFIX)
    assert json.loads(s[len(progress.PREFIX):])['current']==12
    with pytest.raises(ValueError): progress.update(3,'bad',12,10)
    monkeypatch.delenv('FACE5_MONITOR')
    progress.update(4,'opening')
    assert '[####-]' in capsys.readouterr().out


@pytest.mark.parametrize('fail',['','prepare','no_scene','locked','recovered'])
def test_cli_pipeline(tmp_path,monkeypatch,fail,capsys):
    project,ref,source=(tmp_path/x for x in ('Scoreboard Test','Ref','Game'))
    installed(project,ref,source)
    from test_visual54 import fixture_package
    fixture_package(source,project/'Assets/Unreal2Unity')
    from unreal2unity import project_lock
    from types import SimpleNamespace
    import time
    monkeypatch.setattr(project_lock,'WINDOWS',False)
    if fail in ('locked','recovered'): write(project/'Temp/UnityLockfile','open')
    recovered=fail=='recovered'
    if recovered:
        from contextlib import nullcontext
        monkeypatch.setattr(auto_install,'single_update',lambda path:nullcontext())
        monkeypatch.setattr(project_lock,'WINDOWS',True)
        monkeypatch.setattr(project_lock,'windows_processes',lambda:[])
        monkeypatch.setattr(project_lock,'exclusive',lambda path:True)
        monkeypatch.setattr(project_lock,'QUIET',0)
        fail=''
    monkeypatch.setattr(auto_install,'BASE',tmp_path)
    monkeypatch.setattr(sys,'argv',['start.py','--project',str(project),'--unity',sys.executable])
    monkeypatch.setenv('FACE5_MONITOR','1')
    launched=[]
    def run(cmd,log,**kw):
        if fail=='prepare': raise RuntimeError('Simulated Unity failure')
        write(project/'UT99-assembly-result.txt','OK')
        if 'BuildBatch' in str(cmd):
            from test_setup55 import receipt
            receipt(cmd)
            write(project/'UT99-generated-scene.txt','Assets/UT99Worlds/CTF-Face.unity')
            if fail!='no_scene': write(project/'Assets/UT99Worlds/CTF-Face.unity','scene fixture')
    monkeypatch.setattr(auto_install,'run',run)
    monkeypatch.setattr(subprocess,'Popen',lambda cmd:launched.append(cmd))
    monkeypatch.setattr(auto_install,'install',lambda *a:pytest.fail('Repeated extraction'))
    assert auto_install.main()==int(bool(fail))
    lines=capsys.readouterr().out.splitlines()
    steps=[json.loads(line[len(progress.PREFIX):])['completed'] for line in lines if line.startswith(progress.PREFIX)]
    assert steps==sorted(steps)
    if fail:
        assert steps[-1]<5 and not launched
        assert list(tmp_path.glob('UT99-Installer-Logs/*/failure.txt'))
    else:
        if recovered:
            assert not (project/'Temp/UnityLockfile').exists()
            assert next(tmp_path.glob('UT99-Installer-Logs/*/UnityLockfile-*.bak')).read_text()=='open'
        assert set(steps)==set(range(6))
        assert len(launched)==1 and launched[0][-1].endswith('CTF-Face.unity')


def test_launcher_foreign_cwd(tmp_path):
    write(tmp_path/'unreal2unity/__init__.py','raise Exception("wrong package")')
    result=subprocess.run([sys.executable,'-I','-B',str(ROOT/'start.py'),'--help'],env=dict(os.environ,PYTHONPATH=str(tmp_path)),cwd=tmp_path,capture_output=True,text=True)
    assert result.returncode==0 and 'Baseline 5' in result.stdout


def test_rollback_on_io_error(tmp_path,monkeypatch):
    project=tmp_path/'project'
    tree=installed(project,tmp_path/'ref',tmp_path/'game')
    dest=tree/'Common/Runtime/UT99Player.cs'
    write(dest,'older script')
    original=resume.read
    def known(path):
        if path.name=='baseline4.json':
            return {'Common/Runtime/UT99Player.cs':resume.digest(dest)}
        return original(path)
    monkeypatch.setattr(resume,'read',known)
    replace=Path.replace
    def fail(p,target):
        if target.name=='UT99-installer-assets-ready.txt': raise OSError('test')
        return replace(p,target)
    monkeypatch.setattr(Path,'replace',fail)
    with pytest.raises(OSError): resume.upgrade(project,tmp_path/'game',tmp_path)
    assert dest.read_text()=='older script'
    assert (project/'UT99-installer-assets-ready.txt').read_text().startswith(resume.PREVIOUS)

@pytest.mark.parametrize('failed',[False,True])
def test_monitor_state_machine(monkeypatch,tmp_path,failed):
    import start
    import time
    from types import SimpleNamespace
    widgets=[]
    class Widget(dict):
        def __init__(self,*a,**kw):
            super().__init__(kw)
            widgets.append(self)
            self.animating=False
        def __getattr__(self,name):
            if name in ('title','minsize','columnconfigure','rowconfigure','grid','protocol','deiconify','insert','see','delete'):
                return lambda *a,**kw:None
            raise AttributeError(name)
        def configure(self,**kw): self.update(kw)
        def start(self,ms): self.animating=True
        def stop(self): self.animating=False
        def index(self,*a): return '1.0'
        def after(self,ms,func): self.next=func
        def mainloop(self):
            for i in range(60):
                f=self.next
                self.next=None
                f()
                if self.next is None: return
                time.sleep(.01)
            pytest.fail('Monitor did not finish')
    toolkit=SimpleNamespace(Frame=Widget,Button=Widget,Label=Widget,Progressbar=Widget,Text=Widget)
    def event(step,detail,current=None,total=None):
        return progress.PREFIX+json.dumps(dict(completed=step,detail=detail,current=current,total=total,logs=str(tmp_path) if not step else None))
    lines=[event(0,'Starting'),event(1,'Copying',2,3),event(2,'Preparing')]
    lines+=['RuntimeError: test','Logs: test'] if failed else [event(3,'Building'),event(4,'Opening'),event(5,'Saved')]
    child=SimpleNamespace(stdout=lines,wait=lambda:int(failed))
    monkeypatch.setattr(subprocess,'Popen',lambda *args,**kwargs:child)
    assert start.monitor(Widget(),toolkit,toolkit)==int(failed)
    assert all(not w.animating for w in widgets)
    assert any(w.get('text')==('Setup stopped' if failed else 'Scene saved') for w in widgets)
    assert any(w.get('text')==('2 of 5 complete' if failed else '5 of 5 complete') for w in widgets)
    assert any(w.get('text')=='Open logs' and w.get('state')=='normal' for w in widgets)
    assert 'Copying' in (tmp_path/'installer.log').read_text()
