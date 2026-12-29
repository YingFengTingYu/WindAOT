#!/usr/bin/env python3
"""Run the unmodified .NET 11 webapiaot template on Windows or Linux x64, offline.

Use an x64 developer shell on Windows. Restore uses the local NuGet cache and
an optional local feed. Only the template's loopback endpoint is contacted.
"""
import argparse
import datetime
import http.client
import json
import os
from pathlib import Path
import platform
import re
import shutil
import signal
import subprocess
import sys
import time

from check_linux import ROOT, digest, require, run


WINDOWS = sys.platform == "win32"
RID = "win-x64" if WINDOWS else "linux-x64"
APP = "MinimalApi"
EXE = APP + (".exe" if WINDOWS else "")
CONTENT = ("appsettings.json", "appsettings.Development.json", APP + ".staticwebassets.endpoints.json")


def save(file, data):
    file.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


def publish(out, version, jobs, feed):
    source, inputs, official = out / APP, out / "captured", out / "official"
    run(out, "template", ["dotnet", "new", "webapiaot", "--name", APP, "--output", source,
                          "--framework", "net11.0", "--no-openapi", "--no-update-check", "--no-restore"])
    template = {p: digest(p) for p in source.rglob("*") if p.is_file()}
    save(out / "template.json", {str(p.relative_to(source)): h for p, h in template.items()})
    flags = []
    if WINDOWS:
        compiler = shutil.which("cl.exe")
        require(compiler, "Run in the Visual Studio x64 developer shell")
        linker = Path(compiler).with_name("link.exe").resolve(strict=True)
        flags = ["-p:IlcUseEnvironmentalTools=true", f"-p:CppLinker={linker}"]
    capture = ROOT / "NativeWorkload" / "CaptureInput.targets"
    run(out, "publish", [
        "dotnet", "publish", source / (APP + ".csproj"), "-r", RID, "-c", "Release", "-o", official,
        "--disable-build-servers", "-m:1", "-nr:false", "-p:UseSharedCompilation=false", "-p:NuGetAudit=false",
        "-p:RestoreDisableParallel=true", f"-p:RestoreSources={feed}", f"-p:RuntimeFrameworkVersion={version}",
        f"-p:CustomAfterMicrosoftCommonTargets={capture}", f"-p:WindCapture={inputs}", f"-p:WindJobs={jobs}",
        *flags], timeout=1200)
    require(all(digest(p) == h for p, h in template.items()), "Template source changed")
    app = inputs / (APP + ".dll")
    core = source / "bin" / "Release" / "net11.0" / RID / app.name
    original = Path((inputs / "input.txt").read_text(encoding="utf-8-sig").strip()).resolve(strict=True)
    rsp = (inputs / "ilc.rsp").read_text(encoding="utf-8-sig").splitlines()
    images = [(source / line.strip('"')).resolve() for line in rsp
              if not line.startswith("-") and line.strip('"').endswith(".dll")]
    require(images == [original] and original.is_relative_to(source) and original.name == app.name
            and digest(original) == digest(app) == digest(core) and "--targetarch:x64" in rsp
            and "--targetos:" + RID.split("-")[0] in rsp and f"--parallelism:{jobs}" in rsp
            and "--feature:System.Globalization.Invariant=true" in rsp
            and "--feature:System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault=false" in rsp,
            "ILC, CoreCLR or target mismatch")
    config = app.with_suffix(".runtimeconfig.json")
    shutil.copyfile(core.with_suffix(".runtimeconfig.json"), config)
    options = json.loads(config.read_bytes())["runtimeOptions"]
    require(options["tfm"] == "net11.0" and options["configProperties"]["System.Globalization.Invariant"]
            and not options["configProperties"]["System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault"],
            "Unexpected template runtime options")
    refs = [Path(line[3:].strip('"')) for line in rsp if line.startswith("-r:")]
    web, = [p.parent for p in refs if p.name == "Microsoft.AspNetCore.Server.Kestrel.Core.dll"]
    assemblies = {p.stem: digest(p) for p in refs if p.parent == web}
    require(all(digest(core.parent / (n + ".dll")) == h for n, h in assemblies.items()),
            "CoreCLR and ILC selected different ASP.NET implementation assemblies")
    require(all(digest(official / n) == digest(source / n) for n in CONTENT[:2]), "Published settings differ")
    return app, core, web, assemblies


