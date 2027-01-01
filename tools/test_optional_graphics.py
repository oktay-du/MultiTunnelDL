"""Check source pins and packaging policy without downloading or executing components."""

import hashlib
import os
import re
import unittest
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def digest(stream):
    sha = hashlib.sha256()
    while chunk := stream.read(1024 * 1024):
        sha.update(chunk)
    return sha.hexdigest().upper()


def verify(file, content):
    source = (ROOT / file).read_text(encoding="utf-8")
    return hashlib.sha256(content).hexdigest().upper() in source


class TestOptionalGraphics(unittest.TestCase):
    def test_installer_integrity(self):
        for name in ["Install-PlayerMFG.ps1", "Install-PlayerRTX.ps1"]:
            blob = (ROOT / name).read_bytes()
            for consumer in ["src/Desktop/VideoRtx.cs", "Install-PlayerGPU.ps1"]:
                self.assertTrue(verify(consumer, blob), consumer)
                self.assertFalse(verify(consumer, blob + b"synthetic-change"))
        self.assertTrue(
            verify(
                "src/Desktop/WebRtcWindow.cs",
                (ROOT / "Install-WebRTC.ps1").read_bytes(),
            )
        )

    def test_update_contains_only_pinned_installers(self):
        source = (ROOT / "update/adapter.py").read_text()
        pins = dict(re.findall(r'"(Install-[a-zA-Z]+\.ps1)": "([0-9a-f]{64})"', source))
        self.assertEqual(
            set(pins),
            {
                "Install-PlayerGPU.ps1",
                "Install-PlayerMFG.ps1",
                "Install-PlayerRTX.ps1",
                "Install-WebRTC.ps1",
            },
        )
        for name, expected in pins.items():
            self.assertEqual(
                hashlib.sha256((ROOT / name).read_bytes()).hexdigest(), expected
            )
            self.assertIn(name + " -text", (ROOT / ".gitattributes").read_text())

    def test_sources(self):
        for name, expected in [
            ("MFG", "NVIDIA-RTX/Streamline"),
            ("RTX", "RankFTW/rhi-repo"),
        ]:
            source = (ROOT / f"Install-Player{name}.ps1").read_text(encoding="utf-8")
            self.assertIn(f"https://github.com/{expected}/releases/download/", source)
            self.assertIn("Get-FileHash", source)
            self.assertIn("PrepareOnly", source)
            self.assertNotIn("Invoke-Expression", source)

    def test_build_omits_runtime(self):
        build = (ROOT / "Build.ps1").read_text(encoding="utf-8")
        self.assertIsNone(
            re.search(r"(?i)\b(?:nvngx_\w+|sl\.[\w.]+|MFGUnlocker)\.dll", build)
        )
        native = (ROOT / "Build-PlayerRTX.ps1").read_text(encoding="utf-8")
        self.assertNotIn("Copy((Resolve-PlayerAsset", native)
        self.assertIn(
            "-RuntimeOnly:(!$IncludeMfg)", (ROOT / "Install-PlayerGPU.ps1").read_text()
        )
        for helper in ["Install-PlayerMFG.ps1", "Install-PlayerRTX.ps1"]:
            self.assertIn(helper, build)

    def test_pins_are_consistent(self):
        runtime = (ROOT / "src/Desktop/VideoRtx.cs").read_text(encoding="utf-8")
        script = (ROOT / "Install-PlayerMFG.ps1").read_text(encoding="utf-8")
        dlls = re.findall(r"'([^']+\.dll)'='([0-9A-F]{64})'", script)
        self.assertGreaterEqual(len(dlls), 9)
        for name, digest in dlls:
            self.assertIn(f'("{name}","{digest}")', runtime)

    def test_cached_archives(self):
        """Optional full pin check. No download, extraction, or DLL execution."""
        cache = os.environ.get("MTDL_GRAPHICS_TEST_CACHE")
        if not cache:
            self.skipTest(
                "Set MTDL_GRAPHICS_TEST_CACHE to the private directory with both ZIPs"
            )
        for installer, name in [
            ("MFG", "streamline-sdk-v2.14.16.zip"),
            ("RTX", "nvngx_dlssnr_310.9.16.zip"),
        ]:
            script = (ROOT / f"Install-Player{installer}.ps1").read_text(
                encoding="utf-8"
            )
            with (Path(cache) / name).open("rb") as raw:
                pin = (
                    re.search(
                        re.escape("/" + name + "'") + r"\s+'([A-F0-9]{64})'", script
                    )
                    if installer == "MFG"
                    else re.search(r"\$archiveHash='([A-F0-9]{64})'", script)
                )
                self.assertIsNotNone(pin)
                self.assertEqual(digest(raw), pin[1])
                raw.seek(0)
                with zipfile.ZipFile(raw) as archive:
                    if installer == "RTX":
                        self.assertEqual(archive.namelist(), ["nvngx_dlssnr.dll"])
                        entries = {
                            "nvngx_dlssnr.dll": re.search(
                                r"\$known='([A-F0-9]{64})'", script
                            )[1]
                        }
                    else:
                        overrides = {
                            "Streamline-LICENSE.txt": "license.txt",
                            "Streamline-DLSS-LICENSE.txt": "bin/x64/nvngx_dlss.license.txt",
                        }
                        entries = {
                            overrides.get(k, "bin/x64/" + k): h
                            for k, h in re.findall(
                                r"'([^']+)'='([0-9A-F]{64})'", script
                            )
                            if k != "MFGUnlocker.dll"
                        }
                        self.assertEqual(len(entries), 11)
                    for key, value in entries.items():
                        with self.subTest(entry=key), archive.open(key) as member:
                            self.assertEqual(digest(member), value)


if __name__ == "__main__":
    unittest.main()
