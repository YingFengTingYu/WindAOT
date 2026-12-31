#!/usr/bin/env python3
"""Check processor startup overrides and UnixConsole's Darwin terminal behavior."""
import argparse
import fcntl
import os
import re
import select
import signal
import struct
import subprocess
import termios
import time
from pathlib import Path


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def processors(program, simulator):
    command = [str(program.resolve()), "--threads"]
    if simulator:
        command = ["xcrun", "simctl", "spawn", simulator, *command]
    name = ("SIMCTL_CHILD_" if simulator else "") + "DOTNET_PROCESSOR_COUNT"
    env = os.environ.copy()
    env.pop(name, None)
    default = None
    valid = ("1", "2", "0003", "65535")
    for value in (None, *valid, "0", "65536", "-1", "+4", "0xA", "3x", " 5", "0" * 19 + "2"):
        if value is not None:
            env[name] = value
        result = subprocess.run(command, text=True, capture_output=True, env=env, timeout=30)
        match = re.search(r"PASS priority processors=(\d+)", result.stdout)
        require(result.returncode == 0 and match,
                f"{name}={value!r} exited {result.returncode}\n{result.stdout}\n{result.stderr}")
        count = int(match[1])
        if value is None:
            default = count
        expected = int(value) if value in valid else default
        require(count > 0 and count == expected, f"{name}={value!r} returned {count}, expected {expected}")
    print(f"PASS Thread.Priority and processor override (default {default})")


def set_width(fd, width):
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", 24, width, 0, 0))


def terminal_state(fd):
    state = termios.tcgetattr(fd)
    # Darwin sets PENDIN internally when switching back to canonical input.
    state[3] &= ~termios.PENDIN
    return state


def terminal(command, mode):
    master, slave = os.openpty()
    try:
        state = termios.tcgetattr(slave)
        state[3] &= ~(termios.ISIG | termios.ECHO | termios.ECHONL)
        termios.tcsetattr(slave, termios.TCSANOW, state)
        initial = terminal_state(slave)
        set_width(slave, 90)
        # The slave must remain readable after process exit to inspect termios.
        # Keep it out of the child's controlling session and signal only the child.
        child = subprocess.Popen([*command, mode], stdin=slave, stdout=slave, stderr=subprocess.PIPE,
                                 start_new_session=True, env=dict(os.environ, TERM="dumb"))

        def expect(line):
            data = bytearray()
            deadline = time.monotonic() + 10
            while not data.endswith(b"\n") and time.monotonic() < deadline:
                if select.select([master], [], [], 0.1)[0]:
                    data.extend(os.read(master, 1))
                elif child.poll() is not None:
                    break
            require(data in (line + b"\n", line + b"\r\n"), f"{mode} expected {line!r}, got {data!r}")

        try:
            expect(b"ready")
            require(terminal_state(slave)[3] & termios.ISIG, "interrupt processing stayed disabled")
            child.send_signal(signal.SIGINT)
            expect(b"uncanceled" if mode == "allow" else b"removed")
            if mode != "allow":
                set_width(master, 101)
                child.send_signal(signal.SIGWINCH)
                expect(b"resized")
            if mode == "remove":
                child.send_signal(signal.SIGINT)
            _, errors = child.communicate(timeout=8)
            expected = 0 if mode == "cancel" else -signal.SIGINT
            require(child.returncode == expected and not errors, f"{mode} exit={child.returncode}, {errors!r}")
            require(initial == terminal_state(slave), f"{mode} did not restore terminal settings")
        finally:
            if child.poll() is None:
                child.kill()
                child.wait()
            child.stderr.close()
    finally:
        os.close(master)
        os.close(slave)


def console(program):
    command = (["dotnet"] if program.suffix == ".dll" else []) + [str(program.resolve())]
    redirected = subprocess.run([*command, "redirect"], stdin=subprocess.DEVNULL, capture_output=True, timeout=15)
    require(redirected.returncode == 0 and redirected.stdout == b"stdout restored\n"
            and redirected.stderr == b"stderr restored\n", f"redirected streams failed: {redirected}")
    for mode in ("cancel", "remove", "allow"):
        terminal(command, mode)
    print("PASS UnixConsole redirection, signals, window size and terminal restoration")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("apple_pal", type=Path)
    parser.add_argument("--simulator", metavar="UDID", help="Use an already booted iOS simulator")
    parser.add_argument("--console", type=Path, action="append", default=[], help="macOS UnixConsole executable or DLL")
    args = parser.parse_args()
    processors(args.apple_pal, args.simulator)
    for path in args.console:
        console(path)
