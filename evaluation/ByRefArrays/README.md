# By-reference LPArray

Follow the x64 MSVC [buffer probe](../ByRefBuffers/README.md) commands with project name `ByRefArrays`, output directory `artifacts/ref-arrays` and DLL name `ArrayInterop.dll`. Run each executable with argument `checked` for the full 16 checks, or with no arguments for 13. Success returns 100.

CoreCLR 11.0.1 and WindAOT on win-x64 passed all checks, including both GC modes and an export with ILDiet and reflection trimming off. The SDK NativeAOT control passed the first 15 checks including all three invalid lengths. The last assertion requires null when the native result pointer is null. With native count zero, the SDK executable materialized an empty array instead.

For the negative export checks, pass each of the following properties to a fresh `dotnet build` and convert the resulting DLL. These deliberately invalid declarations are for export diagnostics only. Do not run them.

| Property | Expected export diagnostic |
| --- | --- |
| `-p:DefineConstants=BAD_INDEX` | out-of-range SizeParamIndex 2 |
| `-p:DefineConstants=BAD_COUNT` | requires an integer at SizeParamIndex 1 |
| `-p:DefineConstants=BAD_WIDTH` | cannot use ArraySubType I4 with Byte |

The supported ref and out payloads have blittable elements. The native callee must supply storage for the reported number of elements and use the interop allocator. It owns the old buffer when replacing it. A parameter passed by value uses the managed array length, independently of this descriptor.
