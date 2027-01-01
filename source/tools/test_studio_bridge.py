"""Offline regression tests. No installed Studio, model, key, network or process required."""

import runpy
import unittest
import urllib.error
import uuid
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

source = Path(__file__).resolve().parents[1] / "src/Core/StudioBridge.py"


class Studio(unittest.TestCase):
    def setUp(self):
        self.clock = 0
        self.rows = []
        self.seen = []
        self.replies = []
        self.model = {
            "id": "sample",
            "context_length": 65536,
            "owned_by": "unsloth-studio",
            "quant": "Q4_K_M",
            "cache_type_kv": "q4_0",
            "n_parallel": 1,
        }
        self.ns = runpy.run_path(str(source))["run"].__globals__
        self.ns.update(
            {
                "coding": True,
                "uuid": uuid,
                "urllib": urllib,
                "base": "offline",
                "studio": SimpleNamespace(_agent_api_key=lambda *a, **kw: None),
                "time": SimpleNamespace(monotonic=lambda: self.clock, sleep=self.sleep),
            }
        )
        self.ns.update(
            identify=lambda: True,
            request=self.request,
            check=lambda: None,
            pick=lambda job: {"display_name": "sample", "id": "ref:sample"},
            hermes=lambda *args: self.replies.append(args) or "OK",
        )
        self.run_job = self.ns["run"]
        self.notice = self.ns["Notice"]
        self.mode = "normal"

    def sleep(self, seconds):
        self.clock += seconds

    def request(self, route, body=None, timeout=None):
        self.seen.append(route.split("/")[-1])
        if route.endswith("/loaded-models"):
            if self.mode == "invalid":
                return {}
            if self.mode == "late" and self.clock > 1:
                self.rows = []
            return {"data": self.rows}
        if route.endswith("/load"):
            self.assertTrue(body["require_idle"])
            self.assertEqual((body["cache_type_kv"], body["n_parallel"]), ("q4_0", 1))
            self.rows = [dict(self.model, load_request_id=body["load_request_id"])]
            if self.mode == "foreign":
                self.rows[0]["load_request_id"] = "other"
            return {"status": "loaded", "is_gguf": True}
        self.assertTrue(route.endswith("/unload"))
        self.assertIs(body["force_cancel_active"], False)
        if self.mode == "busy" and self.clock < 1:
            raise urllib.error.HTTPError("offline", 409, "busy", {}, None)
        if self.mode in ("normal", "busy"):
            self.rows = []
        return {}

    def test_missing_client_error_does_not_leak(self):
        with (
            patch.dict(self.ns, import_module=lambda _: self.missing_client()),
            self.assertRaises(self.notice) as caught,
        ):
            self.ns["dispatch"]()
        self.assertIn("unreachable", str(caught.exception))
        self.assertNotIn("fixture detail", str(caught.exception))

    def missing_client(self):
        raise ModuleNotFoundError("fixture detail")

    def test_borrow(self):
        self.rows = [self.model]
        self.assertEqual(self.run_job({}), "OK")
        self.assertNotIn("unload", self.seen)

    def test_wrong_cache_or_slots(self):
        for field, value in [
            ("cache_type_kv", "f16"),
            ("cache_type_kv", None),
            ("n_parallel", 2),
            ("n_parallel", True),
            ("n_parallel", None),
            ("context_length", 32000),
            ("context_length", 131072),
            ("quant", "Q8_0"),
        ]:
            with self.subTest(field=field, value=value):
                self.rows = [{**self.model, field: value}]
                with self.assertRaises(self.notice):
                    self.run_job({})
        self.assertFalse(self.replies)
        self.assertNotIn("unload", self.seen)

    def test_non_coding_effective_profile(self):
        self.ns["coding"] = False
        job = {"context": 65536, "quant": "Q4_K_M", "cache_type_kv": "q4_0"}
        self.ns["validate_profile"](self.model, job)
        for name, value in [
            ("context_length", 131072),
            ("n_parallel", 2),
            ("cache_type_kv", "f16"),
            ("quant", "Q8_0"),
        ]:
            with self.subTest(name=name), self.assertRaises(self.notice):
                self.ns["validate_profile"]({**self.model, name: value}, job)

    def test_wrong_after_load(self):
        self.model["n_parallel"] = 2
        with self.assertRaises(self.notice):
            self.run_job({})
        self.assertFalse(self.rows or self.replies)

    def test_still_resident(self):
        self.mode = "stuck"
        with self.assertRaisesRegex(self.notice, "did not confirm the unload"):
            self.run_job({})
        self.assertEqual(self.seen.count("unload"), 1)
        self.assertGreaterEqual(self.clock, 20)

    def test_eventual_release(self):
        self.mode = "late"
        self.assertEqual(self.run_job({}), "OK")
        self.assertEqual(self.seen.count("unload"), 1)
        self.assertGreater(self.clock, 1)

    def test_busy_then_release(self):
        self.mode = "busy"
        self.assertEqual(self.run_job({}), "OK")
        self.assertGreater(self.seen.count("unload"), 1)

    def test_replaced_after_answer(self):
        def replace(*args):
            self.rows[0]["load_request_id"] = "other"

        self.ns["hermes"] = replace
        with self.assertRaises(self.notice):
            self.run_job({})
        self.assertNotIn("unload", self.seen)

    def test_missing_service_never_starts_desktop(self):
        self.ns["identify"] = lambda: False
        with (
            patch("subprocess.Popen") as start,
            self.assertRaisesRegex(self.notice, "Open Unsloth Desktop"),
        ):
            self.run_job({})
        start.assert_not_called()
        self.assertFalse(self.seen)

    def test_no_ownership(self):
        self.mode = "foreign"
        with self.assertRaises(self.notice):
            self.run_job({})
        self.assertNotIn("unload", self.seen)
        self.assertFalse(self.replies)

    def test_unknown_inventory(self):
        self.mode = "invalid"
        with self.assertRaises(self.notice):
            self.run_job({})
        self.assertNotIn("load", self.seen)

    def test_error_cleanup(self):
        self.ns["hermes"] = lambda *a: 1 / 0
        with self.assertRaises(ZeroDivisionError):
            self.run_job({})
        self.assertFalse(self.rows)


if __name__ == "__main__":
    unittest.main()
