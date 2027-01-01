"""Offline safety checks for the private SharedSetup adapter."""

import hashlib
import json
import os
import runpy
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey

root = Path(__file__).resolve().parents[1]
setup = runpy.run_path(str(root / "tools/shared_setup.py"))
profile = json.loads(setup["PROFILE"].read_bytes())


class SharedSetup(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.work = Path(folder.name)
        self.payload = self.work / "payload"
        self.input = self.work / "input.zip"

    def build(self, extra=None, missing=None):
        names = [
            profile["Entry"],
            *profile["Licenses"],
            "dist/Windows/runtime/dotnet.exe",
            "dist/Windows/Core.dll",
        ]
        with zipfile.ZipFile(self.input, "w") as z:
            if extra:
                z.writestr("MultiTunnelDL/" + extra, b"unexpected")
            for name in names:
                if name != missing:
                    z.writestr("MultiTunnelDL/" + name, b"fixture")

        # Windows ZipInfo normalizes backslashes on write. Preserve the raw fixture.
        if extra and "\\" in extra:
            raw = ("MultiTunnelDL/" + extra).encode()
            self.input.write_bytes(self.input.read_bytes().replace(raw.replace(b"\\", b"/"), raw))

    def test_paths(self):
        for item in [
            "../missing",
            "D:/bad",
            "/absolute",
            "foo\\bar",
            "x/./a",
            "x//a",
            "temp./x",
        ]:
            with self.subTest(item=item):
                self.build(extra=item)
                with self.assertRaisesRegex(ValueError, "Invalid payload"):
                    setup["extract"](self.input, self.payload, profile)
                self.assertFalse(self.payload.exists())
                self.assertFalse((self.work / "missing").exists())

    def test_excluded_input(self):
        for item in [
            "Setup.exe",
            "MultiTunnelDL-0.8.39-x64.exe",
            "test.ovpn",
            "model.gguf",
            "private.pfx",
        ]:
            with self.subTest(item=item):
                self.build(extra=item)
                with self.assertRaisesRegex(ValueError, "Unexpected content"):
                    setup["extract"](self.input, self.payload, profile)
                self.assertFalse(self.payload.exists())

    def test_missing_license(self):
        self.build(missing=profile["Licenses"][0])
        with self.assertRaisesRegex(ValueError, "license missing"):
            setup["extract"](self.input, self.payload, profile)

    def test_unlisted_license(self):
        self.build(extra="external/LICENSE.txt")
        with self.assertRaisesRegex(ValueError, "Unlisted terms"):
            setup["extract"](self.input, self.payload, profile)

    def test_windows_duplicate(self):
        self.build(extra=profile["Entry"].lower())
        with self.assertRaisesRegex(ValueError, "Invalid payload"):
            setup["extract"](self.input, self.payload, profile)

    def test_inventory(self):
        self.build()
        inventory = setup["extract"](self.input, self.payload, profile)
        self.assertEqual(len(inventory), len(profile["Licenses"]) + 3)
        self.assertEqual(
            inventory[profile["Entry"]], hashlib.sha256(b"fixture").hexdigest().upper()
        )
        self.assertFalse((self.payload / "state.bin").exists())

    def test_wrong_download(self):
        self.build()
        with (
            patch.dict(os.environ, MTDL_SHAREDSETUP_ZIP=str(self.input)),
            self.assertRaisesRegex(ValueError, "Unapproved SharedSetup archive"),
        ):
            setup["fetch"](self.work)
        self.assertFalse((self.work / "SharedSetup.exe").exists())

    def test_wrong_engine(self):
        with zipfile.ZipFile(self.input, "w") as z:
            for name in [
                "SharedSetup.exe",
                "Pack.ps1",
                "Resolve.ps1",
                "CheckBuild.ps1",
                *setup["NOTICES"],
            ]:
                z.writestr(name, b"synthetic")
        with (
            patch.dict(os.environ, MTDL_SHAREDSETUP_ZIP=str(self.input)),
            patch.dict(setup["fetch"].__globals__, ZIP=setup["sha"](self.input)),
            self.assertRaisesRegex(ValueError, "Unapproved SharedSetup engine"),
        ):
            setup["fetch"](self.work)

    def test_lock(self):
        key = Ed25519PrivateKey.generate()
        pub = self.work / "tools/WindowsUpdate/public.hex"
        pub.parent.mkdir(parents=True)
        pub.write_text(key.public_key().public_bytes_raw().hex())
        lock = self.work / "test.exe.lock.json"
        lock.write_bytes(b'{"appVersion":"0.8.39"}')
        lock.with_suffix(".json.sig").write_bytes(key.sign(lock.read_bytes()))
        with patch.dict(setup["verify_lock"].__globals__, ROOT=self.work):
            setup["verify_lock"](lock)
            lock.write_bytes(b'{"appVersion":"0.8.38"}')
            with self.assertRaises(InvalidSignature):
                setup["verify_lock"](lock)

    def test_profile(self):
        self.assertEqual(profile["Version"], setup["VERSION"])
        self.assertEqual(profile["Id"], "multitunneldl")
        self.assertFalse(profile["AllowMove"])
        self.assertTrue(
            {"Downloads", "state.bin", "ai-privacy.json", "benutzer-v1.bin"}.issubset(
                profile["Preserve"]
            )
        )


if __name__ == "__main__":
    unittest.main()
