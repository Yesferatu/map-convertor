import io
import struct
import wave
from pathlib import Path

import pytest
from test_visual54 import layout
from unreal2unity import visuals, weapons, resume, unitypackage

ROOT=Path(__file__).resolve().parents[1]

def decode(data):
    r=io.BytesIO(data)
    sig,width,height,rest,seq=struct.unpack('<4s4i',r.read(20))
    assert sig==b'FWA1' and 0<=rest<height
    clips={}
    for _ in range(seq):
        size,=struct.unpack('<i',r.read(4))
        name=r.read(size).decode()
        clips[name]=struct.unpack('<iif',r.read(12))
    r.read(8*width)
    return rest,clips,list(struct.iter_unpack('<'+'fff'*width,r.read()))

def test_wedge_coordinates_and_static_pole(tmp_path):
    source,tree,models=layout(tmp_path)
    data=visuals.prepare(source,tree)
    for name in (*weapons.WEAPONS,'Flag'):
        rest,clips,frames=decode(data[models/('FW59_'+name+'.bytes')])
        if name=='Flag':
            obj=data[models/'FW54_Flag.bytes'].decode()
            assert frames[0][:9]==frames[1][:9]
            assert frames[0][-3:]!=frames[1][-3:]
        else:
            assert clips['Still'][0]==rest
            obj=(models/'AutoMR.obj').read_text() if name=='Enforcer' else data[models/('FW54_'+name+'.obj')].decode()
        coords=[]
        for line in obj.splitlines():
            if line.startswith('v '):
                x,y,z=map(float,line.split()[1:])
                coords.extend((-x,y,z))
        assert coords==pytest.approx(frames[rest],abs=.000006)

def test_motion_collision_preserves_original(tmp_path):
    source,tree,models=layout(tmp_path)
    data=visuals.prepare(source,tree)
    key=models/'FW59_Flag.bytes'
    key.write_bytes(b'local change')
    with pytest.raises(RuntimeError,match='preserved'):
        visuals.install_additions(tmp_path,data)
    assert key.read_bytes()==b'local change'
    assert not (models/'FW59_Enforcer.bytes').exists()

def test_audio_payload():
    files=dict(unitypackage.importer_files())
    paths=[key for key in files if key.startswith('Common/Audio59/')]
    assert len(paths)==26
    editor=files['Editor/FacingMotionImporter.cs'].read_text()
    for key in paths:
        assert key in resume.NEW_FILES
        assert '"'+Path(key).stem+'|' in editor
        with wave.open(str(files[key])) as wav:
            assert wav.getnchannels()==1 and wav.getsampwidth()==2
            assert wav.getframerate()==24000 and wav.getnframes()>1500
            assert any(wav.readframes(wav.getnframes()))

def test_update_manifest_includes_every_changed_importer():
    files=dict(unitypackage.importer_files())
    for v in ('581','58'):
        old=resume.read(ROOT/('unreal2unity/baseline'+v+'.json'))
        assert 'Common/Runtime/UT99Pickup.cs' in old
        assert 'Editor/Unreal2UnityWorldInstallerImporter.cs' in old
        assert all(key in files and resume.digest(files[key])!=h for key,h in old.items())
    assert all(k in files for k in resume.NEW_FILES)

def test_player_gun_editor_contract():
    files=dict(unitypackage.importer_files())
    editor=files['Editor/FacingMotionImporter.cs'].read_text()
    runtime=files['Common/Runtime/UT99Pickup.cs'].read_text()
    player=files['Common/Runtime/UT99Player.cs'].read_text()
    assert 'FacingMotionImporter.Install(root.transform,player)' in files['Editor/Unreal2UnityWorldInstallerImporter.cs'].read_text()
    assert 'WeaponInput(primaryHeld,alternateHeld)' in player
    for field in ('clipStarts','clipLengths','restFrame','motionSkins','optic','lens','volley'):
        assert 'gun.'+field in editor and field in runtime
    assert 'Combo(pose.position,forward)' in runtime
    assert 'if(activeShots>0' in runtime and 'ResetShots()' in player
    assert 'activeShots+count>12' in runtime and 'new GameObject[12]' in editor
    assert 'player.TeleportTo(landing.position, landing.rotation)' in files['Unreal2UnityPortal.cs'].read_text()
    assert 'mesh.uv3=lookup' in editor and 'lookup:TEXCOORD2' in files['UT99Motion.shader'].read_text()
