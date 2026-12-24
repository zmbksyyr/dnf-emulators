using Renci.SshNet.Sftp;

namespace SshManager;

public static class SftpPermissions
{
    // SSH.NET accepts octal digits written as decimal integers, not POSIX bitmasks.
    public const short PrivateDirectory = 700;
    public const short PrivateFile = 600;
    public const short ExecutableFile = 755;
    public const short RegularFile = 644;

    public static short FromAttributes(SftpFileAttributes attributes) => (short)(
        (attributes.IsUIDBitSet ? 4000 : 0) + (attributes.IsGroupIDBitSet ? 2000 : 0)
        + (attributes.IsStickyBitSet ? 1000 : 0)
        + (attributes.OwnerCanRead ? 400 : 0) + (attributes.OwnerCanWrite ? 200 : 0)
        + (attributes.OwnerCanExecute ? 100 : 0) + (attributes.GroupCanRead ? 40 : 0)
        + (attributes.GroupCanWrite ? 20 : 0) + (attributes.GroupCanExecute ? 10 : 0)
        + (attributes.OthersCanRead ? 4 : 0) + (attributes.OthersCanWrite ? 2 : 0)
        + (attributes.OthersCanExecute ? 1 : 0));
}
