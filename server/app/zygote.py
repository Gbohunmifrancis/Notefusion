"""A pre-imported parent the worker's per-job children are forked from (``NF_CHILD_ZYGOTE``).

A song's separation (``python -m app.pipeline.separate``) and its words (``python -m app.pipeline.lyrics``)
each run in a child process, so the 1.6 GB of the separation's model and Whisper's gigabyte go back to the
kernel when the job is done.  Each such child used to start a Python of its own and import numpy, scipy,
librosa, onnxruntime and faster-whisper before it did any work, and read its first file through librosa's
lazy imports: about a second and a half before the work began, twice for every song.

The zygote is one long-lived Python, started by the worker the first time a child is wanted, that has done
those imports (and read a short silent file through librosa) and nothing else: no model is opened, no
onnxruntime session made, no thread pool started.  For each child the worker asks it over a Unix socket; it
forks a fresh process that runs the very module ``python -m`` would (``runpy``, same argv, cwd and
environment, its stdout and stderr the ones the worker handed over), and that process exits when its work is
done, so its memory goes back as before.  The zygote itself holds no job's memory.

Forking a process that has started threads is unsafe (a lock held by another thread is held forever in the
child), so the zygote imports with every maths library told to use one thread, checks that it has exactly one
thread before it serves anything (``_one_thread``), and refuses to start otherwise.  Each child then gives the
BLAS and OpenMP libraries the thread counts a freshly started Python would have read from its environment
(``_thread_counts``), so a child computes as the old one did.

Whenever the zygote cannot serve (it would not start, it died, the socket broke), ``popen`` starts the child
the old way, with ``subprocess.Popen``, and says so in the log once.  A handle from either is used the same
way (``pid``, ``stdout``, ``poll``, ``wait``, ``kill``, ``returncode``), so timeouts, kills, the OOM marking
(``oom_first``) and exit codes mean what they always did: a child the kernel killed exits -9 either way.
"""

from __future__ import annotations

import errno
import io
import json
import logging
import os
import select
import signal
import socket
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

logger = logging.getLogger(__name__)

#: The environment variables that size the maths libraries' thread pools at import.
_THREAD_VARS = ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS", "NUMEXPR_NUM_THREADS",
                "VECLIB_MAXIMUM_THREADS", "GOTO_NUM_THREADS")
#: How long the worker waits for a new zygote to say it is ready before starting the child the old way.
READY_TIMEOUT = 60.0
#: After the zygote failed, children start the old way for this long before it is tried again.
RETRY_AFTER = 300.0
_MAX_MESSAGE = 1 << 20


def enabled() -> bool:
    from app.config import settings

    return settings.child_zygote


def oom_first(pid: int) -> None:
    """Ask the kernel to kill ``pid`` before any other process when memory runs out (Linux's ``oom_score_adj``
    at its most; raising it needs no privilege).  Best effort: where it cannot be set nothing changes."""
    try:
        Path(f"/proc/{pid}/oom_score_adj").write_text("1000")
    except OSError:
        pass


# ── The worker's side ─────────────────────────────────────────────────────────────────────────────


def _as_module(cmd: list[str]) -> tuple[str, list[str], bool] | None:
    """(module, its argv, unbuffered) when ``cmd`` is ``python [-u] -m module args...`` run by this interpreter."""
    if not cmd or cmd[0] != sys.executable:
        return None
    rest = list(cmd[1:])
    unbuffered = False
    if rest[:1] == ["-u"]:
        unbuffered, rest = True, rest[1:]
    if len(rest) < 2 or rest[0] != "-m":
        return None
    return rest[1], rest[2:], unbuffered


