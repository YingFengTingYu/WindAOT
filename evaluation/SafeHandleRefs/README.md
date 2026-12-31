# SafeHandle references

From an x64 MSVC developer shell, use the commands in [HandleRefLifetime](../HandleRefLifetime/README.md) with project name `SafeHandleRefs`, output directory `artifacts/safe-refs` and companion name `SafeInterop.dll`. Copy the companion next to each native executable. The native words are test tokens. Release counts come from the managed SafeHandle implementation. [SafeHandleCalls](../SafeHandleCalls/Program.cs) separately exercises real kernel objects.

Run the executable with no arguments for the shared contract. Expect 15 PASS lines and exit 100. The extra invocations below include those 15 checks. They independently expose differences between the two .NET 11.0.1 controls.

| Arguments | CoreCLR | SDK NativeAOT | WindAOT win-x64 in both GC modes |
| --- | --- | --- | --- |
| none | 100 | 100 | 100, also with ILDiet and reflection trimming disabled |
| `base` | MissingMethodException for the abstract type's constructor | 100 (16 checks) | 100 (16 checks) |
| `throw` | 100 (17 checks) | Unhandled NullReferenceException in the interop stub | 100 (17 checks) |

An input-only borrow needs no output constructor. A throwing constructor must propagate the original exception, leave the input unchanged and unwind the borrow. Non-concrete output types and output types without a parameterless constructor are rejected during export. Native wait handles have a separate representation and are outside this by-reference contract.
