"""Opt-in Windows companion. Only the authenticated Malva page may request local speech."""
import argparse
from hashlib import file_digest,sha256
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import subprocess as sp
import sys
import threading
import time
from urllib.request import urlopen

sys.path.insert(0,str(Path(__file__).resolve().parent))
from device_whisper import MODELS as WHISPER_MODELS, installed as whisper_installed, MAX_LINE as WHISPER_MAX, cuda_available as whisper_cuda
from dictation_calls import DictationCalls

CALL_VOICE_ROUTES=("/call-voice/prepare","/call-voice/release","/call-voice/keepalive")
DICTATION_ROUTES=("/dictation/resident","/dictation/install","/dictation/prepare","/dictation/turn","/dictation/release","/dictation/keepalive")
PORT=18746
ORIGIN="https://servidor.taild9ba7a.ts.net:8444"
PIPER="https://huggingface.co/rhasspy/piper-voices/resolve/c6f97394e50f7b497d4c739188a49a0f1b532767/es/es_ES/sharvard/medium/"
DAVEFX="https://huggingface.co/rhasspy/piper-voices/resolve/c6f97394e50f7b497d4c739188a49a0f1b532767/es/es_ES/davefx/medium/"
PIPER_FILES={"piper":"es_ES-sharvard-medium.onnx","piper-davefx":"es_ES-davefx-medium.onnx"}
XTTS="https://huggingface.co/coqui/XTTS-v2/resolve/6c2b0d75eae4b7047358e3b6bd9325f857d43f77/"
MODELS={
 "piper":{
  "MODEL_CARD":("05d80690fb21967f301e69a86c61b3c2320002f941a0d7f9423c805ae653b59f",882),
  "es_ES-sharvard-medium.onnx.json":("c3d92a576c2fb5ac5120c9feeb6dd09e6577a564e20c75b91981ee1ceb441a90",6160),
  "es_ES-sharvard-medium.onnx":("234dc4cf0fdb53ccb76b9b2c4d7ef1330364762674c1b78c1b62d8608c528a54",76753841),
 },
 "piper-davefx":{
  "MODEL_CARD":("2d55d0d84100cde9d9ed88866c2625c89d333a45507d88aa8bae40f6de94c134",418),
  "es_ES-davefx-medium.onnx.json":("7d82d069eccca0f87963bd23c33166fe1ef6d24a6b231543931bfe692397f256",6175),
  "es_ES-davefx-medium.onnx":("d2c9224e122321aac3c33343957fff4d0f465226cb74c66b0f520ca3f8c0dd07",63221984),
 },
 "xtts":{
  "LICENSE.txt":(None,4014),
  "config.json":(None,4368),
  "vocab.json":(None,361219),
  "speakers_xtts.pth":("f0f6137c19a4eab0cbbe4c99b5babacf68b1746e50da90807708c10e645b943b",7754818),
  "model.pth":("c7ea20001c6a0a841c77e252d8409f6a74fb423e79b3206a0771ba5989776187",1867929118),
 }
}
FLAGS=getattr(sp,"CREATE_NO_WINDOW",0)
PYTHON_NAME=Path("venv/Scripts/python.exe")
QUICK=Path(__file__).with_name("device_piper.py")
QUALITY=Path(__file__).with_name("xtts_runner.py")


def run(args,timeout):
 sp.run(args,timeout=timeout,stdout=sp.DEVNULL,stderr=sp.DEVNULL,
        stdin=sp.DEVNULL,creationflags=FLAGS,check=True)


def package_slot(root,kind,compute):
 return root/(kind+"-gpu" if compute=="gpu" else kind)


def ready_package(folder):
 return (folder/"ready.json").is_file() and (folder/PYTHON_NAME).is_file()


def engine_root(root,kind,compute):
 # cuda-enabled PyTorch runs on the CPU as well. Prefer the same package and
 # speaker catalogue in both modes. Physical legacy installs are left untouched.
 gpu=package_slot(root,kind,"gpu")
 if kind=="xtts" and compute=="cpu" and ready_package(gpu):
  return gpu
 return package_slot(root,kind,compute)


def voice_manifest(folder):
 return json.loads((folder/"ready.json").read_text(encoding="utf-8"))


