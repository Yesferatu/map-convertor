from pathlib import Path
import re

import pytest

from test_face5 import installed, write
from unreal2unity import resume, unitypackage

ROOT=Path(__file__).resolve().parents[1]

def test_scope_reticle_uses_valid_identifier():
    code=(ROOT/'unity/UT99Scope.shader').read_text()
    assert not re.search(r'\b(?:float|half|fixed|int)\s+(?:line|point|triangle|lineadj|triangleadj|sample)\b',code)
    assert 'axisDistance=min(abs(p.x),abs(p.y))' in code
    assert 'smoothstep(.001,.002,axisDistance)' in code
    assert 'tex2D(_MainTex,i.uv)' in code and 'clip(.5-r)' in code

def test_scope_validated_before_generation_and_on_cached_import():
    editor=(ROOT/'unity/FacingMotionImporter.cs').read_text()
    assert editor.index('Require("Scope")') < editor.index('Audio(player)') < editor.index('Scope(gun,scopeShader)')
    assert 'AssetDatabase.LoadAssetAtPath<Shader>(path)' in editor
    assert 'ShaderUtil.ShaderHasError(shader)' in editor
    assert 'ShaderUtil.GetShaderMessages(shader)' in editor
    assert 'mat.shader=scopeShader;' in editor and 'mat.mainTexture=rt;' in editor

def test_previous_receipt_and_partial_scope_assets(tmp_path):
    project=tmp_path/'project'
    source=tmp_path/'source'
    tree=installed(project, tmp_path/'ref',source)
    write(project/'UT99-installer-assets-ready.txt',resume.BASELINE59+'\n'+str(source.resolve()))
    assert resume.managed_source(project)==source
    files=dict(unitypackage.importer_files())
    old=resume.read(ROOT/'unreal2unity/baseline59.json')
    assert set(old)=={'UT99Scope.shader','Editor/FacingMotionImporter.cs'}
    for key,f in files.items():
        dest=tree/key
        dest.parent.mkdir(exist_ok=True,parents=True)
        dest.write_bytes(f.read_bytes())
    for key in ('Scope.asset','Scope.renderTexture','Scope.asset.meta','Scope.renderTexture.meta'):
        write(tree/'Common/Facing59'/key,'previous import '+key)
    original=(tree/'UT99Scope.shader').read_bytes().replace(b'axisDistance',b'line')
    (tree/'UT99Scope.shader').write_bytes(original)
    assert resume.digest(tree/'UT99Scope.shader')==old['UT99Scope.shader']
    assert resume.upgrade(project,source,tmp_path)
    assert (tree/'UT99Scope.shader').read_bytes()==files['UT99Scope.shader'].read_bytes()
    assert (tmp_path/'before-update/Assets/Unreal2Unity/UT99Scope.shader').read_bytes()==original
    for f in (tree/'Common/Facing59').glob('*'):
        assert f.read_text()=='previous import '+f.name
    assert not resume.upgrade(project,source,tmp_path)
    (tree/'UT99Scope.shader').write_bytes(b'local change')
    with pytest.raises(RuntimeError,match='Locally edited'):
        resume.upgrade(project,source,tmp_path)
