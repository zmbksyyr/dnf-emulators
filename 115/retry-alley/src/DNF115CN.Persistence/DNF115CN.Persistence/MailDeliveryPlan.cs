using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record MailDeliveryPlan(IReadOnlyList<CashShopDelivery> Items, IReadOnlyList<InventoryStackUpdate> Updates);