def model_directory(root,folder):
 if folder==root/"xtts-gpu" and voice_manifest(folder).get("sharedModel") is True:
  return root/"xtts"/"model"
 return folder/"model"


def installed(root):
 return [(kind,compute) for kind in MODELS for compute in (("cpu","gpu") if kind=="xtts" else ("cpu",))
         if ready_package(engine_root(root,kind,compute))]


XTTS_LANGUAGES=frozenset(("es","en","fr","de","it","pt","pl","tr","ru","nl","cs","ar","zh-cn","hu","ko","ja","hi"))
XTTS_FIELDS={
 "xttsTemperature":(float,.1,1),"xttsTopK":(int,1,100),"xttsTopP":(float,.1,1),
 "xttsRepeat":(float,1,15),"xttsLength":(float,.1,3),"xttsBeam":(int,1,4),
}


def xtts_options(value):
 if not isinstance(value,dict) or set(value)-set(XTTS_FIELDS)-{"xttsLanguage","xttsSample","xttsSplit"}:
  raise ValueError("XTTS options")
 for key,item in value.items():
  if key=="xttsLanguage":
   if not isinstance(item,str) or item not in XTTS_LANGUAGES: raise ValueError("XTTS language")
  elif key in ("xttsSample","xttsSplit"):
   if type(item) is not bool: raise ValueError("XTTS boolean")
  else:
   dtype,low,high=XTTS_FIELDS[key]
   if type(item) not in ((float,int) if dtype is float else (int,)) or not low<=item<=high:
    raise ValueError("XTTS range")
 return value


def download(root,kind,name,expected,size):
 dest=root/name
 partial=dest.with_suffix(dest.suffix+".partial")
 if dest.is_file() and dest.stat().st_size==size:
  with dest.open("rb") as stream:
   if not expected or __import__("hashlib").file_digest(stream,"sha256").hexdigest()==expected: return
 digest=sha256()
 total=0
 with urlopen({"piper":PIPER,"piper-davefx":DAVEFX,"xtts":XTTS}[kind]+name,timeout=30) as data,partial.open("wb") as target:
  while chunk:=data.read(1048576):
   total+=len(chunk)
   if total>size: raise ValueError("size")
   digest.update(chunk)
   target.write(chunk)
 if total!=size or (expected and digest.hexdigest()!=expected): raise ValueError("digest")
 partial.replace(dest)


def exact_model(model,kind):
 for name,(expected,size) in MODELS[kind].items():
  path=model/name
  if not path.is_file() or path.is_symlink() or path.stat().st_size!=size: return False
  if expected:
   with path.open("rb") as stream:
    if file_digest(stream,"sha256").hexdigest()!=expected: return False
 return True


def install(root,kind,compute='cpu'):
 folder=package_slot(root,kind,compute)
 cpu=package_slot(root,"xtts","cpu")
 reuse=kind=="xtts" and compute=="gpu" and ready_package(cpu)
 if reuse and not exact_model(cpu/"model","xtts"):
  raise ValueError("Existing CPU model does not match the pinned weights")
 model=cpu/"model" if reuse else folder/"model"
 folder.mkdir(parents=True,exist_ok=True)
 model.mkdir(parents=True,exist_ok=True)
 python=folder/"venv/Scripts/python.exe"
 if not python.is_file(): run([sys.executable,"-m","venv",str(folder/"venv")],150)
 # pip options are scoped to each install subcommand.
 pip=[str(python),"-I","-m","pip","--disable-pip-version-check","install"]
 if kind in PIPER_FILES:
  run([*pip,"--index-url","https://pypi.org/simple","--only-binary=:all:","piper-tts==1.9.2"],420)
 else:
  run([*pip,"--index-url","https://download.pytorch.org/whl/"+("cu128" if compute=="gpu" else "cpu"),"torch==2.8.0","torchaudio==2.8.0"],1200)
  run([*pip,"--index-url","https://pypi.org/simple","docopt==0.6.2"],180)
  run([*pip,"--index-url","https://pypi.org/simple","--only-binary=:all:","coqui-tts==0.29.0","transformers==4.57.6"],900)
 if not reuse:
  for name,(expected,size) in MODELS[kind].items():
   download(model,kind,name,expected,size)
 # Catalogue names come from the matching provider model, never a remote prompt.
 if kind=="piper":
  voices=["Español de España · Mujer","Español de España · Hombre"]
 elif kind=="piper-davefx":
  voices=["DaveFX"]
 elif reuse:
  voices=voice_manifest(cpu)["voices"]
 else:
  run([str(python),"-I","-c","import json,sys,torch;from pathlib import Path;p=Path(sys.argv[1]);v=torch.load(p/'speakers_xtts.pth',map_location='cpu',weights_only=True);(p/'voices.json').write_text(json.dumps(sorted(v),ensure_ascii=False),encoding='utf-8')",str(model)],90)
  voices=json.loads((model/"voices.json").read_text(encoding="utf-8"))
 pending=folder/"ready.pending"
 pending.write_text(json.dumps({"voices":voices,"license":{"piper":"CC-BY-3.0","piper-davefx":"CC0","xtts":"CPML-1.0.0"}[kind],
                                **({"sharedModel":True} if reuse else {})}),encoding="utf-8")
 pending.replace(folder/"ready.json")


