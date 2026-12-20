"""Command-line helper in the operator's separate XTTS environment. CPU and offline."""
import json
from contextlib import redirect_stdout
from io import BytesIO
from pathlib import Path
import os
import sys
import threading
import wave


def watch_bridge():
    value=os.environ.get("MALVA_XTTS_PARENT")
    if value is None:
        return
    if os.name!="nt" or not value.isdecimal() or int(value)<=0:
        raise SystemExit(4)
    import ctypes
    from ctypes import wintypes
    kernel=ctypes.WinDLL("kernel32",use_last_error=True)
    kernel.OpenProcess.argtypes=(wintypes.DWORD,wintypes.BOOL,wintypes.DWORD)
    kernel.OpenProcess.restype=wintypes.HANDLE
    kernel.WaitForSingleObject.argtypes=(wintypes.HANDLE,wintypes.DWORD)
    kernel.CloseHandle.argtypes=(wintypes.HANDLE,)
    handle=kernel.OpenProcess(0x00100000,False,int(value))
    if not handle:
        raise SystemExit(4)
    def watch():
        kernel.WaitForSingleObject(handle,0xffffffff)
        kernel.CloseHandle(handle)
        os._exit(0)
    threading.Thread(target=watch,daemon=True).start()


# Register exit before importing Torch or loading weights.
if __name__=="__main__":
    watch_bridge()

import numpy as np
import torch

from TTS.tts.configs.xtts_config import XttsConfig
from TTS.tts.models.xtts import Xtts


def load_model(directory, use_gpu):
    if use_gpu and not reserve_gpu():
        raise SystemExit(17)
    torch.set_num_threads(4)
    conf=XttsConfig()
    conf.load_json(str(directory/"config.json"))
    model=Xtts.init_from_config(conf)
    model.load_checkpoint(conf,checkpoint_dir=str(directory),eval=True,use_deepspeed=False)
    if use_gpu:
        model.to(torch.device('cuda:0'))
    return model


def synthesize(model, options, output):
    speaker=options.get("xttsSpeaker","Ana Florence")
    if speaker not in model.speaker_manager.speakers:
        raise ValueError("Speaker not installed")
    latent=model.speaker_manager.speakers[speaker]
    language=options.get("xttsLanguage","es")
    text=" ".join(options["text"].split())
    pieces=[text]
    if options.get("xttsSplit",True):
        # The standalone Windows package has no spaCy. Keep splitting offline.
        import re
        import textwrap
        limit=max(40,min(180,int(model.tokenizer.char_limits.get(language,180))))
        pieces=[chunk for sentence in re.split(r"(?<=[.!?…])\s+",text)
                for chunk in textwrap.wrap(sentence,width=limit,break_long_words=True,break_on_hyphens=False)]
    with torch.inference_mode():
        audio=[]
        for piece in pieces:
            voice=model.inference(piece,language,
                latent["gpt_cond_latent"].cpu(),latent["speaker_embedding"].cpu(),
                temperature=float(options.get("xttsTemperature",0.65)),speed=float(options.get("xttsSpeed",1.0)),
                top_k=int(options.get("xttsTopK",50)),top_p=float(options.get("xttsTopP",0.85)),
                repetition_penalty=float(options.get("xttsRepeat",10.0)),length_penalty=float(options.get("xttsLength",1)),
                do_sample=options.get("xttsSample",True),num_beams=int(options.get("xttsBeam",1)),
                enable_text_splitting=False)
            if audio:
                audio.append(np.zeros(1560,dtype=np.float32))
            audio.append(voice["wav"])
    samples=(np.clip(np.concatenate(audio),-1,1)*32767).astype("<i2")
    with wave.open(output,"wb") as saved:
        saved.setparams((1,2,24000,0,"NONE","not compressed"))
        saved.writeframes(samples.tobytes())



def main():
    if len(sys.argv) not in (3,4) or (len(sys.argv)==4 and sys.argv[3]!='--gpu'):
        raise SystemExit(4)
    directory = Path(sys.argv[1])
    use_gpu = len(sys.argv)==4
    if sys.argv[2] != "--worker":
        options=json.load(sys.stdin.buffer)
        model=load_model(directory,use_gpu)
        synthesize(model,options,sys.argv[2])
        return
    protocol=sys.stdout.buffer
    model=None
    with redirect_stdout(sys.stderr):
        for line in sys.stdin.buffer:
            # Load only while a validated synthesis request is actually pending.
            if model is None:
                model=load_model(directory,use_gpu)
            options=json.loads(line)
            if options=={"preload":True}:
                protocol.write(b"\x00\x00\x00\x01R")
                protocol.flush()
                continue
            audio=BytesIO()
            try:
                synthesize(model,options,audio)
            except torch.cuda.OutOfMemoryError:
                raise SystemExit(17) from None
            data=audio.getvalue()
            protocol.write(len(data).to_bytes(4,"big")+data)
            protocol.flush()


def reserve_gpu():
    if not torch.cuda.is_available():
        return False
    free,total=torch.cuda.mem_get_info(0)
    margin=1536*1048576
    cap=min(3072*1048576,free-margin)
    if cap<2304*1048576:
        return False
    torch.cuda.set_per_process_memory_fraction(cap/total,0)
    torch.cuda.reset_peak_memory_stats(0)
    return True


if __name__=="__main__":
    main()