def export(options, version, app, web, assemblies, content):
    out, tool = options.out, options.tool
    project, build = out / "project", out / "native"
    command = ["dotnet", tool] if tool.suffix == ".dll" else [tool]
    target = "windows" if WINDOWS else "linux"
    assets = [arg for name in CONTENT for arg in ("--content", out / "official" / name)]
    run(out, "export", [*command, app, "-r", web, "--platform", target, "--target", "x64", "--jobs",
                        str(options.jobs), "--cpp-unit-kib", "4096", "--closure", "-o", project, *assets])
    manifest = json.loads((project / "windaot.json").read_bytes())
    require(manifest["app"] == APP and manifest["platform"] == target and manifest["target"] == "x64"
            and manifest["framework"] == version and manifest["standard"] == "c++11" and manifest["ilDiet"]
            and not manifest["interpreter"] and manifest["invariantGlobalization"]
            and manifest["invariantGlobalizationSource"] == "runtimeconfig"
            and sorted(manifest["content"]) == sorted(CONTENT)
            and all(digest(project / "runfiles" / n) == h for n, h in content.items()), "Unexpected export")
    emitted = {a["Name"]: a["Sha256"].lower() for a in manifest["assemblies"]}
    require(len(emitted) == len(manifest["assemblies"]) and emitted.pop(APP) == digest(app)
            and "Microsoft.AspNetCore.Server.Kestrel.Core" in emitted
            and all(assemblies.get(n) == h for n, h in emitted.items()), "Unexpected application or dependency")
    flags = ["-DCMAKE_BUILD_TYPE=Release"]
    pal = None
    if not WINDOWS:
        # Kestrel brings in the full cryptography surface even for a plain HTTP
        # endpoint. Pick the archive next to the exact CoreLib selected by ILC.
        rsp = (app.parent / "ilc.rsp").read_text(encoding="utf-8-sig").splitlines()
        corelib, = [Path(line[3:].strip('"')).resolve(strict=True) for line in rsp
                    if line.startswith("-r:") and line.rstrip('"').endswith("/System.Private.CoreLib.dll")]
        pal = corelib.with_name("libSystem.Security.Cryptography.Native.OpenSsl.a")
        require(corelib.parent.parent.name == RID and pal.is_file(), f"Missing {RID} NativeAOT PAL at {pal}")
        flags.extend(["-DDN2CPP_PORTABLE_WIDE=ON", "-DCMAKE_CXX_FLAGS=-pedantic-errors",
                      f"-DDN2CPP_OPENSSL_PAL:FILEPATH={pal}"])
    if options.runtime_export:
        flags.append(f"-DDN2CPP_RUNTIME_EXPORT={options.runtime_export.resolve(strict=True)}")
    run(out, "configure", ["cmake", "-S", project, "-B", build, "-G", "Ninja", *flags])
    run(out, "compile", ["cmake", "--build", build, "--target", "app", "--parallel", str(options.jobs)], timeout=1800)
    require(all(digest(build / "bin" / n) == h for n, h in content.items()), "Built content differs")
    return {"version": manifest["version"], "tool": digest(tool), "references": emitted,
            **({"opensslPal": digest(pal)} if pal else {}),
            "manifest": digest(project / "SHA256SUMS")}


