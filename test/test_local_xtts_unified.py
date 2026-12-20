from contextlib import contextmanager
from importlib.util import spec_from_file_location,module_from_spec
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import threading
import unittest
from unittest.mock import patch
from urllib.request import Request,urlopen
from urllib.error import HTTPError

spec=spec_from_file_location("device_voice_fixture",Path(__file__).resolve().parents[1]/"voice"/"device_voice.py")
voice=module_from_spec(spec)
spec.loader.exec_module(voice)

class UnifiedXtts(unittest.TestCase):
 def setUp(self):
  self.root=Path(self.enterContext(TemporaryDirectory()))
 def fixture(self,name="xtts-gpu",voices=("Alma",)):
  slot=self.root/name
  python=slot/voice.PYTHON_NAME
  python.parent.mkdir(parents=True)
  python.touch()
  (slot/"model").mkdir()
  (slot/"ready.json").write_text(json.dumps({"voices":voices}),encoding="utf-8")
  return slot
 @contextmanager
 def listener(self):
  origin="https://malva.example"
  server=voice.Service(("127.0.0.1",0),self.root,"a"*43,origin,managed=True)
  runner=threading.Thread(target=server.serve_forever,daemon=True);runner.start()
  try:
   def request(path,payload=None):
    req=Request(f"http://127.0.0.1:{server.server_port}"+path, headers={
       "Origin":origin,"Authorization":"Bearer "+"a"*43,"Content-Type":"application/json"},
       data=json.dumps(payload).encode() if payload is not None else None)
    try:
     with urlopen(req,timeout=3) as r: return r.status,r.read()
    except HTTPError as r: return r.code,r.read()
   yield server,request
  finally:
   server.shutdown();server.server_close()
 def test_gpu_package_serves_cpu_and_gpu_with_same_catalogue(self):
  slot=self.fixture()
  # A second legacy folder may exist; neither it nor its voice catalogue is mutated.
  old=self.fixture("xtts",("Voz anterior",))
  self.assertEqual(voice.engine_root(self.root,"xtts","cpu"),slot)
  self.assertEqual(voice.engine_root(self.root,"xtts","gpu"),slot)
  with self.listener() as (server,req):
   status,body=req("/status")
   self.assertEqual(status,200)
   body=json.loads(body)
   self.assertEqual(body["compute"]["xtts"],["cpu","gpu"])
   self.assertEqual(body["installed"]["xtts"],["Alma"])
   self.assertTrue(body["xttsUnified"] and body["xttsOptions"])
   with patch.object(server,"render_xtts",return_value=b"RIFF....WAVE") as render:
    for mode in ("cpu","gpu"):
     body={"engine":"xtts","compute":mode,"voice":"Alma","text":"Una frase.",
          "speed":1.1,"xtts":{"xttsLanguage":"es","xttsTemperature":.75,"xttsTopK":20,
          "xttsTopP":.9,"xttsRepeat":5,"xttsLength":1.1,"xttsBeam":2,"xttsSample":False,"xttsSplit":True}}
     self.assertEqual(req("/synthesize",body)[0],200)
     args=render.call_args.args
     self.assertEqual(args[:3],(str(slot/voice.PYTHON_NAME),slot/"model",mode))
     self.assertEqual(args[3],{"text":body["text"],"xttsSpeaker":"Alma","xttsSpeed":1.1,**body["xtts"]})
    for invalid in ({"xttsBeam":True},{"xttsTopP":float("inf")},{"path":"arbitraria"},{"xttsLanguage":"nada"}):
     self.assertEqual(req("/synthesize",{**body,"xtts":invalid})[0],400)
    self.assertEqual(render.call_count,2)
  self.assertEqual(voice.voice_manifest(old)["voices"],["Voz anterior"])
 def test_cpu_legacy_can_upgrade_without_copying_or_redownloading_weights(self):
  slot=self.fixture("xtts")
  with patch.object(voice,"exact_model",return_value=True) as exact, patch.object(voice,"run") as run, patch.object(voice,"download") as download:
   voice.install(self.root,"xtts","gpu")
  exact.assert_called_once_with(slot/"model","xtts")
  download.assert_not_called()
  self.assertEqual(run.call_count,4) # venv, torch, helpers and coqui; no new catalogue.
  upgraded=self.root/"xtts-gpu"
  self.assertFalse((upgraded/"model").exists())
  self.assertEqual(voice.voice_manifest(upgraded)["voices"],["Alma"])
  self.assertEqual(voice.model_directory(self.root,upgraded),slot/"model")
 def test_unified_auto_install_resolves_device_without_accepting_license(self):
  with self.listener() as (server,req),patch.object(voice.shutil,"which",return_value="fake-nvidia"),patch.object(server,"start_install",return_value=True) as start:
   self.assertEqual(req("/install",{"engine":"xtts"})[0],403)
   start.assert_not_called()
   self.assertEqual(req("/install",{"engine":"xtts","personalLicense":True})[0],202)
   start.assert_called_once_with("xtts","gpu")

if __name__=="__main__":unittest.main()
