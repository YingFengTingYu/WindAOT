# DynamicGenerics on Windows x64

The [Windows harness](README.md#reproduce) builds the original
[dotnet/runtime project](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/DynamicGenerics).
The 11.0.1 win-x64 source pack, original project, entry point and rd.xml
are unchanged. Discovery uses retained members with the roots profile.
Only exit 100 counts as a full pass.

* The fresh SDK NativeAOT 11.0.1 control returned 100 with 77/77.
  Its image SHA-256 is `c6a0acf89b3fe2dd59c6fdb6453e6c1ba1af6c8609cec6bc076ae3db01dc9e71`.
* The ordinary Release DLL SHA-256 is `dd5662b41fff5ab35b109a342e4ddfd9d410e68b98329d16f0ddcb9b24354731`.
  Each focused rebuild below uses this same DLL and the original runner options.
  The directive SHA-256 is `c82d8128a6d3045260f99d0c8dce5eb7ff731ebea13121d048371fbb734bd402`.
* The initial developer shell had an oversized PATH. After correcting the shell,
  CMake and Ninja built the unchanged export in a fresh Release directory.
  WindAOT `4a4e63f4` reproduced 60/77, exit 17. Later runs reused the native
  runtime only after comparing the exported native source trees.

## Array constructors

[RuntimeArrayTypeInfo](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/TypeInfos/RuntimeArrayTypeInfo.cs)
exposes a constructor for each prefix of consecutive single-dimensional,
zero-based array levels. The new rows share the existing reflection binder
and use the array allocator for each child. Rectangular arrays retain their
separate length and lower-bound signatures.

[ArrayConstructors](../../ArrayConstructors/Program.cs) returned 100 for 18
checks on CoreCLR, SDK NativeAOT and WindAOT in both GC modes. The SDK
warned about the dynamic array type and its constructor annotations.
The original DynamicGenerics image
`ac552557e3f7c1a593f585c8b91ec9b19239d3ca359d652c4698e49404dbd66c`
reached 61/77, exit 16. Only `ArrayTests.ArrayTests.TestArrays` changed.
The same named result repeated with incremental GC disabled and enabled.
