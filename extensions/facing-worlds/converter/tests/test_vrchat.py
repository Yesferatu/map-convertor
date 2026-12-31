import json
from pathlib import Path
import sys
import tarfile
from tempfile import TemporaryDirectory
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from unreal2unity import convert_file, game, map_key


class VRChatTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.directory = Path(tmp.name)
        self.ut = self.directory / 'UT'
        self.output = self.directory / 'export'
        self.map = self.ut / 'Maps' / 'DM-Test.unr'
        self.map.parent.mkdir(parents=True)
        self.map.write_text('Begin Map\nBegin Actor Class=PlayerStart Name=Start1\n'
                            'Location=(X=0,Y=0,Z=40)\nEnd Actor\nEnd Map\n')

    def test_default_off(self):
        scene = convert_file(str(self.map), str(self.output), unity_package=True)
        self.assertFalse(scene['vrchat_conversion'])
        self.assertNotIn('vrchat', scene['meta'])
        self.assertEqual(scene['unity_package'], 'DM-Test.unitypackage')

    def test_batch_package_and_manual_spawn(self):
        run, report = game.extract(self.ut, self.output, {'maps'}, vrchat_conversion=True, common=False)
        self.assertTrue(report['vrchat_conversion'])
        row = report['files'][0]
        self.assertIn('vrchat', row)
        self.assertEqual(row['vrchat']['spawn_candidates'], 0)
        self.assertEqual(row['vrchat']['manual_starts'], 1)
        self.assertEqual(row['unity_package'], 'DM-Test_VRChat.unitypackage')
        directory = Path(run) / row['output']
        with tarfile.open(directory / row['unity_package']) as package:
            paths = {package.extractfile(m).read().decode():m.name.split('/')[0]
                     for m in package if m.name.endswith('/pathname')}
            self.assertIn('Assets/Unreal2Unity/Editor/Unreal2UnityVRChatImporter.cs', paths)
            guid = paths['Assets/Unreal2Unity/DM-Test_VRChat/scene.json']
            scene = json.load(package.extractfile(guid + '/asset'))
        self.assertTrue(scene['vrchat_conversion'])
        self.assertEqual(scene['meta']['vrchat'], row['vrchat'])
        self.assertTrue(any('manual spawn' in w for w in scene['meta']['warnings']))

    def test_library_only(self):
        _, report = game.extract(self.ut, self.output, {'sound'}, vrchat_conversion=True)
        self.assertFalse(report['vrchat_conversion'])
        self.assertTrue(all(row['task']=='Library' and 'vrchat' not in row for row in report['files']))

    def test_separate_map_names(self):
        self.assertEqual(map_key('CTF-Face'), 'CTF-Face')
        self.assertNotEqual(map_key('CTF-Face]['), map_key('CTF-Face'))


if __name__ == '__main__':
    unittest.main()
