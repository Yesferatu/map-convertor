import json
import sys
import tempfile
import unittest
import tarfile
import struct
from pathlib import Path

sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
sys.path.insert(0,str(Path(__file__).resolve().parent))
from test_unr import enc_index as idx, MAGIC
from unreal2unity import convert_file, game, sound


def music_package(name, payload):
    names = ['None','Core','Package','Class','Engine','Music','IT',name]
    table = b''.join(idx(len(n)+1)+n.encode()+bytes(5) for n in names)
    body = idx(0)+idx(6)+bytes(4)+idx(len(payload))+payload
    imports = idx(1)+idx(2)+bytes(4)+idx(4)+idx(1)+idx(3)+struct.pack('<i',-1)+idx(5)
    pos = 64+len(table)
    export = idx(-2)+idx(0)+bytes(4)+idx(7)+struct.pack('<I',1)+idx(len(body))+idx(pos)
    header = struct.pack('<IHHI6I',MAGIC,68,0,1,len(names),64,1,pos+len(body)+len(imports),2,pos+len(body))
    return header.ljust(64,b'\x00')+table+body+imports+export


class InteractionTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.base = Path(folder.name)
        self.game = self.base/'UT'
        self.output = self.base/'output'
        self.map = self.game/'Maps'/'Demo.unr'
        self.map.parent.mkdir(parents=True)
        self.music = self.game/'Music'/'Example.umx'
        self.music.parent.mkdir()
        self.payload = b'IMPM'+bytes(256)
        self.music.write_bytes(music_package('Example',self.payload))
        self.map.write_text("""Begin Map
Begin Actor Class=LevelInfo Name=LevelInfo0
Song=Example
End Actor
Begin Actor Class=Teleporter Name=Pad1
Tag=Red
URL=blue
CollisionRadius=20
CollisionHeight=40
End Actor
Begin Actor Class=VisibleTeleporter Name=Pad2
Tag=Blue
URL=Red
End Actor
End Map
""")

    def export(self,**opts):
        return convert_file(str(self.map),str(self.output),vrchat_conversion=True,
                            with_textures=False,uu_per_metre=40,**opts)

    def test_song_and_program_in_package(self):
        scene=self.export()
        self.assertEqual(scene['bgm'],{'song':'Example','file':'Example.it'})
        with tarfile.open(self.output/scene['unity_package']) as t:
            paths={t.extractfile(e).read().decode():e.name.split('/')[0] for e in t if e.name.endswith('/pathname')}
            self.assertIn('Assets/Unreal2Unity/Unreal2UnityPortal.cs',paths)
            self.assertIn('Assets/Unreal2Unity/Editor/Unreal2UnityInteractionImporter.cs',paths)
            self.assertEqual(t.extractfile(paths['Assets/Unreal2Unity/Demo_VRChat/sounds/Example.it']+'/asset').read(),self.payload)

    def test_music_category(self):
        directory,report=game.extract(self.game,self.output,{'maps','music'},map_textures=False,vrchat_conversion=True)
        row=next(r for r in report['files'] if r['task']=='Maps')
        self.assertEqual(row['vrchat']['bgm']['file'],'Example.it')
        data=json.loads((Path(directory)/row['output']/'scene.json').read_text())
        track=next(v['path'] for v in data['common_assets'] if v['key']=='sounds/Example.it')
        self.assertEqual((Path(directory)/report['common']['root']/track).read_bytes(),self.payload)

    def test_sound_only(self):
        scene=self.export(audio_categories={'sound'})
        self.assertNotIn('bgm',scene)
        self.assertFalse((self.output/'sounds'/'Example.it').exists())

    def test_missing_track(self):
        self.music.unlink()
        scene=self.export()
        self.assertEqual(scene['bgm']['file'],'')
        self.assertTrue(any('Background music Example' in x for x in scene['meta']['warnings']))

    def test_package_qualified_song(self):
        self.map.write_text(self.map.read_text().replace('Song=Example',"Song=Music'Example.Example'"))
        self.assertEqual(self.export()['bgm']['file'],'Example.it')

    def test_routes(self):
        scene=self.export()
        self.assertEqual(scene['meta']['vrchat']['local_routes'],2)
        self.assertEqual(scene['teleporters'][0]['radius'],.5)
        self.assertEqual(scene['teleporters'][0]['height'],2)

    def test_inactive_and_external(self):
        self.map.write_text(self.map.read_text().replace('URL=blue','URL=blue\nbEnabled=False').replace('URL=Red','URL=Other.unr#Red'))
        self.assertEqual(self.export()['meta']['vrchat']['local_routes'],0)

    def test_ambiguous(self):
        self.map.write_text(self.map.read_text().replace('End Map','Begin Actor Class=Teleporter Name=Pad3\nTag=Blue\nEnd Actor\nEnd Map'))
        self.assertEqual(self.export()['meta']['vrchat']['local_routes'],1)


if __name__=='__main__':
    unittest.main()
