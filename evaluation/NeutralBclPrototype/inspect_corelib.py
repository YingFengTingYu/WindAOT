#!/usr/bin/env python3
"""Inventory target-dependent selection hints in a local dotnet/runtime checkout.

Usage: python inspect_corelib.py /path/to/dotnet-runtime
Counts are source-selection entries, not the number of distinct BCL APIs.
"""
import collections
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

core = pathlib.Path(sys.argv[1]) / "src/libraries/System.Private.CoreLib/src"
for name in ("IntPtr", "UIntPtr", "BitConverter", "OperatingSystem"):
    contents = (core / "System" / (name + ".cs")).read_text()
    flags = re.findall(r"^\s*#(?:if|elif)\s+.*(?:TARGET_|BIGENDIAN)", contents, re.M)
    print(f"{name}: {len(flags)} target preprocessor condition lines")

target_hints = (
    "TargetOS", "TargetsWindows", "TargetsUnix", "TargetPlatform",
    "TargetArchitecture", "Platform", "Is64Bit", "Is32Bit", "IsBigEndian",
    "FeatureMono", "FeatureCoreCLR", "FeatureNativeAot",
)
runtime_hints = ("FeatureMono", "FeatureCoreCLR", "FeatureNativeAot")
counts = collections.Counter()

def visit(node, conditions=()):
    if cond := node.attrib.get("Condition"):
        conditions = (*conditions, cond)
    if node.tag.rsplit("}", 1)[-1] == "Compile" and "Include" in node.attrib:
        counts["all Compile Include entries"] += 1
        joined = " ".join(conditions)
        if any(hint in joined for hint in target_hints):
            counts["entries with target or flavor condition hints"] += 1
        if any(hint in joined for hint in runtime_hints):
            counts["entries with runtime flavor condition hints"] += 1
    for child in node:
        visit(child, conditions)

visit(ET.parse(core / "System.Private.CoreLib.Shared.projitems").getroot())
for key, value in counts.items():
    print(f"{key}: {value}")
