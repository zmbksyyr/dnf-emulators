using System;
using System.Net;

namespace DNF115CN.Server.Hosting;

public sealed record ListenerDefinition(int Port, IConnectionHandler Handler, TimeSpan WriteGap, TimeSpan IdleTimeout, IPAddress? BindAddress = null);
