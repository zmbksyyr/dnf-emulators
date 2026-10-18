using System.ComponentModel;

// Every installer reads a retained handle while its owned game is suspended.
// A terminal snapshot thread has no active native frame. Unconfirmed errors
// remain errors; they must never authorize a patch over a live consumer.
internal static class OwnedThreadInspection
{
    internal static bool HasActiveFrame(Func<uint> readExitCode, Func<bool> inspect)
    {
        const uint StillActive=259;
        if(readExitCode()!=StillActive)return false;
        try { return inspect(); }
        catch(Exception error) when(error is Win32Exception or InvalidDataException)
        {
            if(readExitCode()!=StillActive)return false;
            throw;
        }
    }
}
