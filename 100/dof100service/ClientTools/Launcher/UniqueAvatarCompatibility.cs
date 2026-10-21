using static Native;

internal static partial class Program
{
    // Pinned UniqueAvatarMakeWindow reset clears +714 and +716 but leaves the
    // intervening pending flag +715 uninitialized. +717 is structure padding
    // (allocation size718). Clear the complete flag word without bypassing any
    // material, animation, rate or server-result checks.
    internal const int UniqueAvatarResetSite=0xF509B4;
    internal const string UniqueAvatarResetOriginal="C6831407000000C6831607000000";
    internal const string UniqueAvatarResetFixed="C783140700000000000090909090";
    static void TryPatchUniqueAvatarReset(Target target)
    {
        TryPatchUniqueAvatarResultDisplay(target);
        if(target.UniqueAvatarReset)return;
        var original=Convert.FromHexString(UniqueAvatarResetOriginal);
        long at=target.Base+UniqueAvatarResetSite;
        if(Read(target.Handle,at,original.Length)?.SequenceEqual(original)!=true)return;
        Suspend(target);
        try
        {
            if(Read(target.Handle,at,original.Length)?.SequenceEqual(original)!=true)
                throw new IOException("神器装扮窗口初始化入口发生变化。");
            try
            {
                var replacement=Convert.FromHexString(UniqueAvatarResetFixed);
                WriteCode(target.Handle,at,replacement);
                if(Read(target.Handle,at,replacement.Length)?.SequenceEqual(replacement)!=true)
                    throw new IOException("神器装扮窗口初始化补丁复验失败。");
                target.UniqueAvatarReset=true;
                Log("Unique avatar pending flag initialized; original material and server-result checks retained");
            }
            catch {WriteCode(target.Handle,at,original);throw;}
        }
        finally {Resume(target);}
    }
}
