"""Exercise Console.CancelKeyPress in a dedicated Windows console and process group."""
import ctypes
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys


def console_members():
    processes = (ctypes.c_uint32 * 8)()
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    count = kernel.GetConsoleProcessList(processes, len(processes))
    if not 0 < count <= len(processes):
        raise RuntimeError("Cannot establish console ownership")
    return set(processes[:count])


def exercise(image):
    if console_members() != {os.getpid()}:
        raise RuntimeError("Expected a private console")
    command = [str(image), "--wait-for-break"]
    if image.suffix == ".dll":
        command.insert(0, shutil.which("dotnet") or "dotnet")
    with subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NEW_PROCESS_GROUP) as probe:
        try:
            if probe.stdout.readline().strip() != b"Waiting for break" or probe.poll() is not None:
                raise RuntimeError("The probe did not register its handler")
            if probe.pid <= 0 or console_members() != {os.getpid(), probe.pid}:
                raise RuntimeError("Unexpected console membership")
            probe.send_signal(signal.CTRL_BREAK_EVENT)
            out, err = probe.communicate(timeout=15)
            if probe.returncode or out.strip() != b"Control break handled" or err:
                raise RuntimeError((probe.returncode, out, err))
        finally:
            if probe.poll() is None:
                probe.kill()


def main():
    if os.name != "nt" or len(sys.argv) not in (2, 3):
        raise SystemExit("Run on Windows with a path to ConsoleRouting.exe or ConsoleRouting.dll")
    image = Path(sys.argv[1]).resolve(strict=True)
    if image.name not in ("ConsoleRouting.exe", "ConsoleRouting.dll"):
        raise SystemExit("Expected a ConsoleRouting probe")
    if sys.argv[2:] == ["--private"]:
        exercise(image)
        return
    if len(sys.argv) != 2:
        raise SystemExit("Unexpected argument")
    info = subprocess.STARTUPINFO()
    info.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    info.wShowWindow = subprocess.SW_HIDE
    subprocess.run([sys.executable, "-I", "-B", str(Path(__file__).resolve()), str(image), "--private"],
                   creationflags=subprocess.CREATE_NEW_CONSOLE, startupinfo=info, stdin=subprocess.DEVNULL,
                   stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True, timeout=30)
    print("PASS Console.CancelKeyPress", image.name)


if __name__ == "__main__":
    main()
