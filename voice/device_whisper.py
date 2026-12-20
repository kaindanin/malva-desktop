"""Managed Whisper package and private, offline transcription worker."""
import argparse
import base64
from contextlib import redirect_stdout
from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path
import math
import os
import subprocess
import sys
import wave
from urllib.request import urlopen


MODELS = {
    "tiny": ("d90ca5fe260221311c53c58e660288d3deb8d356", 2249, 75538270, "dcb76c6586fc06cbdac6dd21f14cfd129cc4cdd9dce19bf4ffa62e59cbe6e6d1"),
    "base": ("ebe41f70d5b6dfa9166e2c581c45c9c0cfc57b66", 2309, 145217532, "d01c3014881c9c6f3133c182f3d2887eb6ca1c789a7538c5c007196857a0a6a9"),
    "small": ("536b0662742c02347bc0e980a01041f333bce120", 2370, 483546902, "3e305921506d8872816023e4c273e75d2419fb89b24da97b4fe7bce14170d671"),
}
MAX_WAV = 1_000_000  # 30 s at 16 kHz, 16-bit mono plus WAV header
MAX_LINE = 1_350_000
PYTHON = Path("venv/Scripts/python.exe")
FLAGS = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def package(root, size):
    return root / ("whisper-" + size)


def installed(root, size):
    folder = package(root, size)
    revision, config, weights, _ = MODELS[size]
    try:
        return ((folder / PYTHON).is_file()
                and (folder / "ready").read_text(encoding="ascii") == revision
                and all((folder / "model" / f).stat().st_size == n for f, n in (
                    ("model.bin", weights), ("config.json", config),
                    ("tokenizer.json", 2203239), ("vocabulary.txt", 459861))))
    except OSError:
        return False


def install(root, size):
    folder = package(root, size)
    target = folder / "model"
    target.mkdir(parents=True, exist_ok=True)
    python = folder / PYTHON
    if not python.is_file():
        subprocess.run([sys.executable, "-m", "venv", str(folder / "venv")], check=True,
                       creationflags=FLAGS, timeout=180, stdin=subprocess.DEVNULL)
    subprocess.run([str(python), "-I", "-m", "pip", "--disable-pip-version-check", "install",
                    "--index-url", "https://pypi.org/simple", "--only-binary=:all:",
                    "faster-whisper==1.2.1", "ctranslate2==4.9.4"], check=True,
                   creationflags=FLAGS, timeout=600, stdin=subprocess.DEVNULL)
    revision, config, weights, digest = MODELS[size]
    for name, length, expected in (("config.json", config, None), ("model.bin", weights, digest),
                                   ("tokenizer.json", 2203239, None), ("vocabulary.txt", 459861, None)):
        output = target / name
        if output.is_file() and output.stat().st_size == length:
            with output.open("rb") as stream:
                if not expected or __import__("hashlib").file_digest(stream, "sha256").hexdigest() == expected:
                    continue
        staged = output.with_suffix(output.suffix + ".partial")
        url = f"https://huggingface.co/Systran/faster-whisper-{size}/resolve/{revision}/{name}"
        checksum, total = sha256(), 0
        with urlopen(url, timeout=40) as data, staged.open("wb") as stream:
            while chunk := data.read(1048576):
                total += len(chunk)
                if total > length:
                    raise ValueError("model size")
                checksum.update(chunk)
                stream.write(chunk)
        if total != length or (expected and checksum.hexdigest() != expected):
            raise ValueError("model digest")
        staged.replace(output)
    (folder / "ready.pending").write_text(revision, encoding="ascii")
    (folder / "ready.pending").replace(folder / "ready")


def amount(opts, key, default, low, high, *, integer=False):
    v = opts.get(key, default)
    if type(v) not in ((int,) if integer else (int, float)) or not math.isfinite(v) or not low <= v <= high:
        raise ValueError(key)
    return v


def decode(raw):
    if not isinstance(raw, str) or len(raw) > (MAX_WAV + 2) // 3 * 4:
        raise ValueError("audio size")
    wav = base64.b64decode(raw, validate=True)
    with wave.open(BytesIO(wav), "rb") as wav_file:
        if (wav_file.getnchannels(), wav_file.getsampwidth(), wav_file.getframerate()) != (1, 2, 16000):
            raise ValueError("audio format")
        frames = wav_file.getnframes()
        if not 1 <= frames <= 480000:
            raise ValueError("audio length")
        pcm = wav_file.readframes(frames)
        if len(pcm) != frames * 2:
            raise ValueError("audio incomplete")
    return pcm


