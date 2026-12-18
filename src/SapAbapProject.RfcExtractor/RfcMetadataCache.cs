using System.Runtime.InteropServices;

namespace SapAbapProject.RfcExtractor;

/// <summary>
/// Access to the NW RFC SDK repository cache. The SDK caches every function
/// description per system ID for the lifetime of the process, and reconnecting
/// does not clear it; <c>SapNwRfc</c> exposes no way to invalidate it. After a
/// function module interface changed in SAP, the cached description has to be
/// removed or the old parameter list keeps being used.
/// </summary>
internal static class RfcMetadataCache
{
    // RFC_ERROR_INFO is about 1.8 KB (two ints plus fixed UTF-16 buffers); the
    // content is not needed, so an oversized scratch buffer stands in for it.
    private const int ErrorInfoBufferSize = 4096;

    [DllImport("sapnwrfc", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RfcRemoveFunctionDesc(string repositoryId, string functionName, IntPtr errorInfo);

    /// <summary>
    /// Removes the cached description of <paramref name="functionName"/> for the
    /// system <paramref name="systemId"/>. Returns false when nothing was removed
    /// (not cached, or the SDK export is unavailable).
    /// </summary>
    public static bool RemoveFunction(string systemId, string functionName)
    {
        if (string.IsNullOrWhiteSpace(systemId) || string.IsNullOrWhiteSpace(functionName))
            return false;

        var errorInfo = Marshal.AllocHGlobal(ErrorInfoBufferSize);
        try
        {
            return RfcRemoveFunctionDesc(systemId, functionName.ToUpperInvariant(), errorInfo) == 0;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(errorInfo);
        }
    }
}
