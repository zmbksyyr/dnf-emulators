using System.Text;

namespace Serve100.Host;

// Use the current client's inventory artwork, never an arbitrary path supplied by a browser.
// One small stylesheet per client session, not a request for each slot and button.
internal static class GmInventorySkin
{
    internal sealed record SkinFrame(string Name, string Path, int Index);
    internal static IReadOnlyList<SkinFrame> Frames { get; } = CreateFrames();

    internal static string Build(ItemIconService icons)
    {
        var css = new StringBuilder(".bag-window,.cargo-manager{");
        foreach (var (name, path, index) in Frames)
        {
            if (icons.TryGetPng(path, index, out var png))
                css.Append("--dnf-").Append(name).Append(":url(data:image/png;base64,")
                    .Append(Convert.ToBase64String(png)).Append(");");
        }
        return css.Append('}').ToString();
    }

    // The server stylesheet and browser-local renderer must use the same frame numbers.
    private static IReadOnlyList<SkinFrame> CreateFrames()
    {
        var frames = new List<SkinFrame>();
        void Frame(string name, string sheet, int index) => frames.Add(new(name, sheet + ".img", index));
        const string bag = "interface/newstyle/windows/inventory/inventory";
        Frame("forest", bag, 0);
        Frame("rays", bag, 178);
        Frame("bar", bag, 2);
        Frame("fill", bag, 1);
        Frame("cash", bag, 3);
        Frame("gold", bag, 7);
        Frame("wallet", bag, 105);
        Frame("slot", bag, 49);
        Frame("dress", bag, 50);
        Frame("armor", bag, 54);
        Frame("list", bag, 73);
        Frame("settings", bag, 77);
        Frame("search", bag, 94);
        Frame("switch", bag, 128);
        Frame("shirt", bag, 172);
        Frame("gem", bag + "_cn", 1);
        Frame("shield", bag + "_cn", 26);
        const string common = "interface/windowcommon";
        Frame("tab", common, 110);
        Frame("hover", common, 111);
        Frame("active", common, 112);
        Frame("pin", common, 455);
        Frame("pinned", common, 459);
        Frame("close", common, 42);
        Frame("book", common, 315);
        Frame("title", common, 483);
        Frame("wallet-short", bag, 13);
        Frame("cube-panel", "interface2/cubecontract/cubeinventory", 0);
        Frame("contract", "interface2/cubecontract/cubeinventory", 1);
        Frame("soul-panel", "interface2/soulstorage/soulinventory", 0);
        Frame("show-cubes", "interface2/soulstorage/soulinventory", 1);
        Frame("show-souls", "interface2/soulstorage/soulinventory", 5);
        Frame("medal", bag, 111);
        Frame("medal-empty", bag, 112);
        Frame("medal-gem", bag, 113);
        Frame("talisman", "interface2/inventory/talisman/talisman", 0);
        Frame("sockets", "interface2/inventory/talisman/talisman", 15);
        Frame("help", common, 469);
        Frame("blue", common, 12);
        Frame("scroll-up", common, 16);
        Frame("scroll-down", common, 22);
        GmSpecialSkin.Append(Frame);
        GmWeiyangSkin.Append(Frame);
        GmCargoSkin.Append(Frame);
        return frames.AsReadOnly();
    }
}
