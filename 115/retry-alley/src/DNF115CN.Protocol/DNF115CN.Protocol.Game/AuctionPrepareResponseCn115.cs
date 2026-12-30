using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

/// <summary>Real C182 success consumer 144f7eb10 reads69 bytes after the success envelope.</summary>
public sealed record AuctionPrepareResponseCn115(byte ViewKind, int AveragePrice,
    int[] UnitPrices, int[] Quantities, bool UseAccountVaultGold = false)
{
    public const int PayloadLength = 69;
    public const int PriceBandCount = 6;

    public byte[] BuildPayload()
    {
        if (ViewKind != 0 || AveragePrice < 0 || UnitPrices?.Length != PriceBandCount
            || Quantities?.Length != PriceBandCount
            || UnitPrices.Any(value => value < 0) || Quantities.Any(value => value < 0))
            throw new InvalidDataException("Invalid C182 market preview");
        for (int i = 0; i < PriceBandCount; i++)
            if ((UnitPrices[i] == 0) != (Quantities[i] == 0))
                throw new InvalidDataException("C182 price/quantity band must be jointly empty or positive");
        byte[] body = new byte[PayloadLength];
        body[0] = ViewKind;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), AveragePrice);
        // valueB(+5) and the first two unused byte fields(+57,+58) stay zero.
        for (int i = 0; i < PriceBandCount; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(9 + i * 4), UnitPrices[i]);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(33 + i * 4), Quantities[i]);
        }
        body[59] = UseAccountVaultGold ? (byte)1 : (byte)0;
        // Optional cache helper flag(+60), its key(+61), and recommendation
        // price(+65) are explicitly disabled; they are not listing duration.
        return body;
    }

    public byte[] BuildSuccessBody()
    {
        byte[] body = new byte[PayloadLength + 1];
        body[0] = 1;
        BuildPayload().CopyTo(body, 1);
        return body;
    }
}
