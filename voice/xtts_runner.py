"""Command-line helper in the operator's separate XTTS environment. CPU and offline."""
import json
from pathlib import Path
import sys
import wave
import numpy as np
import torch

from TTS.tts.configs.xtts_config import XttsConfig
from TTS.tts.models.xtts import Xtts


def main():
    if len(sys.argv) not in (3,4) or (len(sys.argv)==4 and sys.argv[3]!='--gpu'):
        raise SystemExit(4)
    directory, output = map(Path, sys.argv[1:3])
    use_gpu=len(sys.argv)==4
    if use_gpu and not reserve_gpu():
        raise SystemExit(17)
    options = json.load(sys.stdin.buffer)
    torch.set_num_threads(4)
    conf=XttsConfig()
    conf.load_json(str(directory/"config.json"))
    model=Xtts.init_from_config(conf)
    model.load_checkpoint(conf,checkpoint_dir=str(directory),eval=True,use_deepspeed=False)
    if use_gpu:
        model.to(torch.device('cuda:0'))
    before=torch.cuda.mem_get_info(0)[0] if use_gpu else 0
    speaker=options.get("xttsSpeaker","Ana Florence")
    if speaker not in model.speaker_manager.speakers:
        raise ValueError("Speaker not installed")
    latent=model.speaker_manager.speakers[speaker]
    with torch.inference_mode():
        voice=model.inference(options["text"],options.get("xttsLanguage","es"),
            latent["gpt_cond_latent"].cpu(),latent["speaker_embedding"].cpu(),
            temperature=options.get("xttsTemperature",0.65),speed=options.get("xttsSpeed",1.0),
            top_k=options.get("xttsTopK",50),top_p=options.get("xttsTopP",0.85),
            repetition_penalty=options.get("xttsRepeat",10.0),length_penalty=options.get("xttsLength",1),
            do_sample=options.get("xttsSample",True),num_beams=options.get("xttsBeam",1),
            enable_text_splitting=options.get("xttsSplit",True))
    samples=(np.clip(voice["wav"],-1,1)*32767).astype("<i2")
    with wave.open(str(output),"wb") as saved:
        saved.setparams((1,2,24000,0,"NONE","not compressed"))
        saved.writeframes(samples.tobytes())


    if use_gpu:
        print(json.dumps({'peak_allocated_mib':round(torch.cuda.max_memory_allocated(0)/1048576),
                            'reserved_mib':round(torch.cuda.max_memory_reserved(0)/1048576),
                            'free_before_inference_mib':round(before/1048576)}),flush=True)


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
