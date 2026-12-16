using System;
using System.Collections.Generic;

namespace FreshRoot;

public static partial class Packets
{
    // C2S 1113 失败回执：客户端收到 0 才会退出“合成中”状态，不能像其他未知包一样直接不回复。
    public static byte[] AbsoluteAvatarRejected() => new byte[] { 0, 0, 0 };

    public static byte[] AbsoluteAvatarAccepted(uint product, ushort ability, ushort outputSlot, ushort[] inputSlots)
    {
        byte[] body = new byte[55];
        body[0] = 1;
        BitConverter.GetBytes(outputSlot).CopyTo(body, 5);
        BitConverter.GetBytes(product).CopyTo(body, 7);
        BitConverter.GetBytes(ability).CopyTo(body, 11);
        for (int i = 0; i < 8; i++)
            BitConverter.GetBytes(i < inputSlots.Length ? inputSlots[i] : (ushort)0xFFFF).CopyTo(body, 15 + i * 2);
        return body;
    }

    // C2S 99 失败回执。
    public static byte[] CompoundAvatarRejected() => new byte[] { 0, 0, 0 };

    // C2S 99 成功回执：扣款列表 + 1~2 个结果；结果后带两个空 Block（首饰/染色细节），只有一个结果时补空元组。
    public static byte[] CompoundAvatarAccepted(CompoundAvatarRequest request,
        IReadOnlyList<(int Slot, long ItemId, ushort Ability)> products)
    {
        if (products.Count is < 1 or > 2) throw new InvalidOperationException("普通装扮合成结果数量不合法");
        var list = new List<byte>(128);
        void U8(byte v) => list.Add(v);
        void U16(ushort v) { list.Add((byte)v); list.Add((byte)(v >> 8)); }
        void U32(uint v)
        {
            list.Add((byte)v); list.Add((byte)(v >> 8)); list.Add((byte)(v >> 16)); list.Add((byte)(v >> 24));
        }
        U8(1); U8(3); U8(0); U16(request.Source); U32(1);
        U8(1); U16(request.First); U32(1);
        U8(1); U16(request.Second); U32(1);
        foreach (var p in products)
        {
            U16((ushort)p.Slot);
            U32((uint)p.ItemId);
            U32(0); // 永久时装剩余秒数为 0
            U16(p.Ability);
            U32(0); // 空的镶嵌/颜色细节块
            U32(0);
        }
        if (products.Count == 1)
        {
            U16(0xFFFF); U32(0); U32(0); U16(0);
        }
        return list.ToArray();
    }
}