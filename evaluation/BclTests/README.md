# WindAOT BCL compatibility tests

Research branch (based on main 0e432ae5f266d5847d085ac7f2179be8745fed53).
This complements, not replaces, `evaluation/NativeAotSmokeTests`.

Upstream: dotnet/runtime revision ee358105ac01d75539f3b08a5afd8230664af4ff, matching the existing .NET 11 reference source used for evaluation. Upstream test files remain under their original license. The reference and native test paths must use identical test bodies and assertions; adaptations of test discovery/build/runner are reported separately. Do not count skipped tests, project inventories, or successfully generated C++ as executed tests.

Microsoft documents a separate library-test lane for NativeAOT: [Running library tests](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/docs/workflow/building/coreclr/nativeaot.md#running-library-tests). Source projects are under `src/libraries/*/tests`; they are not the NativeAOT runtime smoke tests.

## Inventory

```sh
python3 evaluation/BclTests/inventory.py /path/to/runtime-source.tar.gz \
  --revision ee358105ac01d75539f3b08a5afd8230664af4ff \
  --out /tmp/bcl-test-inventory.json
```

Plan: begin with a pilot of unmodified System.Collections test sources and official xUnit assertions, then add MemoryMappedFiles and other libraries, respecting target and NativeAOT exclusions. Prefer a source-generated/direct invocation runner over reflection-based discovery inside native executables. Determine the actual case denominator from the discovered test manifest; record per-case reference status and WindAOT export, native build, actual run, timeout, and behavior difference separately. Use a modern Linux x64 baseline first; glibc 2.17, Windows/Win32, UWP and Store targets are distinct runtime configurations, not a combined pass count. Reuse test sources and discovery across them; isolate platform-specific providers/conditions.

The initial inventory does not yet claim any official BCL tests passed. No production runtime edits in this checkpoint.
