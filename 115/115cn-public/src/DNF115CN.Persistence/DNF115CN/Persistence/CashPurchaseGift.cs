namespace DNF115CN.Persistence;

public sealed record CashPurchaseGift(string EventKey, long ExpectedCount, uint Quantity, PurchaseGiftMail? Mail);
