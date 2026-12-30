#!/usr/bin/env python3
"""Compare Linux x64 CoreCLR, NativeAOT and WindAOT on one captured IL input per probe."""
import argparse
import csv
import hashlib
import itertools
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import tempfile
import time
import uuid
import zipfile


ROOT = Path(__file__).resolve().parent
CASES = ("RuntimePlatform", "UnalignedVariants", "BitCastContracts", "Utf8Words", "LoadMessages", "StringComparers", "HashSeeds", "ProcessEnvironment",
         "MappedOpenExisting", "MappedFilePortable", "StreamApm", "AsyncFiles", "RuntimeAsyncAwaiters", "UnixWaitHandles", "UnixConsole",
         "UnixLibrary", "UnixProcess", "ProcessTimes", "UnixSockets", "UnixLinks", "FileWatch")


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def run(directory, stage, command, timeout=600):
    with (directory / (stage + ".log")).open("xb") as log:
        result = subprocess.run(command, cwd=directory, stdout=log, stderr=subprocess.STDOUT,
                                stdin=subprocess.DEVNULL, timeout=timeout)
        require(result.returncode == 0, f"{stage} exited {result.returncode}, see {log.name}")


def check_run(directory, name, command, expected=None, env=None, *, silent=False):
    result = subprocess.run(command, cwd=directory, capture_output=True, input=b"", timeout=30, env=env)
    (directory / (name + ".out")).write_bytes(result.stdout)
    (directory / (name + ".err")).write_bytes(result.stderr)
    require(result.returncode == 0 and bool(result.stdout) != silent and not result.stderr,
            f"{name} exit {result.returncode}, inspect {directory}")
    require(expected is None or result.stdout == expected, f"Output mismatch in {directory}/{name}.out")
    return result.stdout


def check_process_exit(directory, modes):
    # The thread that invokes ProcessExit and the effect of changing ExitCode
    # differ between CoreCLR and NativeAOT. Use the native oracle for both.
    for mode in ("return", "change", "exit", "exit-change", "worker", "thread-info", "worker-info", "nested"):
        expected = None
        for engine in ("NativeAOT", "WindAOT"):
            p = subprocess.run([*modes[engine], mode], cwd=directory, capture_output=True,
                               input=b"", timeout=20)
            (directory / f"{engine}-{mode}.out").write_bytes(p.stdout)
            (directory / f"{engine}-{mode}.err").write_bytes(p.stderr)
            require(p.returncode > 0 and p.stdout and not p.stderr,
                    f"Unexpected {engine} exit for {mode} in {directory}")
            result = (p.returncode, p.stdout)
            require(expected is None or result == expected,
                    f"Exit code or notification mismatch for {mode} in {directory}")
            expected = result


