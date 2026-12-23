using System;

namespace Serve100.Host;

internal static class GmWeiyangSkin
{
    internal static void Append(Action<string,string,int> frame)
    {
        const string odd="interface2/inventory/odd/odd";
        frame("wy-base",odd,0);
        frame("wy-runes",odd,2);
    }
}