class Service(ThreadingHTTPServer):
 daemon_threads=True
 def __init__(self,address,root,token,origin,managed=False):
  self.root,self.token,self.origin=root,token,origin
  self.job=None
  self.error=None
  self.guard=threading.Lock()
  self.render_lock=threading.Lock()
  self.piper=None
  self.piper_kind=None
  self.piper_last=0
  self.xtts=None
  self.xtts_compute=None
  self.xtts_last=0
  self.managed=managed
  self.dictation=DictationCalls(root,Path(__file__).with_name("device_whisper.py")) if managed else None
  self.call_voice=None
  self.closed_calls={}
  self.resident_mode=None
  self.pinned_mode=None
  self.resident_event=threading.Event()
  self.resident_loading=False
  self.resident_error=None
  super().__init__(address,Handler)
  threading.Thread(target=self.trim,daemon=True).start()
  if managed:
   threading.Thread(target=self.resident_loop,daemon=True).start()

 def server_close(self):
  if self.dictation: self.dictation.close()
  super().server_close()

 def pin(self,mode):
  with self.guard:
   self.pinned_mode=mode
   # Changing a preference must not stop or change an active call.
   if self.call_voice:
    return
   self.resident_mode=mode
   self.resident_error=None
   self.resident_event.set()

 def resident_loop(self):
  while True:
   self.resident_event.wait()
   self.resident_event.clear()
   with self.render_lock:
    if self.call_voice:
     continue
    mode=self.resident_mode
    if mode is None:
     if self.xtts: self.stop_xtts()
     continue
    if self.xtts_compute==mode and self.xtts and self.xtts.poll() is None:
     continue
    self.resident_loading=True
    try:
     folder=engine_root(self.root,"xtts",mode)
     self.render_xtts(str(folder/"venv/Scripts/python.exe"),model_directory(self.root,folder),mode,{"preload":True})
    except MemoryError:
     self.resident_error="gpu_unavailable"
    except (OSError,ValueError,RuntimeError,sp.SubprocessError):
     self.resident_error="preload_failed"
    finally:
     self.resident_loading=False
    if self.resident_mode!=mode:
     self.resident_event.set()

 def trim(self):
  while True:
   time.sleep(5)
   if self.dictation: self.dictation.expire()
   lease=self.call_voice
   if lease and time.monotonic()-lease[2]>600:
    self.free_call_voice(lease[0])
   with self.render_lock:
    if self.piper and time.monotonic()-self.piper_last>180 and not self.call_voice:
     self.piper.kill(); self.piper.wait(); self.piper=None
    if self.xtts and self.resident_mode is None and time.monotonic()-self.xtts_last>50:
     self.stop_xtts()

 def prepare_call_voice(self,session,kind,compute):
  if kind not in (*PIPER_FILES,"xtts") or compute not in ("cpu","gpu") or (kind,compute) not in installed(self.root):
   raise ValueError("voice")
  with self.guard:
   now=time.monotonic()
   self.closed_calls={key:t for key,t in self.closed_calls.items() if now-t<110}
   if session in self.closed_calls or self.call_voice:
    raise RuntimeError("voice in use or call closed")
   self.call_voice=(session,kind,now)
   self.resident_mode=compute if kind=="xtts" else None
  try:
   with self.render_lock:
    if not self.call_voice or self.call_voice[0]!=session or session in self.closed_calls: raise RuntimeError("closed")
    folder=engine_root(self.root,kind,compute)
    if kind=="xtts":
     self.render_xtts(str(folder/PYTHON_NAME),model_directory(self.root,folder),compute,{"preload":True})
    else:
     self.piper_request(kind,folder,{"preload":True})
    if not self.call_voice or self.call_voice[0]!=session or session in self.closed_calls: raise RuntimeError("closed")
  except Exception:
   self.free_call_voice(session)
   raise

 def free_call_voice(self,session):
  with self.guard:
   self.closed_calls[session]=time.monotonic()
   if len(self.closed_calls)>256: self.closed_calls.pop(next(iter(self.closed_calls)))
   if not self.call_voice or self.call_voice[0]!=session: return
   # Interrupt physical loading/synthesis before taking the render lock.
   worker=self.xtts if self.call_voice[1]=="xtts" else self.piper
   keep=worker is self.xtts and self.pinned_mode is not None and self.xtts_compute==self.pinned_mode
   if worker and not keep:
    try: worker.kill()
    except OSError: pass
  with self.render_lock:
   with self.guard:
    if not self.call_voice or self.call_voice[0]!=session: return
    self.resident_mode=self.pinned_mode
    if self.call_voice[1]=="xtts":
     if self.pinned_mode is None or self.xtts_compute!=self.pinned_mode:
      self.stop_xtts()
    elif self.piper:
     self.piper.wait(timeout=5)
     self.piper.stdin.close()
     self.piper.stdout.close()
     self.piper=None
    self.call_voice=None
    if self.pinned_mode is not None:
     self.resident_event.set()

 def piper_request(self,kind,folder,body):
  if self.xtts and self.resident_mode is None: self.stop_xtts()
  if self.piper and self.piper_kind!=kind:
   self.piper.kill(); self.piper.wait(); self.piper=None
  if not self.piper or self.piper.poll() is not None:
   self.piper_kind=kind
   self.piper=sp.Popen([str(folder/PYTHON_NAME),"-I",str(QUICK),str(folder/"model"),PIPER_FILES[kind]],stdin=sp.PIPE,stdout=sp.PIPE,
       stderr=sp.DEVNULL,creationflags=FLAGS)
  if self.call_voice and self.call_voice[0] in self.closed_calls:
   self.piper.kill()
   raise RuntimeError('call closed')
  self.piper_last=time.monotonic()
  self.piper.stdin.write(json.dumps(body,ensure_ascii=True).encode()+b"\n")
  self.piper.stdin.flush()
  stop=threading.Timer(20,self.piper.kill)
  stop.daemon=True
  stop.start()
  try:
   count=int.from_bytes(self.piper.stdout.read(4),"big")
   if body=={"preload":True} and count==1 and self.piper.stdout.read(1)==b"R": return b""
   if not 44<=count<=4000000: raise ValueError("wave")
   data=self.piper.stdout.read(count)
   if len(data)!=count: raise ValueError("wave")
   return data
  finally:
   stop.cancel()
   stop.join()

 def stop_xtts(self):
  worker,self.xtts=self.xtts,None
  if worker is not None:
   try:
    if worker.poll() is None: worker.kill()
    worker.wait(timeout=5)
   finally:
    worker.stdin.close()
    worker.stdout.close()

 def render_xtts(self,executable,model,compute,body):
  if self.xtts and (self.xtts_compute!=compute or self.xtts.poll() is not None):
   self.stop_xtts()
  if not self.xtts:
   env={**os.environ,"HF_HUB_OFFLINE":"1","TRANSFORMERS_OFFLINE":"1","CUDA_VISIBLE_DEVICES":"",
        "OMP_NUM_THREADS":"4","MKL_NUM_THREADS":"4"}
   env["MALVA_XTTS_PARENT"]=str(os.getpid())
   if compute=="cpu": env["CUDA_VISIBLE_DEVICES"]="-1"
   if compute=="gpu":
    env.pop("CUDA_VISIBLE_DEVICES",None)
   self.xtts=sp.Popen([executable,"-I",str(QUALITY),str(model),"--worker",*(["--gpu"] if compute=="gpu" else [])],
      stdin=sp.PIPE,stdout=sp.PIPE,stderr=sp.DEVNULL,env=env,creationflags=FLAGS)
   self.xtts_compute=compute
  worker=self.xtts
  if self.call_voice and self.call_voice[0] in self.closed_calls:
   self.stop_xtts()
   raise RuntimeError('call closed')
  def kill():
   try: worker.kill()
   except OSError: pass
  timer=threading.Timer(70,kill)
  timer.daemon=True
  timer.start()
  try:
   worker.stdin.write(json.dumps(body,ensure_ascii=True).encode()+b"\n")
   worker.stdin.flush()
   count=int.from_bytes(worker.stdout.read(4),"big")
   if not count:
    if worker.wait(timeout=2)==17: raise MemoryError("gpu")
    raise RuntimeError("synthesis")
   if body=={"preload":True} and count==1 and worker.stdout.read(1)==b"R":
    self.xtts_last=time.monotonic()
    return b""
   if not 44<=count<=4000000: raise ValueError("wave")
   data=worker.stdout.read(count)
   if len(data)!=count: raise ValueError("wave")
   self.xtts_last=time.monotonic()
   return data
  except (OSError,ValueError,RuntimeError,MemoryError,sp.SubprocessError):
   self.stop_xtts()
   raise
  finally:
   timer.cancel()
   timer.join()

 def start_install(self,kind,compute):
  def task():
   try: install(self.root,kind,compute)
   except (OSError,ValueError,sp.SubprocessError): self.error=kind
   finally: self.job=None
  with self.guard:
   if self.job or (kind,compute) in installed(self.root): return False
   self.job=kind
   self.error=None
   threading.Thread(target=task,daemon=True).start()
   return True

 def render(self,kind,compute,body):
  wait_for_preload=kind=="xtts" and self.resident_loading and self.resident_mode==compute
  if not self.render_lock.acquire(timeout=58 if wait_for_preload else 0): raise RuntimeError("busy")
  if kind=="xtts" and self.resident_mode==compute and self.resident_error=="gpu_unavailable":
   # Explicit use may retry if the GPU now has space.
   self.resident_error=None
  try:
   folder=engine_root(self.root,kind,compute)
   executable=str(folder/"venv/Scripts/python.exe")
   model=model_directory(self.root,folder) if kind=="xtts" else folder/"model"
   if self.call_voice and (self.call_voice[1]!=kind or self.call_voice[0] in self.closed_calls or
                           (kind=="xtts" and self.resident_mode!=compute)):
    raise RuntimeError('voice leased to a call')
   if kind in PIPER_FILES:
    return self.piper_request(kind,folder,body)
   audio=self.render_xtts(executable,model,compute,body)
   if self.resident_mode==compute: self.resident_error=None
   return audio
  finally:
   if self.resident_mode is not None and kind=="xtts" and self.resident_mode!=compute:
    self.resident_event.set()
   self.render_lock.release()