def popen(cmd: list[str], *, cwd: str | None = None, stdout=None, stderr=None, env: dict | None = None,
          mark_oom_first: bool = False):
    """``subprocess.Popen(cmd, ...)`` (text mode), but a ``python -m`` child is forked from the zygote when it is
    on and serving.  ``stdout`` may be ``subprocess.PIPE`` (read the handle's ``stdout`` a line at a time),
    ``subprocess.DEVNULL`` or None (the worker's own); ``stderr`` a file object, ``DEVNULL`` or None.  With
    ``mark_oom_first`` the child is marked for the kernel to take first (``oom_first``).  Raises ``OSError`` as
    Popen does when the child cannot be started."""
    module = _as_module(cmd)
    if module is not None and enabled():
        zygote = _server()
        if zygote is not None:
            try:
                proc = zygote.spawn(module[0], module[1], cwd=cwd, stdout=stdout, stderr=stderr,
                                    env=dict(os.environ if env is None else env), mark_oom_first=mark_oom_first)
            except _Unavailable as ex:
                _fail(f"the child zygote stopped serving ({ex}); children start the old way")
            else:
                return proc
    proc = subprocess.Popen(cmd, cwd=cwd, stdout=stdout, stderr=stderr, env=env, text=True)
    if mark_oom_first:
        oom_first(proc.pid)
    return proc


class _Unavailable(RuntimeError):
    """The zygote cannot serve this child; it is started the old way."""


_LOCK = threading.Lock()
_ZYGOTE: "_Zygote | None" = None
_FAILED_AT: float | None = None


def _fail(message: str) -> None:
    """The zygote failed: logged once, and children start the old way for ``RETRY_AFTER``."""
    global _ZYGOTE, _FAILED_AT
    with _LOCK:
        if _FAILED_AT is None:
            logger.warning("%s", message)
        _FAILED_AT = time.monotonic()
        zygote, _ZYGOTE = _ZYGOTE, None
    if zygote is not None:
        zygote.close()


def _server() -> "_Zygote | None":
    """The running zygote, started on first use; None while it is failing."""
    global _ZYGOTE, _FAILED_AT
    with _LOCK:
        if _ZYGOTE is not None and _ZYGOTE.alive():
            return _ZYGOTE
        if _FAILED_AT is not None and time.monotonic() - _FAILED_AT < RETRY_AFTER:
            return None
        failed_before = _FAILED_AT is not None or _ZYGOTE is not None
        if _ZYGOTE is not None:
            _ZYGOTE.close()
            _ZYGOTE = None
        try:
            _ZYGOTE = _Zygote()
        except Exception as ex:  # noqa: BLE001 - the children start the old way
            if _FAILED_AT is None or not failed_before:
                logger.warning("the child zygote did not start (%s); children start the old way", ex)
            _FAILED_AT = time.monotonic()
            return None
        if _FAILED_AT is not None:
            logger.info("the child zygote is serving again")
        _FAILED_AT = None
        return _ZYGOTE


def shutdown() -> None:
    """Stop the zygote (it also stops by itself when the worker exits: its stdin closes)."""
    global _ZYGOTE
    with _LOCK:
        zygote, _ZYGOTE = _ZYGOTE, None
    if zygote is not None:
        zygote.close()


