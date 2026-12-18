using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public interface ISshMasterClient
{
    event Action<CommandLogEntry>? CommandLogged;

    Task<ServerInfoResult> ProbeServerAsync(Server server, AppSettings settings, CancellationToken ct = default);
    Task<WgKeyEnsureResult> EnsureWgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default);
}