class Handler(BaseHTTPRequestHandler):
 def log_message(self,*args): pass
 def address_ok(self):
  return self.headers.get("Origin")==self.server.origin and self.headers.get("Host")==f"127.0.0.1:{self.server.server_port}"
 def auth(self):
  return self.address_ok() and secrets.compare_digest(self.headers.get("Authorization","").encode("utf-8"),
       ("Bearer "+self.server.token).encode())
 def result(self,status,data=b"",mime="application/json"):
  self.send_response(status)
  if self.address_ok():
   self.send_header("Access-Control-Allow-Origin",self.server.origin)
   self.send_header("Vary","Origin")
  self.send_header("Cache-Control","no-store")
  self.send_header("X-Content-Type-Options","nosniff")
  self.send_header("Content-Type",mime)
  self.send_header("Content-Length",str(len(data)))
  self.end_headers()
  if data: self.wfile.write(data)
 def do_OPTIONS(self):
  if not self.address_ok() or self.path not in ("/status","/install","/synthesize","/resident",*DICTATION_ROUTES,*CALL_VOICE_ROUTES):
   return self.result(403)
  self.send_response(204)
  self.send_header("Access-Control-Allow-Origin",self.server.origin)
  self.send_header("Vary","Origin")
  self.send_header("Access-Control-Allow-Private-Network","true")
  self.send_header("Access-Control-Allow-Methods","GET, POST, OPTIONS")
  self.send_header("Access-Control-Allow-Headers","Authorization, Content-Type")
  self.send_header("Content-Length","0")
  self.end_headers()
 def do_GET(self):
  if not self.auth(): return self.result(403)
  if self.path!="/status": return self.result(404)
  state={}
  compute={}
  for k,mode in installed(self.server.root):
   state[k]=json.loads((engine_root(self.server.root,k,mode)/"ready.json").read_text(encoding="utf-8"))["voices"]
   compute.setdefault(k,[]).append(mode)
  return self.result(200,json.dumps({"installed":state,"compute":compute,"xttsUnified":True,"xttsOptions":True,"job":self.server.job,"error":self.server.error,"busy":self.server.render_lock.locked(),
                                    "resident":self.server.resident_mode,"preparing":self.server.resident_loading,"warmError":self.server.resident_error,
                                    "cuda":bool(shutil.which("nvidia-smi.exe")),"callSession":self.server.managed,"persistentXtts":self.server.managed,
                                    "residentLoaded":bool(self.server.xtts and self.server.xtts.poll() is None and not self.server.resident_loading),"whisperCuda":bool(self.server.dictation and whisper_cuda(self.server.root)),
                                    "whisper": [size for size in WHISPER_MODELS if self.server.dictation and whisper_installed(self.server.root,size)],
                                    "whisperInstalling":self.server.dictation.installing if self.server.dictation else None,
                                    "whisperError":self.server.dictation.error if self.server.dictation else None,
                                    "persistentWhisper":bool(self.server.dictation),
                                    **(self.server.dictation.resident_status() if self.server.dictation else {})}).encode())

 def dictate(self, data):
  service=self.server.dictation
  if not service: return self.result(404)
  if self.path=="/dictation/resident":
   if set(data)=={"compute"} and data["compute"] is None:
    service.pin(None)
   elif set(data)=={"compute","size","threads"}:
    selection=service.selection(data["size"],data["compute"],data["threads"])
    if not whisper_installed(self.server.root,selection[0]): return self.result(409)
    service.pin(selection)
   else: return self.result(400)
   return self.result(202)
  if self.path=="/dictation/install":
   service.install(data.get("size"))
   return self.result(202)
  session=data.get("session")
  if not isinstance(session,str) or not re.fullmatch(r"[a-f0-9]{32}",session): return self.result(400)
  if self.path=="/dictation/prepare":
   service.prepare(session,data.get("size"),data.get("compute"),data.get("threads"))
   return self.result(204)
  if self.path=="/dictation/keepalive":
   service.keepalive(session)
   return self.result(204)
  if self.path=="/dictation/release":
   service.release(session)
   return self.result(204)
  text=service.transcribe(session,{"wav":data.get("wav"),"options":data.get("options")})
  return self.result(200,json.dumps({"text":text},ensure_ascii=True).encode("ascii"))

 def do_POST(self):
  if not self.auth(): return self.result(403)
  if self.path not in ("/install","/synthesize","/resident",*DICTATION_ROUTES,*CALL_VOICE_ROUTES): return self.result(404)
  try:
   n=int(self.headers.get("Content-Length","0"))
   limit=WHISPER_MAX if self.path=="/dictation/turn" else 10000
   if self.headers.get("Content-Type")!="application/json" or not 1<=n<=limit: return self.result(400)
   self.connection.settimeout(8)
   data=json.loads(self.rfile.read(n))
   if not isinstance(data,dict): return self.result(400)
   if self.path in DICTATION_ROUTES: return self.dictate(data)
   if self.path in CALL_VOICE_ROUTES:
    if not self.server.managed: return self.result(404)
    session=data.get("session")
    if not isinstance(session,str) or not re.fullmatch(r"[a-f0-9]{32}",session): return self.result(400)
    if self.path=="/call-voice/prepare":
     self.server.prepare_call_voice(session,data.get("engine"),data.get("compute","cpu"))
    elif self.path=="/call-voice/release":
     self.server.free_call_voice(session)
    else:
     with self.server.guard:
      active=self.server.call_voice
      if active and active[0]==session:
       self.server.call_voice=(session,active[1],time.monotonic())
    return self.result(204)
   if self.path=="/resident":
    if not self.server.managed: return self.result(404)
    mode=data.get("compute")
    if set(data)!={"compute"} or mode not in (None,"cpu","gpu"): return self.result(400)
    if mode is not None and ("xtts",mode) not in installed(self.server.root): return self.result(409)
    self.server.pin(mode)
    return self.result(202)
   kind=data.get("engine")
   if not isinstance(kind,str) or kind not in MODELS: return self.result(400)
   compute=data.get("compute","auto" if self.path=="/install" and kind=="xtts" else "cpu")
   if compute=="auto" and self.path=="/install" and kind=="xtts":
    compute="gpu" if shutil.which("nvidia-smi.exe") else "cpu"
   if compute not in ("cpu","gpu") or (compute=='gpu' and kind!='xtts'): return self.result(400)
   if self.path=="/install":
    if compute=="gpu" and not shutil.which("nvidia-smi.exe"): return self.result(409)
    if kind=="xtts" and data.get("personalLicense") is not True: return self.result(403)
    return self.result(202 if self.server.start_install(kind,compute) else 409)
   if (kind,compute) not in installed(self.server.root): return self.result(409)
   text=data.get("text")
   if not isinstance(text,str) or not text.strip() or len(text)>580 or "\x00" in text: return self.result(400)
   voice=data.get("voice")
   voices=json.loads((engine_root(self.server.root,kind,compute)/"ready.json").read_text(encoding="utf-8"))["voices"]
   if not isinstance(voice,str) or voice not in voices: return self.result(400)
   speed=data.get("speed",1)
   if isinstance(speed,bool) or not isinstance(speed,(float,int)) or not .7<=speed<=1.4: return self.result(400)
   if kind in PIPER_FILES:
    payload={"text":text,"speaker":1 if kind=="piper" and voice==voices[0] else 0,"speed":speed}
   else:
    payload={"text":text,"xttsSpeaker":voice,"xttsSpeed":speed,**xtts_options(data.get("xtts",{}))}
   audio=self.server.render(kind,compute,payload)
   if not (audio[:4]==b"RIFF" and audio[8:12]==b"WAVE"): return self.result(503)
   return self.result(200,audio,"audio/wav")
  except (ValueError,TypeError): return self.result(400)
  except MemoryError: return self.result(503,b'{"code":"gpu_unavailable"}')
  except (OSError,RuntimeError,sp.SubprocessError): return self.result(503)


