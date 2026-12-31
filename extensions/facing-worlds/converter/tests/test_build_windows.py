"""Cross-platform tests for diagnostics and the Windows build path."""
import importlib.util
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("build_windows", ROOT/"packaging"/"build_windows.py")
driver = importlib.util.module_from_spec(spec)
spec.loader.exec_module(driver)


class BuildTests(unittest.TestCase):
    def test_diagnostics(self):
        output = []
        with self.assertRaisesRegex(RuntimeError, "code 17"):
            driver.run([sys.executable, "-c",
                        "import sys; print('failure details', file=sys.stderr); sys.exit(17)"], output.append)
        self.assertIn("failure details", output)

    def test_quiet_process(self):
        output = []
        driver.run([sys.executable, "-c", "import time; time.sleep(.18)"],
                   output.append, timeout=5, heartbeat=.04)
        self.assertTrue(any(x.startswith("Still running") for x in output))

    def test_timeout(self):
        with self.assertRaises(TimeoutError):
            driver.run([sys.executable, "-c", "import time; time.sleep(10)"], lambda line:None,
                       timeout=.2, heartbeat=.05)

    def test_incomplete(self):
        with tempfile.TemporaryDirectory() as tmp:
            with self.assertRaisesRegex(FileNotFoundError,"launcher.py"):
                driver.check_source(Path(tmp))

    def test_existing_executable_survives_failed_build(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            dest = root/driver.APP
            dest.write_bytes(b"original")
            stage = root/"staged.exe"
            for content in (b"",b"invalid"*500):
                stage.write_bytes(content)
                with self.assertRaises(RuntimeError):
                    driver.publish(stage,dest)
                self.assertEqual(dest.read_bytes(),b"original")

    def test_build_commands(self):
        with tempfile.TemporaryDirectory(prefix="test path with spaces ") as tmp:
            root = Path(tmp)
            commands = []
            def fake_run(argv, *args):
                commands.append(argv)
                if "PyInstaller" in argv:
                    stage = Path(argv[argv.index("--distpath")+1])
                    stage.mkdir(parents=True)
                    (stage/driver.APP).write_bytes(b"MZ"+b"x"*1024)
            driver.check_source(ROOT)
            with patch.object(driver,"check_source"), patch.object(driver,"run",fake_run):
                driver.build(root,lambda line:None)
            self.assertTrue((root/"dist"/driver.APP).is_file())
            self.assertEqual(commands[-1].count("--add-data"),1)
            self.assertIn(str(root/"unity")+":unity",commands[-1])
            self.assertEqual(commands[-1][-1],root/"packaging"/"launcher.py")
            self.assertEqual(commands[-1][0],commands[-2][0])


if __name__ == "__main__":
    unittest.main()
