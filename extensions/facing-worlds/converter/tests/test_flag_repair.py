from types import SimpleNamespace
from unittest.mock import patch
from pathlib import Path
import json
import pytest
from unreal2unity import flags

@pytest.mark.parametrize('ambiguous',[False,True])
def test_flag_resolution(tmp_path,ambiguous):
    (tmp_path/'Maps').mkdir(); (tmp_path/'Maps/CTF-Face.unr').touch()
    stage=tmp_path/'stage'; scene=stage/'Maps/Face/scene.json'; scene.parent.mkdir(parents=True)
    scene.write_text(json.dumps({'decorations':[{'class':'FlagBase','name':'A'},{'class':'FlagBase','name':'B'}]}))
    baseline=stage/'Common/WeaponBaseline/Botpack/Textures'; baseline.mkdir(parents=True)
    names=['RedFlag','BlueFlag']+(['RedFlag2'] if ambiguous else [])
    for n in names: (baseline/(n+'.png')).touch()
    pkg=SimpleNamespace(exports=[{'name':n} for n in names],name=lambda n:n,class_name=lambda e:'Texture')
    actors=[SimpleNamespace(name=n,num=lambda k,d,t=t:t) for n,t in [('A',0),('B',1)]]
    def load(pkg,single):
        n=single['name']; pixel=bytes([255,0,0,255] if 'Red' in n else [0,0,255,255]); return {n:SimpleNamespace(rgba=pixel*64)}
    with patch.object(flags.unr,'parse_file',return_value=SimpleNamespace(actors=actors)),patch.object(flags.texture,'open_package',return_value=pkg),patch.object(flags.texture,'load_textures',side_effect=load):
        if ambiguous:
            with pytest.raises(ValueError,match='Unresolved red'): flags.resolve(tmp_path,tmp_path/'Botpack.u',stage)
        else:
            flags.resolve(tmp_path,tmp_path/'Botpack.u',stage)
            assert [d['flag_texture'].split('/')[-1] for d in json.loads(scene.read_text())['decorations']]==['RedFlag.png','BlueFlag.png']
