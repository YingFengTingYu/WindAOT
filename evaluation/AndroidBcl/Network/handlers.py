"""Check Android handler selection, including SDK switch conflicts. No Gradle or device."""
import argparse
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from permissions import run

KEY = "System.Net.Http.UseNativeHttpHandler"
PROJECT = Path(__file__).resolve().with_name("Network.csproj")


def check_native_export(project):
    """Shared method bodies alone do not prove MakeGenericType can activate a wrapper."""
    metadata = json.loads((project / "windaot.json").read_text(encoding="utf-8"))
    capture = json.loads((project / "capture/capture.json").read_text(encoding="utf-8"))
    if metadata["applicationId"] != "org.windaot.probes.network" or capture["features"][KEY].lower() != "true":
        raise RuntimeError("Expected a Network SDK export with the native handler enabled")
    for target in metadata["targets"]:
        abi = target["targetProfile"]["abi"]
        generated = project / "native" / abi / "generated"
        if not any(b"refl_ti_Android_Runtime_JavaList_String " in cpp.read_bytes() for cpp in generated.glob("*.cpp")):
            raise RuntimeError(f"{abi}: missing JavaList<string> reflection metadata for CopyHeaders")
        print("PASS JNI response header wrapper", abi, flush=True)


def exercise(args, work):
    tool = args.tool.resolve()
    driver = ["dotnet", tool] if tool.suffix.lower() == ".dll" else [tool]
    common = [*driver, "--platform", "android", "--abi", "x86_64", "--runtime-pack", args.runtime_pack, "--check"]

    def build(probe):
        folder = work / probe
        run(["dotnet", "build", PROJECT, "-c", "Release", f"-p:Probe={probe}", "-p:NuGetAudit=false",
             f"-p:RestoreSources={work}", "--artifacts-path", work / ("obj-" + probe), "-o", folder])
        return folder / "Network.dll"

    def check(label, command, enabled, native=False):
        out = work / label
        run([*command, "--report", out])
        summary = json.loads((out / "summary.json").read_text(encoding="utf-8"))
        bodies = (out / "s0-bodies.tsv").read_text(encoding="utf-8")
        if (summary["featureSwitches"][KEY] is not enabled or "DnHttp.DnHttpBackend\tSendAsync\t" not in bodies
                or ("Xamarin.Android.Net.AndroidMessageHandler\tSendAsync\t" in bodies) != native):
            raise RuntimeError(f"Wrong HTTP handler graph for {label}")
        print("PASS", label, flush=True)

    all_cases = build("All")
    check("portable", [*common, all_cases], False)
    check("explicit-sockets", [*common, build("SocketsHttp"), "--feature", KEY, "true"], True)
    if args.mono_x86:
        check("mono-x86", [*driver, all_cases, "--platform", "android", "--abi", "x86",
                           "--runtime-pack", args.mono_x86, "--check"], False)
    run([*common, all_cases, "--feature", KEY, "true"], "UnsafeAccessorType dependency absent")
    config = all_cases.with_suffix(".runtimeconfig.json")
    data = json.loads(config.read_text(encoding="utf-8"))
    data["runtimeOptions"]["configProperties"][KEY] = True
    config.write_text(json.dumps(data), encoding="utf-8")
    run([*common, all_cases, "--feature", KEY, "false"], "conflicts with the target runtime property")
    print("PASS missing Mono.Android and conflicting runtimeconfig", flush=True)

    for capture in args.sdk:
        value = json.loads((capture / "capture.json").read_text(encoding="utf-8"))["features"][KEY]
        enabled = {"true": True, "false": False}[value.lower()]
        sdk = [*driver, "--android-sdk", capture, "--runtime-pack", args.runtime_pack, "--check"]
        run([*sdk, "--feature", KEY, str(not enabled).lower()], "conflicts with the SDK capture")
        check("sdk-" + value.lower(), [*sdk, "--feature", KEY, value], enabled, native=enabled)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True)
    parser.add_argument("--runtime-pack", type=Path, required=True, help="Android x64 CoreCLR pack or bundle")
    parser.add_argument("--mono-x86", type=Path, help="Optional .NET 11.0.1 Mono Android x86 pack")
    parser.add_argument("--sdk", type=Path, action="append", default=[], help="Optional full SDK capture of Probe=All")
    parser.add_argument("--native-export", type=Path, help="Optional native-handler Probe=All SDK project to inspect")
    args = parser.parse_args()
    if args.native_export:
        check_native_export(args.native_export)
    with TemporaryDirectory(prefix="wind-android-handlers-") as temp:
        exercise(args, Path(temp))
