from pathlib import Path
import pytest
from test_face5 import installed, write
from unreal2unity import resume, unitypackage

def prior(tmp_path):
    project, source, logs = tmp_path/'ScoreboardTest', tmp_path/'Game', tmp_path/'Logs'
    tree=installed(project,tmp_path/'Ref',source)
    logs.mkdir()
    write(project/'UT99-installer-assets-ready.txt',resume.BASELINE52+'\n'+str(source.resolve()))
    write(project/'Assets/UT99Worlds/CTF-Face.unity','older scene')
    return project,source,logs,tree

def test_add_assets_then_repeat(tmp_path):
    project,source,logs,tree=prior(tmp_path)
    resume.upgrade(project,source,logs)
    for path in resume.NEW_FILES:
        assert resume.digest(tree/path)==resume.digest(dict(unitypackage.importer_files())[path])
    assert (logs/'before-update/UT99-installer-assets-ready.txt').read_text().startswith(resume.BASELINE52)
    assert (project/'Assets/UT99Worlds/CTF-Face.unity').read_text()=='older scene'
    resume.upgrade(project,source,logs)
    assert resume.managed_source(project)==source.resolve()

@pytest.mark.parametrize('path',resume.NEW_FILES)
def test_addition_collision(path,tmp_path):
    project,source,logs,tree=prior(tmp_path)
    write(tree/path,'mine')
    with pytest.raises(RuntimeError,match='Locally edited'):
        resume.upgrade(project,source,logs)
    assert (tree/path).read_text()=='mine'
    assert not (logs/'before-update').exists()

def test_failed_commit_removes_new_files(tmp_path,monkeypatch):
    project,source,logs,tree=prior(tmp_path)
    original=Path.replace
    def commit(p,dest):
        if dest.name=='UT99-installer-assets-ready.txt': raise OSError('interrupted')
        return original(p,dest)
    monkeypatch.setattr(Path,'replace',commit)
    with pytest.raises(OSError,match='interrupted'): resume.upgrade(project,source,logs)
    assert all(not (tree/name).exists() for name in resume.NEW_FILES)
    assert (project/'UT99-installer-assets-ready.txt').read_text().startswith(resume.BASELINE52)

def test_require_third_person_mesh(tmp_path):
    project,source,logs,tree=prior(tmp_path)
    (tree/'Common/WeaponBaseline/Botpack/Models/EnforcerThird.obj').unlink()
    with pytest.raises(ValueError,match='EnforcerThird'):
        resume.upgrade(project,source,logs)
    assert not (logs/'before-update').exists()

def test_manifest_coverage():
    root=Path(__file__).resolve().parents[1]
    files=dict(unitypackage.importer_files())
    for label in ['4','5','52']:
        old=resume.read(root/'unreal2unity'/('baseline'+label+'.json'))
        assert set(old)==set(resume.read(root/'unreal2unity/baseline4.json'))
        assert set(old).issubset(files)
        assert all(resume.digest(files[k])!=v for k,v in old.items())
    assert all(k in files for k in resume.NEW_FILES)
    assert not any(k.startswith('Common/HUD/') and k.endswith('.png') for k in files)
    assert 'AssetDatabase.CreateFolder("Assets/Unreal2Unity/Common","HUD")' in files['Editor/Unreal2UnityHudImporter.cs'].read_text()
