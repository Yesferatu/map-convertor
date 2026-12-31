"""5.10 local audio, animation and update contracts."""
import hashlib
import re
import wave
from pathlib import Path

import pytest
from unreal2unity import local_audio, resume, visuals, unitypackage

ROOT = Path(__file__).resolve().parents[1]
EDITOR = (ROOT/'unity/FacingMotionImporter.cs').read_text()
GUN = (ROOT/'unity/Common/Runtime/UT99Pickup.cs').read_text()


def test_flag_and_brass_routes():
    entries = EDITOR.split('string[] Events={', 1)[1].split('};', 1)[0]
    cues = [s.split('|') for s in re.findall(r'"([^"]+)"', entries)]
    assert len(cues) == 30
    assert [cues[i][1] for i in (16, 17, 18, 19, 26, 27)] == [
        'flagtaken', 'ReturnSound', 'CaptureSound2', 'E_Shot', 'CaptureSound3', 'Shell2']
    match = (ROOT/'unity/Common/Runtime/UT99Match.cs').read_text()
    assert 'if(previousRed!=scores[0]) inventory.Cue(18);' in match
    assert 'if(previousBlue!=scores[1]) inventory.Cue(26);' in match
    assert '&& !scored) inventory.Cue(carriers[team]>0 ? 16 : 17)' in match
    with wave.open(str(ROOT/'unity/Common/Brass510.wav')) as w:
        assert w.getnchannels()==1 and w.getnframes()>1000 and any(w.readframes(w.getnframes()))


def test_original_audio_group_and_cache(tmp_path, monkeypatch):
    class Package:
        exports = [dict(name='shell2', outer='Other'), dict(name='SHELL2', outer='Automag')]
        def class_name(self, e): return 'Sound'
        def name(self, n): return n
        def object_name(self, n): return n

    audio = (ROOT/'unity/Common/Brass510.wav').read_bytes()
    monkeypatch.setattr(local_audio.texture, 'open_package', lambda path: Package())
    monkeypatch.setattr(local_audio.sound, '_read_sound',
                        lambda p, e: ('wav', audio if e['outer']=='Automag' else b'bad'))
    game, tree = tmp_path/'game', tmp_path/'Assets/Unreal2Unity'
    (game/'System').mkdir(parents=True)
    assert not local_audio.prepare(game, tree)
    (game/'System/UNREALSHARE.U').touch()
    data = local_audio.prepare(game, tree)
    target = tree/'Common/Audio510/Shell2.wav'
    assert data == {target:audio}
    visuals.install_additions(tmp_path, data)
    visuals.install_additions(tmp_path, data)
    assert target.read_bytes() == audio
    target.write_bytes(b'edited')
    with pytest.raises(RuntimeError, match='preserved'):
        visuals.install_additions(tmp_path, data)
    assert target.read_bytes() == b'edited'
    cached = tree/'Common/Audio'/hashlib.sha256(audio).hexdigest()[:20]/'shell2.wav'
    cached.parent.mkdir(parents=True)
    cached.write_bytes(audio)
    assert not local_audio.prepare(game, tree)


def test_enforcer_trace_and_animation():
    fire = GUN.split('public void Fire(bool alternate)', 1)[1]
    assert fire.index('SpendRound') < fire.index('Trace(pose.position') < fire.index('Eject(pose.position')
    pistol = fire.split('Eject(pose.position', 1)[1].split('DrawShot(origin,end)', 1)[0]
    assert 'hit && traceWall' in pistol and 'return;' in pistol
    assert 'gun.casings=new Transform[20]' in EDITOR
    assert 'brassUntil[i]=Time.time+3f' in GUN and 'inventory.Cue(27)' in GUN
    assert 'Vector3.Reflect(v,hit.normal)' in GUN
    assert 'frames.Clip("T1")' in EDITOR and 'frames.Clip("T2")' in EDITOR
    assert EDITOR.count('gun.barrelFrames=frames.Barrel')==1 and 'muzzle.localPosition=Vector3.Lerp' in GUN
    assert 'offset+=viewShift' in GUN.split('if(!vr) {\n                SampleMotion();')[1]
    assert 'viewShift' not in GUN.split('private Vector3 ShotOrigin')[1].split('private Vector3 AimPoint')[0]
    assert 'VRCInstantiate' not in GUN.split('private void Eject')[1].split('private void Animate')[0]


def test_591_upgrade_manifest(tmp_path):
    source = tmp_path/'game'
    (tmp_path/'UT99-installer-assets-ready.txt').write_text(resume.BASELINE591+'\n'+str(source))
    assert resume.managed_source(tmp_path)==source
    old=resume.read(ROOT/'unreal2unity/baseline591.json')
    files=dict(unitypackage.importer_files())
    assert set(old)=={'Editor/FacingMotionImporter.cs','Common/Runtime/UT99Match.cs',
                      'Common/Runtime/UT99Pickup.cs','Common/Runtime/UT99Player.cs'}
    assert all(resume.digest(files[k])!=v for k,v in old.items())
    assert 'Common/Brass510.wav' in resume.NEW_FILES