def probe(port, out, started, records):
    titles = ("Walk the dog", "Do the dishes", "Do the laundry", "Clean the bathroom", "Clean the car")
    routes = [("/todos", 200), ("/todos/1", 200), ("/todos/2", 200), ("/todos/5", 200),
              ("/todos/99", 404), ("/todos/not-an-id", 400), ("/todos/", 200)]
    todos = None
    for cycle in range(2):
        client = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
        try:
            client.connect()
            client.auto_open = False  # An implicit reconnect must fail the keep-alive test.
            sock = client.sock
            for i, (path, status) in enumerate(routes):
                client.request("GET", path, headers={"Accept": "application/json"})
                with client.getresponse() as response:
                    body = response.read()
                    mime = response.getheader("Content-Type")
                    file = out / f"{cycle}-{i}.body"
                    file.write_bytes(body)
                    records.append({"path": path, "status": response.status, "contentType": mime,
                                    "sha256": digest(file), "cycle": cycle})
                    require(client.sock is sock and response.version == 11 and response.status == status,
                            f"Expected HTTP/1.1 {status} on the same connection: {records[-1]}")
                    if status != 200:
                        require(not body, f"Expected empty response for {path}")
                        continue
                    require(mime and mime.split(";")[0] == "application/json", f"Invalid MIME for {path}")
                    data = json.loads(body)
                    if todos is None:
                        day = datetime.date.fromisoformat(data[1]["dueBy"])
                        require(started <= day <= datetime.date.today(), "Unexpected base date")
                        todos = [dict(id=n, title=title, isComplete=False,
                                      dueBy=None if d is None else str(day + datetime.timedelta(days=d)))
                                 for n, (title, d) in enumerate(zip(titles, [None, 0, 1, None, 2]), 1)]
                    expected = todos if path.rstrip("/") == "/todos" else todos[int(path[-1]) - 1]
                    # Preserve the JSON distinction between false and 0, and between true and 1.
                    require(json.dumps(data, sort_keys=True) == json.dumps(expected, sort_keys=True),
                            f"Wrong JSON for {path}: {body[:512]!r}")
        finally:
            client.close()
    return day.isoformat()


