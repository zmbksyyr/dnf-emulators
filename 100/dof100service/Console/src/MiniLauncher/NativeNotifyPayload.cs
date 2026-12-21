// Generated from the in-process output of DNF100CN.Launcher.Kernel.dll on the pinned WeGame client.
// Regenerate with devtools-x/work/memdump/gen_native_notify_payload.py; do not edit by hand.
// 2026-12-17: block 0 now admits every class0/class1 opcode the TerSafe gate rejects (allow-list tails jump to the accept exit).
internal static class NativeNotifyPayload
{
    public const long ImageBase = 0x140000000;
    public const string BlocksSha256 = "b32c680c66e53e339cacb757758bafe757481adfb7c5c8d27f40f8d2caf02c8d";

    public static readonly BlockSpec[] Blocks =
    [
        new(0x15000000, 0x3000, "74121391fa0d6fb30578e2bf745339ffa8e5ae194577fa374e72d9daadcc78dc"),
        new(0x15010000, 0x1000, "6c239b2f1b3c13f97e5eb4c37e0e9fada1a7a5c3aa52618979df576e6fbd93bf"),
        new(0x15020000, 0x2000, "1686fa49f0ee1bc91f0ef7b7efb52b71cbf08aefd67bda4a4db3517e7f73af35"),
        new(0x15030000, 0x1000, "994790caa553035da4e99feb1b5e13979823874579ad3c2dc402b8379c7ec937"),
        new(0x15040000, 0x1000, "f7e7272d27bcdcfbf75fda2d4025893bbf0e8824e46fa4e15f1f007e177367a7"),
        new(0x15050000, 0x1000, "a645485eaf802f791951f692484955d78ebf32e2c6b59116cb4e7e1d7ddfe192"),
        new(0x15060000, 0x1000, "868fc640942a7a0086f63b04925aa460460d667c60457439cfe6387d0d1202f6"),
        new(0x15070000, 0x1000, "53af7c8c054d4c712fbdbe4506925d97546e492e9ad06ec396f8215b5b5a2d0f"),
        new(0x15080000, 0x1000, "8107927f4d80955e99efc3353e4d620fa4e7611fa0bcbd71691047f0615fd715"),
        new(0x15090000, 0x1000, "ba4a7a5c38143f0b1c3f16b01156804972ccc2f7fc273b373e1f3c04ce547f45"),
        new(0x150A0000, 0x1000, "8a46b0792b249d99a5cc7046f4063f0c4f94fbeb17ebbb0f18b0d35a86aeaf8d"),
    ];

    public static readonly PatchSpec[] Patches =
    [
        new(0x00F68D64, "C6831407000000C6831607000000", "C783140700000000000090909090"),
        new(0x00F6D073, "C68314070000004533C033D2", "33D2668993140700004533C0"),
        new(0x00F6D35A, "92D59D04", "A22C0D14"),
        new(0x01B2C4A1, "E30000", "3B5713"),
        new(0x01B2E9E5, "BE0000", "165713"),
        new(0x02B7C21C, "0F85F2000000", "E9F300000090"),
        new(0x02C1E555, "74", "EB"),
        new(0x02C1E5E5, "74", "EB"),
        new(0x032E3B59, "4883C4205EC3", "E9A2C4D91190"),
        new(0x035B1D5A, "837D7F2B0F8588060000", "E9D7E2AD119090909090"),
        new(0x03A5EE2C, "C0095901", "D0115A11"),
        new(0x03B2A35E, "0C", "02"),
        new(0x03B2C8BC, "837C24502B0F85F7000000", "E93F375611909090909090"),
        new(0x03B2DF00, "837C24502B7571", "E9162156119090"),
        new(0x03C35142, "411A01", "AE4111"),
        new(0x03F97AA6, "41B001", "4532C0"),
        new(0x04105EDD, "8E", "95"),
        new(0x04A2CBE9, "43FAF5FF", "13346410"),
        new(0x04C466A0, "405348", "30C0C3"),
        new(0x04F2D61C, "D04BB1FE", "772A1310"),
        new(0x04F2D663, "A9110B00", "99291310"),
        new(0x04F2D6D3, "194BB1FE", "C0291310"),
        new(0x04F2E2E1, "2B050B00", "1B1D1310"),
        new(0x04F3437F, "8DA40A00", "7DBC1210"),
        new(0x04F343F3, "F9DDB0FE", "A0BC1210"),
        new(0x04F89840, "1CE60AFE", "BC670810"),
        new(0x04F99DAD, "83FF0F7E", "909090EB"),
        new(0x04FA617D, "DF1C09FE", "7F9E0610"),
        new(0x04FD0620, "2CF80100", "DCF90410"),
        new(0x05071143, "A9BF0100", "D9F3FB0F"),
        new(0x05071176, "76BF0100", "A6F3FB0F"),
        new(0x0508550C, "48BA4201", "90ADFA0F"),
        new(0x050BE761, "A0000000", "21FEFFFF"),
        new(0x0513AD03, "FF15A7170402", "E8F852EF0F90"),
        new(0x051D22D9, "FF15D1A1FA01", "E822DDE50F90"),
        new(0x051D26DA, "FF15D09DFA01", "E821D9E50F90"),
        new(0x051D2A1F, "FF158B9AFA01", "E8DCD5E50F90"),
        new(0x062EAD4C, "14621C00", "505AD40E"),
        new(0x062EAD89, "D7611C00", "135AD40E"),
    ];

    internal readonly record struct BlockSpec(int rva, int length, string sha256);
    internal readonly record struct PatchSpec(int rva, string beforeHex, string afterHex);
}
