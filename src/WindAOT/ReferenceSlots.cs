namespace WindAOT;

internal sealed partial class MethodEmitter
{
    // Only initialized Ref temporaries belong here. A local, block parameter,
    // byref or aggregate may expose an address or live across unrelated paths.
    // Those and the exception machinery keep their own permanent roots.
    private readonly List<string> referenceSlots = [];
    private int activeReferences;

    private string TakeReferenceSlot()
    {
        if (activeReferences == referenceSlots.Count)
        {
            string name = "wa_ref" + referenceSlots.Count;
            Declare(Core.Object, name);
            referenceSlots.Add(name);
        }
        return referenceSlots[activeReferences++];
    }

    private void ReleaseConsumedReferences()
    {
        // Pop() is too early. An instruction can still allocate, call managed
        // code or yield the heap while using its operands. After lowering, the
        // remaining stack (including duplicates and casts) owns all live names.
        for (int i = activeReferences - 1; i >= 0; --i)
        {
            string slot = referenceSlots[i];
            int j = stack.Count - 1;
            while (j >= 0 && stack[j].Name != slot) --j;
            if (j >= 0) continue;
            Line($"{slot} = nullptr;");
            referenceSlots[i] = referenceSlots[--activeReferences];
            referenceSlots[activeReferences] = slot;
        }
    }
}
