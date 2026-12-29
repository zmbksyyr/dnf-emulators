using System;
using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record SpecialDungeonMail(Guid Request, string Sender, long CreatedAt, long ExpiresAt, IReadOnlyList<MailAttachment> Attachments);
