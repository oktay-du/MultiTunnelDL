"""Isolated integration tests for the actual embedded payload. No real network or app launches."""

import argparse
import contextlib
import io
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey

# Exercise exactly the modules inside the candidate, including zipimport.
sys.path.insert(0, str(Path(sys.argv[1]).resolve()))
import adapter as a
import channel as c
import onefile as u

PYZ = Path(sys.argv.pop(1)).absolute()
OLD = Path(sys.argv.pop(1)).absolute()
BLOB, M, KNOWN = u.bundled(PYZ)


class Trust(unittest.TestCase):
    repo = "example/mtdl"

    def setUp(self):
        self.key = Ed25519PrivateKey.generate()
        self.pub = self.key.public_key().public_bytes_raw().hex()
        self.meta = dict(M, repository=self.repo)

    def signed(self, **kw):
        m = dict(self.meta, **kw)
        return {"signed": m, "signature": self.key.sign(a.encode(m)).hex()}

    def check(self, s, key=None):
        return c.authenticate(s, self.repo, key or self.pub, M)

    def test_signed(self):
        self.assertEqual(c.validate(BLOB, self.check(self.signed()))[1], self.meta)

    def test_downgrade(self):
        with self.assertRaisesRegex(a.Conflict, "downgrade"):
            self.check(self.signed(version="0.8.32", tag="v0.8.32"))

    def test_collision(self):
        with self.assertRaisesRegex(a.Conflict, "collision"):
            self.check(self.signed(sha256="f" * 64))

    def test_wrong_key(self):
        with self.assertRaisesRegex(a.Conflict, "signature"):
            self.check(self.signed(), "ab" * 32)

    def test_metadata(self):
        s = self.signed()
        s["signed"]["build"] = "changed"
        with self.assertRaisesRegex(a.Conflict, "signature"):
            self.check(s)

    def test_identity(self):
        for k, v in {
            "repository": "other/repo",
            "app_id": "suite",
            "platform": "win-arm64",
            "no_start": False,
            "asset": "../other.zip",
        }.items():
            with self.subTest(k=k), self.assertRaises(a.Conflict):
                self.check(self.signed(**{k: v}))

    def test_manifest_and_list(self):
        for k in ("manifest_sha256", "files_sha256"):
            with self.assertRaisesRegex(a.Conflict, "metadata_hash"):
                c.validate(BLOB, self.check(self.signed(**{k: "0" * 64})))

    def test_corrupt_blob(self):
        with self.assertRaisesRegex(a.Conflict, "download_hash"):
            c.validate(BLOB[:-1] + b"X", self.meta)

    def test_redirect(self):
        for url in [
            "http://github.com/",
            "https://github.com.other/a",
            "https://user@github.com/a",
            "https://127.0.0.1/",
        ]:
            with self.assertRaises(a.Conflict):
                c.safe_url(url)

    def github(self, short=False, draft=False, bad=False):
        assets = {c.ASSET: BLOB, c.META: a.encode(self.signed())}
        base = (
            "https://github.com/" + self.repo + "/releases/download/" + M["tag"] + "/"
        )
        response = {
            "tag_name": M["tag"],
            "draft": draft,
            "prerelease": False,
            "assets": [
                {
                    "name": n,
                    "browser_download_url": ("https://other/" if bad else base) + n,
                    "size": len(v),
                }
                for n, v in assets.items()
            ],
        }

        def read(url, limit):
            if url.endswith("/latest"):
                return a.encode(response)
            buf = assets[url.split("/")[-1]]
            return buf[:-1] if short and url.endswith(".zip") else buf

        return c.latest(c.binding(self.repo, self.pub), M, read)

    def test_latest(self):
        self.assertEqual(self.github()[0], BLOB)

    def test_short(self):
        with self.assertRaisesRegex(a.Conflict, "short_download"):
            self.github(short=True)

    def test_release_missing(self):
        with self.assertRaisesRegex(a.Conflict, "no_stable_release"):
            c.latest(c.binding(self.repo, self.pub), M, lambda *_: b"{}")

    def test_draft(self):
        with self.assertRaisesRegex(a.Conflict, "no_stable_release"):
            self.github(draft=True)

    def test_asset(self):
        with self.assertRaisesRegex(a.Conflict, "unexpected_asset"):
            self.github(bad=True)

    def test_process(self):
        for row in [
            {"name": "MultiTunnelDL.exe"},
            {"name": "dotnet.exe", "cmdline": ["dotnet", "multitunneldl-cli.dll"]},
        ]:
            with self.assertRaises(a.Conflict):
                u.check_processes([row])

    def test_schema(self):
        for extra in [
            b'"schema":2',
            b'"version":1,"schema":0',
            b'"schemaVersion":"new"',
        ]:
            with self.assertRaises(a.Conflict):
                a.prefs(b'{"onlineDisabled":true,"localDisabled":false,' + extra + b"}")

    def test_multiple(self):
        with tempfile.TemporaryDirectory() as d:
            paths = [Path(d) / x for x in ("Public", "Old")]
            for p in paths:
                p.mkdir()
                (p / "state.bin").write_bytes(b"x")
            self.assertEqual(u.choose(paths, "data", lambda _: "2"), paths[1])
            with self.assertRaises(a.Conflict):
                u.choose(paths, "data", lambda _: "")


