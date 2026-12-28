"""Compare a self-launching Linux app on CoreCLR and one or more native implementations.

python3 check.py /path/to/UnixProcess.dll /path/to/native/UnixProcess [...]
"""
import os
import pathlib
import socket
import subprocess
import sys
import tempfile


def run(command, mode):
    with tempfile.TemporaryDirectory(prefix="pipe-test-") as work:
        app = subprocess.run(command, cwd=work, stdin=subprocess.DEVNULL,
                             capture_output=True, timeout=30, check=True)
        if app.stderr:
            raise RuntimeError((mode, app.stderr))
        return app.stdout


def pair(command, mode):
    with tempfile.TemporaryDirectory(prefix="pipe-test-") as work:
        if mode.startswith("fifo"):
            read, write = os.pipe()
        else:
            left, right = socket.socketpair()
            read, write = left.detach(), right.detach()
        try:
            for fd in (read, write):
                os.set_blocking(fd, mode.endswith("-blocking"))
            if mode.endswith(("-read", "-write")):
                op = mode.split("-")[-1]
                if op == "write":
                    try:
                        while True:
                            os.write(write, bytes(4096))
                    except BlockingIOError:
                        pass
                fd = read if op == "read" else write
                app = subprocess.run([*command, "pressure", op, str(fd)], cwd=work,
                                     pass_fds=(fd,), capture_output=True, timeout=10, check=True)
                if app.stderr:
                    raise RuntimeError((mode, app.stderr))
                return app.stdout
            proc = subprocess.Popen([*command, "pair", str(read), str(write)], cwd=work,
                                    pass_fds=(read, write), stdin=subprocess.PIPE,
                                    stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        finally:
            os.close(read)
            os.close(write)
        with proc:
            try:
                output, error = proc.communicate(b"start\n", timeout=30)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.communicate()
                raise
            if proc.returncode or error:
                raise RuntimeError((command, mode, proc.returncode, output, error))
            return output


def main():
    source, *native = [pathlib.Path(arg).resolve(strict=True) for arg in sys.argv[1:]]
    if not native:
        raise SystemExit("Expected a managed DLL followed by at least one native executable")
    modes = [f"{kind}-{case}" for kind in ("fifo", "socket")
             for case in ("blocking", "nonblocking", "read", "write")]
    for mode in ["self", *modes]:
        probe = run if mode == "self" else pair
        expected = probe(["dotnet", source], mode)
        for exe in native:
            actual = probe([exe], mode)
            if expected != actual:
                raise RuntimeError((exe, mode, expected, actual))
        print(mode, expected.decode("utf-8").strip())


if __name__ == "__main__":
    main()
