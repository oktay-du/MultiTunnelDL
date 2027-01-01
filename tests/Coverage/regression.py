"""Tests for interrupted writes, migration and the boundaries of offline services."""

import contextlib
import io
import json
import os
import runpy
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

root = Path(__file__).resolve().parents[2]
archive = Path(sys.argv.pop(1))
sys.path.insert(0, str(root / "update"))
import adapter as a
import channel
import onefile


class Boundaries(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.base = Path(tmp.name)

    def test_public_error_boundary(self):
        with self.assertRaises(a.Conflict) as caught, a.public_errors():
            raise PermissionError("fixture private path")
        self.assertEqual(str(caught.exception), "invalid_or_inaccessible")
        self.assertIsInstance(caught.exception.__cause__, PermissionError)
        with (
            self.assertRaisesRegex(a.Conflict, "^concurrent_change$"),
            a.public_errors(),
        ):
            raise a.Conflict("concurrent_change")
        with self.assertRaises(KeyboardInterrupt), a.public_errors():
            raise KeyboardInterrupt()

    def test_write_conflict(self):
        p = self.base / "data"
        a.put(p, b"old")
        with self.assertRaisesRegex(a.Conflict, "concurrent_change"):
            a.put(p, b"new", a.digest(b"stale"))
        self.assertEqual([p], list(self.base.iterdir()))
        with (
            patch.object(os, "replace", side_effect=PermissionError),
            self.assertRaises(PermissionError),
        ):
            a.put(p, b"new", a.digest(b"old"))
        self.assertEqual(p.read_bytes(), b"old")
        self.assertEqual([p], list(self.base.iterdir()))

    def test_links_and_pending_state(self):
        p = self.base / "state.bin"
        p.write_bytes(b"state")
        link = self.base / "shortcut"
        link.symlink_to(p)
        with self.assertRaisesRegex(a.Conflict, "link_or_reparse"):
            a.read(link)
        link.unlink()
        os.link(p, link)
        with self.assertRaisesRegex(a.Conflict, "linked_file"):
            a.read(p)
        link.unlink()
        (self.base / "state.bin.tmp").write_bytes(b"in flight")
        with self.assertRaisesRegex(a.Conflict, "pending_write"):
            a.state_names(self.base)
        self.assertEqual(p.read_bytes(), b"state")

    def test_member_names(self):
        for value in ["a/../b", "x/CON.exe", "lpt1", "A.", "a//b", "x" * 201, "x:y", 3]:
            with (
                self.subTest(value=value),
                self.assertRaisesRegex(a.Conflict, "unsafe_member"),
            ):
                a.check_name(value)
        self.assertIsNone(a.check_name("sub/path-01.json"))

    def test_migration(self):
        p = b'{"onlineDisabled":true,"localDisabled":false,"preserve":1.2300000000000}'
        result = a.prefs(p)
        self.assertEqual(result, p[:-1] + b',"scheduleGpu":false}')
        self.assertEqual(a.prefs(result), result)
        for fields, code in [
            ({"schema": 0, "version": 1}, "schema_conflict"),
            ({"schemaVersion": True}, "unsupported_schema"),
            ({"localDisabled": 1}, "invalid_privacy"),
            ({"videoStrength": False}, "invalid_setting"),
            ({"scheduleGpu": 0}, "invalid_setting"),
        ]:
            with self.subTest(fields=fields), self.assertRaisesRegex(a.Conflict, code):
                a.prefs(a.encode({**a.parse(p), **fields}))

    def test_malformed_metadata(self):
        for data, error in [
            (b'{"A":1,"a":2}', "duplicate_key"),
            (b"[]", "object_required"),
            (b'{"x":NaN}', "invalid_number"),
        ]:
            with self.assertRaisesRegex(a.Conflict, error):
                a.parse(data)
        for value in ["01.2.3", "1.2", "1.1.2-beta", None]:
            with self.assertRaisesRegex(a.Conflict, "invalid_version"):
                channel.version(value)

    def test_fetch(self):
        url = "https://api.github.com/test"
        with patch.object(channel.urllib.request, "build_opener") as factory:
            opener = factory.return_value
            response = opener.open.return_value.__enter__.return_value
            response.status = 200
            response.getheader.return_value = None
            response.read.return_value = b"ok"
            self.assertEqual(channel.fetch(url, 2), b"ok")
            response.read.assert_called_once_with(3)
            with self.assertRaisesRegex(a.Conflict, "oversized_download"):
                channel.fetch(url, 1)
            response.getheader.return_value = "gzip"
            with self.assertRaisesRegex(a.Conflict, "release_unavailable"):
                channel.fetch(url, 8)
            opener.open.side_effect = OSError("fixture")
            with self.assertRaisesRegex(a.Conflict, "release_unavailable"):
                channel.fetch(url, 8)
            opener.open.reset_mock()
            for bad in [
                "http://github.com/",
                "https://github.com.example/",
                url + "#x",
            ]:
                with self.assertRaisesRegex(a.Conflict, "unexpected_url"):
                    channel.fetch(bad, 8)
            opener.open.assert_not_called()

    def test_process_guard(self):
        for name, cmd in [
            ("MultiTunnelDL.exe", []),
            ("dotnet", []),
            ("dotnet.exe", ["dotnet", "/program/multitunneldl-cli.dll"]),
        ]:
            with self.assertRaises(a.Conflict):
                onefile.check_processes([{"name": name, "cmdline": cmd}])
        self.assertIsNone(
            onefile.check_processes([{"name": "dotnet", "cmdline": ["other.dll"]}])
        )

    def test_selection(self):
        with patch.dict(os.environ, {"MULTITUNNELDL_DATA": str(self.base / "absent")}):
            install = self.base / "dist/Windows"
            install.mkdir(parents=True)
            (install / "MultiTunnelDL.exe").touch()
            from types import SimpleNamespace

            opts = SimpleNamespace(search=None, root=self.base, data=self.base)
            with self.assertRaisesRegex(a.Conflict, "data_override_missing"):
                onefile.detect(
                    opts, self.base, lambda _: self.fail("unexpected prompt")
                )

    def test_real_overlay(self):
        raw = archive.read_bytes()
        doc, parts = a.package(raw, a.digest(raw))
        self.assertEqual(doc["version"], a.VERSION)
        self.assertEqual(set(parts), set(a.PAYLOAD_FILES))
        self.assertTrue(doc["no_start"])
        self.assertFalse(doc["start_allowed"])

    def test_filter_refresh(self):
        module = runpy.run_path(str(root / "Update-BraveFilters.py"))
        target = self.base / "filters.zip"
        cache, fresh, missing = [
            "https://fixture.invalid/" + k for k in ("a", "b", "c")
        ]
        with zipfile.ZipFile(target, "w") as z:
            z.writestr("manifest.json", "[]")
            z.writestr("keep", b"local")
            z.writestr(module["source_entry"](cache), b"||A.example^")

        def response(req, timeout):
            self.assertEqual(timeout, 28)
            if req.full_url == module["CATALOG"]:
                return io.BytesIO(
                    json.dumps(
                        [
                            {
                                "uuid": str(i),
                                "title": "Some",
                                "desc": "",
                                "langs": [],
                                "sources": [{"url": url}],
                            }
                            for i, url in enumerate((cache, fresh, missing))
                        ]
                    ).encode()
                )
            if req.full_url == missing:
                raise OSError("offline")
            self.assertEqual(req.full_url, fresh)
            return io.BytesIO(b"||b.example^")

        with patch.dict(module["download"].__globals__, {"urlopen": response}):
            with contextlib.redirect_stdout(io.StringIO()):
                module["write_package"](target, None)
            original = target.read_bytes()
            with (
                patch.object(os, "replace", side_effect=PermissionError),
                self.assertRaises(PermissionError),
            ):
                module["write_package"](target, None)
            self.assertEqual(target.read_bytes(), original)
            self.assertEqual(list(self.base.iterdir()), [target])
        with zipfile.ZipFile(target) as z:
            self.assertEqual(z.read("keep"), b"local")
            self.assertEqual(z.read("brave-dns-0.txt"), b"||a.example^\n")
            self.assertEqual(z.read("brave-dns-1.txt"), b"||b.example^\n")
            self.assertNotIn("brave-dns-2.txt", z.namelist())
            self.assertFalse(
                any(x["DefaultEnabled"] for x in json.loads(z.read("manifest.json")))
            )


if __name__ == "__main__":
    unittest.main()
