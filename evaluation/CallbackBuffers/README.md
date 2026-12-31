# Buffers across callback boundaries

In the [typed callback instructions](../CallbackText/README.md), use `CallbackBuffers` as the project name, `artifacts/callback-buffers` as the output directory and `ReturnInterop.dll` as the companion. Run with no arguments. The expected result is seven PASS lines and exit 100.

The native caller reads and frees UTF-8 and UTF-16 results, and also distinguishes an allocated empty string from a null result. A function pointer returned by native code produces a string in the other direction. The array callbacks check native-sized counts, a constant, addition of a constant to parameter zero, input isolation, and bounded write-back to native memory.

On Windows x64 with .NET 11.0.1, CoreCLR and WindAOT in both GC modes passed all seven checks. SDK NativeAOT passed six, then returned status -2 in the last check. The callback received the expected combined count and returned 19, but the first native element had not been updated. The regression requires the original `[In, Out]` write-back.
