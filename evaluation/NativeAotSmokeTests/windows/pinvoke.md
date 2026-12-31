# Windows x64 PInvoke

The [Windows runner](README.md) extracted `PInvoke/PInvoke` from dotnet/runtime
`ee358105ac01d75539f3b08a5afd8230664af4ff`. The Release managed assembly SHA-256
was `35de8b3a0b275ba60e76028222ec7a1d3215f2ad2d39eeb36b96cfb39e53a31c`.
The project, source, assertions, CMake companion and exit codes were unchanged.
Microsoft SDK NativeAOT 11.0.1 returned 100 with the original companion.
CoreCLR terminated with `0xC0000374` during string marshalling. These are separate controls.

## Nested native records

WindAOT at `4a4e63f4` stopped at `StructTest_Nested`. The inner explicit record
has an LPStr at offset 24. Its native layout needs both the intervening gaps and
the outer field's pointer-dependent alignment. The implementation follows
[StructMarshaller](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/Interop/IL/Marshaller.Aot.cs)
and [StructMarshallingThunk](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/IL/Stubs/StructMarshallingThunk.cs)
for recursive conversion and cleanup. The typed by-value path rejects overlapping
or unaligned native fields. Pointer-only records without owned references can
still use the existing byte-buffer path.

The unchanged managed assembly exported through the struct array and auto-layout
cases and then stopped at `AsAnyTest`. This stage did not run the complete application.

For the [NestedRecords](../../NestedRecords/Program.cs) regression, follow the
[typed callback instructions](../../CallbackText/README.md) with project
`NestedRecords` and companion `FieldInterop.dll`. Run without arguments.
The DLL frees and replaces a nested string, mutates a second encoding in place
and checks by-value input, ref, out, array stride and null versus empty arrays.
The managed caller also requires a catchable `MarshalDirectiveException` for
a by-value auto-layout record. CoreCLR and WindAOT with
`DN2CPP_GC_INCREMENTAL=0` and `1` passed all nine checks and returned 100.
SDK NativeAOT passed eight checks, reported `title length 0` and failed the
last assertion. A null UTF-16 field came back as an empty string there.
The assertion for a null field remains in place.

The same NestedRecords IL also passed all nine checks on Windows x86 in
both GC modes. The native stride was 28 bytes there and 40 bytes on x64.
In an x86 MSVC shell append the following linker arguments to the DLL
build for plain export names, then export the IL with `--target x86` and
configure with `-DWINDAOT_BUILD_ARCH=x86`.

```text
/link /EXPORT:Inspect=_Inspect@28 /EXPORT:Change=_Change@4 /EXPORT:Fill=_Fill@4 /EXPORT:Many=_Many@8
```

The typed native mirror currently requires a representable layout at both
pointer widths. An explicit record that fits only at 32 bits because a wider
pointer overlaps the next field is conservatively rejected even on x86.

## Formatted classes, AsAny and DECIMAL

[InteropHelpers.AsAny](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/Internal/Runtime/CompilerHelpers/InteropHelpers.cs)
uses the object's runtime layout. The generated dispatch uses the layouts
requested by typed imports, generic structure copies and application
`Marshal.SizeOf<T>` calls. Other boxes must pass the raw copy check.
Strings, arrays and StringBuilder are unsupported AsAny inputs in the
Microsoft control. Arbitrary runtime-discovered layouts remain unverified.

Build [FormattedRecords](../../FormattedRecords/Program.cs) as above with
`LayoutInterop.dll`. Ten checks returned 100 under CoreCLR, SDK NativeAOT and
both WindAOT GC modes on Windows x64. They distinguish updating the caller's
object or box from assigning a freshly unmarshalled class field inside a
record. The latter case matches
[EmitMarshalFieldNativeToManaged](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/Interop/IL/Marshaller.cs)
and both Microsoft controls. The fixture also copies a class through an
unaligned address, releases old fields and returns a Win32 DECIMAL by value.
Currency conversion is separate and remains unsupported.

The original PInvoke assembly now exported, compiled and ran. The first
failed assertion was in `TestStringBuilder`. A Unicode input marked only
`[In]` was written back as upper case.

## StringBuilder and last-error capture

StringBuilder now follows the direction defaults in
[Marshaller.CreateMarshaller](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/Interop/IL/Marshaller.cs).
The original executable next failed in `TestDelegate`. A Cdecl delegate
requested last-error capture and returned a saved error of 0 instead of 516.
[PInvokeILEmitter](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/IL/Stubs/PInvokeILEmitter.cs)
clears the platform slot after argument conversion and saves it immediately
after the call. This sequence now applies to imports and native delegate
wrappers carrying SetLastError.

Use [ImportDirections](../../ImportDirections/Program.cs) with
`DirectionInterop.dll` as above. SDK NativeAOT and WindAOT in both GC modes
passed all nine checks on Windows x64. CoreCLR passed eight, then failed
the final check for preservation of the managed slot after an unmarked
delegate call. This fixture obtains two delegate types over the same address.
The original project advanced through the delegate, struct and Marshal API
checks and reached an HRESULT mapping failure in `TestWithoutPreserveSig`.
