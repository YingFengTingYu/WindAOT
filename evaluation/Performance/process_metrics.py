"""Run one Windows benchmark and read its lifetime high water mark."""
import ctypes
from ctypes import wintypes
import subprocess


class _Counters(ctypes.Structure):
    _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD),
                ("PeakWorkingSetSize", ctypes.c_size_t), ("WorkingSetSize", ctypes.c_size_t),
                ("other", ctypes.c_size_t * 6)]


def run_process(command, *, env=None, timeout=120, cwd=None):
    """Return a CompletedProcess and peak resident bytes, including startup."""
    # Keep the handle open through the query. Sampling RSS at intervals misses
    # short-lived peaks and perturbs the measured process on a pinned core.
    query = ctypes.WinDLL("kernel32", use_last_error=True).K32GetProcessMemoryInfo
    query.argtypes = [wintypes.HANDLE, ctypes.POINTER(_Counters), wintypes.DWORD]
    query.restype = wintypes.BOOL
    with subprocess.Popen(command, env=env, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                          text=True, errors="replace") as p:
        try:
            out, err = p.communicate(timeout=timeout)
        except subprocess.TimeoutExpired:
            p.kill()
            p.communicate()
            raise
        counters = _Counters()
        counters.cb = ctypes.sizeof(counters)
        if not query(int(p._handle), ctypes.byref(counters), counters.cb):
            raise ctypes.WinError(ctypes.get_last_error())
        if not counters.PeakWorkingSetSize:
            raise RuntimeError("Missing process high water mark")
        return subprocess.CompletedProcess(command, p.returncode, out, err), counters.PeakWorkingSetSize
