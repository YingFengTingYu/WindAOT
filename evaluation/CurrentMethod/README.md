# Calling method identity

Build `dotnet build evaluation/CurrentMethod -c Release` and use the resulting
`CurrentMethod.dll` on both CoreCLR and WindAOT. Keep `CallerLibrary.dll` adjacent
to the input. Expect 14 PASS lines and exit code 100 on each run. Exercise both
default trimming and `--no-ildiet --reflection-trim-level none`. Use
`DN2CPP_GC_INCREMENTAL=0` and `1` for the native runs.

The checks cover ordinary methods, constructors, a property getter, definitions
on open generic declaring types, method handles and reading custom attributes
across an assembly boundary. The oracle is the method definition seen by the IL
caller. Two instantiations of the same generic definition must agree even if
they produce different machine code.
