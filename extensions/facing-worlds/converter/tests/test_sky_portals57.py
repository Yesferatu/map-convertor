from pathlib import Path
import shutil
import sys
import pytest
from test_face5 import write,fixture_tree
from test_visual54 import fixture_package
from test_hud52 import example
from test_setup55 import receipt
from unreal2unity import auto_install as installer,game,flags,resume,weapons,unitypackage
ROOT=Path(__file__).resolve().parents[1]

def snapshot(path):
    return {p.relative_to(path):p.read_bytes() for p in path.rglob('*') if p.is_file()}

@pytest.mark.parametrize("locked_version",[True,False])
def test_clean_rebuild_from_cache(tmp_path,monkeypatch,capsys,locked_version):
    ref=tmp_path/'Unity Projects/ExampleWorld'
    project=ref
    source=tmp_path/'Game'
    output=tmp_path/'UT99-Face-Exports'
    run=output/'UT99-existing'
    write(ref/'Packages/vpm-manifest.json',{'dependencies':{'com.vrchat.worlds':{}}})
    write(ref/'Packages/com.vrchat.worlds/package.json',{})
    write(ref/'ProjectSettings/ProjectVersion.txt','m_EditorVersion: 2022.3.22f1')
    write(ref/'Assets/Lobby.unity','must stay private')
    if locked_version:
        write(ref/'Packages/packages-lock.json',{'dependencies':{'com.unity.textmeshpro':{'version':'3.0.6'}}})
    write(ref/'Assets/Lobby.unity.meta','guid: '+'a'*32)
    if locked_version: example(ref)
    tree=run/resume.TREE
    fixture_tree(tree)
    fixture_package(source,tree)
    write(source/'Maps/CTF-Face.unr','source')
    write(run/'report.json',dict(status='Finished',results={},common=dict(map_count=1,unique_assets=1),
        vrchat_conversion=True,files=[dict(task=t,source=p.relative_to(source).as_posix()) for t,p in game.tasks(game.scan(source),set(game.CATEGORIES))]))
    before=snapshot(ref)
    cache=snapshot(output)
    monkeypatch.setattr(installer,'BASE',tmp_path)
    monkeypatch.setattr(installer,'ACTIVE_PROJECT',ref)
    monkeypatch.setattr(sys,'argv',['start.py','--game',str(source),'--unity',sys.executable])
    monkeypatch.setattr(game,'extract',lambda *args,**kwargs:pytest.fail('unexpected map extraction'))
    def export(pkg,dest,**kwargs):
        assert pkg==source/'System/Botpack.u'
        shutil.copytree(tree/'Common/WeaponBaseline/Botpack',dest)
        return 0
    monkeypatch.setattr(weapons,'export',export)
    monkeypatch.setattr(flags,'resolve',lambda *a:None)
    name='Assets/Lobby.unity'
    def batch(cmd,log,**kwargs):
        assert Path(cmd[cmd.index('-projectPath')+1])==project
        if log.name=='ResolvePackages.process.log':
            assert not locked_version
            example(project)
            return
        assert (project/'Assets/TextMesh Pro/Resources/TMP Settings.asset').is_file()
        write(project/'UT99-assembly-result.txt','OK')
        if 'BuildBatch' in str(cmd):
            receipt(cmd,name)
            write(project/'UT99-generated-scene.txt',name)
            assert (project/name).read_text()=='must stay private'
    monkeypatch.setattr(installer,'run',batch)
    launched=[]
    monkeypatch.setattr(installer.subprocess,'Popen',lambda cmd:launched.append(cmd))
    assert project.exists()
    assert installer.main()==0
    assert 'Reusing completed extraction:' in capsys.readouterr().out
    assert all((ref/key).read_bytes()==v for key,v in before.items()) and snapshot(output)==cache
    assert list(ref.parent.iterdir())==[ref]
    assert (project/'Assets/Unreal2Unity/UT99PortalEnergy.shader').is_file()
    assert (project/name).is_file() and Path(launched[0][-1])==project/name
    assert resume.managed_source(project)==source
    assert list(tmp_path.glob('UT99-Installer-Logs/*/setup-report.txt'))

def test_motion_and_portals_installed():
    files=dict(unitypackage.importer_files())
    for name in ('Unreal2UnityPortal.cs','Editor/Unreal2UnityBspImporter.cs','Editor/UT99VisualRepair.cs'):
        assert resume.read(ROOT/'unreal2unity/baseline56.json')[name]!=resume.digest(files[name])
    assert 'UT99PortalEnergy.shader' in resume.NEW_FILES
    shader=files['UT99PortalEnergy.shader'].read_text()
    assert 'chevron' not in shader and '_Phase' in shader and 'UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO' in shader
    portal=files['Unreal2UnityPortal.cs'].read_text()
    assert portal.count('player.TeleportTo(')==1
    assert 'destination.arriving = true;' in portal and 'arrivalBurst.gameObject.SetActive(false)' in portal
    sky=files['Editor/Unreal2UnityBspImporter.cs'].read_text()
    assert 'if (background) {' in sky and 'material.SetFloat("_Motion",rate.sqrMagnitude>0 ? 1f : 0f)' in sky
    assert 'REVIEW  No nonzero map rate' in sky
