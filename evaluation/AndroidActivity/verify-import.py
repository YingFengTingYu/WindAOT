"""Exercise the WindAOT Activity CLI against original .NET Android SDK captures."""

import argparse
import copy
import csv
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET


ANDROID = "{http://schemas.android.com/apk/res/android}"
ET.register_namespace("android", ANDROID[1:-1])
ABIS = {"x86_64": "android-x64", "arm64-v8a": "android-arm64", "armeabi-v7a": "android-arm", "x86": "android-x86"}

VARIANTS = r"""
// Build valid, unsigned, test-only variants. Never load or execute the app.
using Mono.Cecil;
using Mono.Cecil.Cil;

void Variant(string name, Action<ModuleDefinition, TypeDefinition, MethodDefinition> change)
{
    using var module = ModuleDefinition.ReadModule(args[0]);
    if (module.Assembly.Name.HasPublicKey || module.Attributes.HasFlag(ModuleAttributes.StrongNameSigned))
        throw new InvalidDataException("Use an unsigned Debug template for the IL tests.");
    var type = module.GetType(args[1]);
    var callback = type.Methods.Single(m => m.Name == "OnCreate");
    change(module, type, callback);
    module.Write(Path.Combine(args[2], name + ".dll"));
}
Variant("roundtrip", (_, _, _) => {});
Variant("binding-version", (m, _, _) =>
    m.AssemblyReferences.Single(a => a.Name == "Mono.Android").Version = new Version(77, 0, 0, 0));
Variant("designer-version", (m, _, _) =>
    m.AssemblyReferences.Single(a => a.Name == "_Microsoft.Android.Resource.Designer").Version = new Version(77, 0, 0, 0));
Variant("hidden-oncreate", (_, _, method) => method.IsNewSlot = true);
foreach (var name in new[] { "onpause", "wrong-base", "twice" })
Variant(name, (m, type, _) => {
    var pause = new MethodDefinition("OnPause", MethodAttributes.Family | MethodAttributes.Virtual |
        MethodAttributes.HideBySig, m.TypeSystem.Void);
    type.Methods.Add(pause);
    var il = pause.Body.GetILProcessor();
    for (int i = 0; i < (name == "twice" ? 2 : 1); i++) {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, new MethodReference(name == "wrong-base" ? "OnStop" : pause.Name,
            pause.ReturnType, type.BaseType) { HasThis = true });
    }
    il.Emit(OpCodes.Ret);
});
Variant("null-bundle", (_, _, method) =>
    method.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldarg_1).OpCode = OpCodes.Ldnull);
Variant("store-bundle", (_, type, method) => {
    var field = new FieldDefinition("State", FieldAttributes.Private, method.Parameters[0].ParameterType);
    type.Fields.Add(field);
    var il = method.Body.GetILProcessor();
    var first = method.Body.Instructions.First();
    il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
    il.InsertBefore(first, il.Create(OpCodes.Stfld, field));
});
Variant("unknown-layout", (_, _, method) => {
    var id = method.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "SetContentView" }).Previous;
    if (id.OpCode != OpCodes.Ldc_I4) throw new InvalidDataException("Expected a literal layout ID.");
    id.Operand = 0x7f789abc;
});
foreach (var bundle in new[] { true, false })
    Variant(bundle ? "escape-bundle" : "escape-activity", (_, type, method) => {
        var field = new FieldDefinition("SavedPeer", FieldAttributes.Private | FieldAttributes.Static,
            bundle ? method.Parameters[0].ParameterType : type);
        type.Fields.Add(field);
        var first = method.Body.Instructions.First();
        var il = method.Body.GetILProcessor();
        il.InsertBefore(first, il.Create(bundle ? OpCodes.Ldarg_1 : OpCodes.Ldarg_0));
        il.InsertBefore(first, il.Create(OpCodes.Stsfld, field));
    });
"""


