import json
from pathlib import Path
import struct
import pytest
from test_unr import enc_index as ix
from unreal2unity import convert, emit, mesh, texture, unr, visuals, weapons

def fixture_package(source,tree):
    folder=tree/'Common/WeaponBaseline/Botpack'
    catalog=json.loads((folder/'catalog.json').read_text())
    catalog['units_per_metre']=43.33
    (folder/'catalog.json').write_text(json.dumps(catalog))
    report=json.loads((folder/'weapon-baseline.json').read_text())
    frames=[17,0,51,22,15,25,47,21,45,19,17,15]
    models={r['defaults']['PlayerViewMesh']:f for r,f in zip(report['weapons'],frames)}
    models.update(UTRocket=1,UTGrenade=0,newflag=1)
    launcher=next(r for r in report['weapons'] if r['name']=='UT_Eightball')
    launcher['ProjectileClass']=dict(Mesh='UTRocket',DrawScale=.02,speed=900,Damage=75,LifeSpan=6,AnimSequence='Wing')
    launcher['AltProjectileClass']=dict(Mesh='UTGrenade',DrawScale=.02)
    (folder/'weapon-baseline.json').write_text(json.dumps(report))
    names=['None','Mesh','Still','Wing',*models]
    data=bytearray(40)
    for name in names:
        data+=ix(len(name)+1)+name.encode()+bytes(5)
    imports=len(data)
    data+=bytes(6)+ix(1)
    table=bytearray()
    for name,frame in models.items():
        start=len(data)
        data+=bytes(42)
        def lazy(payload,n):
            data.extend(struct.pack('<i',len(data)+4+len(ix(n))+len(payload))+ix(n)+payload)
        def vertex(x,y,z):
            return struct.pack('<I',x+(y<<11)+(z<<22))
        frames=b''.join(vertex(0,0,0)+vertex(0,0,90)+vertex(0,2,0)+vertex(0,3+j,35) for j in range(frame+1))
        lazy(frames,len(frames)//4)
        def face(a,b,c,slot):
            return struct.pack('<3H6BII',a,b,c,0,0,0,255,255,255,0,slot)
        lazy(face(0,1,2,0)+face(0,1,3,1),2)
        data+=ix(1)+ix(3 if name=='UTRocket' else 2)+ix(0)+struct.pack('<iiBf',frame,1,0,30)
        lazy(b'',0)
        data+=bytes(41)
        lazy(b'',0)
        data+=bytes(3)+struct.pack('<4i6f5i',4,frame+1,0,0,1,1,1,0,0,0,0,0,0,0,0)+ix(0)
        table+=ix(-1)+ix(0)+bytes(4)+ix(names.index(name))+bytes(4)+ix(len(data)-start)+ix(start)
    struct.pack_into('<IHH7I',data,0,unr.MAGIC,69,0,0,len(names),40,len(models),len(data),1,imports)
    path=source/'System/Botpack.u'
    path.parent.mkdir(parents=True,exist_ok=True)
    path.write_bytes(data+table)
    pkg=texture.open_package(str(path))
    for e in pkg.exports:
        model=mesh.parse(pkg,e)
        obj=emit.build_mesh_obj(model,convert.Space(),model.name)
        (folder/'Models'/(model.name+'.obj')).write_text('mtllib models.mtl\n'+obj,encoding='utf-8')
    return folder/'Models'

def layout(tmp_path):
    from test_face5 import fixture_tree
    tree=tmp_path/'Assets/Unreal2Unity'
    fixture_tree(tree)
    source=tmp_path/'game'
    return source,tree,fixture_package(source,tree)

def test_all_poses_and_flag(tmp_path):
    source,tree,directory=layout(tmp_path)
    data=visuals.prepare(source,tree)
    assert len(data)==26
    assert sum(key.name.startswith("FW59_") for key in data)==13
    originals={p:p.read_bytes() for p in directory.glob('*.obj')}
    visuals.install_additions(tmp_path,data)
    visuals.install_additions(tmp_path,data)
    for dest,content in originals.items():
        assert dest.read_bytes()==content
    for key in weapons.WEAPONS:
        if key=='Enforcer':
            assert not (directory/'FW54_AutoMR.obj').exists()
            continue
        old=(directory/(key+'.obj')).read_text(encoding='utf-8')
        new=(directory/('FW54_'+key+'.obj')).read_text(encoding='utf-8')
        assert new!=old and old.split('vt ')[1:]==new.split('vt ')[1:]
    flag=(directory/'FW54_Flag.bytes').read_text(encoding='utf-8')
    assert 'usemtl FW54Cloth\nf 6/6 5/5 4/4\nf 4/4 5/5 6/6' in flag
    assert 'v -0.50773' in (directory/'FW54_UT_Eightball.obj').read_text(encoding='utf-8')
    assert (directory/'FW54_UTRocket.obj').read_bytes()!=(directory/'UTRocket.obj').read_bytes()

def test_conflict_before_writes(tmp_path):
    source,tree,directory=layout(tmp_path)
    data=visuals.prepare(source,tree)
    (directory/'FW54_Flag.bytes').write_bytes(b'my edit')
    with pytest.raises(RuntimeError,match='preserved'):
        visuals.install_additions(tmp_path,data)
    assert len(list(directory.glob('FW54*')))==1

def test_mismatch_and_missing_package(tmp_path):
    source,tree,directory=layout(tmp_path)
    (directory/'ShockRifle.obj').write_bytes(b'broken')
    with pytest.raises(ValueError,match='ShockRifle'): visuals.prepare(source,tree)
    (source/'System/Botpack.u').unlink()
    with pytest.raises(FileNotFoundError,match='Botpack'): visuals.prepare(source,tree)

def test_bad_frame_rejected():
    from types import SimpleNamespace
    m=SimpleNamespace(name='Test',sequences=[dict(name='Still',start=19,count=1)],frame_count=19)
    with pytest.raises(ValueError,match='19'): visuals.pose(m,'Still')
