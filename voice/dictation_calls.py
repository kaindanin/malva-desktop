"""One private Whisper process shared by an active lease and optional idle residency."""
import json
import os
import shutil
import subprocess as sp
import sys
import threading
import time

from device_whisper import MODELS, FLAGS, installed, package, PYTHON


class DictationWorker:
    def __init__(self, root, script, size, compute, threads):
        folder = package(root, size)
        if not installed(root, size):
            raise FileNotFoundError("Whisper not installed")
        self.protocol = threading.Lock()
        self.process = sp.Popen(
            [str(folder / PYTHON), "-I", str(script), "worker", str(root), size,
             "--compute", compute, "--threads", str(threads)],
            stdin=sp.PIPE, stdout=sp.PIPE, stderr=sp.DEVNULL, creationflags=FLAGS,
            env={**os.environ, 'MALVA_WHISPER_PARENT': str(os.getpid()), 'HF_HUB_OFFLINE': '1'},
        )

    def alive(self):
        return self.process.poll() is None

    def stop(self):
        try:
            self.process.kill()
        except OSError:
            pass

    def exchange(self, request=None):
        with self.protocol:
            timer = threading.Timer(45, self.stop)
            timer.daemon = True
            timer.start()
            try:
                if request is not None:
                    self.process.stdin.write(json.dumps(request, ensure_ascii=True).encode("ascii") + b"\n")
                    self.process.stdin.flush()
                line = self.process.stdout.readline(25001)
                if not line or len(line) > 25000:
                    raise RuntimeError("Whisper stopped")
                reply = json.loads(line)
                if not isinstance(reply, dict):
                    raise RuntimeError("Whisper invalid reply")
                return reply
            finally:
                timer.cancel()
                timer.join()

    def close(self):
        self.stop()
        try:
            self.process.wait(timeout=5)
        finally:
            # Stop first so a cancelled read returns before closing its pipes.
            with self.protocol:
                self.process.stdin.close()
                self.process.stdout.close()



class LoadedWhisper:
    def __init__(self, selection, engine):
        self.selection, self.engine = selection, engine
        self.done = threading.Event()
        self.ready = False

    def usable(self):
        return self.ready and self.engine.alive()


def gpu_idle_room():
    # Keep a conservative free margin for the other local engines. Never evict
    # another process, change devices, or fall back from NVIDIA to CPU.
    nvidia = shutil.which("nvidia-smi.exe")
    if not nvidia:
        return False
    try:
        index = os.environ.get("CUDA_VISIBLE_DEVICES", "0").split(",")[0].strip()
        if not index.isdecimal():
            return False
        probe = sp.run([nvidia, "-i", index, "--query-gpu=memory.free", "--format=csv,noheader,nounits"],
                       capture_output=True, check=True, timeout=3, stdin=sp.DEVNULL, creationflags=FLAGS)
        return int(probe.stdout.strip()) >= 2048
    except (OSError, ValueError, sp.SubprocessError):
        return False

