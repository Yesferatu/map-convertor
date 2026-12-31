from pathlib import Path
import pytest
from unreal2unity import world_target as worlds, install_world, resume, unitypackage, auto_install
from test_face5 import write,fixture_tree

BP='wrld_01234567-89ab-cdef-0123-456789abcdef'
LOBBY='Assets/World scenes/My lobby.unity'
ROOT=Path(__file__).resolve().parents[1]

def existing(p,name=LOBBY,blueprint=BP):
    write(p/name,'%YAML 1.1\n  blueprintId: '+blueprint+'\n')
    write(p/(name+'.meta'),'guid: '+'a'*32)
    return p/name

def pin(p,blueprint=BP):
    write(p/worlds.PIN,dict(path=LOBBY,guid='a'*32,blueprint=blueprint,lobby=True))

def test_target(tmp_path):
    assert auto_install.ACTIVE_PROJECT is None
    assert worlds.select(tmp_path)==tmp_path/worlds.NEW
    scene=existing(tmp_path)
    assert worlds.select(tmp_path)==scene
    assert not (tmp_path/worlds.NEW).exists()

def test_choice_once(tmp_path,monkeypatch):
    chosen=existing(tmp_path)
    other='Assets/Old version.unity'
    existing(tmp_path,other)
    calls=[]
    def choose(p):
        calls.append(p)
        return LOBBY
    monkeypatch.setattr(worlds,'pick',choose)
    assert worlds.select(tmp_path)==chosen
    pin(tmp_path)
    assert worlds.select(tmp_path)==chosen
    assert calls==[tmp_path]
    with pytest.raises(ValueError): worlds.select(tmp_path,other)

@pytest.mark.parametrize('bad',['Assets/../Other.unity','../Assets/X.unity','Library/a.unity','Assets/a.prefab','/tmp/a.unity'])
def test_bad_target(tmp_path,bad):
    with pytest.raises(ValueError): worlds.checked(tmp_path,bad)

@pytest.mark.parametrize('failure',['missing','guid','meta','blank','relinked'])
def test_stop_on_replacement(tmp_path,failure):
    scene=existing(tmp_path)
    meta=Path(str(scene)+'.meta')
    pin(tmp_path)
    if failure=='missing': scene.unlink()
    elif failure=='guid': write(meta,'guid: '+'b'*32)
    elif failure=='meta': meta.unlink()
    elif failure=='blank': existing(tmp_path,blueprint='')
    elif failure=='relinked': existing(tmp_path,blueprint=BP.replace('0','1'))
    with pytest.raises(ValueError): worlds.select(tmp_path)
    assert not (tmp_path/worlds.NEW).exists()

def test_post_save_and_backup(tmp_path):
    scene=existing(tmp_path)
    pin(tmp_path)
    logs=tmp_path/'Logs'
    worlds.backup(tmp_path,scene,logs)
    for name in (LOBBY,LOBBY+'.meta',worlds.PIN):
        assert (logs/'before-world'/name).read_bytes()==(tmp_path/name).read_bytes()
    assert worlds.verify(tmp_path,scene,'a'*32,logs)==BP
    pin(tmp_path,'')
    with pytest.raises(RuntimeError): worlds.verify(tmp_path,scene,'a'*32,logs)
    pin(tmp_path,BP.replace('0','1'))
    with pytest.raises(RuntimeError): worlds.verify(tmp_path,scene,'a'*32,logs)

def test_adopt_complete_assets_and_protect_custom_scripts(tmp_path):
    project=tmp_path/'active'
    tree=project/'Assets/Unreal2Unity'
    fixture_tree(tree)
    logs=tmp_path/'logs'
    logs.mkdir()
    file=tree/'Editor/Unreal2UnityImporter.cs'
    write(file,'local changes')
    with pytest.raises(RuntimeError,match='Locally edited'):resume.upgrade(project,tmp_path/'game',logs,adopt=True)
    assert file.read_text()=='local changes' and not (project/'UT99-installer-assets-ready.txt').exists()
    file.unlink()
    assert resume.upgrade(project,tmp_path/'game',logs,adopt=True)
    for name,src in unitypackage.importer_files():
        assert resume.digest(tree/name)==resume.digest(src)

def test_partial_folder_adds_only_missing_files(tmp_path):
    staged=tmp_path/'source'
    target=tmp_path/'Assets/Unreal2Unity'
    fixture_tree(staged)
    write(target/'Common/a','conflict')
    with pytest.raises(RuntimeError,match='differs'): install_world.fill_missing(tmp_path,staged)
    assert not (target/'Maps').exists()
    write(target/'Common/a','a')
    write(target/'Common/a.meta','original')
    write(staged/'Common/a.meta','export')
    write(staged/'Editor/FacingWorldImporter.cs.meta','source script metadata')
    install_world.fill_missing(tmp_path,staged)
    assert (target/'Common/a.meta').read_text()=='original'
    assert not (target/'Editor/FacingWorldImporter.cs.meta').exists()
    resume.validate_assets(target)

def test_editor_safety_and_shared_workflow():
    src=(ROOT/'unity/FacingWorldImporter.cs').read_text()
    batch=(ROOT/'unity/Unreal2UnityWorldInstallerImporter.cs').read_text()
    assert src.index('ReadID(p)!=blueprint')<src.index('SaveScene(world,path)')<src.index('Write(Pin,JsonUtility.ToJson(this,true))')
    assert 'item.blueprint!=current' in src and 'EditorJsonUtility.ToJson(d)!=originalDescriptor' in src
    assert 'AssetDatabase.AssetPathToGUID(path)!=guid' in src
    assert 'EditorSceneManager.sceneSaved+=RememberLink' in src
    assert 'GenerateUniqueAssetPath(path)' not in batch
    assert 'if(existing)' in batch and 'Execute(pin.path,pin.guid,' in batch
    assert 'Execute(Arg("-ut99Scene"),Arg("-ut99Guid")' in batch
    assert 'InstallEntry(player,state.lobbySpawn)' in batch
    assert 'VerifyEffects(player)' in batch
    assert 'VRCCameraSettings.ScreenCamera' in (ROOT/'unity/Common/Runtime/UT99Match.cs').read_text()
