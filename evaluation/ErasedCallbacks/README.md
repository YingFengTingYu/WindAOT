# Delegate and MulticastDelegate input marshalling

Use the [typed callback](../CallbackText/README.md) commands with project name `ErasedCallbacks`, output directory `artifacts/erased-callbacks` and DLL name `EraseInterop.dll`. Run each program without arguments and expect eight PASS lines and exit code 100.

This win-x64 probe covers arguments and sequential struct fields with a base delegate type. It checks null propagation, multicast ordering, distinct target instances, two concrete signatures and pointer identity across the erased and generic APIs. It does not infer a managed signature for an unknown returned function pointer.
