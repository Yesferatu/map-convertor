import sys
from pathlib import Path
from tempfile import TemporaryDirectory
import json
import struct

sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from unreal2unity import bsp, compiled, convert, convert_file, emit, t3d, texture


def test_floor():
    tri = ((0,0,0),(8,0,0),(0,8,0))
    raised = tuple((x,y,z+10) for x,y,z in tri)
    assert compiled.floor_height((2,2,12),[tri,raised]) == 10
    assert compiled.floor_height((2,2,8),[tri,raised]) == 0
    assert compiled.floor_height((2,2,110),[tri,raised]) is None
    assert compiled.floor_height((5,5,12),[tri,raised]) is None


def test_zones_and_fire():
    class Pkg:
        def object_name(self,i): return ["Wall","Torch","Horizon"][i-1]
        def root_package(self,i): return "Test"
    tree = bsp.Bsp([bsp.Node((0,0,1,0),(-1,-1),(0,z),i,0,3)
                    for i,z in enumerate([1,1,3,1,1,1])],
                   [{"actor_name":n} for n in [None,None,None,"MySky"]])
    tree.vertices=[0,1,2]
    tree.points=[(0,0,0),(0,1,0),(0,0,1)]
    tree.vectors=[(1,0,0),(0,1,0),(0,0,1)]
    tree.surfaces=[(t,f,0,0,1,2,0,0,0,0,1) for t,f in
                   [(1,0),(2,0x40010c),(3,0),(1,1),(1,128),(1,0x4000000)]]
    level=t3d.Level(actors=[t3d.Actor("SkyZoneInfo","MySky",{"Location":"(X=0,Y=0,Z=2)"})])
    model,zones,ids,_=compiled.split(tree,Pkg(),level,[])
    assert len(ids)==1 and len(model.actors[0].polygons)==2
    assert model.actors[1].polygons[0].texture=="Horizon"
    scene=emit.build_scene(level,convert.Space(),"Test","1")
    tex=texture.Texture("Torch","Test",1,1,b"1234",source_class="FireTexture")
    with TemporaryDirectory() as temp:
        path=Path(temp)/"x"
        compiled.write_mesh(path,model,zones,convert.Space(),{"Torch":tex},level,scene,{}, {})
        assert struct.unpack_from("<4sI",path.read_bytes())==(b"BSP1",3)
        assert scene["meta"]["counts"]["world_triangles"]==2
        assert scene["meta"]["counts"]["sky_triangles"]==1


def test_pickups():
    actors=[t3d.Actor("ripper","ripper0"),t3d.Actor("Custom","custom0",{"myMarker":"InventorySpot21"}),
            t3d.Actor("InventorySpot","InventorySpot21")]
    scene=emit.build_scene(t3d.Level(actors=actors),convert.Space(),"Test","1")
    assert [v["name"] for v in scene["pickups"]]==["ripper0","custom0"]


def test_packaging():
    import tarfile
    with TemporaryDirectory() as d:
        path=Path(d)/"Test.t3d"
        path.write_text("Begin Map\nBegin Actor Class=ripper Name=ripper0\nEnd Actor\nEnd Map\n")
        out=Path(d)/"output"
        out.mkdir()
        (out/"old.txt").write_text("unrelated")
        scene=convert_file(str(path),str(out))
        assert scene["meta"]["geometry_source"]=="Brushes"
        with tarfile.open(out/"Test.unitypackage") as package:
            paths=[package.extractfile(m).read().decode() for m in package if m.name.endswith("/pathname")]
        assert any(p.endswith("/DirectionalSky.shader") for p in paths)
        assert not any(p.endswith("old.txt") for p in paths)
        assert (out/"old.txt").exists()


if __name__=="__main__":
    test_floor()
    test_zones_and_fire()
    test_pickups()
    test_packaging()
    print("4 passed")
