using System.ComponentModel;

// Every installer reads a retained handle while its owned game is suspended.
// A terminal snapshot thread has no active native frame. A live thread with
// an unavailable context must defer installation, never authorize a patch.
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
            // ERROR_GEN_FAILURE can occur while a snapshot thread is still
            // live but its context is unavailable. Resume and let the existing
            // bounded startup loop obtain a fresh snapshot on its next pass.
            if(error is Win32Exception { NativeErrorCode:31 })return true;
            throw;
        }
    }
}
