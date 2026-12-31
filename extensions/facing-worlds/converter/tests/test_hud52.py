import json
from pathlib import Path
import sys
import pytest
from unreal2unity import hud_resources as hud, batch_checks, unitypackage, auto_install
from test_face5 import installed, write

FONT=hud.ROOT/'Resources/Fonts & Materials/Test SDF.asset'


def example(root,extra=None,settings=True,version='3.0.6'):
    directory=root/'Library/PackageCache'/(hud.NAME+'@'+version)
    write(directory/'package.json',dict(name=hud.NAME,version=version))
    package=directory/hud.PACKAGE
    package.parent.mkdir(parents=True)
    builder=unitypackage.Builder()
    if settings:
        builder.add_bytes(hud.SETTINGS.as_posix(),b'sample settings')
    builder.add_bytes(FONT.as_posix(),b'sample font')
    if extra:
        builder.add_bytes(extra,b'extra')
    builder.write(str(package))
    return package


def test_install_and_repair_missing_only(tmp_path):
    project=tmp_path/'my test'
    example(project)
    assert hud.prepare(project,tmp_path)
    assert (project/hud.SETTINGS).read_bytes()==b'sample settings'
    assert (project/FONT).read_bytes()==b'sample font'
    assert (project/FONT.with_suffix('.asset.meta')).is_file()
    assert (project/hud.ROOT.with_suffix('.meta')).is_file()
    (project/FONT).unlink()
    (project/hud.SETTINGS).write_bytes(b'custom')
    assert hud.prepare(project,tmp_path)
    assert (project/FONT).read_bytes()==b'sample font'
    assert (project/hud.SETTINGS).read_bytes()==b'custom'


@pytest.mark.parametrize('extra',['Assets/TextMesh Pro/tools.cs','Assets/Other/File','Assets/TextMesh Pro/../unsafe'])
def test_invalid_archive_rejected(tmp_path,extra):
    example(tmp_path,extra)
    with pytest.raises(ValueError): hud.prepare(tmp_path,tmp_path)
    assert not (tmp_path/'Assets').exists()


def test_mismatched_version(tmp_path):
    write(tmp_path/'Packages/packages-lock.json',dict(dependencies={hud.NAME:dict(version='3.0.6')}))
    example(tmp_path,version='3.0.5')
    assert not hud.prepare(tmp_path,tmp_path)
    expected=example(tmp_path)
    assert hud.locate(tmp_path,tmp_path)==expected


def test_no_settings(tmp_path):
    example(tmp_path,settings=False)
    with pytest.raises(ValueError,match='TMP Settings'): hud.prepare(tmp_path,tmp_path)
    assert not (tmp_path/'Assets').exists()


def test_stop_before_overwriting_conflicting_meta(tmp_path):
    example(tmp_path)
    old=tmp_path/FONT.with_suffix('.asset.meta')
    write(old,'guid: 00000000000000000000000000000000')
    with pytest.raises(ValueError,match='Preserved'): hud.prepare(tmp_path,tmp_path)
    assert old.read_text().endswith('0'*32)
    assert not (tmp_path/hud.SETTINGS).exists()


@pytest.mark.parametrize('code',[0,1])
def test_serialized_import_failure(tmp_path,code):
    log=tmp_path/'prep.log'
    write(log,'UnityException: Creating asset at path Assets\\SerializedUdonPrograms\\test.asset failed.\nExiting batchmode successfully now!')
    with pytest.raises(batch_checks.UdonImportError): batch_checks.check_log(log,code)


def test_hud_exception(tmp_path):
    log=tmp_path/'build.log'
    write(log,'NullReferenceException: Object reference not set to an instance of an object\n  at TMPro.TMP_Settings.get_defaultFontAsset ()')
    with pytest.raises(RuntimeError,match='HUD cannot read'): batch_checks.check_log(log,1)


@pytest.mark.parametrize('repeat',[False,True])
def test_udon_retry_only_during_preparation(tmp_path,monkeypatch,repeat):
    project,ref,source=(tmp_path/x for x in ('Scoreboard Test','Ref','Game'))
    installed(project,ref,source)
    from test_visual54 import fixture_package
    fixture_package(source,project/'Assets/Unreal2Unity')
    (project/hud.SETTINGS).unlink()
    example(project)
    monkeypatch.setattr(auto_install,'BASE',tmp_path)
    monkeypatch.setattr(sys,'argv',['start.py','--project',str(project),'--unity',sys.executable])
    monkeypatch.setattr(auto_install,'wait_for_project',lambda *a:None)
    called=[]
    def fake(cmd,log,**kw):
        assert (project/hud.SETTINGS).is_file()
        assert (project/FONT).is_file()
        called.append(log.name)
        if repeat or len(called)==1:
            raise batch_checks.UdonImportError('synthetic test')
        write(project/'UT99-assembly-result.txt','OK')
        if 'BuildBatch' in log.name:
            from test_setup55 import receipt
            receipt(cmd)
            write(project/'UT99-generated-scene.txt','Assets/UT99Worlds/CTF-Face.unity')
            write(project/'Assets/UT99Worlds/CTF-Face.unity','sample scene')
    monkeypatch.setattr(auto_install,'run',fake)
    launched=[]
    monkeypatch.setattr(auto_install.subprocess,'Popen',lambda cmd:launched.append(cmd))
    assert auto_install.main()==int(repeat)
    assert called[:2]==['PrepareBatch.process.log','PrepareBatch.retry.process.log']
    assert bool(launched)!=repeat
    assert len(called)==(2 if repeat else 3)