class _Zygote:
    """The worker's handle on a running zygote process."""

    def __init__(self) -> None:
        root = Path(__file__).resolve().parents[1]  # the directory that holds the ``app`` package
        self._dir = tempfile.mkdtemp(prefix="nf-zygote-")
        self.path = os.path.join(self._dir, "socket")
        self._proc = subprocess.Popen([sys.executable, "-u", "-m", "app.zygote", self.path], cwd=str(root),
                                      stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        ready = select.select([self._proc.stdout], [], [], READY_TIMEOUT)[0]
        line = self._proc.stdout.readline().strip() if ready else ""
        if line != "ready":
            self.close()
            raise RuntimeError(line or "it did not answer in time")

    def alive(self) -> bool:
        return self._proc.poll() is None

    def close(self) -> None:
        try:
            if self._proc.stdin:
                self._proc.stdin.close()  # the zygote exits on its stdin's end
            self._proc.wait(5)
        except Exception:  # noqa: BLE001
            self._proc.kill()
        finally:
            for name in (self.path, self._dir):
                try:
                    os.rmdir(name) if name == self._dir else os.unlink(name)
                except OSError:
                    pass

    def spawn(self, module: str, argv: list[str], *, cwd, stdout, stderr, env: dict, mark_oom_first: bool):
        sock = socket.socket(socket.AF_UNIX, socket.SOCK_SEQPACKET)
        opened: list[int] = []  # ours to close once the zygote has them
        read_end = None
        try:
            try:
                sock.connect(self.path)
            except OSError as ex:
                raise _Unavailable(f"connect: {ex}") from ex
            fds = []
            for stream, which in ((stdout, 1), (stderr, 2)):
                if stream == subprocess.PIPE:
                    if which == 2:
                        raise ValueError("stderr=PIPE is not supported; pass a file")
                    read_end, write_end = os.pipe()
                    opened.append(write_end)
                    fds.append(write_end)
                elif stream == subprocess.DEVNULL:
                    fd = os.open(os.devnull, os.O_WRONLY)
                    opened.append(fd)
                    fds.append(fd)
                elif stream is None:
                    fds.append(which)
                else:
                    fds.append(stream.fileno())
            request = {"module": module, "argv": argv, "cwd": cwd or os.getcwd(), "env": env,
                       "oom_first": mark_oom_first}
            try:
                socket.send_fds(sock, [json.dumps(request).encode()], fds)
                answer = json.loads(sock.recv(_MAX_MESSAGE) or b"{}")
            except (OSError, ValueError) as ex:
                raise _Unavailable(f"request: {ex}") from ex
            if "errno" in answer:  # the fork itself failed: the caller hears it as Popen's OSError
                raise OSError(answer["errno"], os.strerror(answer["errno"]))
            if "pid" not in answer:
                raise _Unavailable("no answer")
        except BaseException:
            sock.close()
            if read_end is not None:
                os.close(read_end)
            raise
        finally:
            for fd in opened:
                os.close(fd)
        handle = ZygoteChild(answer["pid"], sock,
                             io.open(read_end, "r", encoding="utf-8", errors="replace") if read_end is not None else None)
        if mark_oom_first:
            oom_first(handle.pid)
        return handle


class ZygoteChild:
    """A child forked by the zygote, used as a ``subprocess.Popen``: its exit status comes over the socket."""

    def __init__(self, pid: int, sock: socket.socket, stdout) -> None:
        self.pid = pid
        self.stdout = stdout
        self.returncode: int | None = None
        self._sock = sock
        self._lock = threading.Lock()
        # A handle on the process itself, so a kill can never reach another process that took its pid after it
        # ended (the zygote, not this process, reaps it).
        try:
            self._pidfd: int | None = os.pidfd_open(pid)
        except (AttributeError, OSError):
            self._pidfd = None

    def poll(self) -> int | None:
        return self._status(0.0)

    def wait(self, timeout: float | None = None) -> int:
        code = self._status(timeout)
        if code is None:
            raise subprocess.TimeoutExpired(f"pid {self.pid}", timeout)
        return code

    def kill(self) -> None:
        """SIGKILL, as ``Popen.kill``.  Never waits on the lock ``wait`` holds: a timer or another thread kills a
        child whose caller is blocked in ``wait``, and that wait is what then returns."""
        if self.returncode is not None:
            return
        try:
            if self._pidfd is not None:
                signal.pidfd_send_signal(self._pidfd, signal.SIGKILL)
            else:
                os.kill(self.pid, signal.SIGKILL)
        except (ProcessLookupError, OSError):
            pass

    def _status(self, timeout: float | None) -> int | None:
        with self._lock:
            if self.returncode is not None:
                return self.returncode
            try:
                self._sock.settimeout(timeout)
                data = self._sock.recv(_MAX_MESSAGE)
            except (socket.timeout, BlockingIOError):
                return None
            except OSError:
                data = b""
            finally:
                try:
                    self._sock.settimeout(None)
                except OSError:
                    pass
            if data:
                self.returncode = int(json.loads(data)["status"])
            else:  # the zygote went away before telling: the child's end is not known
                self.returncode = -int(signal.SIGKILL) if not _pid_alive(self.pid) else _wait_gone(self.pid)
            self._sock.close()
            return self.returncode

    def __del__(self) -> None:
        try:
            self._sock.close()
            if self._pidfd is not None:
                os.close(self._pidfd)
                self._pidfd = None
        except Exception:  # noqa: BLE001
            pass


def _pid_alive(pid: int) -> bool:
    try:
        os.kill(pid, 0)
        return True
    except ProcessLookupError:
        return False
    except PermissionError:
        return True


def _wait_gone(pid: int) -> int:
    """A child whose zygote died while it ran: it is killed (no status can come for it) and counts as killed."""
    try:
        os.kill(pid, signal.SIGKILL)
    except ProcessLookupError:
        pass
    while _pid_alive(pid):
        time.sleep(0.05)
    return -int(signal.SIGKILL)


# ── The zygote's side ─────────────────────────────────────────────────────────────────────────────


def _thread_counts(env: dict) -> tuple[int | None, int | None]:
    """(BLAS threads, OpenMP threads) a freshly started Python would size its pools by under ``env``:
    OpenBLAS reads OPENBLAS_NUM_THREADS, then GOTO_NUM_THREADS, then OMP_NUM_THREADS, else the CPUs it is
    scheduled on; OpenMP reads OMP_NUM_THREADS, else the same.  None where a value is not a count."""
    def count(name: str) -> int | None | bool:
        value = (env.get(name) or "").strip()
        if not value:
            return False
        try:
            return max(1, int(value.split(",")[0]))
        except ValueError:
            return None

    try:
        cpus = len(os.sched_getaffinity(0)) or 1
    except (AttributeError, OSError):
        cpus = os.cpu_count() or 1
    blas: int | None | bool = False
    for name in ("OPENBLAS_NUM_THREADS", "GOTO_NUM_THREADS", "OMP_NUM_THREADS"):
        blas = count(name)
        if blas is not False:
            break
    omp = count("OMP_NUM_THREADS")
    return (cpus if blas is False else blas), (cpus if omp is False else omp)


def _thread_count() -> int:
    try:
        return len(os.listdir("/proc/self/task"))
    except OSError:
        return threading.active_count()


def _preload() -> None:
    """Import what the children import, and read a short silent file through librosa the way they read theirs
    (its lazy submodules and the resampler are loaded on a first read), opening no model and no thread pool."""
    import numpy as np  # noqa: F401
    import scipy.fft  # noqa: F401
    import scipy.ndimage  # noqa: F401
    import scipy.signal  # noqa: F401
    import soundfile as sf
    import librosa
    import onnxruntime  # noqa: F401

    try:
        import faster_whisper  # noqa: F401
        import ctranslate2  # noqa: F401
    except ImportError:
        pass
    with tempfile.TemporaryDirectory(prefix="nf-zygote-warm-") as work:
        path = os.path.join(work, "silence.wav")
        sf.write(path, np.zeros((2205, 2), dtype=np.float32), 22_050)
        librosa.load(path, sr=44_100, mono=False)
        librosa.load(path, sr=16_000, mono=True)
        librosa.resample(np.zeros(4410, dtype=np.float32), orig_sr=44_100, target_sr=22_050)


def _child(request: dict, fds: list[int], keep: set[int]) -> None:
    """In the forked child: become the process ``python -m <module>`` would have been, run it, exit."""
    code = 1
    try:
        signal.set_wakeup_fd(-1)
        signal.signal(signal.SIGCHLD, signal.SIG_DFL)
        null = os.open(os.devnull, os.O_RDONLY)
        os.dup2(null, 0)
        os.dup2(fds[0], 1)
        os.dup2(fds[1], 2)
        for fd in {null, *fds, *keep} - {0, 1, 2}:
            try:
                os.close(fd)
            except OSError:
                pass
        if request.get("oom_first"):
            oom_first(os.getpid())
        os.chdir(request["cwd"])
        os.environ.clear()
        os.environ.update(request["env"])
        blas, omp = _thread_counts(request["env"])
        from threadpoolctl import threadpool_limits

        if blas is not None:
            threadpool_limits(limits=blas, user_api="blas")
        if omp is not None:
            threadpool_limits(limits=omp, user_api="openmp")
        import runpy

        import numpy as np

        np.random.seed()  # a fresh interpreter's global generator is seeded afresh too
        sys.argv = [request["module"], *request["argv"]]
        try:
            runpy.run_module(request["module"], run_name="__main__", alter_sys=True)
            code = 0
        except SystemExit as ex:
            code = ex.code if isinstance(ex.code, int) else (0 if ex.code is None else 1)
            if ex.code is not None and not isinstance(ex.code, int):
                print(ex.code, file=sys.stderr)
    except BaseException:  # noqa: BLE001 - reported as the interpreter would, then the exit code says it
        import traceback

        traceback.print_exc()
        code = 1
    finally:
        try:
            sys.stdout.flush()
            sys.stderr.flush()
        except Exception:  # noqa: BLE001
            pass
        os._exit(code)


def serve(path: str) -> int:
    """The zygote's loop: one child per connection, its exit status sent back on it."""
    for name in _THREAD_VARS:
        os.environ[name] = "1"
    _preload()
    if _thread_count() != 1:
        print(f"zygote: {_thread_count()} threads after the imports; forking them is unsafe", flush=True)
        return 1
    listener = socket.socket(socket.AF_UNIX, socket.SOCK_SEQPACKET)
    listener.bind(path)
    os.chmod(path, 0o600)
    listener.listen(16)
    wake_r, wake_w = os.pipe()
    os.set_blocking(wake_w, False)
    os.set_blocking(wake_r, False)
    signal.signal(signal.SIGCHLD, lambda *_: None)
    signal.set_wakeup_fd(wake_w)
    print("ready", flush=True)

    children: dict[int, socket.socket] = {}
    by_conn: dict[socket.socket, int | None] = {}
    stdin = sys.stdin.fileno()
    try:
        while True:
            try:
                readable = select.select([listener, stdin, wake_r, *by_conn], [], [])[0]
            except InterruptedError:
                continue
            if stdin in readable and not os.read(stdin, 4096):
                return 0  # the worker is gone
            if wake_r in readable:
                try:
                    while os.read(wake_r, 4096):
                        pass
                except BlockingIOError:
                    pass
            _reap(children, by_conn)
            if listener in readable:
                conn, _ = listener.accept()
                by_conn[conn] = None
            for conn in [c for c in readable if isinstance(c, socket.socket) and c is not listener]:
                if by_conn.get(conn, 0) is not None:  # a child is running for it: the client hung up early
                    if conn in by_conn:
                        pid = by_conn.pop(conn)
                        children.pop(pid, None)
                        try:
                            os.kill(pid, signal.SIGKILL)
                        except ProcessLookupError:
                            pass
                        conn.close()
                    continue
                try:
                    data, fds, _flags, _addr = socket.recv_fds(conn, _MAX_MESSAGE, 4)
                except OSError:
                    data, fds = b"", []
                if not data or len(fds) != 2:
                    for fd in fds:
                        os.close(fd)
                    by_conn.pop(conn, None)
                    conn.close()
                    continue
                request = json.loads(data)
                keep = {listener.fileno(), wake_r, wake_w, stdin, *(c.fileno() for c in by_conn)}
                try:
                    pid = os.fork()
                except OSError as ex:
                    for fd in fds:
                        os.close(fd)
                    conn.send(json.dumps({"errno": ex.errno or errno.EAGAIN}).encode())
                    by_conn.pop(conn, None)
                    conn.close()
                    continue
                if pid == 0:
                    _child(request, fds, keep)
                for fd in fds:
                    os.close(fd)
                children[pid] = conn
                by_conn[conn] = pid
                conn.send(json.dumps({"pid": pid}).encode())
            _reap(children, by_conn)
    finally:
        for pid in children:
            try:
                os.kill(pid, signal.SIGKILL)
            except ProcessLookupError:
                pass


def _reap(children: dict[int, socket.socket], by_conn: dict) -> None:
    while children:
        try:
            pid, status = os.waitpid(-1, os.WNOHANG)
        except ChildProcessError:
            return
        if pid == 0:
            return
        conn = children.pop(pid, None)
        if conn is None:
            continue
        by_conn.pop(conn, None)
        try:
            conn.send(json.dumps({"status": os.waitstatus_to_exitcode(status)}).encode())
        except OSError:
            pass
        conn.close()


if __name__ == "__main__":
    raise SystemExit(serve(sys.argv[1]))
