#!/usr/bin/env python3
"""Run from the repository root with fresh output directories on Linux.

dotnet build evaluation/UnixConsole -c Release -o out/managed
windaot out/managed/UnixConsole.dll --platform linux --target x64 -o out/project
cmake -S out/project -B out/build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build out/build --target app
python3 evaluation/UnixConsole/check.py out/managed/UnixConsole.dll out/project out/build/bin/UnixConsole
"""
import fcntl
import hashlib
import json
import os
from pathlib import Path
import select
import signal
import struct
import subprocess
import sys
import termios
import time


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def child_session():
    os.setsid()
    fcntl.ioctl(0, termios.TIOCSCTTY, 0)
    signal.signal(signal.SIGINT, signal.SIG_DFL)
    signal.signal(signal.SIGWINCH, signal.SIG_DFL)
    signal.pthread_sigmask(signal.SIG_UNBLOCK, {signal.SIGINT, signal.SIGWINCH})


def resize(fd, columns):
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", 24, columns, 0, 0))


def terminal(command, mode):
    master, slave = os.openpty()
    try:
        attrs = termios.tcgetattr(slave)
        attrs[3] &= ~(termios.ISIG | termios.ECHO | termios.ECHONL)
        attrs[6][termios.VINTR] = b"\x03"
        termios.tcsetattr(slave, termios.TCSANOW, attrs)
        initial = termios.tcgetattr(slave)
        resize(slave, 90)
        child = subprocess.Popen([*command, mode], stdin=slave, stdout=slave, stderr=subprocess.PIPE,
                                 env=dict(os.environ, TERM="dumb"), preexec_fn=child_session)

        def expect(line):
            data = bytearray()
            deadline = time.monotonic() + 10
            while not data.endswith(b"\n") and time.monotonic() < deadline:
                if select.select([master], [], [], 0.1)[0]:
                    data.extend(os.read(master, 1))
                elif child.poll() is not None:
                    break
            if data not in (line + b"\n", line + b"\r\n"):
                error = child.stderr.read() if child.poll() is not None else b""
                raise RuntimeError(f"{mode} expected {line!r}, got {data!r}, exit {child.poll()}, {error!r}")

        def check_owner():
            # Writing VINTR signals the foreground group. Only use our child's private PTY.
            require(child.poll() is None and os.getsid(child.pid) == child.pid
                    and os.tcgetpgrp(master) == child.pid, "Lost private terminal ownership")

        try:
            expect(b"ready")
            require(termios.tcgetattr(slave)[3] & termios.ISIG, "Interrupt processing stayed disabled")
            check_owner()
            os.write(master, b"\x03")
            expect(b"uncanceled" if mode == "allow" else b"removed")
            if mode != "allow":
                check_owner()
                resize(master, 101)
                expect(b"resized")
            if mode == "remove":
                check_owner()
                os.write(master, b"\x03")
            _, errors = child.communicate(timeout=7)
            expected = 0 if mode == "cancel" else -signal.SIGINT
            require(child.returncode == expected and not errors, f"{mode} exit {child.returncode}, {errors!r}")
            require(termios.tcgetattr(slave) == initial, f"{mode} did not restore termios")
        finally:
            if child.poll() is None:
                child.kill()
                child.wait()
            child.stderr.close()
    finally:
        os.close(master)
        os.close(slave)


if __name__ == "__main__":
    if len(sys.argv) not in (4, 5):
        sys.exit(__doc__)
    dll, project, *images = map(Path, sys.argv[1:])
    info = json.loads((project / "windaot.json").read_text(encoding="utf-8"))
    require(info["assemblies"][0]["Sha256"].lower() == hashlib.sha256(dll.read_bytes()).hexdigest(),
            "The exported project uses a different input DLL")
    for command in [["dotnet", str(dll.resolve())], *([str(image.resolve())] for image in images)]:
        result = subprocess.run([*command, "redirect"], input=b"", capture_output=True, timeout=10,
                                start_new_session=True)
        require((result.returncode, result.stdout, result.stderr) ==
                (0, b"stdout restored\n", b"stderr restored\n"), result)
        for mode in ("cancel", "remove", "allow"):
            terminal(command, mode)
        print("PASS", command[0], "redirection, resize, Ctrl+C cancellation/removal/default, terminal restoration")
