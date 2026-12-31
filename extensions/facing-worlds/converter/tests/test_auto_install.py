import json
import tempfile
import unittest
from pathlib import Path
from unreal2unity.auto_install import valid_project, run
import sys

class InstallerTests(unittest.TestCase):
    def test_incomplete_preserved(self):
        with tempfile.TemporaryDirectory() as d:
            p=Path(d)/'Project with spaces'; p.mkdir(); (p/'keep.txt').write_text('keep')
            self.assertFalse(valid_project(p))
            self.assertEqual((p/'keep.txt').read_text(),'keep')
    def test_valid_project_preserved(self):
        with tempfile.TemporaryDirectory() as d:
            p=Path(d)
            for folder in ('Assets','Packages','ProjectSettings'): (p/folder).mkdir()
            (p/'ProjectSettings/ProjectVersion.txt').write_text('m_EditorVersion: 2022.3.22f1')
            (p/'Packages/vpm-manifest.json').write_text(json.dumps({'dependencies':{'com.vrchat.worlds':{'version':'3.0.0'}}}))
            self.assertTrue(valid_project(p))
    def test_command_error(self):
        with tempfile.TemporaryDirectory() as d:
            log=Path(d)/'test log.txt'
            with self.assertRaises(RuntimeError): run([sys.executable,'-c','print("failure"); raise SystemExit(2)'],log)
            self.assertIn('failure',log.read_text())