def exercise(out, name, command, content):
    directory = out / name
    directory.mkdir()
    for file in content:
        shutil.copyfile(out / "official" / file, directory / file)
    env = {k: v for k, v in os.environ.items() if k.upper() in {
        "SYSTEMROOT", "WINDIR", "SYSTEMDRIVE", "COMSPEC", "PATH", "TZ", "LANG", "LC_ALL", "LD_LIBRARY_PATH"}}
    env.update(TEMP=str(directory), TMP=str(directory), TMPDIR=str(directory), HOME=str(directory),
               DOTNET_PROCESSOR_COUNT="2", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
    stdout, stderr = directory / "stdout.log", directory / "stderr.log"
    info = {"image": digest(command[-1]), "requests": []}
    started = datetime.date.today()
    with stdout.open("xb") as log, stderr.open("xb") as errors:
        server = subprocess.Popen([*command, "--urls", "http://127.0.0.1:0", "--environment", "Production"],
                                  cwd=directory, env=env, stdin=subprocess.DEVNULL, stdout=log, stderr=errors,
                                  creationflags=subprocess.CREATE_NEW_PROCESS_GROUP if WINDOWS else 0)
    try:
        deadline = time.monotonic() + 45
        while True:
            require(server.poll() is None and time.monotonic() < deadline, f"{name} startup failed, see {directory}")
            urls = re.findall(rb"Now listening on: (\S+)\s", stdout.read_bytes())
            if urls:
                require(len(urls) == 1 and re.fullmatch(rb"http://127\.0\.0\.1:[1-9]\d{0,4}", urls[0]),
                        f"Unexpected listener {urls}")
                info["port"] = int(urls[0].split(b":")[-1])
                require(info["port"] <= 65535, "Invalid port")
                break
            time.sleep(0.05)
        info["day"] = probe(info["port"], directory, started, info["requests"])
        require(server.poll() is None, f"{name} exited before shutdown")
    finally:
        try:
            if server.poll() is None:
                server.send_signal(signal.CTRL_BREAK_EVENT if WINDOWS else signal.SIGTERM)
                server.wait(timeout=15)
        finally:
            if server.poll() is None:
                server.kill()
                server.wait(timeout=10)
            info.update(pid=server.pid, exit=server.returncode, stdout=digest(stdout), stderr=digest(stderr))
            save(directory / "result.json", info)
    output = stdout.read_bytes()
    require(output.count(b"Now listening on:") == 1 and b"Application is shutting down" in output
            and server.returncode == 0 and not stderr.stat().st_size,
            f"{name} did not shut down cleanly, see {directory}")
    require(all(digest(directory / n) == h for n, h in content.items()), f"{name} changed content")
    if name != "CoreCLR":
        oracle = json.loads((out / "CoreCLR" / "result.json").read_bytes())
        # The template computes due dates on startup. Compare bytes only for the same calendar day.
        require(oracle["day"] != info["day"] or oracle["requests"] == info["requests"],
                f"{name} responses differ from CoreCLR")
    print("PASS", name, len(info["requests"]), "requests, graceful exit", flush=True)
    return info["image"]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", required=True, type=Path, help="New output directory")
    parser.add_argument("--source", type=Path, help="Optional local NuGet directory for offline restore")
    parser.add_argument("--jobs", type=int, default=1, choices=range(1, 17))
    modes = parser.add_mutually_exclusive_group(required=True)
    modes.add_argument("--baseline-only", action="store_true", help="Run only CoreCLR and official NativeAOT")
    modes.add_argument("--tool", type=Path, help="Installed WindAOT launcher or managed tool")
    parser.add_argument("--runtime-export", type=Path, help="Matching invariant Release runtime for --tool")
    options = parser.parse_args()
    require(sys.platform in ("win32", "linux") and platform.machine().lower() in ("amd64", "x86_64"),
            "Run on Windows or Linux x64")
    if options.tool:
        options.tool = options.tool.resolve(strict=True)
    elif options.runtime_export:
        parser.error("--runtime-export requires --tool")
    options.out = out = options.out.resolve()
    out.mkdir(parents=True)
    feed = options.source.resolve(strict=True) if options.source else out / "empty-feed"
    if not options.source:
        feed.mkdir()
    require(feed.is_dir(), "Expected a local NuGet feed")
    os.environ.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
                      DOTNET_SKIP_WORKLOAD_INTEGRITY_CHECK="true", DOTNET_NOLOGO="1",
                      DOTNET_GENERATE_ASPNET_CERTIFICATE="false", NUGET_CERT_REVOCATION_MODE="offline")
    run(out, "runtimes", ["dotnet", "--list-runtimes"])
    runtimes = (out / "runtimes.log").read_bytes().decode("utf-8", errors="replace")
    versions = re.findall(r"^Microsoft\.NETCore\.App (11\.0\.\d+) ", runtimes, re.M)
    require(versions, "Install a .NET 11 SDK and runtime")
    version = max(versions, key=lambda v: int(v.split(".")[-1]))
    app, core, web, assemblies = publish(out, version, options.jobs, feed)
    content = {n: digest(out / "official" / n) for n in CONTENT}
    result = {"framework": version, "target": RID, "input": digest(app), "content": content,
              "ilcResponse": digest(app.parent / "ilc.rsp"),
              "runtimeconfig": digest(app.with_suffix(".runtimeconfig.json"))}
    result["CoreCLR"] = exercise(out, "CoreCLR", ["dotnet", core], content)
    result["NativeAOT"] = exercise(out, "NativeAOT", [out / "official" / EXE], content)
    if options.tool:
        result["export"] = export(options, version, app, web, assemblies, content)
        result["WindAOT"] = exercise(out, "WindAOT", [out / "native" / "bin" / EXE], content)
    require(digest(app) == result["input"] == result["CoreCLR"] == digest(core)
            and digest(app.with_suffix(".runtimeconfig.json")) == result["runtimeconfig"]
            and digest(app.parent / "ilc.rsp") == result["ilcResponse"], "Input changed")
    save(out / "result.json", result)
    print("PASS webapiaot", RID, result["input"])


if __name__ == "__main__":
    main()
