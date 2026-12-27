# Windows console encodings

WindAOT is based on [dn2cpp](https://github.com/takuma-komatsu/dn2cpp). Its sole purpose is to support older platforms.

Build the managed and native versions of this sample on Windows. Run the
comparison with the paths to both files.

```powershell
python evaluation/ConsoleEncoding/compare.py path/to/ConsoleEncoding.dll path/to/ConsoleEncoding.exe
```

The script captures both pipes as bytes under the inherited console and
`CREATE_NO_WINDOW`. In `--default` mode it reports the managed and native
`Console.OutputEncoding.CodePage` values and each stream's equality. Windows
can select a different code page for the child console. The Windows default
must match .NET in each process. For a binary built with the compact console
option, append `--expect-compact` to the comparison command to require fixed
UTF-8 bytes instead.

For an application that needs UTF-8 regardless of the active code page, use
the `Utf8` writer in `Program.cs` for each standard stream and pass it to
`TextWriterTraceListener` for tracing. Use that writer for all text on its
stream. Static `Console.WriteLine` and `ConsoleTraceListener` still use the
process defaults. The example leaves the process code page unchanged.

The script fails if `--utf8` output differs from the expected UTF-8 without
a BOM or either binary suffix changes. The `FF 00 80 0A` suffix goes through
the raw stream after text has been flushed.