def transcribe(model, request):
    import numpy as np
    pcm = np.frombuffer(decode(request.get("wav")), dtype="<i2").astype(np.float32)
    if not np.any(abs(pcm) > 32):
        return ""
    options = request.get("options")
    if not isinstance(options, dict):
        raise ValueError("options")
    language = options.get("whisperLanguage", "es")
    if language not in {"auto", "es", "en", "fr", "de", "it", "pt", "ca"}:
        raise ValueError("language")
    hints = options.get("whisperGlossary", "")
    if not isinstance(hints, str) or len(hints) > 320 or (hints and not hints.isprintable()):
        raise ValueError("glossary")
    start = amount(options, "whisperTemperature", 0, 0, 1)
    step = amount(options, "whisperTempStep", .2, 0, 1)
    temps = [min(1.0, start + step * n) for n in range(6)] if step else [start]
    # The backend uses compression ratio instead of whisper.cpp's entropy
    # cutoff. Do not silently use the old limit for a different quantity.
    segments, _ = model.transcribe(
        pcm / 32768, language=None if language == "auto" else language,
        beam_size=amount(options, "whisperBeam", 4, 1, 8, integer=True),
        best_of=amount(options, "whisperBestOf", 2, 1, 8, integer=True),
        log_prob_threshold=amount(options, "whisperLogProb", -1, -5, 0),
        no_speech_threshold=amount(options, "whisperNoSpeech", .6, .1, .95),
        temperature=list(dict.fromkeys(temps)), hotwords=hints or None,
        condition_on_previous_text=False, without_timestamps=True,
    )
    text = " ".join(" ".join(part.text for part in segments).split())
    if len(text) > 4000 or (text and not text.isprintable()):
        raise ValueError("transcript")
    return text


def cuda_directories(root):
    paths = [root / "xtts-gpu/venv/Lib/site-packages/torch/lib"]
    # Reuse a supported NVIDIA runtime already installed on this device.
    paths += [Path(item) for item in os.environ.get("PATH","").split(os.pathsep) if item and Path(item).is_absolute()]
    return [path for path in paths if path.is_dir() and any((path / dll).is_file()
            for dll in ("cublas64_12.dll","cudnn64_9.dll","cudnn64_8.dll"))]


def cuda_available(root):
    import shutil
    candidate=shutil.which("nvidia-smi.exe")
    paths=cuda_directories(root)
    return bool(candidate and any((path/"cublas64_12.dll").is_file() for path in paths)
                and any((path/"cudnn64_9.dll").is_file() or (path/"cudnn64_8.dll").is_file() for path in paths))


def worker(root, size, compute, threads):
    if os.name == "nt":
        # The venv redirector can be killed independently of its real Python
        # child. Exit as soon as the process owning our lifetime disappears.
        import ctypes
        import threading
        from ctypes import wintypes
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
        kernel.OpenProcess.restype = wintypes.HANDLE
        kernel.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
        kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
        def monitor(pid):
            handle = kernel.OpenProcess(0x00100000, False, pid)
            if not handle:
                raise SystemExit(4)
            def watch():
                kernel.WaitForSingleObject(handle, 0xffffffff)
                kernel.CloseHandle(handle)
                os._exit(0)
            threading.Thread(target=watch, daemon=True).start()
        monitor(os.getppid())
        supervisor = os.environ.get("MALVA_WHISPER_PARENT")
        if supervisor and supervisor.isdecimal() and int(supervisor) != os.getppid():
            monitor(int(supervisor))
    protocol = sys.stdout
    def send(data):
        protocol.write(json.dumps(data, ensure_ascii=True) + "\n")
        protocol.flush()

    links=[]
    if compute=="gpu" and os.name=="nt":
        if not cuda_available(root): raise SystemExit(17)
        linked=cuda_directories(root)
        links=[os.add_dll_directory(str(path)) for path in linked]
        os.environ["PATH"]=os.pathsep.join([*(str(path) for path in linked),os.environ.get("PATH","")])
    with redirect_stdout(sys.stderr):
        from faster_whisper import WhisperModel
        model = WhisperModel(str(package(root, size) / "model"), device="cuda" if compute == "gpu" else "cpu",
                             compute_type="int8_float16" if compute == "gpu" else "int8",
                             cpu_threads=threads, local_files_only=True)
        # CUDA can defer its first operation; run the encoder before reporting
        # readiness so a missing CUDA library cannot masquerade as success.
        import numpy as np
        model.encode(model.feature_extractor(np.zeros(16000, dtype=np.float32)))
        send({"ready": True})
        while raw := sys.stdin.buffer.readline(MAX_LINE + 1):
            if len(raw) > MAX_LINE:
                break
            try:
                request = json.loads(raw)
                if not isinstance(request, dict):
                    raise ValueError("request")
                send({"text": transcribe(model, request)})
            except (TypeError, ValueError, UnicodeError, wave.Error, EOFError):
                send({"error": "invalid_input"})
            except RuntimeError:
                send({"error": "dictation_failed"})
                break


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("verb", choices=["install", "worker"])
    parser.add_argument("root", type=Path)
    parser.add_argument("size", choices=MODELS)
    parser.add_argument("--compute", choices=["cpu", "gpu"], default="cpu")
    parser.add_argument("--threads", type=int, choices=range(1, 9), default=4)
    args = parser.parse_args()
    if args.verb == "install":
        install(args.root, args.size)
    else:
        if not installed(args.root, args.size):
            raise SystemExit(4)
        worker(args.root, args.size, args.compute, args.threads)


if __name__ == "__main__":
    main()
