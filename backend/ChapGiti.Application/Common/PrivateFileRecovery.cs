namespace ChapGiti.Application.Common;

public static class PrivateFileRecovery
{
    // The caller supplies only objects created by this failed operation. SQL may
    // already have committed even when the client did not receive its acknowledgement.
    public static async Task RemoveUnreferenced(IEnumerable<string> written, Func<string,Task<bool>> referenced, Action<string> remove)
    {
        foreach (var key in written)
        {
            try
            {
                if (!await referenced(key)) remove(key);
            }
            catch (Exception)
            {
                // Keep the bytes and the original business exception. Operations can
                // compare private storage with SQL after connectivity is restored.
                System.Diagnostics.Trace.TraceWarning("Private file reconciliation deferred.");
            }
        }
    }
}