def check_archive(directory, command, expected):
    # A round trip through one implementation can hide a shared byte-order bug.
    path = directory / "interop.zip"
    check_run(directory, "WindAOT-archive", [*command, path], expected)
    with zipfile.ZipFile(path) as archive:
        folder = "中文 目录/"
        entries = {"keep.bin"} | {folder + name for name in
                                  ("空/", "说明.txt", "新增.txt", "reference.br", "encoded.br")}
        require(sorted(archive.namelist()) == sorted(entries), f"Unexpected entries in {path}")
        require(archive.testzip() is None, f"Invalid ZIP data or CRC in {path}")
        require(archive.read("keep.bin") == bytes((i * 17 + i // 251) & 255 for i in range(131089)),
                f"Incorrect DEFLATE content in {path}")


def named_waits(directory, modes):
    for (owner, host), (guest, client) in itertools.product(modes.items(), repeat=2):
        pair = directory / (owner + "-" + guest)
        pair.mkdir()
        name = "WindAOT-" + uuid.uuid4().hex
        with subprocess.Popen([*host, name, "marker"], cwd=pair, stdin=subprocess.DEVNULL,
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE) as child:
            try:
                until = time.monotonic() + 8
                while not (pair / "marker.ready").is_file():
                    require(child.poll() is None and time.monotonic() < until, f"Owner not ready in {pair}")
                    time.sleep(0.02)
                check_run(pair, "contender", [*client, name, "contender"], b"contended\n")
            finally:
                (pair / "marker.release").touch()
                try:
                    out, err = child.communicate(timeout=8)
                except subprocess.TimeoutExpired:
                    child.kill()
                    child.wait()
                    raise
                (pair / "owner.out").write_bytes(out)
                (pair / "owner.err").write_bytes(err)
            require((child.returncode, out, err) == (0, b"named mutex passed\n", b""), f"Owner failed in {pair}")
        check_run(pair, "reuse", [*client, name], b"named mutex passed\n")


CONFIG_ASPNET = {"Microsoft.Extensions." + suffix for suffix in (
    "Configuration", "Configuration.FileExtensions", "Configuration.Json",
    "FileProviders.Physical", "FileSystemGlobbing")}
CONFIG_NETCORE = {"Microsoft.Extensions." + suffix for suffix in (
    "Configuration.Abstractions", "FileProviders.Abstractions", "Primitives")}
DI = {"Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.DependencyInjection.Abstractions"}
PROBE_REFERENCES = {
    "MarshalDirectives": {"Disabled"},
    "MethodVersions": {"MethodClient", "MethodContracts"},
    "DependencyAssets": {"RuntimeProvider"},
    "ConstructorAttributes": {"System.ConstructorProbe.Tests"},
    "ConfigReload": CONFIG_ASPNET | CONFIG_NETCORE,
    "ServiceActivation": DI,
    "ServiceRequests": DI,
    "ServiceProjection": DI,
    "ServiceConstructors": DI,
    "ServiceSlices": DI,
    "ServiceReceivers": DI,
    "ParameterLookup": {"Microsoft.Extensions.DependencyInjection.Abstractions"},
    "ParameterOverrides": {"ParameterSource"},
    "MiddlewareDispatch": DI | {
        "Microsoft.AspNetCore.Connections.Abstractions", "Microsoft.AspNetCore.Http.Abstractions",
        "Microsoft.AspNetCore.Http.Extensions", "Microsoft.AspNetCore.Http.Features",
        "Microsoft.AspNetCore.Http", "Microsoft.AspNetCore.WebUtilities", "Microsoft.Extensions.Features",
        "Microsoft.Extensions.FileProviders.Abstractions", "Microsoft.Extensions.Logging.Abstractions",
        "Microsoft.Extensions.ObjectPool", "Microsoft.Extensions.Options", "Microsoft.Extensions.Primitives",
        "Microsoft.Net.Http.Headers"},
}
SERVICE_CONSTRUCTORS = {
    "ServiceActivation": {
        "Log`1[Blue]", "Log`1[Green]", "Writer`1[Blue]", "Pair`2[Red,Blue]", "Report`1[Lifetime]",
        "Report`1[Host]", "Part`1[Lifetime]", "Part`1[Host]", "Tree`1[Red]", "Leaf`1[Red]", "Tag`1[Blue]",
        "Topic`1[Red]", "Lease`1[Green]", "Leaf`1[Created]", "Leaf`1[Product]", "Leaf`1[Resolved]",
        "Leaf`1[Forwarded]", "Leaf`1[TypedProduct]", "Leaf`1[Selected]", "Leaf`1[Aliased]",
        "Leaf`1[Through]", "AliasService`1[Blue]", "AnotherService`1[Red]", "KeyedService`1[Green]",
        "SelfService`1[Red]"},
    "ServiceProjection": {f"Item`1[{argument}]" for argument in (
        "Named", "Inherited", "TruePath", "FalsePath", "First", "Second", "Reversed", "MixedCase", "Specific",
        "Exact", "Generic", "Local", "Hidden", "Lifted", "Ordinal", "Folded", "Nested")},
    "ServiceConstructors": {f"Leaf`1[{arg}]" for arg in (
        "Factory", "Delayed", "First", "Loop", "Cached", "Chosen", "Secret")},
    "ServiceRequests": {
        "Consumer`1[First]", "Item`1[First]", "Other`1[Second]", "Tag`1[Third]",
        "Item`1[Fourth]", "Tag`1[Fifth]", "Item`1[Sixth]", "Item`1[Seventh]",
        "Tag`1[Eighth]", "Item`1[Ninth]", "Item`1[Tenth]", "Tag`1[Eleventh]"},
    "MiddlewareDispatch": {
        "Leaf`1[GenericPath]", "Leaf`1[Constructor]", "KeyedLeaf`1[TypePath]",
        "Leaf`1[InterfaceDependency]", "Leaf`1[RegisteredDependency]"},
    "ServiceSlices": {"Color`1[Back]", "Color`1[Poster]", "Shade`1[Ink]", "Color`1[Red]", "Color`1[Blue]"},
    "ServiceReceivers": {"Color`1[Hot]", "Color`1[Late]"},
}


def check_activation(name, project):
    def rows(table):
        with (project / "generated" / "closure" / table).open(encoding="utf-8-sig", newline="") as data:
            yield from csv.DictReader(data, delimiter="\t")

    if name == "ConvertDispatch":
        owners = {r["id"] for r in rows("types.tsv") if r["definition"] == "System.Convert"}
        bodies = [r["name"] for r in rows("methods.tsv")
                  if r["owner"] in owners and r["body"] == r["hasIL"] == "1"]
        require(bodies.count("ChangeType") >= 4
                and {"GetTypeCode", "DefaultToType", "ToInt32", "ToUInt64", "ToDecimal", "ToDateTime"}.issubset(bodies),
                f"Missing CoreLib Convert overloads: {bodies}")
        return

    if name == "DeclaredOverrides":
        owners = {r["id"]: r["owner"].removeprefix("[DeclaredOverrides]") for r in rows("types.tsv")
                  if r["owner"].startswith("[DeclaredOverrides]")}
        selected = [(owners[r["owner"]], r["name"]) for r in rows("members.tsv")
                    if r["kind"] == "method" and r["owner"] in owners and r["name"] in ("Read", "Echo")]
        require(sorted(selected) == sorted(itertools.product(("Scope", "Middle", "Last"), ("Read", "Echo"))),
                f"Expected both override chains to stop at their new slots: {selected}")
        return

    if name == "DependencyMethods":
        # GetMethods must expose the selected generic definition even though
        # it cannot be invoked until closed. Match overloads by signature.
        targets = {(r["module"], r["token"]): (r["name"], r["signature"]) for r in rows("definitions.tsv")
                   if r["kind"] == "method" and r["definition"] == "Operations"}
        visible = [(*targets[r["module"], r["token"]], r["invoke"]) for r in rows("members.tsv")
                   if r["kind"] == "method" and (r["module"], r["token"]) in targets]
        integer = "[System.Private.CoreLib]System.Int32"
        require(sorted(visible) == [("Fold", "!!0(!!0)", "0"), ("Select", f"{integer}({integer})", "1")],
                f"Unexpected methods selected by DynamicDependency: {visible}")
        return

    if name == "TypeNameFlow":
        prefix = f"[{name}]"
        concrete = {"FieldItem", "PropertyItem", "LiteralItem", "Items+Box`1[Items+Red]", "Items+Box`1[Items+Blue]"}
        owners = {r["id"]: r["owner"].replace(prefix, "") for r in rows("types.tsv")
                  if r["owner"].startswith(prefix)}
        constructors = [r for r in rows("members.tsv") if r["kind"] == "constructor" and r["owner"] in owners]
        invoked = [owners[r["owner"]] for r in constructors if r["invoke"] == "1"]
        require("Unrelated" in owners.values() and sorted(invoked) == sorted(concrete),
                f"Unexpected constructors selected by string annotations: {invoked}")
        # Verify ILDiet as well as the C++ reflection tables, without assuming
        # stable metadata tokens across SDKs or after rewriting the assembly.
        actions = {r["outputToken"]: r["action"] for r in rows("tokens.tsv")
                   if r["assembly"] == name and r["kind"] == "MethodDef"}
        boxes = [r for r in constructors if owners[r["owner"]].startswith("Items+Box`1[")]
        require(len(boxes) == 4 and all(actions[r["token"]] == ("kept" if r["invoke"] == "1" else "stub")
                                        for r in boxes), "Unexpected ILDiet constructor retention")
        return

    if name == "ParameterLookup":
        owners = {row["id"]: row["definition"] for row in rows("types.tsv")}
        names = {owners[row["owner"]] for row in rows("methods.tsv")
                 if row["name"] == ".ctor" and row["reachable"] == "1"}
        expected = {"TextKeyAttribute", "BoxedKeyAttribute",
                    "Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute"}
        unexpected = {"ReturnKeyAttribute", "HiddenKeyAttribute", "UnrelatedAttribute"}
        require(expected <= names and not names & unexpected,
                f"Attribute constructors missing {sorted(expected - names)}, extra {sorted(names & unexpected)}")
        return

    # Reject unused arguments that were merely mentioned by typeof, passed as
    # a key, or used in a public method that the binder never invokes.
    expected = SERVICE_CONSTRUCTORS[name]
    definitions = {owner.split("[", 1)[0] for owner in expected}
    owners = {}
    constructed = set()
    for row in rows("types.tsv"):
        if row["definition"] not in definitions or not row["owner"].startswith(f"[{name}]"):
            continue
        owners[row["id"]] = row["owner"].replace(f"[{name}]", "")
        if row["constructed"] == "1":
            constructed.add(owners[row["id"]])
    invoked = {owners[r["owner"]] for r in rows("members.tsv")
               if r["owner"] in owners and r["kind"] == "constructor" and r["invoke"] == "1"}
    checks = {"constructed": constructed, "invokable": invoked}
    controls = {
        "ServiceActivation": {"Leaf`1[Cold]", "Tag`1[Cold]", "Pair`2[Blue,Red]"},
        "ServiceRequests": {"Item`1[Shadowed]", "Item`1[Cold]", "Item`1[Unused]"},
        "ServiceProjection": {"Item`1[Cold]", "Item`1[Ignored]"},
        "ServiceConstructors": {"Leaf`1[Cold]", "Leaf`1[Ignored]", "Leaf`1[Unused]"},
        "MiddlewareDispatch": {"Leaf`1[NeverUsed]", "Leaf`1[Unrelated]", "Leaf`1[UnusedDependency]"},
        "ServiceSlices": {"Color`1[Supplied]", "Color`1[Unselected]", "Color`1[StaticOnly]", "Color`1[NotPublic]"},
        "ServiceReceivers": {"Color`1[Cold]", "Color`1[ManualInput]"},
    }
    if name == "ServiceReceivers":
        receiver_types = {row["id"]: row["definition"] for row in rows("types.tsv")}
        targets = {receiver_types[row["receiver"]] for row in rows("dispatch.tsv") if row["kind"] == "interface"}
        require({"Reader", "ManualReader", "Silent", "SilentReader", "Other"} <= targets, "Missing interface dispatch controls")
    if name in controls:
        missing = controls[name] - set(owners.values())
        require(not missing, f"{name} missing metadata controls {sorted(missing)}")
    if name in ("ServiceProjection", "ServiceConstructors"):
        # All selected arguments are reference types. Their shared body is
        # reachable too, but does not identify another concrete service.
        ctors = [r for r in rows("methods.tsv")
                 if r["owner"] in owners and r["name"] == ".ctor" and r["reachable"] == "1"]
        concrete = [r for r in ctors if r["canonical"] == "0"]
        bodies = [r for r in ctors if r["canonical"] == "1"]
        checks["reachable"] = {owners[r["owner"]] for r in concrete}
        require(len(bodies) == 1 and bodies[0]["body"] == "1"
                and all(r["sharedImpl"] == bodies[0]["id"] and r["body"] == "0" for r in concrete),
                "Expected one shared implementation for the selected service constructors")
    for label, actual in checks.items():
        require(actual == expected,
                f"{name} {label} missing {sorted(expected - actual)}, extra {sorted(actual - expected)}")


def probe_references(app):
    # Capture both package and framework implementations from ILC, including
    # Microsoft.Extensions libraries supplied by NETCore.App.
    names = PROBE_REFERENCES.get(app.stem)
    if not names:
        return {}
    refs = {}
    for arg in (app.parent / "ilc.rsp").read_text(encoding="utf-8-sig").splitlines():
        arg = arg.strip('"')
        if not arg.startswith("-r:"):
            continue
        source = Path(arg[3:].strip('"'))
        if source.suffix != ".dll" or source.stem not in names:
            continue
        require(source.is_absolute() and source.stem not in refs, f"Ambiguous ILC reference {source}")
        refs[source.stem] = digest(source)
        shutil.copyfile(source, app.parent / source.name)
    require(refs.keys() == names, f"Missing ILC references: {sorted(names - refs.keys())}")
    return refs


def isolated_coreclr(directory, app, version, expected, *args, label="CoreCLR"):
    # CoreCLR prefers shared ReadyToRun images over same-version local IL.
    # Use an isolated host for the oracle and verify the actual bindings.
    source = Path(shutil.which("dotnet")).resolve().parent
    shared = Path("shared/Microsoft.NETCore.App") / version

    def copy_runtime(path, destination):
        file = Path(path)
        if file.suffix == ".dll" and file.stem in expected:
            file = app.parent / file.name
        return shutil.copy2(file, destination)

    with tempfile.TemporaryDirectory(dir=directory) as tmp:
        host = Path(tmp)
        shutil.copy2(source / "dotnet", host / "dotnet")
        shutil.copytree(source / "host/fxr", host / "host/fxr")
        shutil.copytree(source / shared, host / shared, copy_function=copy_runtime)
        trace = directory / (label + ".host.log")
        env = dict(os.environ, DOTNET_ROOT=tmp, DOTNET_HOST_TRACE="1", DOTNET_HOST_TRACE_VERBOSITY="4",
                   DOTNET_HOST_TRACEFILE=str(trace))
        output = check_run(directory, label, [host / "dotnet", app, *args], env=env)
        prefix = "Property TRUSTED_PLATFORM_ASSEMBLIES = "
        paths = next((s[len(prefix):] for s in trace.read_text().splitlines() if s.startswith(prefix)), "")
        bound = {p.stem: digest(p) for p in map(Path, paths.split(":")) if p.stem in expected}
        require(bound == expected, f"CoreCLR did not bind {app.stem} to the captured ILC inputs")
        return output


def capture(directory, name, version, jobs):
    target = ROOT / "NativeWorkload" / "CaptureInput.targets"
    inputs = directory / "captured"
    run(directory, "publish", [
        "dotnet", "publish", ROOT / name / (name + ".csproj"), "-r", "linux-x64", "-c", "Release",
        "--disable-build-servers", "-m:1", "-nr:false", "-p:PublishAot=true", "-p:UseSharedCompilation=false",
        "-p:DebugType=None", "-p:DebugSymbols=false", "-p:NuGetAudit=false", f"-p:RuntimeFrameworkVersion={version}",
        f"-p:CustomAfterMicrosoftCommonTargets={target}", f"-p:WindJobs={jobs}", f"-p:WindCapture={inputs}",
        "--artifacts-path", directory / "build", "-o", directory / "official"])
    dll = inputs / (name + ".dll")
    original = Path((inputs / "input.txt").read_text(encoding="utf-8-sig").strip())
    response = (inputs / "ilc.rsp").read_text(encoding="utf-8-sig")
    require(original.resolve().is_relative_to(directory) and original.name == dll.name
            and str(original) in [line.strip('"') for line in response.splitlines()]
            and digest(original) == digest(dll), f"ILC input mismatch in {inputs}")
    config = {"runtimeOptions": {"tfm": "net11.0", "framework": {"name": "Microsoft.NETCore.App", "version": version}}}
    dll.with_suffix(".runtimeconfig.json").write_text(json.dumps(config), encoding="utf-8")
    return dll


def probe(options, name, version, runtime):
    print("Checking", name, flush=True)
    directory = options.out / name
    directory.mkdir()
    app = capture(directory, name, version, options.jobs)
    before = digest(app)
    refs = probe_references(app)
    export_input = app
    if name == "DependencyAssets":
        # ILC uses a self-contained SDK manifest. Give that manifest to the exporter,
        # keeping its runtime pack separate from our framework-dependent CoreCLR host.
        manifests = list((directory / "build/bin" / name).glob("*/DependencyAssets.deps.json"))
        require(len(manifests) == 1, "Expected the application dependency manifest")
        export_input = directory / "deployment" / app.name
        export_input.parent.mkdir()
        for source in (app, app.with_suffix(".runtimeconfig.json"), app.parent / "RuntimeProvider.dll", manifests[0]):
            shutil.copyfile(source, export_input.parent / source.name)
    expected = {name: before, **refs}
    official = directory / "official" / name
    project = directory / "project"
    tool = ["dotnet", options.tool] if options.tool.suffix == ".dll" else [options.tool]
    export = [*tool, export_input, "--platform", "linux", "--target", "x64", "--jobs", str(options.jobs), "-o", project]
    if options.portable_http:
        export.append("--portable-http")
    check_closure = name in SERVICE_CONSTRUCTORS or name in ("ParameterLookup", "TypeNameFlow", "DependencyMethods", "DeclaredOverrides", "ConvertDispatch")
    if check_closure:
        export.append("--closure")
    run(directory, "export", export)
    manifest = json.loads((project / "windaot.json").read_text(encoding="utf-8"))
    if name in ("HttpCallback", "UnixHttpCallback", "HttpLoopback"):
        require(manifest["httpTransport"] == ("portable" if options.portable_http else "framework"),
                f"Unexpected HTTP transport in {project}")
    require(manifest["app"] == name and manifest["platform"] == "linux" and manifest["target"] == "x64"
            and manifest["standard"] == "c++11" and manifest["ilDiet"] and not manifest["interpreter"]
            and manifest["framework"] == version and len(manifest["assemblies"]) == len(expected)
            and {a["Name"]: a["Sha256"].lower() for a in manifest["assemblies"]} == expected,
            f"Unexpected export at {project}")
    if check_closure:
        check_activation(name, project)
    if name in ("UnixDateData", "LinuxCalendars"):
        imports = (project / "generated/linux-pal-imports.txt").read_text().splitlines()
        require({"GlobalizationNative_LoadICU", "GlobalizationNative_EnumCalendarInfo",
                 "GlobalizationNative_GetCalendars"}.issubset(imports), "Missing Unix calendar imports")
    if name == "DateChangeReach":
        code = (project / "generated/generated.cpp").read_text(encoding="utf-8")
        require("dn2cpp_date_to_string =" in code and "dn2cpp_set_format_provider_dispatch(" in code,
                "ChangeType lost its date formatter or format provider slot")
    build = directory / "native"
    flags = ["-DCMAKE_BUILD_TYPE=Release", "-DDN2CPP_PORTABLE_WIDE=ON", "-DCMAKE_CXX_FLAGS=-pedantic-errors"]
    if options.openssl_pal:
        flags.append(f"-DDN2CPP_OPENSSL_PAL:FILEPATH={options.openssl_pal}")
    if runtime:
        flags.append(f"-DDN2CPP_RUNTIME_EXPORT={runtime}")
    run(directory, "configure", ["cmake", "-S", project, "-B", build, "-G", "Ninja", *flags])
    run(directory, "compile", ["cmake", "--build", build, "--target", "app", "--parallel", str(options.jobs)])
    image = build / "bin" / name
    run(directory, "dynamic", ["readelf", "-d", image])
    dependencies = (directory / "dynamic.log").read_text(encoding="utf-8")
    require(not re.search(r"lib(?:coreclr|hostfxr|hostpolicy|System\.)", dependencies), "Unexpected .NET runtime import")
    modes = {"CoreCLR": ["dotnet", app], "NativeAOT": [official], "WindAOT": [image]}
    if name == "UnixConsole":
        for i in range(options.repeat):
            run(directory, f"term-{i}", [sys.executable, "-I", "-B", ROOT / name / "check.py",
                                          app, project, image, official], timeout=120)
    elif name == "UnixProcess":
        for i in range(options.repeat):
            run(directory, f"pipes-{i}", [sys.executable, "-I", "-B", ROOT / name / "check.py",
                                           app, official, image], timeout=120)
    else:
        env = None
        library = {"StringArrayMarshalling": "array_text", "ThreadCallbacks": "ThreadProbe",
                   "NativeUnionMarshalling": "native_union"}.get(name)
        if library:
            run(directory, "native-helper", [os.environ.get("CXX", "c++"), "-std=c++11", "-pedantic-errors",
                                              "-shared", "-fPIC", "-pthread", ROOT / name / (library + ".cpp"),
                                              "-o", directory / ("lib" + library + ".so")])
            env = dict(os.environ, LD_LIBRARY_PATH=os.pathsep.join(
                filter(None, [str(directory), os.environ.get("LD_LIBRARY_PATH")])))
        if name == "ThreadCallbacks":
            # Compare callback completion independently of the default probe's
            # additional checks for the thread state of a detached native thread.
            for command in modes.values():
                command.append("--promises")
        if name == "DependencyMethods":
            for command in modes.values():
                command.append("Operations")
        if name == "NameVisibility":
            for command in modes.values():
                command.extend(["TokenOnly", "TokenOnly, NameVisibility", "TokenOnly, WrongAssembly",
                                "ByLiteral", "Parent", "Parent+Nested", "Child", "Base", "Box`1",
                                "Box`1[[Argument, NameVisibility]], NameVisibility", "Argument", "ByDependency", "Program"])
        # Printing a success message would retain additional formatting methods.
        silent = name == "DateChangeReach"
        reference = (isolated_coreclr(directory, app, version, expected) if refs
                     else check_run(directory, "CoreCLR", modes["CoreCLR"], env=env, silent=silent))
        if name == "DeclaredOverrides":
            # With only DeclaredOnly queries, NativeAOT 11 may omit ancestor
            # metadata. Record its answer, then require the full CoreCLR chain.
            native = check_run(directory, "NativeAOT", modes["NativeAOT"]).splitlines()
            require(reference == b"Scope\nScope\nScope\nTrue\nTrue\nTrue\nFalse\n",
                    "Unexpected override baseline")
            require(len(native) == 7 and native[0] == native[1]
                    and set(native[:3]) <= {b"Last", b"Middle", b"Scope"}
                    and native[3:5] == [b"True", b"True"] and native[6] == b"False",
                    "Unexpected native override shape")
        else:
            check_run(directory, "NativeAOT", modes["NativeAOT"], reference, env=env, silent=silent)
        for i in range(options.repeat):
            check_run(directory, f"WindAOT-{i}", modes["WindAOT"], reference, env=env, silent=silent)
        if name == "NameVisibility":
            # CoreCLR can resolve all four definitions. In a native image,
            # executing a static method alone need not expose its owner by name.
            extra = ["Called", "Dead", "PublicDead", "Unreached"]
            full = check_run(directory, "CoreCLR-names", [*modes["CoreCLR"], *extra])
            trimmed = check_run(directory, "NativeAOT-names", [*modes["NativeAOT"], *extra])
            require(full != trimmed and all((n + " missing").encode() in trimmed.splitlines() for n in extra),
                    "Expected the native compiler to omit unrequested names")
            check_run(directory, "WindAOT-names", [*modes["WindAOT"], *extra], trimmed)
        elif name == "ServiceReceivers":
            other = isolated_coreclr(directory, app, version, expected, "reverse", label="CoreCLR-reverse")
            require(other != reference, "Reversing service registrations must change the selected implementation")
            for engine in ("NativeAOT", "WindAOT"):
                check_run(directory, engine + "-reverse", [*modes[engine], "reverse"], other)
        elif name == "UnixWaitHandles":
            named_waits(directory, modes)
        elif name == "ProcessExitEvents":
            check_process_exit(directory, modes)
        elif name == "HttpLoopback" and options.portable_http:
            check_run(directory, "WindAOT-portable", [image, "--portable-contract"],
                      b"stream callbacks rejected before connecting\n", env)
        elif name == "ArchiveFiles":
            check_archive(directory, modes["WindAOT"], reference)
        elif name == "ParameterOverrides":
            # CoreCLR may run constructors before rejecting a hidden or local
            # attribute. NativeAOT filters metadata first, including IsDefined.
            for mode in ("counts", "fault"):
                check_run(directory, "CoreCLR-" + mode, [*modes["CoreCLR"], "--" + mode])
                native = check_run(directory, "NativeAOT-" + mode, [*modes["NativeAOT"], "--" + mode])
                check_run(directory, "WindAOT-" + mode, [*modes["WindAOT"], "--" + mode], native)
        elif name == "RoundDigits":
            messages = check_run(directory, "CoreCLR-messages", [*modes["CoreCLR"], "--messages"])
            for engine in ("NativeAOT", "WindAOT"):
                check_run(directory, engine + "-messages", [*modes[engine], "--messages"], messages)
        elif name == "LoadMessages":
            # The CoreCLR loader uses platform-specific HRESULT descriptions.
            # Require the native toolchains to agree on the full message text.
            native = check_run(directory, "NativeAOT-messages", [*modes["NativeAOT"], "--messages"])
            check_run(directory, "WindAOT-messages", [*modes["WindAOT"], "--messages"], native)
        elif name == "NativeUnionMarshalling":
            # NativeAOT and CoreCLR differ on CharSet.Auto and overlapping
            # nested writes. Record both, then require NativeAOT's layout.
            check_run(directory, "CoreCLR-layout", [*modes["CoreCLR"], "--layout-details"], env=env)
            native = check_run(directory, "NativeAOT-layout", [*modes["NativeAOT"], "--layout-details"], env=env)
            check_run(directory, "WindAOT-layout", [*modes["WindAOT"], "--layout-details"], native, env)
        elif name == "FieldHandles":
            # NativeAOT 11.0.1 dereferences a null handle before validating
            # it. Compare the exception contracts separately with CoreCLR.
            invalid = check_run(directory, "CoreCLR-invalid", [*modes["CoreCLR"], "--invalid"])
            check_run(directory, "WindAOT-invalid", [*modes["WindAOT"], "--invalid"], invalid)
        elif name == "ThreadCallbacks":
            # Running this mode under CoreCLR or NativeAOT would block forever.
            empty = subprocess.run([image, "--empty"], cwd=directory, env=env, capture_output=True,
                                   input=b"", timeout=30)
            (directory / "WindAOT-empty.out").write_bytes(empty.stdout)
            (directory / "WindAOT-empty.err").write_bytes(empty.stderr)
            require(empty.returncode == 0 and empty.stdout.strip() == b"empty waits detected"
                    and empty.stderr.count(b"dn2cpp: async: deadlock") == 9,
                    f"Unexpected empty-wait diagnostics in {directory}")
    require(all(digest(app.parent / (key + ".dll")) == value for key, value in expected.items()),
            f"Input changed for {name}")
    print("PASS", name, before, flush=True)
    return runtime or build / "dn2cpp-targets.cmake", {
        "name": name, "tool": manifest["version"], "input": before, "ilcResponse": digest(app.parent / "ilc.rsp"),
        "official": digest(official), "image": digest(image), "manifest": digest(project / "SHA256SUMS"),
        **({"references": refs} if refs else {})}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--runtime-export", type=Path, help="Matching Release runtime from the same tool")
    parser.add_argument("--openssl-pal", type=Path, help="SDK OpenSSL PAL archive for the target (required by UnixCrypto)")
    parser.add_argument("--jobs", default=2, type=int, choices=range(1, 17))
    parser.add_argument("--portable-http", action="store_true", help="Exercise the bundled HTTP transport")
    parser.add_argument("--repeat", default=3, type=int, choices=range(1, 65))
    parser.add_argument("--cases", nargs="+", choices=(
        *CASES, "Accessors", "ArchiveFiles", "AsyncWaits", "CallableEnvironment", "CancellationEvents", "CancellationDisposeAsync", "ConstructorFlow",
        *PROBE_REFERENCES, "ExpressionOperators", "ExpressionMembers", "PropertyExpressions", "TypeNameFlow", "DependencyMethods", "NameVisibility",
        "FieldHandles", "MethodLookupBinder", "DeclaredOverrides", "RegistrationInterfaces", "SharedTypeQueries", "SocketEvents",
        "StringArrayMarshalling", "NativeUnionMarshalling", "NativeBitWidths", "TaskContracts", "DelayDispatch",
        "AwaitInlining", "BlockingPool", "ThreadIds", "ThreadCallbacks", "TypeGuids", "RoundDigits", "FloatBoundaries",
        "UnixCrypto", "UnixDateData", "LinuxCalendars", "CalendarFormats", "DateConversions", "DateChangeReach",
        "ConvertObject", "ConvertDispatch", "ValueTaskContexts", "ValueTaskEquality", "ParallelBatch", "SharedAsync", "ProcessExitEvents",
        "HttpCallback", "UnixHttpCallback", "HttpLoopback", "VectorMasks", "VectorConversions", "X64LaneBits"), default=CASES)
    options = parser.parse_args()
    if options.portable_http and {"UnixHttpCallback", "HttpCallback"}.intersection(options.cases):
        parser.error("Managed HTTP callbacks require framework HTTP. Use --cases HttpLoopback for portable HTTP.")
    require(sys.platform == "linux" and platform.machine() == "x86_64", "Run on x64 Linux")
    require(len(set(options.cases)) == len(options.cases), "Duplicate case")
    if "UnixCrypto" in options.cases and not options.openssl_pal:
        parser.error("UnixCrypto requires --openssl-pal from the matching Linux x64 NativeAOT pack")
    if options.openssl_pal:
        options.openssl_pal = options.openssl_pal.resolve(strict=True)
        require(options.openssl_pal.is_file(), "Expected a static archive for --openssl-pal")
        pal_digest = digest(options.openssl_pal)
    versions = re.findall(r"^Microsoft\.NETCore\.App (11\.0\.\d+) ",
                          subprocess.check_output(["dotnet", "--list-runtimes"], text=True), re.M)
    require(versions, "Install the .NET 11 SDK and runtime")
    version = max(versions, key=lambda v: int(v.split(".")[-1]))
    options.tool = options.tool.resolve(strict=True)
    options.out = options.out.resolve()
    options.out.mkdir(parents=True)
    runtime = options.runtime_export.resolve(strict=True) if options.runtime_export else None
    results = []
    for name in options.cases:
        runtime, info = probe(options, name, version, runtime)
        results.append(info)
    report = {"framework": version, "target": "linux-x64", "repeat": options.repeat, "results": results}
    if options.portable_http:
        report["httpTransport"] = "portable"
    if options.openssl_pal:
        require(digest(options.openssl_pal) == pal_digest, "OpenSSL PAL changed during the test")
        report["openSslPalSha256"] = pal_digest
    (options.out / "contracts.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
