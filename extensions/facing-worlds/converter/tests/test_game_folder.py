from pathlib import Path
import json
import sys
from tempfile import TemporaryDirectory
from threading import Event
from unittest.mock import patch
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from unreal2unity import game


def fixture(base):
    root=Path(base)/"Unreal Tournament"
    for folder,name in [("Maps","DM-A.unr"),("System","Botpack.u"),("Textures","World.UTX"),
                        ("Music","Song.umx"),("Sounds","World.uax"),("System","skip.dll"),
                        ("Textures","SoldierSkins.utx")]:
        file=root/folder/name
        file.parent.mkdir(exist_ok=True,parents=True)
        file.write_bytes(b"test")
    return root


def test_discovery():
    with TemporaryDirectory() as folder:
        root=fixture(folder)
        paths=game.scan(root)
        assert len(paths)==6
        assert len(game.tasks(paths,{"maps"}))==1
        assert len(game.tasks(paths,set(game.CATEGORIES)))==7
        assert {p.name for t,p in game.tasks(paths,{"sound"})}=={"Botpack.u","DM-A.unr","World.uax"}
        assert {p.name for t,p in game.tasks(paths,{"players"})}=={"Botpack.u","DM-A.unr","SoldierSkins.utx"}
        assert all(p.suffix.lower() not in (".utx",".umx") for _,p in game.tasks(paths,{"weapons"}))


def test_cancellation_and_error_isolation():
    with TemporaryDirectory() as folder:
        root=fixture(folder)
        out=Path(folder)/"Output"
        event=Event()
        def progress(done,total,msg):
            if done==1:
                event.set()
        directory,report=game.extract(root,out,{"sound"},progress=progress,cancel=event)
        assert report["status"]=="Cancelled"
        assert len(report["files"])==1
        assert json.loads((Path(directory)/"report.json").read_text())["status"]=="Cancelled"
        again,report=game.extract(root,out,{"sound"})
        assert report["results"]["failed"]==3 and directory!=again
        assert all(path.read_bytes()==b"test" for path in game.scan(root))


def test_output_protection():
    with TemporaryDirectory() as folder:
        root=fixture(folder)
        for out in (root,root/"Maps"/"Out"):
            try:
                game.extract(root,out,{"maps"})
            except ValueError:
                continue
            raise AssertionError("Accepted output under UT installation")


def test_weapon_filter():
    with TemporaryDirectory() as folder:
        root=fixture(folder)
        with patch.object(game.assets,"export",return_value={"counts":{"Models":1},"skipped":[],"characters":[],"inventory":[]}) as export:
            game.extract(root,Path(folder)/"output",{"pickups"})
            assert export.call_args.args[2]=={"pickups","weapons"}


if __name__=="__main__":
    test_discovery()
    test_cancellation_and_error_isolation()
    test_output_protection()
    test_weapon_filter()
    print("4 passed")
