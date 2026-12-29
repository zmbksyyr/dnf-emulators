using System;
using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record PurchaseGiftMail(Guid Request, string Sender, IReadOnlyList<MailAttachment> Attachments, long ExpiresAt);
