using System;

namespace ILCompiler.DependencyAnalysisFramework;

public sealed partial class DependencyAnalyzer<MarkStrategy, DependencyContextType>
{
    // WindAOT discovers additional dependencies during canonical planning and
    // C++ emission. Reuse the same mark stack and conditional edge store between
    // rounds. This path accepts only nodes with ready static dependencies.
    public void ProcessPendingNodes()
    {
        if (_markingCompleted)
            throw new InvalidOperationException("Dependency analysis is already complete.");
        ProcessMarkStack();
        if (_deferredStaticDependencies.Count != 0)
            throw new InvalidOperationException("Deferred nodes require ComputeMarkedNodes().");
    }
}
