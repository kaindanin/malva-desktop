import io
import json
from pathlib import Path
import sys
import wave

from piper_tts import PiperVoice, SynthesisConfig

model=Path(sys.argv[1])/(sys.argv[2] if len(sys.argv)==3 else "es_ES-sharvard-medium.onnx")
voice=PiperVoice.load(model)
for raw in sys.stdin.buffer:
 try:
  request=json.loads(raw)
  if request=={"preload":True}:
   sys.stdout.buffer.write(b"\x00\x00\x00\x01R")
   sys.stdout.buffer.flush()
   continue
  out=io.BytesIO()
  with wave.open(out,"wb") as stream:
   voice.synthesize_wav(request["text"],stream,syn_config=SynthesisConfig(
       speaker_id=request["speaker"],length_scale=1/request["speed"]))
  data=out.getvalue()
 except (KeyError,ValueError,RuntimeError):
  data=b""
 sys.stdout.buffer.write(len(data).to_bytes(4,"big"))
 sys.stdout.buffer.write(data)
 sys.stdout.buffer.flush()
