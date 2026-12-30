using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static class Game
{
    private sealed class State
    {
        public int Sequence;
    }

    private static State? s_state;
    private static int s_initializations;

    // Probe startup of a library without Main, including repeated native init calls.
#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Initialize()
    {
        s_initializations++;
        s_state = new State();
    }
#pragma warning restore CA2255

    // Both hosts serialize callbacks on their process's Android main thread.
    [UnmanagedCallersOnly(EntryPoint = "game_event")]
    public static int OnEvent(int kind)
    {
        try
        {
            if (kind < 1 || kind > 4) return -1;
            if (kind == 2) GC.Collect(); // Exercise the static root before reading it.
            if (s_initializations != 1 || s_state is null) return -2;
            return ++s_state.Sequence;
        }
        catch
        {
            return -3;
        }
    }
}
