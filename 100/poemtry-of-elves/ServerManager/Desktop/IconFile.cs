internal static class IconFile
{
    public static long Key(int id, string kind)
    {
        long family = kind switch { "equipment" => 1, "creature" => 2, "skin" => 3, _ => 0 };
        return family << 32 | (uint)id;
    }

    public const int Magic = 0x31434941; // AIC1
    public const int Header = 16, Entry = 20;
    public const int MaxBytes = 1024 * 1024;
}
