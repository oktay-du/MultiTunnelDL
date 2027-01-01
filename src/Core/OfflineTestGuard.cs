using System.Runtime.CompilerServices;

namespace MultiTunnelDL.Core;

// Process wide, so a new Task, thread or ExecutionContext cannot escape the test boundary.
// Only the offline test entry point seals it. There is no environment switch to unseal it.
public static class OfflineTestGuard
{
    private static int sealedProcess;
    private static string? violation;
    public static bool IsSealed => Active;
    internal static bool Active => Volatile.Read(ref sealedProcess) != 0;
    internal static void Seal() => Interlocked.Exchange(ref sealedProcess, 1);

    public static void RequireLive([CallerMemberName] string operation = "")
    {
        if (!Active) return;
        Interlocked.CompareExchange(ref violation, operation, null);
        throw new InvalidOperationException($"{I18n.Diagnostic("Offline test has prevented system access (", "c18dea58d952")}{operation}).");
    }

    // A catch/retry path must not turn a prohibited call into a passing test.
    internal static void Verify()
    {
        if (Volatile.Read(ref violation) is { } operation)
            throw new InvalidOperationException($"{I18n.Diagnostic("Prohibited system access in offline test (", "96b2e1fb316f")}{operation}).");
    }
}
