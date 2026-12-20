"""Opt-in Windows companion. Only the authenticated Malva page may request local speech."""
import argparse
from hashlib import sha256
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
QUICK=Path(__file__).with_name("device_piper.py")
QUALITY=Path(__file__).with_name("xtts_runner.py")


def run(args,timeout):
 sp.run(args,timeout=timeout,stdout=sp.DEVNULL,stderr=sp.DEVNULL,
        stdin=sp.DEVNULL,creationflags=FLAGS,check=True)


def engine_root(root,kind,compute):
 return root/(kind+"-gpu" if compute=="gpu" else kind)


def installed(root):
 return [(kind,compute) for kind in MODELS for compute in (("cpu","gpu") if kind=="xtts" else ("cpu",))
         if (engine_root(root,kind,compute)/"ready.json").is_file()
         and (engine_root(root,kind,compute)/"venv/Scripts/python.exe").is_file()]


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


def install(root,kind,compute='cpu'):
 folder=engine_root(root,kind,compute)
 model=folder/"model"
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
 for name,(expected,size) in MODELS[kind].items():
  download(model,kind,name,expected,size)
 # Catalogue names come from the matching provider model, never a remote prompt.
 if kind=="piper":
  voices=["Español de España · Mujer","Español de España · Hombre"]
 elif kind=="piper-davefx":
  voices=["DaveFX"]
 else:
  run([str(python),"-I","-c","import json,sys,torch;from pathlib import Path;p=Path(sys.argv[1]);v=torch.load(p/'speakers_xtts.pth',map_location='cpu',weights_only=True);(p/'voices.json').write_text(json.dumps(sorted(v),ensure_ascii=False),encoding='utf-8')",str(model)],90)
  voices=json.loads((model/"voices.json").read_text(encoding="utf-8"))
 pending=folder/"ready.pending"
 pending.write_text(json.dumps({"voices":voices,"license":{"piper":"CC-BY-3.0","piper-davefx":"CC0","xtts":"CPML-1.0.0"}[kind]}),encoding="utf-8")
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
  self.resident_mode=None
  self.resident_event=threading.Event()
  self.resident_loading=False
  self.resident_error=None
  super().__init__(address,Handler)
  threading.Thread(target=self.trim,daemon=True).start()
  if managed:
   threading.Thread(target=self.resident_loop,daemon=True).start()

 def pin(self,mode):
  self.resident_mode=mode
  self.resident_error=None
  self.resident_event.set()

 def resident_loop(self):
  while True:
   self.resident_event.wait()
   self.resident_event.clear()
   with self.render_lock:
    mode=self.resident_mode
    if mode is None:
     if self.xtts: self.stop_xtts()
     continue
    if self.xtts_compute==mode and self.xtts and self.xtts.poll() is None:
     continue
    self.resident_loading=True
    try:
     folder=engine_root(self.root,"xtts",mode)
     self.render_xtts(str(folder/"venv/Scripts/python.exe"),folder/"model",mode,{"preload":True})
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
   with self.render_lock:
    if self.piper and time.monotonic()-self.piper_last>180:
     self.piper.kill(); self.piper.wait(); self.piper=None
    if self.xtts and self.resident_mode is None and time.monotonic()-self.xtts_last>50:
     self.stop_xtts()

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
   if compute=="gpu":
    env.pop("CUDA_VISIBLE_DEVICES",None)
   self.xtts=sp.Popen([executable,"-I",str(QUALITY),str(model),"--worker",*(["--gpu"] if compute=="gpu" else [])],
      stdin=sp.PIPE,stdout=sp.PIPE,stderr=sp.DEVNULL,env=env,creationflags=FLAGS)
   self.xtts_compute=compute
  worker=self.xtts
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
   model=folder/"model"
   if kind in PIPER_FILES:
    if self.xtts and self.resident_mode is None: self.stop_xtts()
    if self.piper and self.piper.poll() is None and self.piper_kind!=kind:
     self.piper.kill(); self.piper.wait(); self.piper=None
    if not self.piper or self.piper.poll() is not None:
     self.piper_kind=kind
     self.piper=sp.Popen([executable,"-I",str(QUICK),str(model),PIPER_FILES[kind]],stdin=sp.PIPE,stdout=sp.PIPE,
        stderr=sp.DEVNULL,creationflags=FLAGS)
    self.piper_last=time.monotonic()
    self.piper.stdin.write(json.dumps(body,ensure_ascii=True).encode()+b"\n")
    self.piper.stdin.flush()
    stop=threading.Timer(20,self.piper.kill)
    stop.daemon=True
    stop.start()
    try:
     count=int.from_bytes(self.piper.stdout.read(4),"big")
     if not 44<=count<=4000000: raise ValueError("wave")
     data=self.piper.stdout.read(count)
     if len(data)!=count: raise ValueError("wave")
     return data
    finally:
     stop.cancel()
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
  if not self.address_ok() or self.path not in ("/status","/install","/synthesize","/resident"):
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
  return self.result(200,json.dumps({"installed":state,"compute":compute,"job":self.server.job,"error":self.server.error,"busy":self.server.render_lock.locked(),
                                    "resident":self.server.resident_mode,"preparing":self.server.resident_loading,"warmError":self.server.resident_error,
                                    "cuda":bool(shutil.which("nvidia-smi.exe"))}).encode())
 def do_POST(self):
  if not self.auth(): return self.result(403)
  if self.path not in ("/install","/synthesize","/resident"): return self.result(404)
  try:
   n=int(self.headers.get("Content-Length","0"))
   if self.headers.get("Content-Type")!="application/json" or not 1<=n<=10000: return self.result(400)
   self.connection.settimeout(8)
   data=json.loads(self.rfile.read(n))
   if not isinstance(data,dict): return self.result(400)
   if self.path=="/resident":
    if not self.server.managed: return self.result(404)
    mode=data.get("compute")
    if set(data)!={"compute"} or mode not in (None,"cpu","gpu"): return self.result(400)
    if mode is not None and ("xtts",mode) not in installed(self.server.root): return self.result(409)
    self.server.pin(mode)
    return self.result(202)
   kind=data.get("engine")
   if not isinstance(kind,str) or kind not in MODELS: return self.result(400)
   compute=data.get('compute','cpu')
   if compute not in ('cpu','gpu') or (compute=='gpu' and kind!='xtts'): return self.result(400)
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
    payload={"text":text,"xttsSpeaker":voice,"xttsLanguage":"es","xttsSpeed":speed}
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
