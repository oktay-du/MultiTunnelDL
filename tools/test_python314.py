"""No host inventory is changed. Only synthetic records are passed to the probe."""

import hashlib
import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

launcher = Path(__file__).with_name("python314.py").resolve()


class RuntimeTests(unittest.TestCase):
    def test_shared_snapshot(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            file = base / "inventory.json"
            poison = base / "sitecustomize.py"
            poison.write_text("raise SystemExit(71)")
            (base / "json.py").write_text("raise SystemExit(72)")

            def probe(mode, expected):
                reply = subprocess.run(
                    [sys.executable, "-ISB", str(launcher), "--inventory", str(file)],
                    cwd=base,
                    capture_output=True,
                    check=False,
                    text=True,
                    timeout=60,
                    env=dict(
                        os.environ,
                        PYTHONPATH=tmp,
                        PYTHONOPTIMIZE="2",
                        MTDL_PYTHON_JIT=mode,
                    ),
                )
                self.assertEqual(reply.returncode, expected, reply.stderr)
                flags = json.loads(reply.stderr)
                self.assertEqual(flags["version"], "3.14.11")
                self.assertTrue(flags["available"] and flags["gil"])
                self.assertEqual(flags["enabled"], mode == "1")
                return json.loads(reply.stdout)

            installed = probe("1", 3)["packages"]
            record = {
                "executable": sys.executable,
                "version": "3.14.11",
                "packages": installed,
                "sha256": hashlib.sha256(Path(sys.executable).read_bytes()).hexdigest(),
            }
            for difference in (
                {},
                {"version": "3.13.0"},
                {"executable": "untrusted.exe"},
                {"sha256": "0" * 64},
                {"packages": {**installed, "unexpected": "1"}},
            ):
                data = json.dumps(
                    {"schema": "mtdl-probe-1", "python": [{**record, **difference}]}
                )
                file.write_text(data)
                self.assertEqual(
                    probe("0" if difference else "1", 3 if difference else 0)[
                        "inventoryMatch"
                    ],
                    not difference,
                )
                self.assertEqual(file.read_text(), data)
            file.write_text("{")
            self.assertFalse(probe("1", 3)["inventoryMatch"])

    def test_multi_inventory_is_only_a_comparison(self):
        import runpy
        from unittest.mock import patch

        match = runpy.run_path(str(launcher))["match_inventory"]
        digest = hashlib.sha256(Path(sys.executable).read_bytes()).hexdigest().upper()
        with tempfile.TemporaryDirectory() as tmp:
            file = Path(tmp) / "inventory.json"
            row = {"id": "shared", "version": "3.14.11", "executable": sys.executable}
            ref = {"id": "shared", "path": sys.executable, "SHA256": digest}
            unknown = {"id": "other", "path": "untrusted.exe", "SHA256": digest}
            for change, expected in [
                ({}, True),
                ({"id": "other"}, False),
                ({"path": "untrusted.exe"}, False),
                ({"SHA256": "A" * 64}, False),
                ({"SHA256": digest.lower()}, False),
            ]:
                data = {
                    "environments": [unknown, row],
                    "sharedSetupV1Paths": [unknown, {**ref, **change}],
                }
                file.write_text(json.dumps(data))
                with patch(
                    "subprocess.Popen", side_effect=AssertionError("unexpected launch")
                ):
                    self.assertEqual(match(file, {}), expected)
            data["environments"] = [{**row, "packages": {"torch": "wrong"}}]
            data["sharedSetupV1Paths"] = [ref]
            file.write_text(json.dumps(data))
            self.assertFalse(match(file, {}))

    def test_reject_missing_requested_jit(self):
        import contextlib
        import io
        import runpy
        from unittest.mock import patch

        result = io.StringIO()
        diagnostics = io.StringIO()
        with (
            patch.object(sys, "_jit", None, create=True),
            patch.dict(os.environ, {"PYTHON_JIT": "1"}),
            contextlib.redirect_stdout(result),
            contextlib.redirect_stderr(diagnostics),
            self.assertRaisesRegex(SystemExit, "Unexpected JIT state"),
        ):
            runpy.run_path(str(launcher))["probe"]([])
        self.assertFalse(json.loads(diagnostics.getvalue())["available"])
        self.assertFalse(json.loads(diagnostics.getvalue())["enabled"])
        self.assertEqual(result.getvalue(), "")

    def test_bad_archive(self):
        with tempfile.TemporaryDirectory() as tmp:
            file = Path(tmp) / "bad.pyz"
            file.write_bytes(b"broken")
            result = subprocess.run(
                [sys.executable, "-ISB", str(launcher), "--pyz", "0" * 64, str(file)],
                capture_output=True,
                check=False,
                timeout=45,
            )
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(b"Wrong archive hash", result.stderr)


if __name__ == "__main__":
    unittest.main()
