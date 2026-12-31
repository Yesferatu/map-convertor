from pathlib import Path
import json
import sys
import tarfile
import tempfile
import unittest

sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from unreal2unity.common import SharedBatch,migrate
from unreal2unity import game,unitypackage


def package_files(p):
    with tarfile.open(p) as tf:
        entries={e.name:tf.extractfile(e).read() for e in tf if e.isfile()}
    return {v.decode():(k.split('/')[0],entries[k.replace('/pathname','/asset')]) for k,v in entries.items()
            if k.endswith('/pathname') and k.replace('/pathname','/asset') in entries}


class CommonTests(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.base=Path(tmp.name)
        self.run=self.base/'output'
        self.batch=SharedBatch(self.run,True)

    def add(self,name,skin=b'first',coord=1):
        src=self.base/name
        (src/'textures').mkdir(parents=True)
        (src/'sounds').mkdir()
        (src/'sounds'/'Theme.it').write_bytes(b'IMPM')
        (src/'textures'/'skin.png').write_bytes(skin)
        (src/'mesh_Sample.obj').write_text('mtllib geometry.mtl\no item\nv 1 2 3\nusemtl skin\n')
        (src/'geometry.mtl').write_text('newmtl skin\nmap_Kd textures/skin.png\n')
        (src/'geometry.obj').write_text('o '+name)
        (src/'scene.json').write_text(json.dumps({'meta':{'source':name+'.unr','counts':{}},
            'pickups':[{'file':'mesh_Sample.obj','pos':[coord,0,0]}]}))
        dest=self.batch.add(src,{'task':'Maps'})
        s=json.loads((dest/'scene.json').read_text())
        return dest,s,{x['key']:x['path'] for x in s['common_assets']}

    def test_shared_positions(self):
        a,one,r=self.add('First')
        b,two,s=self.add('Second',coord=9)
        result=self.batch.finish()
        self.assertEqual(result['unique_assets'],3)
        self.assertEqual(result['reused'],3)
        self.assertEqual(r,s)
        self.assertNotEqual(one['pickups'],two['pickups'])
        self.assertNotEqual((a/'geometry.obj').read_bytes(),(b/'geometry.obj').read_bytes())
        self.assertFalse((b/'mesh_Sample.obj').exists())
        self.assertIn('../../Common/',(a/'geometry.mtl').read_text())

    def test_different_same_named_skins(self):
        _,_,one=self.add('First')
        _,_,two=self.add('Second',b'second')
        self.batch.finish()
        self.assertNotEqual(one['textures/skin.png'],two['textures/skin.png'])
        self.assertEqual(one['mesh_Sample.obj'],two['mesh_Sample.obj'])
        self.assertEqual((self.batch.root/two['textures/skin.png']).read_bytes(),b'second')

    def test_package_parity(self):
        self.add('CTF-Face')
        self.batch.finish()
        common=package_files(self.run/'Packages/Common.unitypackage')
        level=package_files(self.run/'Packages/CTF-Face.unitypackage')
        self.assertFalse(common.keys() & level.keys())
        self.assertTrue(all('/Maps/' in k for k in level))
        self.assertTrue(any(k.endswith('/UT99Pickup.cs') for k in common))
        for name,(guid,data) in {**common,**level}.items():
            target=self.run/'Copy-to-Assets'/Path(name).relative_to('Assets')
            self.assertEqual(target.read_bytes(),data)
            self.assertIn(guid,Path(str(target)+'.meta').read_text())

    def test_migration_keeps_original(self):
        self.add('Test')
        src=self.base/'Test'
        report=self.base/'report.json'
        report.write_text(json.dumps({'status':'Finished','files':[{'output':'Test','task':'Maps',
            'source':'Test.unr','status':'ok'}]}))
        before={p:p.read_bytes() for p in src.rglob('*') if p.is_file()}
        with tempfile.TemporaryDirectory() as parent:
            converted=migrate(report,parent)
            self.assertTrue((converted/'Copy-to-Assets/Unreal2Unity/Maps/Test/scene.json').exists())
            self.assertEqual(before,{p:p.read_bytes() for p in src.rglob('*') if p.is_file()})

    def test_missing_reference_rejected(self):
        _,_,r=self.add('Broken')
        (self.batch.root/r['textures/skin.png']).unlink()
        with self.assertRaises(IOError): self.batch.finish()

    def test_catalog_and_map_use_same_files(self):
        _,_,scene=self.add('First')
        catalog=self.base/'Library/System/Botpack'
        (catalog/'Models').mkdir(parents=True)
        (catalog/'Textures').mkdir()
        (catalog/'Textures/renamed.png').write_bytes(b'first')
        (catalog/'Models/Sample.obj').write_text('mtllib models.mtl\no Sample\nv 1 2 3\nusemtl skin\n')
        (catalog/'catalog.json').write_text('{"inventory":[]}')
        target=self.batch.add(catalog,{'task':'Library'})
        pairs=json.loads((target/'catalog.json').read_text())['common_assets']
        refs={r['key']:r['path'] for r in pairs}
        self.assertEqual(scene['textures/skin.png'],refs['Textures/renamed.png'])
        self.assertEqual(scene['mesh_Sample.obj'],refs['Models/Sample.obj'])
        self.assertEqual(self.batch.finish()['reused'],2)

    def test_default_folder_export_without_packages(self):
        game_dir=self.base/'Input'
        (game_dir/'Maps').mkdir(parents=True)
        for name in ('DM-Test','CTF-Test'):
            (game_dir/'Maps'/(name+'.unr')).write_text('Begin Map\nBegin Actor Class=PlayerStart Name=Start1\nLocation=(X=0,Y=0,Z=40)\nEnd Actor\nEnd Map\n')
        run,report=game.extract(game_dir,self.base/'Export',{'maps'},unity=False,vrchat_conversion=True)
        self.assertEqual(report['common']['map_count'],2)
        self.assertFalse(list(Path(run).rglob('*.unitypackage')))
        for row in report['files']:
            path=Path(run)/row['output']/'scene.json'
            self.assertEqual(json.loads(path.read_text())['common_version'],1)
            self.assertTrue(row['vrchat']['unity_folder'].startswith('Assets/Unreal2Unity/Maps/'))

    def test_rules(self):
        definitions={}
        pools={}
        for file in (self.batch.root/'Common/Items').glob('*.json'):
            for rule in json.loads(file.read_text())['items']:
                key=rule['name'].lower()
                self.assertNotIn(key,definitions)
                self.assertGreater(rule['respawn'],0)
                definitions[key]=rule
                if rule['kind']=='ammo':
                    self.assertEqual(pools.setdefault(rule['pool'],rule['cap']),rule['cap'])
        for rule in definitions.values():
            if rule['kind']=='weapon': self.assertIn(rule['pool'],pools)
        self.assertTrue(set('medbox healthpack shockcore rocketpack bulletbox armor2 udamage shockrifle ripper ut_eightball sniperrifle warheadlauncher'.split())<=definitions.keys())

if __name__=='__main__':
    unittest.main()
