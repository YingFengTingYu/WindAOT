using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // ILC's ScannedReadOnlyPolicy consumes the completed scanner graph.
    // Here a cctor can be evaluated before a caller that writes to one of
    // its inputs has even been scanned. Track those inputs transitively.
    private HashSet<FieldInfo>? _writableInitialFields;
    private Dictionary<ClassInfo, (MethodInfo Constructor, HashSet<FieldInfo> Inputs)>? _conditionalInitializers;

    private void NoteInitializerWrite(MethodInfo method, ILOpCode op, ClassInfo owner, string name)
    {
        if (!_preinitializeStatics || ReflectionMembers != ReflectionMemberPolicy.Roots
            || op is not (ILOpCode.Stsfld or ILOpCode.Stfld or ILOpCode.Ldsflda or ILOpCode.Ldflda)
            || owner.Module.IsTargetFramework)
            return;
        // A MemberRef may name an inherited field through a derived class.
        // Taking the address escapes the slot, even from a constructor.
        for (var level = owner; level is not null && !level.Module.IsTargetFramework; level = level.BaseClass)
            if (level.Module == AppModule && level.GenericArity == 0)
                foreach (var field in EnsureShape(level).Fields)
                    if (field.Name == name && !(op == ILOpCode.Stsfld && field.IsStatic
                        && method.DeclaringClass == level && method.Name == ".cctor"))
                        (_writableInitialFields ??= new()).Add(field);
    }

    private bool MayWriteInitialField(FieldInfo field)
    {
        var owner = field.DeclaringClass;
        if (_writableInitialFields?.Contains(field) == true || _reflectionListedFields.Contains(field)
            || _namedStaticFieldRows.Contains(field) || UnsafeAccessorTargets.Values.Any(x => x.Field == field))
            return true;
        // The whole member table on a root also includes inherited rows.
        foreach (var root in _explicitReflectionKeep.Concat(_backend!.ReflectionMemberMetadataRoots))
            for (var level = root; level is not null; level = level.BaseClass)
                if (level == owner)
                    return true;
        return false;
    }

    internal bool ApplyInitializerDependencies()
    {
        if (_conditionalInitializers is not { Count: > 0 } pending)
            return false;
        List<MethodInfo>? restore = null;
        foreach (var (owner, (ctor, inputs)) in pending)
        {
            if (!inputs.Any(MayWriteInitialField)) continue;
            owner.PreinitializedFields = null;
            pending.Remove(owner);
            (_preinitAttempts ??= new()).Add(ctor);
            (restore ??= new()).Add(ctor);
        }
        if (restore is null) return false;
        // Restore every invalidated trigger before discovering any new IL.
        foreach (var method in restore)
            Reach(method);
        return true;
    }

    private sealed partial class ConstantEvaluator
    {
        internal HashSet<FieldInfo>? ReadOnlyInputs;

        private void RequireReadOnly(FieldInfo field)
        {
            if (compilation.Phase != EmitPhase.Discovery
                || compilation.ReflectionMembers != ReflectionMemberPolicy.Roots
                || compilation._reflectionTrimLevel != ReflectionTrimLevel.Aggressive
                || compilation._strippingLevel.UsesTypeWideRetention()
                || field.DeclaringClass.Module != compilation.AppModule || field.DeclaringClass.GenericArity != 0
                || compilation._reflectionRoots.Any(r => ReflectionRootScopeMatches(field.DeclaringClass.Module.AssemblyName, r.Name))
                || compilation.MayWriteInitialField(field))
                throw new NotSupportedException("potentially writable initializer input");
            (ReadOnlyInputs ??= new()).Add(field);
        }

        private void InheritReadOnlyInputs(HashSet<FieldInfo>? fields)
        {
            if (fields is null) return;
            Spend(fields.Count);
            (ReadOnlyInputs ??= new()).UnionWith(fields);
        }
    }
}