class Local(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.mock = patch.object(
            c, "latest", side_effect=AssertionError("unexpected network")
        )
        cls.mock.start()

    @classmethod
    def tearDownClass(cls):
        cls.mock.stop()

    def setUp(self):
        t = tempfile.TemporaryDirectory(prefix="Office exercise ")
        self.addCleanup(t.cleanup)
        self.local = Path(t.name)
        self.root = self.local / "Installation"
        self.home = self.local / "Data"
        self.home.mkdir()
        (self.home / "state.bin").write_bytes(b"opaque queue")
        self.cfg = self.home / "ai-privacy.json"
        self.cfg.write_bytes(
            b'{"onlineDisabled":true,"localDisabled":false,"custom":1.0000000000000000000123,"textModel":"phi3-gguf"}'
        )
        self.bin = self.root / "dist/Windows"
        self.bin.mkdir(parents=True)
        with zipfile.ZipFile(OLD) as z:
            for n in a.BINARIES | {a.VISION}:
                (self.bin / n).write_bytes(z.read("Windows/" + n))
        (self.bin / "private.extra").write_bytes(b"local")

    def snapshot(self):
        return {
            p: a.digest(p.read_bytes())
            for folder in (self.root, self.home)
            for p in folder.rglob("*")
            if p.is_file()
        }

    def call(self, action="", reply="UPDATE"):
        opts = argparse.Namespace(
            root=self.root,
            data=self.home,
            inspect=False,
            check=action == "check",
            connect=None,
            resume=action == "resume",
            rollback=action == "rollback",
            search=None,
        )
        with (
            contextlib.redirect_stdout(io.StringIO()),
            contextlib.redirect_stderr(io.StringIO()),
        ):
            u.run(opts, PYZ, self.local, lambda _: reply, lambda: None)

    def test_cycle(self):
        before = self.snapshot()
        self.call("check")
        self.assertFalse((self.local / "MultiTunnelDL-Updater").exists())
        self.call()
        self.assertNotEqual(self.snapshot(), before)
        self.assertEqual(before[self.bin / a.VISION], a.OLD_VISION_SHA)
        self.assertEqual(a.old_hash(self.bin / a.VISION), a.VISION_SHA)
        self.assertIn(b"1.0000000000000000000123", self.cfg.read_bytes())
        self.assertIn(b'"textModel":"phi3-gguf"', self.cfg.read_bytes())
        self.call()
        self.call("rollback", "ZURUECK")
        self.assertEqual(self.snapshot(), before)

    def test_legacy_retained_vision(self):
        # Simulate a completed av1.3 transaction with the old, retained native library.
        tx_id = "0" * 32
        key = a.identity(self.root, self.home)
        folder = self.local / "MultiTunnelDL-Updater" / key
        (folder / tx_id).mkdir(parents=True)
        release = dict(
            M,
            version="0.8.33",
            tag="v0.8.33",
            build="0.8.33-av1.3",
            sha256=u.OLD_OFFLINE["0.8.33-av1.3"],
        )
        old = self.snapshot()
        entries = {
            "windows/" + n: [None, old[self.bin / n]] for n in a.BINARIES - {a.VISION}
        }
        snap = a.encode({"files": entries})
        (folder / tx_id / "snapshot.json").write_bytes(snap)
        journal = {
            "id": tx_id,
            "identity": key,
            "state": "installed",
            "release": release,
            "floor": release,
            "versions": [a.VERSION],
            "receipt": a.digest(snap),
        }
        (folder / "journal.json").write_bytes(a.encode(journal))
        self.call("check")
        self.call()
        self.assertEqual(a.old_hash(self.bin / a.VISION), a.VISION_SHA)
        self.call("rollback", "ZURUECK")
        self.assertEqual(old, self.snapshot())

    def test_no_consent(self):
        with self.assertRaisesRegex(a.Conflict, "cancelled"):
            self.call(reply="")
        self.assertFalse((self.local / "MultiTunnelDL-Updater").exists())

    def test_no_config(self):
        self.cfg.unlink()
        self.call()
        self.assertFalse(self.cfg.exists())

    def test_manual_change(self):
        self.call()
        self.cfg.write_bytes(b"later")
        original = self.snapshot()
        with self.assertRaisesRegex(a.Conflict, "local_changes"):
            self.call("rollback", "ZURUECK")
        self.assertEqual(self.snapshot(), original)

    def test_modified_old(self):
        (self.bin / "Core.dll").write_bytes(b"custom")
        with self.assertRaisesRegex(a.Conflict, "unrecognized_local_build"):
            self.call()

    def test_untrusted_resume(self):
        original = self.snapshot()
        with (
            patch.object(a, "replace_target", side_effect=KeyboardInterrupt),
            self.assertRaises(KeyboardInterrupt),
        ):
            self.call()
        journal = next((self.local / "MultiTunnelDL-Updater").glob("*/journal.json"))
        meta = a.parse(journal.read_bytes())
        meta["release"]["build"] = "foreign"
        journal.write_bytes(a.encode(meta))
        with self.assertRaisesRegex(a.Conflict, "wrong_offline_release"):
            self.call("resume")
        self.assertEqual(self.snapshot(), original)

    def test_resume(self):
        before = self.snapshot()
        replace = a.replace_target
        calls = 0

        def stop(*args):
            nonlocal calls
            calls += 1
            if calls == 3:
                raise KeyboardInterrupt()
            replace(*args)

        with (
            patch.object(a, "replace_target", stop),
            self.assertRaises(KeyboardInterrupt),
        ):
            self.call()
        self.assertNotEqual(before, self.snapshot())
        self.call("resume")
        self.call("rollback", "ZURUECK")
        self.assertEqual(before, self.snapshot())


if __name__ == "__main__":
    unittest.main()
