"""One private Whisper process per explicitly active call."""
import json
import os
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


class DictationCalls:
    def __init__(self, root, script):
        self.root, self.script = root, script
        self.lock = threading.Lock()
        self.active = None
        self.installing = None
        self.error = None
        self.closed = {}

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

    def prepare(self, session, size, compute, threads):
        if size not in MODELS or compute not in ("cpu", "gpu") or type(threads) is not int or not 1 <= threads <= 8:
            raise ValueError("Whisper selection")
        with self.lock:
            now = time.monotonic()
            self.closed = {key: t for key, t in self.closed.items() if now - t < 90}
            if session in self.closed or self.active is not None:
                raise RuntimeError("Whisper in use")
            engine = DictationWorker(self.root, self.script, size, compute, threads)
            self.active = (session, engine, time.monotonic())
        try:
            if engine.exchange() != {"ready": True}:
                raise RuntimeError("Whisper initialization failed")
            with self.lock:
                if self.active is None or self.active[1] is not engine:
                    raise RuntimeError("Whisper initialization cancelled")
        except Exception:
            self.release(session, expected=engine)
            raise

    def transcribe(self, session, request):
        with self.lock:
            if self.active is None or self.active[0] != session:
                raise RuntimeError("Whisper not ready")
            engine = self.active[1]
            self.active = (session, engine, time.monotonic())
        result = engine.exchange(request)
        if result.get("error") == "invalid_input":
            raise ValueError("invalid input")
        if not isinstance(result.get("text"), str):
            self.release(session, expected=engine)
            raise RuntimeError("Whisper transcription unavailable")
        return result["text"]

    def release(self, session, *, expected=None):
        with self.lock:
            self.closed[session] = time.monotonic()
            if len(self.closed) > 256:
                self.closed.pop(next(iter(self.closed)))
            if (self.active is None or self.active[0] != session
                    or (expected is not None and self.active[1] is not expected)):
                return
            engine = self.active[1]
            self.active = None
        engine.close()

    def keepalive(self, session):
        with self.lock:
            if self.active is not None and self.active[0] == session:
                self.active = (session, self.active[1], time.monotonic())

    def expire(self):
        with self.lock:
            info = self.active
        if info and time.monotonic() - info[2] > 600:
            self.release(info[0], expected=info[1])
