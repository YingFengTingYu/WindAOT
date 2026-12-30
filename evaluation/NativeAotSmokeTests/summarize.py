#!/usr/bin/env python3
"""Check the pinned smoke-test baseline reports without conflating stages."""
import json
from pathlib import Path

HERE = Path(__file__).resolve().parent
PIN = "ee358105ac01d75539f3b08a5afd8230664af4ff"
EXPECTED = {
    "framework-strings-baseline": "FrameworkStrings/Baseline",
    "attribute-trimming": "AttributeTrimming/AttributeTrimming",
    "exceptions": "Exceptions/Exceptions",
    "reflection": "Reflection/Reflection",
    "unit-tests": "UnitTests/UnitTests",
    "pinvoke": "PInvoke/PInvoke",
    "stacktrace-metadata": "StackTraceMetadata/StackTraceMetadata",
    "reflection-from-usage": "Reflection/Reflection_FromUsage",
    "preinitialization": "Preinitialization/Preinitialization",
    "dynamic-generics": "DynamicGenerics/DynamicGenerics",
    "framework-strings-resource-keys": "FrameworkStrings/UseSystemResourceKeys",
    "stacktrace-stripped": "StackTraceMetadata/StackTraceMetadata_Stripped",
    "hardware-intrinsics-baseline": "HardwareIntrinsics/X64Baseline",
}

def rc(report, label):
    return report["steps"].get(label, {}).get("exit")

def main():
    reports = []
    for key, project in EXPECTED.items():
        r = json.loads((HERE/(key+".json")).read_text())
        assert r["project"] == project, key
        assert r["upstream_commit"] == PIN, key
        assert r["target"] == "linux-x64", key
        assert r["expected_exit"] == 100, key
        assert r["original_sources_unchanged"] is True, key
        if r["classification"] == "pass":
            assert rc(r,"native") == 100 and rc(r,"compile") == 0, key
            assert not r.get("configuration_warning"), key
        reports.append(r)
        print(f'{project:44} managed={rc(r,"build")!s:4} export={rc(r,"export")!s:4} '
              f'native={rc(r,"native")!s:4} {r["classification"]}')
    totals = {
        "original_project_reports": len(reports),
        "managed_build_succeeded": sum(rc(r,"build")==0 for r in reports),
        "export_attempted": sum(rc(r,"export") is not None for r in reports),
        "export_failed": sum(rc(r,"export") not in (None,0) for r in reports),
        "native_compiled": sum(rc(r,"compile")==0 for r in reports),
        "native_executed": sum(rc(r,"native") is not None for r in reports),
        "native_prerequisite_unavailable": sum(r["classification"]=="native-server-gc-prerequisite-unavailable" for r in reports),
        "native_policy_contrast": sum(rc(r,"native") is not None and bool(r.get("configuration_warning")) for r in reports),
        "native_other_failure": sum(rc(r,"native") not in (None,100) and
                                    r["classification"]!="native-server-gc-prerequisite-unavailable" and
                                    not r.get("configuration_warning") for r in reports),
        "equivalent_configuration_not_attempted": sum(rc(r,"export") is None for r in reports),
        "complete_native_pass": sum(r["classification"]=="pass" for r in reports),
    }
    print(json.dumps(totals, indent=2))

if __name__ == "__main__":
    main()
