from pathlib import Path
import json, re
import pytest
from unreal2unity import scene_setup, resume, unitypackage

ROOT=Path(__file__).resolve().parents[1]
DEFAULTS={'portalMarkers':True,'flameParticles':True,'pickupTestStation':False,'buildPickupPrefabs':True,'playerStart':''}


def receipt(cmd,scene='Assets/UT99Worlds/CTF-Face.unity'):
    dest=Path(cmd[cmd.index('-ut99Setup')+1])
    assert dest.is_file()
    if '-projectPath' in cmd:
        project=Path(cmd[cmd.index('-projectPath')+1])
        assert cmd[cmd.index('-ut99Scene')+1]==scene
        meta=project/(scene+'.meta')
        meta.parent.mkdir(exist_ok=True,parents=True)
        if not meta.exists(): meta.write_text('guid: '+'a'*32)
        (project/'ProjectSettings/FacingWorlds.json').write_text(json.dumps(dict(path=scene,guid='a'*32,blueprint='')))
    path=dest.parent/'setup-report.txt'
    path.write_text(''.join(key+' | fixture\n' for key in scene_setup.STEPS[:-1])+'Scene | '+scene+'\n',encoding='utf-8')
    return path


def test_default_choices_and_override(tmp_path):
    path=scene_setup.configure(tmp_path)
    assert resume.read(path)==DEFAULTS
    choices={name:not value for name,value in DEFAULTS.items()}
    choices['playerStart']='PlayerStart12'
    src=tmp_path/'override.json'
    src.write_text(json.dumps(choices))
    assert resume.read(scene_setup.configure(tmp_path,src))==choices


@pytest.mark.parametrize('mutation',[{'portalMarkers':1},{'flameParticles':'yes'},{'pickupTestStation':None},
    {'playerStart':'../../marker'},{'playerStart':-1},{'playModeCheats':True}])
def test_invalid_settings_fail(tmp_path,mutation):
    src=tmp_path/'bad.json'
    src.write_text(json.dumps(dict(DEFAULTS,**mutation)))
    with pytest.raises(ValueError): scene_setup.configure(tmp_path,src)


def test_verify_report(tmp_path):
    cfg=scene_setup.configure(tmp_path)
    with pytest.raises(RuntimeError): scene_setup.verify_report(tmp_path,Path('CTF-Face.unity'))
    path=receipt(['-ut99Setup',cfg])
    assert scene_setup.verify_report(tmp_path,Path('CTF-Face.unity'))==0
    path.write_text(path.read_text().replace('Sky | fixture','Sky | REVIEW  Preserved'))
    assert scene_setup.verify_report(tmp_path,Path('CTF-Face.unity'))==1
    with pytest.raises(RuntimeError): scene_setup.verify_report(tmp_path,Path('different.unity'))
    path.write_text(path.read_text().replace('Station | fixture\n',''))
    with pytest.raises(RuntimeError): scene_setup.verify_report(tmp_path,Path('CTF-Face.unity'))


def test_all_editor_menus_documented():
    labels=[]
    for f in (ROOT/'unity').rglob('*.cs'):
        code=f.read_text()
        names=dict(re.findall(r'const string (\w+)\s*=\s*"([^"]+)"',code))
        for expr in re.findall(r'\[MenuItem\((.*?)\)\]',code):
            tokens=[t.strip() for t in expr.split('+')]
            labels.append(''.join(names.get(t,t.strip('"')) for t in tokens))
    doc=(ROOT.parent/'Menu review.txt').read_text()
    assert len(set(labels))==len(labels)==2
    for name in labels:
        assert name.split('Tools/Unreal2Unity/')[-1] in doc


def test_shared_editor_actions_and_build_order():
    code=(ROOT/'unity/Unreal2UnityWorldInstallerImporter.cs').read_text()
    run=code.split('public static void BuildBatch()')[1].split('[MenuItem(')[0]
    assert run.index('RepairSky(')<run.index('Extras(root,player')<run.index('state.Save(')<run.index('Note(report,"Scene"')
    assert run.index('Execute(Arg(')<run.index('ResultPath,"OK"')
    for method in ['MarkGates(portals,false)','Unreal2UnityFlameImporter.Install(','InstallTestStation(','Unreal2UnityCatalogImporter.Build(']:
        assert method in code
    for cmd in ['_TestArsenal','ExecuteMenuItem','OpenFilePanel','DisplayDialog','Selection.active']:
        assert cmd not in code.split('[MenuItem(')[0]
    importer=(ROOT/'unity/Unreal2UnityImporter.cs').read_text()
    assert importer.index('prepareSky?.Invoke')<importer.index('setup.Configure')<importer.index('Unreal2UnityInteractionImporter.Apply')
    visual=(ROOT/'unity/UT99VisualRepair.cs').read_text()
    assert visual.index('RoomPiece(stars')<visual.index('collider.enabled=false')<visual.index('if(!rocks ||')
    assert '&& RoomPiece(nebula' in visual


def test_patch_includes_menu_scripts():
    changed=resume.read(ROOT/'unreal2unity/baseline54.json')
    files=dict(unitypackage.importer_files())
    assert set(changed).issubset(set(resume.read(ROOT/'unreal2unity/baseline4.json')) | set(resume.NEW_FILES))
    for name in ['UT99VisualRepair','Unreal2UnityImporter','Unreal2UnityWorldInstallerImporter','Unreal2UnityVRChatImporter',
                 'Unreal2UnityFlameImporter','Unreal2UnityPickupImporter','Unreal2UnityCatalogImporter']:
        key='Editor/'+name+'.cs'
        assert changed[key]!=resume.digest(files[key])
