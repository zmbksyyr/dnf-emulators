namespace Serve100.Host;

internal static class GmSpecialSkin
{
    internal static void Append(Action<string,string,int> frame)
    {
        const string sheet = "interface/newstyle/windows/inventory/inventory";
        frame("avatar-base", sheet, 104);
        frame("avatar-emblems", sheet, 90);
        frame("avatar-emblems-hover", sheet, 91);
        frame("avatar-light", sheet, 179);
        frame("avatar-skin", sheet, 159);
        frame("avatar-title", sheet, 136);
        frame("avatar-closet", sheet, 137);
        frame("pet-base", sheet, 12);
        frame("pet-light", sheet, 180);
        frame("pet-skin", sheet, 119);
    }
}
