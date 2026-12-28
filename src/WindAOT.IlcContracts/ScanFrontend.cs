using System.Reflection.PortableExecutable;

namespace WindAOT.ILC;

// This small assembly is shared across the scanner's isolated load context.
// Neither compiler needs to load the other compiler's copy of the type system.
public interface IScanFrontend
{
    int Run(string[] arguments, IScanReceiver receiver, bool saveGraph);
}

public enum ModuleUse { Ignore, Application, Framework }
public enum TypeForm
{
    Definition, Canon, UniversalCanon, SzArray, MdArray, Pointer, ByRef,
    TypeParameter, MethodParameter, Synthetic, FunctionPointer
}

// A TypeDef plus its actual instantiation or an element type plus a modifier.
// Names refer to the original ECMA declaration. RankOrIndex is also used for
// generic parameters. The element of a parameterized type is Arguments[0].
public sealed record ScanType(TypeForm Form, string Assembly, Guid Mvid, int Token,
    string Definition, ScanType[] Arguments, int RankOrIndex = 0);

public readonly record struct ScanNode(int Id, string Role, string Kind, int Token,
    ScanType? Owner, ScanType[] Arguments, string Flags);

public interface IScanReceiver
{
    void Begin(string targetOS, string targetArchitecture, IReadOnlyDictionary<string, bool> features,
        int markedCount, string? backendRootsSha256);

    // Image ownership stays with the scanner. The receiver may inspect its
    // metadata during the run, but must not retain or dispose a PEReader.
    ModuleUse UseModule(PEReader image);
    void Accept(PEReader image, in ScanNode node);
    void End();
}
