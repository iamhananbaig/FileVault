namespace FileVault.Core;

internal static class Retry
{
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(10);

    /// <summary>Doubles the wait after each failure (P4).</summary>
    public static TimeSpan Wait(TimeSpan first, int failures)
    {
        var wait = first * Math.Pow(2, Math.Min(failures, 10));
        return wait < Longest ? wait : Longest;
    }

    /// <summary>Problems that may pass by themselves: the share, the network, the server or the sign-in.</summary>
    public static bool IsTemporary(Exception error) => error switch
    {
        ApiException api => api.IsTemporary,
        IOException or UnauthorizedAccessException or HttpRequestException => true,
        _ => false,
    };
}
