import shutil
import sys
from pathlib import Path
from types import SimpleNamespace
import pytest
from test_face5 import installed,write
from test_visual54 import fixture_package
from test_setup55 import receipt
from unreal2unity import auto_install,flags,migration,resume,world_target,weapons

SCENE='Assets/Scenes/VRCDefaultWorldScene.unity'
MAPPATH='Maps/CTF-Face_VRChat/scene.json'
ASSET='Assets/Unreal2Unity'
ID='wrld_01234567-89ab-cdef-0123-456789abcdef'

def legacy(tmp_path,monkeypatch,mode='complete'):
    project=tmp_path/'Unity Projects/ExampleWorld'
    source=tmp_path/'Game'
    tree=installed(project,tmp_path/'former',source)
    (project/'UT99-installer-assets-ready.txt').unlink()
    write(project/SCENE,'%YAML 1.1\n  blueprintId: \n')
    write(project/(SCENE+'.meta'),'guid: '+'a'*32)
    write(source/'Maps/CTF-Face.unr','fixture')
    fixture_package(source,tree)
    manifest=tree/MAPPATH
    scene=resume.read(manifest)
    scene.update(custom={'position':[9,3.5,8]},common_assets=[dict(key='model',path='Common/a')])
    scene['decorations']=[dict(name='FlagBase1',**{'class':'FlagBase'}),dict(name='Statue',**{'class':'Statue'}),dict(name='FlagBase0',**{'class':'FlagBase'})]
    write(manifest,scene)
    write(Path(str(manifest)+'.meta'),'guid: '+'f'*32)
    write(tree/'Common/index.json',{'summary':{'map_count':17},'assets':[dict(path='Common/a',bytes=1)]})
    write(tmp_path/'UT99-Face-Exports/UT99-other'/resume.TREE/'Common/index.json',{'summary':{'map_count':1}})
    data=tree/migration.BASE
    catalog=resume.read(data/'catalog.json')
    catalog['package']='BotPack.u'
    write(data/'catalog.json',catalog)
    names=['JpflagR','BlueFlag']
    for name in names: write(data/'Textures'/(name+'.png'),name)
    seed=tmp_path/'generated'
    shutil.copytree(data,seed)
    if mode=='missing': shutil.rmtree(data)
    if mode=='old':
        old=resume.read(data/'weapon-baseline.json')
        old['missing']=['Enforcer PlayerViewMesh']
        old['weapons'][1]['defaults'].pop('PlayerViewMesh')
        write(data/'weapon-baseline.json',old)
        catalog['inventory'][1]['views'].pop('PlayerViewMesh')
        catalog['custom']='retain'
        write(data/'catalog.json',catalog)
    def export(pkg,dest,**kw):
        assert mode!='complete'
        shutil.copytree(seed,dest)
        return 0
    monkeypatch.setattr(weapons,'export',export)
    monkeypatch.setattr(auto_install,'install',lambda *a,**k:pytest.fail('unexpected full export or merge'))
    actors=[SimpleNamespace(name='FlagBase'+str(t),num=lambda k,d,t=t:t) for t in (0,1)]
    pkg=SimpleNamespace(exports=[dict(name=n) for n in names],name=lambda n:n,class_name=lambda e:'Texture')
    monkeypatch.setattr(flags.unr,'parse_file',lambda *a:SimpleNamespace(actors=actors))
    def load(pkg,single):
        name=single['name']
        return {name:SimpleNamespace(rgba=bytes([255,0,0,255] if name=='JpflagR' else [0,0,255,255])*64)}
    monkeypatch.setattr(flags.texture,'load_textures',load)
    original=flags.resolve
    def resolve(*a,**kw):
        with monkeypatch.context() as m:
            m.setattr(flags.texture,'open_package',lambda *args:pkg)
            original(*a,**kw)
    monkeypatch.setattr(flags,'resolve',resolve)
    return project,tree,source