class DictationCalls:
    def __init__(self, root, script):
        self.root, self.script = root, script
        self.lock = threading.Lock()
        self.active = None
        self.installing = None
        self.error = None
        self.closed = {}
        self.slot = None
        self.pinned = None
        self.warm_error = None
        self.turn = None
        self.stopped = False

    def install(self, size):
        if size not in MODELS:
            raise ValueError("size")
        with self.lock:
            if self.installing or installed(self.root, size):
                raise RuntimeError("Whisper install unavailable")
            self.installing, self.error = size, None
        def job():
            try:
                sp.run([sys.executable, "-I", str(self.script), "install", str(self.root), size],
                       timeout=1200, check=True, creationflags=FLAGS, stdin=sp.DEVNULL,
                       stdout=sp.DEVNULL, stderr=sp.DEVNULL)
            except (OSError, sp.SubprocessError):
                self.error = size
            finally:
                with self.lock:
                    self.installing = None
        threading.Thread(target=job, daemon=True).start()

    @staticmethod
    def selection(size, compute, threads):
        if size not in MODELS or compute not in ("cpu", "gpu") or type(threads) is not int or not 1 <= threads <= 8:
            raise ValueError("Whisper selection")
        return size, compute, threads

    def _drop(self):
        slot, self.slot = self.slot, None
        if slot is not None:
            slot.engine.close()

    def _start(self, selection):
        if self.slot and self.slot.selection == selection and self.slot.engine.alive():
            return self.slot
        self._drop()
        slot = LoadedWhisper(selection, DictationWorker(self.root, self.script, *selection))
        self.slot = slot

        def load():
            try:
                # The worker does not accept or transcribe audio until its
                # fixed readiness handshake has finished.
                if slot.engine.exchange() != {"ready": True}:
                    raise RuntimeError("Whisper initialization failed")
                slot.ready = True
            except (OSError, ValueError, RuntimeError, sp.SubprocessError):
                with self.lock:
                    if self.slot is slot and self.pinned == selection:
                        self.warm_error = "preload_failed"
                    # A failed handshake must never be treated as resident.
                    if self.slot is slot:
                        slot.engine.stop()
            finally:
                slot.done.set()

        threading.Thread(target=load, daemon=True).start()
        return slot

    def _reconcile_idle(self):
        if self.active or self.stopped:
            return
        if self.pinned is None:
            self._drop()
            return
        if self.slot and self.slot.selection == self.pinned and self.slot.engine.alive():
            return
        # Before assessing VRAM, free any obsolete Whisper worker first.
        self._drop()
        if self.pinned[1] == "gpu" and not gpu_idle_room():
            self.warm_error = "gpu_unavailable"
            return
        try:
            self._start(self.pinned)
        except (OSError, RuntimeError, sp.SubprocessError):
            self.warm_error = "preload_failed"

    def pin(self, selection):
        with self.lock:
            if self.stopped:
                raise RuntimeError("Whisper is closing")
            if self.pinned == selection:
                return
            self.pinned, self.warm_error = selection, None
            self._reconcile_idle()

    def resident_status(self):
        with self.lock:
            slot, selected = self.slot, self.pinned
            target = bool(selected and slot and slot.selection == selected)
            alive = target and slot.engine.alive()
            failed = self.warm_error or ("preload_failed" if target and not alive else None)
            return {"whisperResident": selected[1] if selected else None,
                    "whisperResidentLoaded": bool(alive and slot.usable()),
                    "whisperPreparing": bool(alive and not slot.done.is_set()),
                    "whisperWarmError": failed}

    def prepare(self, session, size, compute, threads):
        selection = self.selection(size, compute, threads)
        with self.lock:
            now = time.monotonic()
            self.closed = {key: t for key, t in self.closed.items() if now - t < 90}
            if self.stopped or session in self.closed or self.active is not None:
                raise RuntimeError("Whisper in use")
            slot = self._start(selection)
            engine = slot.engine
            self.active = (session, engine, now)
        try:
            if not slot.done.wait(47) or not slot.usable():
                raise RuntimeError("Whisper initialization failed")
            with self.lock:
                if self.active is None or self.active[1] is not engine:
                    raise RuntimeError("Whisper initialization cancelled")
                if self.pinned == selection:
                    self.warm_error = None
        except Exception:
            self.release(session, expected=engine, broken=True)
            raise

    def transcribe(self, session, request):
        with self.lock:
            if (self.active is None or self.active[0] != session or self.turn is not None
                    or self.slot is None or not self.slot.usable()):
                raise RuntimeError("Whisper not ready")
            engine = self.active[1]
            self.turn = session
            self.active = (session, engine, time.monotonic())
        try:
            result = engine.exchange(request)
            if result.get("error") == "invalid_input":
                raise ValueError("invalid input")
            if not isinstance(result.get("text"), str):
                raise RuntimeError("Whisper transcription unavailable")
            return result["text"]
        except (OSError, RuntimeError, sp.SubprocessError):
            self.release(session, expected=engine, broken=True)
            raise
        finally:
            with self.lock:
                if self.turn == session:
                    self.turn = None

    def release(self, session, *, expected=None, broken=False):
        with self.lock:
            self.closed[session] = time.monotonic()
            if len(self.closed) > 256:
                self.closed.pop(next(iter(self.closed)))
            if (self.active is None or self.active[0] != session
                    or (expected is not None and self.active[1] is not expected)):
                return
            self.active = None
            if broken or self.turn == session:
                self.turn = None
                failed_selection = self.slot.selection if self.slot else None
                self._drop()
                # Do not spin up a new worker endlessly for a failed model.
                if broken and failed_selection is not None and self.pinned == failed_selection:
                    self.warm_error = "preload_failed"
                    return
            self._reconcile_idle()

    def close(self):
        with self.lock:
            self.stopped = True
            self.active = self.pinned = self.turn = None
            self._drop()

    def keepalive(self, session):
        with self.lock:
            if self.active is not None and self.active[0] == session:
                self.active = (session, self.active[1], time.monotonic())

    def expire(self):
        with self.lock:
            info = self.active
        if info and time.monotonic() - info[2] > 600:
            self.release(info[0], expected=info[1])