if __name__=="__main__":
 parser=argparse.ArgumentParser()
 parser.add_argument("--root",type=Path,required=True)
 parser.add_argument("--serve",action="store_true")
 parser.add_argument("--port",type=int,choices=(PORT,18747),default=PORT)
 parser.add_argument("--parent",type=int)
 args=parser.parse_args()
 root=args.root.resolve()
 root.mkdir(parents=True,exist_ok=True)
 key=root/"pairing.txt"
 if not key.is_file():
  key.write_text(secrets.token_urlsafe(32),encoding="ascii")
 token=key.read_text(encoding="ascii").strip()
 if not re.fullmatch(r"[a-zA-Z0-9_-]{43}",token): raise SystemExit("Vinculación no válida.")
 if args.serve:
  if args.parent is not None:
   if os.name!="nt" or args.parent<=0 or os.getppid()!=args.parent: raise SystemExit(4)
   import ctypes
   from ctypes import wintypes
   k32=ctypes.WinDLL("kernel32",use_last_error=True)
   k32.OpenProcess.argtypes=(wintypes.DWORD,wintypes.BOOL,wintypes.DWORD)
   k32.OpenProcess.restype=wintypes.HANDLE
   k32.WaitForSingleObject.argtypes=(wintypes.HANDLE,wintypes.DWORD)
   k32.WaitForSingleObject.restype=wintypes.DWORD
   k32.CloseHandle.argtypes=(wintypes.HANDLE,)
   parent=k32.OpenProcess(0x00100000,False,args.parent)
   if not parent: raise SystemExit(4)
   def watch_parent():
    k32.WaitForSingleObject(parent,0xffffffff)
    k32.CloseHandle(parent)
    os._exit(0)
   threading.Thread(target=watch_parent,daemon=True).start()
  Service(("127.0.0.1",args.port),root,token,ORIGIN,managed=args.parent is not None and args.port==18747).serve_forever()
 else:
  print(token)
