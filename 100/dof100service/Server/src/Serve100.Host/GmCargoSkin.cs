namespace Serve100.Host;

internal static class GmCargoSkin
{
    internal static void Append(Action<string,string,int> frame)
    {
        const string safe="interface/newstyle/windows/safe/safe";
        const string common="interface/windowcommon";
        frame("cargo-title",safe+"_title/safe_title",9);
        frame("cargo-meter",safe,0);
        frame("cargo-weight",safe,3);
        frame("cargo-lock",common,142);
        frame("cargo-expand",common,426);
        frame("cargo-gold",common,370);
        frame("cargo-button",common,12);
        frame("cargo-button-hover",common,13);
    }
}
