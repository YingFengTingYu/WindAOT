# UnsafeAccessorType assembly-closure diagnostic

This diagnostic is independent of certificate verification. Compiler tool
0.3.0-preview.1+7ee4bc2fdf393b0d18785ea4f71a2d0d041323bc, .NET 11.0.1
runtime, SDK 11.0.101 Linux x64. No changes in compiler sources between the
tool's built revision and the local 7eee247 checkout (git diff --stat
7ee4bc2..7eee247 -- src produced no output).

Real ordinary C# test results:

| Test | Stock CoreCLR | WindAOT --check |
|---|---|---|
| Cross-assembly late-bound private constructor/method, app .deps.json lists real implementation | PASS | exit 0 |
| Same ordinary test with explicit matching -r target DLL | PASS | exit 0 |
| Genuine SocketsHttpHandler constructor/getter/setter via UnsafeAccessorType only, no static AssemblyRef | PASS | exit 1 |
| Same genuine framework test + explicit -r selected System.Net.Http.dll | PASS | exit 0 |
| Existing X509Chain Reference.cs without Http assembly reference | 12/12 | exit 2 export |
| Same existing X509Chain fixture with genuine GC.KeepAlive(typeof(System.Net.Http.SocketsHttpHandler)) reference, no policy change | 12/12 | exit 0 static analysis |

The ordinary framework marker-only failure was:
Program::Create is an InternalCall/extern method with no IL body and no
intrinsic mapping [chain: Program.Main]

This is evidence of an assembly-closure dependency issue, not of an absent
generic UnsafeAccessor binder. The CLI's Inputs.LocalRuntimeAssets already
handles actual project/dependency-manifest runtime assets; the transpiler's
AssemblyLoadSet.LoadReferenceClosure only follows AssemblyRef rows (plus one
existing DefaultPrincipal contract), so pure framework marker dependencies
are absent unless independently rooted. A generic, identity-checked closure
edge for genuine UnsafeAccessorType attributes is the appropriate direction.
Do not change certificate validation, falsify a handler, or suppress a
policy branch.

Unmodified chain fixture's previous precise diagnostic is documented in
windaot-baseline.md. Actual generated C++ execution of X509Chain.Build and
trust/store PAL compatibility remain pending; this test only removed the
static-analysis blocker through a real dependency edge. Cloud disconnected
before the candidate compiler change could be built. No fix claimed.
