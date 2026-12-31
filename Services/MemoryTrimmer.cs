using System;
using System.Runtime;
using System.Runtime.InteropServices;

namespace ClaudeIsland.Services;

/// <summary>
/// Devolve memória ao Windows quando a ilha está parada: coleta de lixo completa e "esvazia" o working set
/// (o número que aparece no Gerenciador de Tarefas). O que for preciso volta sozinho, sob demanda.
/// </summary>
internal static class MemoryTrimmer
{
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr hProcess);

    public static void Trim()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch { }
    }
}