def generate_cases(app, activity, cecil, work, logs):
    """Only the small test helper is built. No restore from remote feeds."""
    project = work / "mutator"
    project.mkdir()
    shutil.copyfile(cecil, project / "Mono.Cecil.dll")
    (project / "Program.cs").write_text(VARIANTS, encoding="utf-8")
    (project / "Mutator.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <UseAppHost>false</UseAppHost>
  </PropertyGroup>
  <ItemGroup><Reference Include="Mono.Cecil"><HintPath>Mono.Cecil.dll</HintPath></Reference></ItemGroup>
</Project>
""", encoding="utf-8")
    env = dict(os.environ, DOTNET_CLI_HOME=str(project), DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1", NUGET_PACKAGES=str(project / "packages"))
    with (logs / "mutator.log").open("wb") as log:
        for cmd in (["build", "Mutator.csproj", "-m:1", "-nr:false", "--source", str(project),
                     "-p:NuGetAudit=false", "-p:UseSharedCompilation=false", "-v:q"],
                    ["bin/Debug/net11.0/Mutator.dll", str(app), activity, str(work)]):
            subprocess.run(["dotnet", *cmd], cwd=project, stdout=log, stderr=subprocess.STDOUT,
                           env=env, check=True, timeout=120)


def stage(source, dest):
    # A full SDK capture also contains the BCL, Java sources and debug symbols.
    # Only copy the input files consumed by --android-activity.
    owner, = [line.split(";")[0] for line in (source / "bindings/acw-map.txt").read_text(
        encoding="utf-8-sig").splitlines() if ", " in line.split(";")[0]]
    activity, assembly = owner.split(", ")
    if not re.fullmatch(r"[\w-]+(?:\.[\w-]+)*", assembly):
        raise ValueError("invalid SDK assembly name")
    files = ["manifest/AndroidManifest.xml", "bindings/acw-map.txt", "bindings/R.txt",
             f"bindings/{assembly}.jlo.xml", f"bindings/{assembly}.typemap.xml"]
    for name in (assembly, "Java.Interop", "Mono.Android", "Mono.Android.Runtime",
                 "_Microsoft.Android.Resource.Designer", "Mono.Android.Export", "System.IO.Hashing"):
        if (source / "managed" / (name + ".dll")).is_file():
            files.append("managed/" + name + ".dll")
    files.extend(f.relative_to(source) for f in (source / "resources/res").glob("*/*"))
    for item in files:
        src, dst = source / item, dest / item
        if not src.is_file() or not src.resolve().is_relative_to(source):
            raise ValueError(f"unexpected capture input: {src}")
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(src, dst)
    return assembly, activity


class Suite:
    def __init__(self, tool, output):
        self.command = ["dotnet", str(tool)] if tool.suffix.lower() == ".dll" else [str(tool)]
        self.output = output
        self.count = 0

    def check(self, root, name, abi="x86_64", *, reject=None, flags=(), methods_required=()):
        report = self.output / name
        cmd = self.command + ["--android-activity", str(root), "--abi", abi, "--check", "--jobs", "1", *flags]
        if not reject:
            cmd += ["--report", str(report)]
        proc = subprocess.run(cmd, cwd=root.parent, timeout=180, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        log = self.output / (name + ".log")
        log.write_bytes(proc.stdout)
        text = proc.stdout.decode("utf-8", errors="replace")
        if reject:
            if proc.returncode != 2 or reject not in text:
                raise RuntimeError(f"{name}: expected exit 2 containing {reject!r}, got {proc.returncode}. See {log}")
        else:
            if proc.returncode:
                raise RuntimeError(f"{name}: --check failed ({proc.returncode}). See {log}")
            data = json.loads((report / "summary.json").read_text(encoding="utf-8-sig"))
            target = data["targetProfile"]
            if not (data["passedStaticAnalysis"] and data["ilDiet"] and data["platform"] == "android"
                    and target["abi"] == abi and target["runtimeIdentifier"] == ABIS[abi]):
                raise RuntimeError(f"{name}: unexpected platform or analysis result in {report}")
            mapping, = (root / "bindings").glob("*.typemap.xml")
            entry = ET.parse(mapping).find("managed-to-java/entry")
            activity, assembly = entry.attrib["managed-name"].split(", ")
            with (report / "s0-bodies.tsv").open(encoding="utf-8-sig", newline="") as src:
                methods = {r["method"] for r in csv.DictReader(src, delimiter="\t")
                           if r["assembly"] == assembly and r["type"] == activity and r["hasIL"] == "1"}
            expected = {".ctor", "OnCreate", *methods_required}
            if not expected <= methods:
                raise RuntimeError(f"{name}: missing IL bodies {expected - methods}")
        self.count += 1
        print("PASS", name, flush=True)

    def changed(self, root, name, path, new, message=None):
        original = path.read_bytes()
        if new == original and message:
            raise ValueError(f"{name}: mutation did not apply")
        try:
            path.write_bytes(new)
            self.check(root, name, reject=message)
        finally:
            path.write_bytes(original)

    def xml(self, root, name, path, xpath, update, message):
        path = root / path
        doc = ET.parse(path)
        node = doc.find(xpath)
        if node is None:
            raise ValueError(f"{name}: no {xpath} in {path}")
        update(node)
        self.changed(root, name, path, ET.tostring(doc.getroot()), message)

    def template(self, source, cecil, work):
        root = work / "template"
        assembly, activity = stage(source, root)
        app = root / "managed" / (assembly + ".dll")
        self.check(root, "official")
        for abi in ABIS:
            if abi != "x86_64":
                self.check(root, "mismatch-" + abi, abi, reject="The SDK assembly targets x86_64")
        self.check(root, "external-reference", reject="uses the SDK's references", flags=("-r", str(app)))
        self.check(root, "main-argument", reject="no Main arguments", flags=("--android-argument", "test"))
        self.check(root, "below-minimum", reject="requires Android API", flags=("--min-os", "23"))

        manifest = "manifest/AndroidManifest.xml"
        launch = "application/activity"
        for name, node, key, value, reason in (
            ("custom-application", "application", "name", "demo.App", "custom Application"),
            ("custom-provider", "application/provider", "name", "demo.Init", "SDK runtime initialization provider"),
            ("extra-permission", "uses-permission", "name", "android.permission.CAMERA", "unsupported permission"),
            ("child-process", launch, "process", ":other", "unsupported activity attribute process"),
            ("not-exported", launch, "exported", "false", "expected an exported"),
            ("label", launch, "label", "changed", "no matching ActivityAttribute"),
            ("wrong-intent", launch + "/intent-filter/action", "name", "android.intent.action.VIEW", "MAIN / LAUNCHER"),
            ("sdk-range", "uses-sdk", "targetSdkVersion", "20", "minSdkVersion exceeds targetSdkVersion"),
        ):
            self.xml(root, name, manifest, node, lambda n: n.set(ANDROID + key, value), reason)
        self.xml(root, "second-activity", manifest, "application",
                 lambda n: n.append(copy.deepcopy(n.find("activity"))), "expected exactly one activity")
        self.xml(root, "receiver", manifest, "application",
                 lambda n: ET.SubElement(n, "receiver", {ANDROID + "name": "demo.Receiver"}), "unsupported element receiver")

        typemap = f"bindings/{assembly}.typemap.xml"
        jlo = f"bindings/{assembly}.jlo.xml"
        for name, path, node, key, value, reason in (
            ("mvid", typemap, ".", "mvid", "0" * 32, "different assembly or MVID"),
            ("token", typemap, "managed-to-java/entry", "managed-type-token-id", "33554999", "typemap mismatch"),
            ("owner", jlo, "acw-types/type", "managed-key", "demo.Other", "ACW type identity mismatch"),
            ("ctor-signature", jlo, "jcw-types/type/constructors/constructor", "jni_signature", "(I)V", "wrapper signatures"),
            ("callback-signature", jlo, "jcw-types/type/methods/method", "jni_signature", "()V", "wrapper signatures"),
            ("handler", jlo, "jcw-types/type/methods/method", "method", "n_onCreate:()V:Other", "registration mismatch"),
        ):
            self.xml(root, name, path, node, lambda n: n.set(key, value), reason)
        self.xml(root, "extra-callback", jlo, "jcw-types/type/methods",
                 lambda n: ET.SubElement(n, "method", {"name": "onPause"}), "lifecycle wrapper count mismatch")

        symbols = root / "bindings/R.txt"
        original = symbols.read_bytes()
        row, = [row for row in original.splitlines() if row.startswith(b"int layout ")]
        self.changed(root, "duplicate-resource", symbols, original + b"\n" + row, "duplicate R.txt entry")
        self.changed(root, "resource-id", symbols, original.replace(row, row.rsplit(b" ", 1)[0] + b" 0x7f789abc"),
                     "missing or inconsistent SDK layout")
        layout, = (root / "resources/res/layout").glob("*.xml")
        self.xml(root, "on-click", layout, ".", lambda n: n.set(ANDROID + "onClick", "press"), "layout element or callback")
        self.xml(root, "custom-view", layout, ".", lambda n: setattr(n, "tag", "demo.View"), "layout element or callback")

        generate_cases(app, activity, cecil, work, self.output)
        for name, reason in (
            ("roundtrip", None),
            ("binding-version", "assembly reference mismatch"),
            ("designer-version", "assembly reference mismatch"),
            ("hidden-oncreate", "single managed OnCreate(Bundle) override"),
            ("onpause", "lifecycle wrapper count mismatch"),
            ("store-bundle", "(stfld)"),
            ("null-bundle", "expected original base callback"),
            ("unknown-layout", "unproven layout or receiver"),
            ("escape-bundle", "(stsfld)"),
            ("escape-activity", "(stsfld)"),
        ):
            self.changed(root, name, app, (work / (name + ".dll")).read_bytes(), reason)

        # A single registered override should not pull in unregistered events.
        doc = ET.parse(root / jlo)
        ET.SubElement(doc.find("jcw-types/type/methods"), "method", name="onPause", retval="void",
                      method="n_onPause:()V:GetOnPauseHandler", jni_signature="()V", is_dynamically_registered="True")
        doc.write(root / jlo)
        for name, reason in (("wrong-base", "expected original base callback"), ("twice", "unsupported Android call")):
            self.changed(root, name, app, (work / (name + ".dll")).read_bytes(), reason)
        app.write_bytes((work / "onpause.dll").read_bytes())
        self.check(root, "one-override", methods_required=("OnPause",))
        self.xml(root, "wrong-registration", jlo, "jcw-types/type/methods/method[@name='onPause']",
                 lambda n: n.set("method", "n_onPause:()V:GetOnStopHandler"), "SDK lifecycle binding mismatch")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("template", type=Path, help="x86_64 capture of the original .NET 11 android template")
    parser.add_argument("output", type=Path, help="new directory for logs and analysis reports")
    parser.add_argument("--windaot", default="windaot", help="WindAOT executable or managed windaot.dll")
    parser.add_argument("--cecil", type=Path, help="Mono.Cecil.dll for the test fixture writer")
    parser.add_argument("--anycpu", type=Path, help="optional AnyCPU template capture for all four ABIs")
    parser.add_argument("--two-layout", type=Path, help="optional two-layout capture using a static Choose helper")
    parser.add_argument("--lifecycle", type=Path, help="optional LifecycleProbe SDK capture")
    args = parser.parse_args()
    tool = Path(shutil.which(args.windaot) or args.windaot).resolve(strict=True)
    cecil = (args.cecil or tool.with_name("Mono.Cecil.dll")).resolve(strict=True)
    output = args.output.resolve()
    for source in (args.template, args.anycpu, args.two_layout, args.lifecycle):
        if source and output.is_relative_to(source.resolve(strict=True)):
            parser.error("choose an output outside the SDK captures")
    output.mkdir(parents=True)
    suite = Suite(tool, output)
    with tempfile.TemporaryDirectory(dir=output) as tmp:
        suite.template(args.template.resolve(), cecil, Path(tmp))
    if args.two_layout:
        with tempfile.TemporaryDirectory(dir=output) as tmp:
            root = Path(tmp) / "two-layout"
            stage(args.two_layout.resolve(), root)
            suite.check(root, "two-layout", methods_required=("Choose",))
    if args.lifecycle:
        with tempfile.TemporaryDirectory(dir=output) as tmp:
            root = Path(tmp) / "lifecycle"
            stage(args.lifecycle.resolve(), root)
            suite.check(root, "lifecycle", methods_required=(
                "OnStart", "OnResume", "OnPause", "OnStop", "OnRestart", "OnDestroy"))
    if args.anycpu:
        with tempfile.TemporaryDirectory(dir=output) as tmp:
            root = Path(tmp) / "anycpu"
            stage(args.anycpu.resolve(), root)
            for abi in ABIS:
                suite.check(root, "anycpu-" + abi, abi)
    print(f"PASS {suite.count} Activity import checks")


if __name__ == "__main__":
    main()