@pytest.mark.parametrize('mode',['complete','missing','old'])
def test_default_scene_and_installed_export(tmp_path,monkeypatch,mode):
    p,t,s=legacy(tmp_path,monkeypatch,mode)
    before={f:f.read_bytes() for f in [p/SCENE,p/(SCENE+'.meta'),t/(MAPPATH+'.meta'),t/'Common/index.json',t/'Maps/CTF-Face_VRChat/geometry.obj']}
    old=(t/MAPPATH).read_bytes()
    monkeypatch.setattr(auto_install,'BASE',tmp_path)
    monkeypatch.setattr(sys,'argv',['start.py','--project',str(p),'--game',str(s),'--unity',sys.executable])
    def batch(cmd,log,**kwargs):
        write(p/'UT99-assembly-result.txt','OK')
        if 'BuildBatch' in str(cmd):
            assert cmd[cmd.index('-ut99Guid')+1]=='a'*32
            receipt(cmd,SCENE)
            write(p/'UT99-generated-scene.txt',SCENE)
    monkeypatch.setattr(auto_install,'run',batch)
    launched=[]
    monkeypatch.setattr(auto_install.subprocess,'Popen',lambda cmd:launched.append(cmd))
    assert auto_install.main()==0
    assert all(f.read_bytes()==v for f,v in before.items())
    assert world_target.select(p)==p/SCENE
    assert (next((tmp_path/'UT99-Installer-Logs').iterdir())/'before-update'/ASSET/MAPPATH).read_bytes()==old
    assert list(p.rglob('*.unity'))==[p/SCENE]
    repaired=resume.read(t/MAPPATH)
    assert repaired['custom']['position']==[9,3.5,8]
    assert [Path(x['flag_texture']).stem for x in repaired['decorations'] if x['class']=='FlagBase']==['BlueFlag','JpflagR']
    if mode=='old': assert resume.read(t/migration.BASE/'catalog.json')['custom']=='retain'
    resume.validate_assets(t)
    after=(t/MAPPATH).read_bytes()
    monkeypatch.setattr(flags,'resolve',lambda *a,**kw:pytest.fail('second repair'))
    assert auto_install.main()==0
    assert len(launched)==2 and all(Path(cmd[-1])==p/SCENE for cmd in launched)
    assert (t/MAPPATH).read_bytes()==after

@pytest.mark.parametrize('problem',['receipt','script','custom','geo','texture','map_actor'])
def test_stop_without_partial_repair(tmp_path,monkeypatch,problem):
    p,t,s=legacy(tmp_path,monkeypatch)
    if problem=='receipt':
        original=Path.replace
        def commit(path,dest):
            if dest.name=='UT99-installer-assets-ready.txt': raise OSError('unwritable receipt')
            return original(path,dest)
        monkeypatch.setattr(Path,'replace',commit)
    if problem=='script': write(t/'Editor/Unreal2UnityImporter.cs','local code')
    if problem=='geo': (t/'Maps/CTF-Face_VRChat/geometry.obj').unlink()
    if problem=='texture': (t/'Common/a').unlink()
    if problem in ('custom','map_actor'):
        data=resume.read(t/MAPPATH)
        if problem=='custom': data['decorations'][0]['flag_texture']='Assets/Unreal2Unity/CustomFlag.png'
        else: data['decorations'][0]['name']='FlagBase3'
        write(t/MAPPATH,data)
    before={f:f.read_bytes() for f in t.rglob('*') if f.is_file()}
    logs=tmp_path/'logs'
    logs.mkdir()
    with pytest.raises((ValueError,RuntimeError,OSError)): migration.repair(p,s,logs,True)
    assert before=={f:f.read_bytes() for f in t.rglob('*') if f.is_file()}
    assert not (p/'UT99-installer-assets-ready.txt').exists()

@pytest.mark.parametrize('same',[True,False])
def test_retry_selection_from_58_log(tmp_path,monkeypatch,same):
    p=tmp_path/'active'
    write(p/SCENE,'saved scene')
    write(p/(SCENE+'.meta'),'guid: '+'a'*32)
    write(p/'Assets/other.unity','other')
    write(p/'Assets/other.unity.meta','guid: '+'b'*32)
    previous=tmp_path/'logs/20261228-220815-891119'
    write(previous/'installer.log','Refreshing active project: '+str(p)+'\n[0/5 complete] World    '+SCENE+'\n')
    write(previous/'failure.txt','flag_texture')
    world_target.backup(p,p/SCENE,previous)
    if not same: write(p/(SCENE+'.meta'),'guid: '+'c'*32)
    monkeypatch.setattr(world_target,'pick',lambda project:'Assets/other.unity')
    selected=world_target.select(p,logs=tmp_path/'logs/20261228-230000-111111')
    assert selected==(p/SCENE if same else p/'Assets/other.unity')

def test_index_outside_installed_scene(tmp_path):
    from unreal2unity.install_world import fill_missing
    from test_face5 import fixture_tree
    stage=tmp_path/'staged'
    fixture_tree(stage)
    index=tmp_path/ASSET/'Common/index.json'
    write(index,{'assets':[],'comment':'my existing index'})
    before=index.read_bytes()
    fill_missing(tmp_path,stage)
    assert index.read_bytes()==before
    resume.validate_assets(tmp_path/ASSET)
