"""Negative installer tests use temporary data and never sign a release."""

import contextlib
import io
import json
import os
import runpy
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

root = Path(__file__).resolve().parents[2]
desktop = runpy.run_path(str(root / "tools/package_desktops.py"))


class ReleaseSafety(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.where = Path(folder.name)

    def test_archive_collision(self):
        exe = self.where / "sample.exe"
        archive = desktop["archive_installer"]
        exe.write_bytes(b"first")
        target = archive(exe, self.where)
        self.assertEqual(archive(exe, self.where), target)
        exe.write_bytes(b"other")
        with self.assertRaisesRegex(ValueError, "Different installer"):
            archive(exe, self.where)
        self.assertEqual(target.read_bytes(), b"first")
        self.assertEqual(list(target.parent.iterdir()), [target])

    def test_refuse_mixed_binaries(self):
        stage = self.where
        for name in ("Desktop", "Cli"):
            directory = stage / ("local-" + name)
            directory.mkdir()
            (directory / "Core.dll").write_text(name)
        with self.assertRaisesRegex(ValueError, "Mixed builds"):
            desktop["compose"](stage, stage, stage / "out")
        self.assertEqual((stage / "out/Windows/Core.dll").read_text(), "Desktop")

    def test_no_signing_with_untrusted_inputs(self):
        tool = root / "tools/WindowsUpdate/build.py"
        key = self.where / "fixture"
        key.write_bytes(os.urandom(32))
        for refs, error in [
            (str(key), "Unexpected reference"),
            (os.environ["MTDL_NET48_REFS"], "Signing key mismatch"),
        ]:
            args = [
                str(tool),
                refs,
                str(key),
                "missing",
                "missing",
                str(self.where / "out"),
            ]
            with (
                patch.object(sys, "argv", args),
                self.assertRaisesRegex(ValueError, error),
            ):
                runpy.run_path(str(tool), run_name="__main__")
            self.assertEqual(list(self.where.iterdir()), [key])

    def test_public_adapter_no_archive(self):
        driver = root / "update/adapter.py"
        args = [
            str(driver),
            "apply",
            "--root",
            "app",
            "--stage",
            "stage",
            "--data",
            "data",
            "--sha256",
            "0" * 64,
        ]
        with (
            contextlib.chdir(self.where),
            patch.object(sys, "argv", args),
            contextlib.redirect_stdout(io.StringIO()) as out,
            self.assertRaises(SystemExit) as exc,
        ):
            runpy.run_path(str(driver), run_name="__main__")
        self.assertEqual(exc.exception.code, 1)
        report = json.loads(out.getvalue())
        self.assertEqual(report["conflicts"], ["archive_required"])
        self.assertFalse(report["started"])
        self.assertFalse(report["ok"])
        self.assertEqual(list(self.where.iterdir()), [])

    def test_published_pair(self):
        version = desktop["VERSION"]
        folder = Path(os.environ["MTDL_HISTORY"]) / ("Desktop-" + version)
        paths = [
            folder / f"MultiTunnelDL-{version}-{suffix}"
            for suffix in ("windows-x64.zip", "linux-x64.tar.gz")
        ]
        with contextlib.redirect_stdout(io.StringIO()) as out:
            desktop["compare"](*paths)
        self.assertIn("identical shared files", out.getvalue())


if __name__ == "__main__":
    unittest.main()
