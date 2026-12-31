# ComWrappers weak references

The probe keeps one WRL object alive across a collection. A registered
`ComWrappers` factory creates the first proxy. Both forms of `WeakReference`
must find a second proxy for that same native object after the first proxy
dies. Once the WRL owner and the replacement proxy are gone, neither
reference may resurrect the object.

The [CoreLib overloads](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/System.Private.CoreLib/src/System/ComAwareWeakReference.CoreCLR.cs)
separate built-in COM from managed wrappers. Cutting both overloads by
name also cut the [managed IWeakReferenceSource and IWeakReference callbacks](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/ComWrappers.cs#L1701-L1773).
The transpiler now retains the IL. The separate built-in COM QCalls for
`__ComObject` still require CoreCLR.

Run in a Visual Studio developer shell with the locked WindAOT CLI.

```powershell
./evaluation/CheckRuntime.ps1 -Tool $tool -Out "$dest/desktop" -Cases ComWeakRcw
./evaluation/WindowsApps/Test-Uwp.ps1 -Tool $tool -Out "$dest/uwp" -Cases ComWeakRcw -Arch x64
./evaluation/WindowsApps/Test-Uwp.ps1 -Tool $tool -Out "$dest/uwp" -Cases ComWeakRcw -Arch x86
```

On Windows 11 the .NET 11 control passed. The original native desktop build
failed with `RCW was not rehydrated`. The corrected desktop build and both
UWP packages passed. See the [package records](../WindowsApps/projects-20261231.json).
