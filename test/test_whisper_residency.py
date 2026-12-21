import http.client
import json
from pathlib import Path
import tempfile
import threading
import time
import unittest
from unittest.mock import patch
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "voice"))
from device_voice import Service


class Worker:
    created = []
    def __init__(self, _root, _script, *settings):
        self.open = True
        self.settings = settings
        self.requests = []
        self.created.append(self)

    def alive(self):
        return self.open

    def close(self):
        self.open = False

    stop = close

    def exchange(self, request=None):
        self.requests.append(request)
        return {"ready": True} if request is None else {"text": "Dictado sintético"}


class WhisperResidency(unittest.TestCase):
    def setUp(self):
        Worker.created = []
        self.origin = "https://voice-test.example"
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.enterContext(patch("dictation_calls.DictationWorker", Worker))
        self.enterContext(patch("device_voice.whisper_installed", return_value=True))
        self.enterContext(patch("dictation_calls.gpu_idle_room", return_value=True))
        self.app = Service(("127.0.0.1", 0), self.root, "fixture-token", self.origin, managed=True)
        self.thread = threading.Thread(target=self.app.serve_forever)
        self.thread.start()

    def tearDown(self):
        self.app.shutdown()
        self.app.server_close()
        self.thread.join(3)

    def request(self, path, body=None, *, valid=True):
        conn = http.client.HTTPConnection("127.0.0.1", self.app.server_port, timeout=3)
        try:
            conn.request("GET" if body is None else "POST", path,
                         None if body is None else json.dumps(body),
                         {"Origin": self.origin if valid else "https://other.example",
                          "Authorization": "Bearer fixture-token", "Content-Type": "application/json"})
            res = conn.getresponse()
            raw = res.read()
            return res.status, json.loads(raw) if raw else None
        finally:
            conn.close()

    def state(self):
        status, data = self.request("/status")
        self.assertEqual(status, 200)
        return data

    def ready(self):
        for _ in range(50):
            state = self.state()
            if state["whisperResidentLoaded"]:
                return
            time.sleep(.01)
        self.fail("Whisper did not become ready")

    def test_owner_opt_in_warms_without_audio_reuses_across_calls_and_frees(self):
        cfg = {"size": "base", "compute": "cpu", "threads": 4}
        self.assertTrue(self.state()["persistentWhisper"])
        self.assertFalse(self.state()["whisperResidentLoaded"])
        self.assertEqual(self.request("/dictation/resident", cfg, valid=False)[0], 403)
        self.assertFalse(Worker.created)
        self.assertEqual(self.request("/dictation/resident", cfg)[0], 202)
        self.ready()
        worker, = Worker.created
        self.assertEqual(worker.requests, [None], "preload only waits for readiness; no recording")
        self.assertIsNone(self.app.dictation.active)
        self.assertEqual(self.request("/dictation/resident", cfg)[0], 202)
        for session in ("a" * 32, "b" * 32):
            self.assertEqual(self.request("/dictation/prepare", {**cfg, "session": session})[0], 204)
            self.assertIs(self.app.dictation.active[1], worker)
            self.assertEqual(self.request("/dictation/turn", {"session": session, "wav": "synthetic"})[0], 200)
            self.assertEqual(self.request("/dictation/release", {"session": session})[0], 204)
            self.assertTrue(worker.alive())
        self.assertEqual(len(Worker.created), 1)
        self.assertEqual(self.request("/dictation/resident", {"compute": None})[0], 202)
        self.assertFalse(worker.alive())

    def test_change_during_call_waits_until_release_and_runtime_close_frees(self):
        cfg = {"size": "base", "compute": "cpu", "threads": 4}
        session = "c" * 32
        self.assertEqual(self.request("/dictation/prepare", {**cfg, "session": session})[0], 204)
        worker, = Worker.created
        gpu = {"size": "small", "compute": "gpu", "threads": 2}
        self.assertEqual(self.request("/dictation/resident", gpu)[0], 202)
        self.assertTrue(worker.alive())
        self.assertEqual(len(Worker.created), 1)
        self.assertEqual(self.request("/dictation/release", {"session": session})[0], 204)
        self.ready()
        self.assertFalse(worker.alive())
        self.assertEqual(Worker.created[-1].settings, ("small", "gpu", 2))
        self.app.dictation.close()
        self.assertFalse(Worker.created[-1].alive())

    def test_insufficient_gpu_room_never_loads_or_silently_switches(self):
        cfg = {"size": "base", "compute": "gpu", "threads": 4}
        with patch("dictation_calls.gpu_idle_room", return_value=False):
            self.assertEqual(self.request("/dictation/resident", cfg)[0], 202)
        health = self.state()
        self.assertEqual(health["whisperWarmError"], "gpu_unavailable")
        self.assertFalse(health["whisperResidentLoaded"])
        self.assertEqual(Worker.created, [])
        self.assertEqual(self.request("/dictation/resident", {**cfg, "threads": True})[0], 400)
        self.assertEqual(self.request("/dictation/resident", {"compute": None})[0], 202)
        # No express idle preload: opening a call still uses the prior selection path.
        with patch("dictation_calls.gpu_idle_room", return_value=False):
            self.assertEqual(self.request("/dictation/prepare", {**cfg, "session": "e" * 32})[0], 204)
        self.assertEqual(Worker.created[-1].settings, ("base", "gpu", 4))
        self.assertEqual(self.request("/dictation/release", {"session": "e" * 32})[0], 204)
        self.assertFalse(Worker.created[-1].alive())


if __name__ == "__main__":
    unittest.main()
