"""Run with python -B update/test_update.py /absolute/path/to/candidate.zip."""

import argparse
import json
import os
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

import adapter as a

ZIP = Path(sys.argv.pop(1)).resolve()
SHA = a.digest(ZIP.read_bytes())


class Update(unittest.TestCase):
    def setUp(self):
        t = tempfile.TemporaryDirectory(prefix="Changes with spaces ")
        self.addCleanup(t.cleanup)
        base = Path(t.name).resolve()
        self.args = argparse.Namespace(
            root=base / "Production",
            data=base / "My profile",
            stage=base / "Copy",
            archive=ZIP,
            sha256=SHA,
            bindings=base / "links.json",
            receipt=None,
            confirm_stopped=True,
            confirm_prerequisites=True,
        )
        root, home = self.args.root, self.args.data
        self.d = root / "dist/Windows"
        self.d.mkdir(parents=True)
        self.home = home
        home.mkdir()
        self.extra = home / ("user-" + "a" * 32)
        self.extra.mkdir()
        self.old = b'{"onlineDisabled":true, "localDisabled":false, "path":"Z:\\\\Ziel", "custom":1.2300, "useUnsloth":true}'
        self.tunnel = home / "synthetic-tunnel.json"
        self.tunnel.write_bytes(b'{"id":"fixture","enabled":false,"futureField":17}')
        self.policy = home / "ai-privacy.json"
        self.policy.write_bytes(self.old)
        (self.extra / "ai-privacy.json").write_bytes(
            a.prefs(self.old).replace(b"false}", b"true}")
        )
        (self.extra / "state.bin").write_bytes(b"opaque resume state")
        (home / "state.bin").write_bytes(b"encrypted queue + profiles")
        (home / "benutzer-v1.bin").write_bytes(b"opaque index")
        (self.extra / "Downloads").mkdir()
        (self.extra / "Downloads/keep.part").write_bytes(b"partial file")
        (self.d / "web.config").write_bytes(b"custom")
        (self.d / "Core.dll").write_bytes(b"old")
        with zipfile.ZipFile(ZIP) as z:
            for n in a.PROGRAMS[:2]:
                (self.d / (n + ".exe")).write_bytes(
                    z.read(a.PREFIX + n + ".exe") + b"fixture"
                )
                for ext in (".deps.json", ".runtimeconfig.json"):
                    (self.d / (n + ext)).write_bytes(z.read(a.PREFIX + n + ext))
                (self.d / (n + ".dll")).write_bytes(b"old dll")
        links = {
            role: {
                "target": str(root / s["target"]),
                "cwd": str(root / s["cwd"]),
                "args": s["args"],
            }
            for role, s in a.START.items()
        }
        links.update(
            data_root=str(home),
            omniroute=str(base / "AI Modes" / "optional.cmd"),
            omniroute_expected=str(base / "optional.cmd"),
        )
        self.args.bindings.write_bytes(a.encode(links))
        (self.d / a.VISION).write_bytes(
            (Path(__file__).resolve().parents[1] / "src/Core" / a.VISION).read_bytes()
        )
        self.original = self.hashes()

    def hashes(self):
        return {
            p: a.digest(p.read_bytes())
            for d in [self.args.root, self.home]
            for p in d.rglob("*")
            if p.is_file()
        }

    def phase(self, name):
        self.args.phase = name
        result = a.execute(self.args)
        if name == "stage":
            self.args.receipt = result["receipt"]
        return result

    def ready(self):
        self.phase("stage")
        self.phase("migrate")

    def test_mixed_baseline_versions(self):
        deps = self.d / (a.PROGRAMS[0] + ".deps.json")
        previous = deps.read_bytes().replace(a.VERSION.encode(), b"0.8.33")
        self.assertNotEqual(previous, deps.read_bytes())
        deps.write_bytes(previous)
        with self.assertRaisesRegex(a.Conflict, "baseline_version_conflict"):
            self.phase("plan")

    def test_cycle(self):
        p = self.phase("plan")
        self.assertFalse(self.args.stage.exists())
        self.assertIn("omniroute_path_mismatch", p["warnings"])
        self.assertIn("studio_missing", p["warnings"])
        self.assertEqual(self.phase("stage")["receipt"], p["receipt"])
        with self.assertRaisesRegex(a.Conflict, "migration_pending"):
            self.phase("verify")
        self.phase("migrate")
        new = self.args.stage / "candidate/data/ai-privacy.json"
        wanted = new.read_bytes()
        self.assertIn(b"1.2300", wanted)
        self.assertEqual(
            json.loads(wanted), dict(json.loads(self.old), scheduleGpu=False)
        )
        self.phase("migrate")
        self.assertEqual(wanted, new.read_bytes())
        self.assertEqual("verified_staging", self.phase("verify")["status"])
        self.assertEqual(self.original, self.hashes())
        self.phase("apply")
        self.assertEqual(self.policy.read_bytes(), wanted)
        self.assertEqual(
            self.tunnel.read_bytes(),
            b'{"id":"fixture","enabled":false,"futureField":17}',
        )
        self.assertEqual(self.phase("verify")["status"], "verified_installed")
        self.phase("apply")
        for p, h in self.original.items():
            if p not in [self.policy, self.d / "Core.dll"] and p.suffix not in (
                ".exe",
                ".dll",
            ):
                self.assertEqual(h, a.digest(p.read_bytes()))
        self.args.archive = None
        self.phase("rollback")
        self.phase("rollback")
        self.assertEqual(self.original, self.hashes())

    def test_archive(self):
        self.args.archive = self.home.parent / "corrupt.zip"
        self.args.archive.write_bytes(ZIP.read_bytes()[:-50])
        with self.assertRaisesRegex(a.Conflict, "archive_sha256"):
            self.phase("stage")
        self.assertFalse(self.args.stage.exists())

    def test_member_paths(self):
        for s in [
            "../a",
            "/a",
            "C:/evil",
            "a:stream",
            "a/CON.dll",
            "x\\y",
            "a/.",
            "AUX",
            "a//b",
        ]:
            with self.assertRaises(a.Conflict):
                a.check_name(s)

    def test_wrong_shortcut(self):
        doc = a.parse(self.args.bindings.read_bytes())
        doc["hermes"]["args"] = []
        self.args.bindings.write_bytes(a.encode(doc))
        with self.assertRaisesRegex(a.Conflict, "shortcut_mismatch"):
            self.phase("plan")

    def test_stopped_gate(self):
        self.ready()
        self.args.confirm_stopped = False
        with self.assertRaisesRegex(a.Conflict, "stopped_confirmation_required"):
            self.phase("apply")
        self.assertEqual(self.original, self.hashes())

    def test_conflicting_provider_and_settings(self):
        for cfg in [
            b'{"localDisabled":false}',
            self.old[:-1] + b',"useUnsloth":false}',
            self.old[:-1] + b',"scheduleGpu":"on"}',
        ]:
            self.policy.write_bytes(cfg)
            with self.assertRaises(a.Conflict):
                self.phase("plan")

    def test_vision_dependency(self):
        with zipfile.ZipFile(ZIP) as z:
            self.assertEqual(a.digest(z.read(a.PREFIX + a.VISION)), a.VISION_SHA)
            self.assertNotEqual(a.VISION_SHA, a.OLD_VISION_SHA)
        (self.d / a.VISION).unlink()
        with self.assertRaisesRegex(a.Conflict, "vision_missing_or_changed"):
            self.phase("plan")
        (self.d / a.VISION).write_bytes(b"modified")
        with self.assertRaisesRegex(a.Conflict, "vision_missing_or_changed"):
            self.phase("plan")
        self.assertFalse(self.args.stage.exists())

    def test_baseline(self):
        (self.d / "multitunneldl-cli.deps.json").unlink()
        with self.assertRaisesRegex(a.Conflict, "baseline_incomplete"):
            self.phase("plan")

    def test_changed_data_root(self):
        other = self.home.parent / "Other data"
        other.mkdir()
        self.args.data = other
        with self.assertRaisesRegex(a.Conflict, "data_root_mismatch"):
            self.phase("plan")

    def test_tampered_receipt(self):
        self.ready()
        self.args.receipt = "f" * 64
        with self.assertRaisesRegex(a.Conflict, "wrong_receipt"):
            self.phase("verify")

    def test_blocked(self):
        f = self.d / "Core.dll"
        f.chmod(0o400)
        try:
            with self.assertRaisesRegex(a.Conflict, "target_blocked"):
                self.phase("stage")
        finally:
            f.chmod(0o600)
        self.assertEqual(self.original, self.hashes())

    @unittest.skipIf(os.name == "nt", "Linux lock fixture")
    def test_locked(self):
        import fcntl

        with (self.home / "engine.lock").open("wb") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            with self.assertRaisesRegex(a.Conflict, "target_busy"):
                self.phase("stage")

    def test_partial_stage(self):
        with patch.object(a, "put", side_effect=OSError), self.assertRaises(OSError):
            self.phase("stage")
        self.assertFalse((self.args.stage / "snapshot.json").exists())
        self.assertEqual(self.original, self.hashes())

    def test_abort(self):
        self.ready()
        real = a.replace_target
        calls = []

        def faulty(p, buf, h):
            calls.append(p)
            if len(calls) == 5:
                raise OSError()
            real(p, buf, h)

        with (
            patch.object(a, "replace_target", faulty),
            self.assertRaisesRegex(a.Conflict, "apply_failed_restored"),
        ):
            self.phase("apply")
        self.assertEqual(self.original, self.hashes())

    def test_recovery_after_interrupt(self):
        self.ready()
        real = a.replace_target

        def interrupt(*args):
            real(*args)
            raise KeyboardInterrupt()

        with (
            patch.object(a, "replace_target", interrupt),
            self.assertRaises(KeyboardInterrupt),
        ):
            self.phase("apply")
        self.assertNotEqual(self.original, self.hashes())
        self.phase("rollback")
        self.assertEqual(self.original, self.hashes())

    def test_new_user_choice(self):
        self.ready()
        self.phase("apply")
        self.policy.write_bytes(self.old + b" ")
        with self.assertRaisesRegex(a.Conflict, "local_changes"):
            self.phase("rollback")
        self.assertEqual(self.policy.read_bytes(), self.old + b" ")

    def test_wrong_backup(self):
        self.ready()
        (self.args.stage / "backup/data/state.bin").write_bytes(b"changed")
        with self.assertRaisesRegex(a.Conflict, "backup_changed"):
            self.phase("apply")
        self.assertEqual(self.original, self.hashes())

    def test_wrong_candidate(self):
        self.ready()
        (self.args.stage / "candidate/windows/Core.dll").write_bytes(b"changed")
        with self.assertRaisesRegex(a.Conflict, "staged_change"):
            self.phase("apply")
        self.assertEqual(self.original, self.hashes())

    def test_reparse(self):
        try:
            (self.d / "Acornima.dll").symlink_to(self.policy)
        except OSError:
            self.skipTest("symlinks unsupported")
        with self.assertRaisesRegex(a.Conflict, "link_or_reparse"):
            self.phase("plan")

    def test_self_contained(self):
        (self.d / "hostfxr.dll").write_bytes(b"local runtime")
        with self.assertRaisesRegex(a.Conflict, "self_contained_conflict"):
            self.phase("plan")


if __name__ == "__main__":
    unittest.main()
