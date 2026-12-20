import sys
import threading
import unittest
from pathlib import Path
from unittest.mock import Mock
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"voice"))
from device_voice import Service

class WarmLeaseTest(unittest.TestCase):
    def make(self,pinned):
        svc=Service.__new__(Service)
        svc.guard=threading.RLock()
        svc.render_lock=threading.Lock()
        svc.closed_calls={}
        svc.call_voice=("call","xtts",0)
        svc.xtts=Mock()
        svc.xtts_compute="cpu"
        svc.piper=None
        svc.resident_mode="cpu"
        svc.pinned_mode=pinned
        svc.resident_event=threading.Event()
        svc.stop_xtts=Mock()
        svc.resident_error=None
        return svc

    def test_retains_same_worker_when_pinned(self):
        svc=self.make("cpu")
        svc.free_call_voice("call")
        svc.xtts.kill.assert_not_called()
        svc.stop_xtts.assert_not_called()
        self.assertEqual(svc.resident_mode,"cpu")
        self.assertIsNone(svc.call_voice)

    def test_off_releases_on_hangup_without_interrupting_when_changed(self):
        svc=self.make("cpu")
        svc.pin(None)
        self.assertEqual(svc.resident_mode,"cpu")
        self.assertFalse(svc.resident_event.is_set())
        svc.free_call_voice("call")
        svc.xtts.kill.assert_called_once()
        svc.stop_xtts.assert_called_once()
        self.assertIsNone(svc.resident_mode)

    def test_processor_changes_after_the_call(self):
        svc=self.make("cpu")
        svc.pin("gpu")
        self.assertEqual(svc.resident_mode,"cpu")
        svc.free_call_voice("call")
        svc.stop_xtts.assert_called_once()
        self.assertEqual(svc.resident_mode,"gpu")
        self.assertTrue(svc.resident_event.is_set())

