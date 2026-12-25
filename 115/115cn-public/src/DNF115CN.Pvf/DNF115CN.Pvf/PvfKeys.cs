using System;

namespace DNF115CN.Pvf;

public static class PvfKeys
{
    public const int Aes256KeyLength = 32;

    // 公开源码不包含私有资源的访问材料。
    public static byte[] Aes256Key => throw new InvalidOperationException("公开版未提供本地资源密钥。");
}
