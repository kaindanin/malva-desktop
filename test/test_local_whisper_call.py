import base64
import http.client
import json
import os
from pathlib import Path
import sys
import threading
import time
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "voice"))
from device_voice import Service

ROOT = Path(os.environ["MALVA_WHISPER_QA_ROOT"]) if os.environ.get("MALVA_WHISPER_QA_ROOT") else None
WAV = Path(os.environ["MALVA_WHISPER_QA_WAV"]) if os.environ.get("MALVA_WHISPER_QA_WAV") else None


@unittest.skipUnless(ROOT and WAV and WAV.is_file(), "Requires a disposable Whisper Small install and synthetic WAV")
class ScopedDictation(unittest.TestCase):
    def setUp(self):
        self.origin = "https://voice-test.example"
        self.token = "fixture-test-token"
        self.service = Service(("127.0.0.1", 0), ROOT, self.token, self.origin, managed=True)
        self.thread = threading.Thread(target=self.service.serve_forever)
        self.thread.start()
        self.session = "a" * 32

    def tearDown(self):
        self.service.dictation.release(self.session)
        self.service.free_call_voice(self.session)
        self.service.shutdown()
        self.service.server_close()
        self.thread.join()

    def call(self, endpoint, data=None, allowed=True):
        c = http.client.HTTPConnection("127.0.0.1", self.service.server_port, timeout=60)
        try:
            c.request("POST" if data is not None else "GET", endpoint, None if data is None else json.dumps(data),
                      {"Origin": self.origin if allowed else "https://other.example",
                       "Authorization": "Bearer " + self.token, "Content-Type": "application/json"})
            res = c.getresponse()
            return res.status,res.read()
        finally:
            c.close()

    def _voice_roundtrip(self, engine, voice):
        settings={"session":self.session,"engine":engine,"compute":"cpu"}
        self.assertIsNone(self.service.call_voice)
        payload={"engine":engine,"compute":"cpu","voice":voice,"text":"Hola, te escucho.","speed":1}
        self.assertEqual(self.call("/call-voice/prepare",settings,False)[0],403)
        self.assertEqual(self.call("/call-voice/prepare",settings)[0],204)
        worker=self.service.xtts if engine=="xtts" else self.service.piper
        self.assertIsNone(worker.poll())
        status,body=self.call("/synthesize",payload)
        self.assertEqual(status,200)
        self.assertEqual(body[:4],b"RIFF")
        self.assertEqual(self.call("/call-voice/release",{"session":self.session})[0],204)
        self.assertIsNone(self.service.call_voice)
        self.assertIsNotNone(worker.poll())
        self.assertEqual(self.call("/call-voice/prepare",settings)[0],503)

    def test_prepare_and_release_piper(self):
        if not (ROOT/"piper"/"ready.json").is_file(): self.skipTest("Disposable Piper package unavailable")
        self._voice_roundtrip("piper","QA")

    def test_prepare_and_release_xtts(self):
        if not (ROOT/"xtts"/"ready.json").is_file(): self.skipTest("Disposable XTTS package unavailable")
        self._voice_roundtrip("xtts","Alma Mar\u00eda")

    def test_prepare_transcribe_and_release_real_cpu_model(self):
        status, body = self.call("/status")
        self.assertEqual(status, 200)
        self.assertIn("small", json.loads(body)["whisper"])
        self.assertIsNone(self.service.dictation.active)
        payload = {"session": self.session, "size": "small", "compute": "cpu", "threads": 4}
        self.assertEqual(self.call("/dictation/prepare", payload, False)[0],403)
        self.assertEqual(self.call("/dictation/prepare", payload)[0],204)
        worker = self.service.dictation.active[1].process
        clip = {"session": self.session, "wav": base64.b64encode(WAV.read_bytes()).decode(),
                "options": {"whisperLanguage":"es","whisperGlossary":"Lirael, Malva"}}
        start=time.monotonic()
        status, body = self.call("/dictation/turn", clip)
        self.assertEqual(status,200)
        self.assertGreater(len(json.loads(body)["text"]),10)
        print("Warm Whisper: %.2fs"% (time.monotonic()-start),flush=True)
        self.assertEqual(self.call("/dictation/turn", {**clip,"session":"b"*32})[0],503)
        self.assertEqual(self.call("/dictation/release", {"session":self.session})[0],204)
        self.assertIsNotNone(worker.poll())
        self.assertIsNone(self.service.dictation.active)
        self.assertEqual(self.call("/dictation/prepare", payload)[0],503)


    def test_pinned_idle_uses_same_actual_cpu_worker_without_microphone(self):
        config = {"size": "small", "compute": "cpu", "threads": 4}
        self.assertEqual(self.call("/dictation/resident", config)[0], 202)
        deadline = time.monotonic() + 46
        while not json.loads(self.call("/status")[1])["whisperResidentLoaded"]:
            self.assertLess(time.monotonic(), deadline, "resident model did not load")
            time.sleep(.15)
        worker = self.service.dictation.slot.engine.process
        self.assertIsNone(self.service.dictation.active)
        self.assertEqual(self.call("/dictation/prepare", {**config, "session": self.session})[0], 204)
        self.assertIs(self.service.dictation.active[1].process, worker)
        clip = {"session": self.session, "wav": base64.b64encode(WAV.read_bytes()).decode(),
                "options": {"whisperLanguage": "es"}}
        status, body = self.call("/dictation/turn", clip)
        self.assertEqual(status, 200)
        self.assertGreater(len(json.loads(body)["text"]), 10)
        self.assertEqual(self.call("/dictation/release", {"session": self.session})[0], 204)
        self.assertIsNone(worker.poll())
        self.assertEqual(self.call("/dictation/resident", {"compute": None})[0], 202)
        self.assertIsNotNone(worker.poll())


if __name__ == "__main__":
    unittest.main()
