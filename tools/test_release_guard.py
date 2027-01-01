import io
import json
import sys
import unittest
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from release_guard import Guard, feed_sources


class Tests(unittest.TestCase):
    def check(self, path, blob):
        scanner = Guard()
        scanner.inspect(path, blob, package=True)
        return scanner.issues

    def test_profile_and_account_files(self):
        for name in [
            "src/.mono/registry/current/values.xml",
            "node.ovpn",
            "provider.conf",
            "cookies.txt",
            "state.bin",
            "test.nzb",
            "file.torrent",
            "test.pem",
            "profiles/test.txt",
            "home-dns-rules.txt",
            "home.txt",
            "profile.sqlite",
            "private.key",
            ".env",
            "accounts.json",
        ]:
            self.assertTrue(self.check(name, b"no data"))

    def test_secrets(self):
        for pattern in [
            b"?api" + b"key=" + b"a" * 24,
            b"pass" + b'word="' + b"A" * 20 + b'"',
            b"Private" + b"Key = " + b"b" * 43 + b"=",
            b"gh" + b"p_" + b"a" * 40,
            b"xy-abc.prod." + b"surfshark.com",
        ]:
            self.assertTrue(self.check("x.json", pattern))
            self.assertTrue(self.check("x.dll", pattern.decode().encode("utf-16le")))

    def test_nested(self):
        b = io.BytesIO()
        with zipfile.ZipFile(b, "w") as z:
            z.writestr("filters/home.txt", "private")
        self.assertTrue(self.check("Windows/dns-filters.zip", b.getvalue()))

    def test_public_feed(self):
        name, url = next(iter(feed_sources().items()))
        row = {
            "Name": name,
            "Landing": url,
            "Audience": None,
            "Nodes": ["https://example.invalid"],
        }
        check = lambda: self.check(
            "Windows/tunnel-bootstrap.json", json.dumps([row]).encode()
        )
        self.assertFalse(check())
        row["Landing"] = "https://other.invalid"
        self.assertTrue(check())
        row["Landing"] = url
        row["Nodes"] = ["https://vpn." + "surfshark.com"]
        self.assertTrue(check())

    def test_public_socks5(self):
        name, url = next(iter(feed_sources().items()))
        row = {
            "Name": name,
            "Landing": url,
            "Audience": None,
            "Nodes": ["socks5://example.invalid:1080"],
        }
        self.assertFalse(
            self.check("Windows/tunnel-bootstrap.json", json.dumps([row]).encode())
        )
        self.assertTrue(self.check("tunnel-bootstrap.json", json.dumps([row]).encode()))

    def test_unapproved_gpu_binaries(self):
        for name in [
            "nvngx_dlssnr.dll",
            "MFGUnlocker.dll",
            "SL.DLSS.DLL",
            "amd_fidelityfx_dx12.dll",
        ]:
            self.assertTrue(self.check("Windows/player/" + name, b"test"))
        self.assertFalse(self.check("Windows/Streamline-LICENSE.txt", b"notice"))

    def test_plain_file(self):
        self.assertFalse(
            self.check("src/Core/HostVpn.cs", b"Surfshark adapter support")
        )


if __name__ == "__main__":
    unittest.main()
