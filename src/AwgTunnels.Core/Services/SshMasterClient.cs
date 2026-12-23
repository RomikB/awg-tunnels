using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AwgTunnels.Core.Models;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace AwgTunnels.Core.Services;

public sealed class SshMasterClient : ISshMasterClient, IDisposable
{
    private static readonly TimeSpan SingleConnectTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MultiConnectTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);

    private readonly ConcurrentDictionary<string, PooledSession> _sessions = new(StringComparer.Ordinal);
    private bool _disposed;

    public event Action<CommandLogEntry>? CommandLogged;

    public async Task<ServerInfoResult> ProbeServerAsync(Server server, AppSettings settings, CancellationToken ct = default)
    {
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, "info --json", ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseInfo(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"Master script returned ok=false (exit {exitCode}).");
        return result;
    }

    public async Task<SelfUpdateResult> SelfUpdateAsync(
        Server server,
        AppSettings settings,
        string? refName = null,
        CancellationToken ct = default)
    {
        var args = new StringBuilder("self-update");
        if (!string.IsNullOrWhiteSpace(refName))
            args.Append(" --ref ").Append(ShellQuote(refName.Trim()));
        args.Append(" --json");

        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args.ToString(), ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseSelfUpdate(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"Self-update failed (exit {exitCode}).");
        return result;
    }

    public async Task<WgKeyEnsureResult> EnsureWgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default)
    {
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, "wg key-ensure --json", ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseWgKeyEnsure(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"Master script returned ok=false (exit {exitCode}).");
        return result;
    }

    public async Task<WgCreateResult> CreateWgInterfaceAsync(
        Server server,
        AppSettings settings,
        WgCreateRequest request,
        CancellationToken ct = default)
    {
        var args = new StringBuilder("wg create");
        args.Append(" --iface ").Append(ShellQuote(request.InterfaceName));
        args.Append(" --ipv4 ").Append(ShellQuote(request.LocalIpv4Cidr));
        args.Append(" --ipv6 ").Append(ShellQuote(request.LocalIpv6Cidr));
        if (!string.IsNullOrWhiteSpace(request.PeerPublicKey))
            args.Append(" --peer-pubkey ").Append(ShellQuote(request.PeerPublicKey.Trim()));
        if (!string.IsNullOrWhiteSpace(request.PeerIpv4Allowed))
            args.Append(" --peer-ipv4 ").Append(ShellQuote(request.PeerIpv4Allowed.Trim()));
        if (!string.IsNullOrWhiteSpace(request.PeerIpv6Allowed))
            args.Append(" --peer-ipv6 ").Append(ShellQuote(request.PeerIpv6Allowed.Trim()));

        if (request.ListenPort.HasValue && request.ListenPort.Value > 0)
            args.Append(" --listen-port ").Append(request.ListenPort.Value);

        if (!string.IsNullOrWhiteSpace(request.Endpoint))
            args.Append(" --endpoint ").Append(ShellQuote(request.Endpoint.Trim()));

        args.Append(" --keepalive ").Append(request.KeepaliveSeconds);
        if (request.Transit)
            args.Append(" --transit");
        if (request.Force)
            args.Append(" --force");
        args.Append(" --json");

        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args.ToString(), ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseWgCreate(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"wg create failed (exit {exitCode}).");
        return result;
    }

    public async Task<WgSetPeerResult> SetWgPeerAsync(
        Server server,
        AppSettings settings,
        WgSetPeerRequest request,
        CancellationToken ct = default)
    {
        var args = new StringBuilder("wg set-peer");
        args.Append(" --iface ").Append(ShellQuote(request.InterfaceName));
        args.Append(" --peer-pubkey ").Append(ShellQuote(request.PeerPublicKey.Trim()));
        if (!string.IsNullOrWhiteSpace(request.PeerIpv4Allowed))
            args.Append(" --peer-ipv4 ").Append(ShellQuote(request.PeerIpv4Allowed.Trim()));
        if (!string.IsNullOrWhiteSpace(request.PeerIpv6Allowed))
            args.Append(" --peer-ipv6 ").Append(ShellQuote(request.PeerIpv6Allowed.Trim()));
        if (!string.IsNullOrWhiteSpace(request.Endpoint))
            args.Append(" --endpoint ").Append(ShellQuote(request.Endpoint.Trim()));
        if (request.KeepaliveSeconds > 0)
            args.Append(" --keepalive ").Append(request.KeepaliveSeconds);
        if (request.Transit)
            args.Append(" --transit");
        args.Append(" --json");

        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args.ToString(), ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseWgSetPeer(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"wg set-peer failed (exit {exitCode}).");
        return result;
    }

    public async Task<WgSetTransitResult> SetWgTransitAsync(
        Server server,
        AppSettings settings,
        string interfaceName,
        bool enabled,
        string? peerIpv4Allowed = null,
        string? peerIpv6Allowed = null,
        CancellationToken ct = default)
    {
        var args = new StringBuilder("wg set-transit");
        args.Append(" --iface ").Append(ShellQuote(interfaceName));
        args.Append(" --enabled ").Append(enabled ? "true" : "false");
        if (!string.IsNullOrWhiteSpace(peerIpv4Allowed))
            args.Append(" --peer-ipv4 ").Append(ShellQuote(peerIpv4Allowed.Trim()));
        if (!string.IsNullOrWhiteSpace(peerIpv6Allowed))
            args.Append(" --peer-ipv6 ").Append(ShellQuote(peerIpv6Allowed.Trim()));
        args.Append(" --json");

        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args.ToString(), ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseWgSetTransit(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"wg set-transit failed (exit {exitCode}).");
        return result;
    }

    public async Task<WgIngressSyncResult> SyncWgIngressAsync(
        Server server,
        AppSettings settings,
        WgIngressSyncRequest request,
        CancellationToken ct = default)
    {
        var peersText = BuildIngressPeersPayload(request.Peers);
        var peersB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(peersText));

        var args = new StringBuilder("wg ingress-sync");
        args.Append(" --iface ").Append(ShellQuote(request.InterfaceName));
        args.Append(" --ipv4 ").Append(ShellQuote(request.GatewayIpv4Cidr));
        args.Append(" --ipv6 ").Append(ShellQuote(request.GatewayIpv6Cidr));
        args.Append(" --listen-port ").Append(request.ListenPort);
        if (server.Backend == ServerBackend.MikroTik && request.SkipFirewall)
            args.Append(" --no-firewall");
        if (!string.IsNullOrEmpty(peersB64))
            args.Append(" --peers-b64 ").Append(ShellQuote(peersB64));
        args.Append(" --json");

        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args.ToString(), ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseWgIngressSync(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"wg ingress-sync failed (exit {exitCode}).");
        return result;
    }

    public async Task<WgDeleteResult> DeleteWgInterfaceAsync(
        Server server,
        AppSettings settings,
        string interfaceName,
        CancellationToken ct = default)
    {
        var args = $"wg delete --iface {ShellQuote(interfaceName)} --json";
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args, ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseWgDelete(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"wg delete failed (exit {exitCode}).");
        return result;
    }

    public async Task<WgStatusResult> GetWgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default)
    {
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, "wg status --json", ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseWgStatus(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"wg status failed (exit {exitCode}).");
        return result;
    }

    public async Task<WgKeyEnsureResult> EnsureAwgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default)
    {
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, "awg key-ensure --json", ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseWgKeyEnsure(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"awg key-ensure failed (exit {exitCode}).");
        return result;
    }

    internal static string BuildAwgIngressSyncArgs(WgIngressSyncRequest request)
    {
        var awg = request.AwgParams
            ?? throw new InvalidOperationException("Параметры обфускации AmneziaWG не заданы.");
        var validationErrors = awg.Validate();
        if (validationErrors.Count > 0)
            throw new InvalidOperationException(string.Join(" ", validationErrors));

        var peersText = BuildIngressPeersPayload(request.Peers);
        var peersB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(peersText));

        // For inbound hubs, do not send client-only Jc/Jmin/Jmax or I1..I5 to the server.
        // For OutboundInitiator (reverse 1-to-1), our server initiates the handshake, so send them and omit server-only DisableCookies.
        var args = new StringBuilder("awg ingress-sync");
        args.Append(" --iface ").Append(ShellQuote(request.InterfaceName));
        args.Append(" --ipv4 ").Append(ShellQuote(request.GatewayIpv4Cidr));
        args.Append(" --ipv6 ").Append(ShellQuote(request.GatewayIpv6Cidr));
        args.Append(" --listen-port ").Append(request.ListenPort);
        if (request.IsOutboundInitiator && awg.Jc > 0)
        {
            args.Append(" --jc ").Append(awg.Jc);
            args.Append(" --jmin ").Append(awg.Jmin);
            args.Append(" --jmax ").Append(awg.Jmax);
        }
        args.Append(" --s1 ").Append(awg.S1);
        args.Append(" --s2 ").Append(awg.S2);
        args.Append(" --s3 ").Append(awg.S3);
        args.Append(" --s4 ").Append(awg.S4);
        args.Append(" --h1 ").Append(ShellQuote(awg.H1.Trim()));
        args.Append(" --h2 ").Append(ShellQuote(awg.H2.Trim()));
        args.Append(" --h3 ").Append(ShellQuote(awg.H3.Trim()));
        args.Append(" --h4 ").Append(ShellQuote(awg.H4.Trim()));
        if (awg.Version == AwgVersion.V3_1)
        {
            if (!string.IsNullOrWhiteSpace(awg.HeaderProtectionKey))
                args.Append(" --header-protection-key ").Append(ShellQuote(awg.HeaderProtectionKey.Trim()));
            if (awg.RandomTrailers)
                args.Append(" --random-trailers on");
            if (!request.IsOutboundInitiator && awg.DisableCookies)
                args.Append(" --disable-cookies on");
            if (!string.IsNullOrWhiteSpace(awg.ContentPaddingAddition))
                args.Append(" --content-padding-addition ").Append(ShellQuote(awg.ContentPaddingAddition.Trim()));
        }
        if (request.IsOutboundInitiator)
        {
            if (!string.IsNullOrWhiteSpace(awg.I1)) args.Append(" --i1 ").Append(ShellQuote(awg.I1.Trim()));
            if (!string.IsNullOrWhiteSpace(awg.I2)) args.Append(" --i2 ").Append(ShellQuote(awg.I2.Trim()));
            if (!string.IsNullOrWhiteSpace(awg.I3)) args.Append(" --i3 ").Append(ShellQuote(awg.I3.Trim()));
            if (!string.IsNullOrWhiteSpace(awg.I4)) args.Append(" --i4 ").Append(ShellQuote(awg.I4.Trim()));
            if (!string.IsNullOrWhiteSpace(awg.I5)) args.Append(" --i5 ").Append(ShellQuote(awg.I5.Trim()));
        }
        if (!string.IsNullOrEmpty(peersB64))
            args.Append(" --peers-b64 ").Append(ShellQuote(peersB64));
        args.Append(" --json");
        return args.ToString();
    }

    public async Task<WgIngressSyncResult> SyncAwgIngressAsync(
        Server server,
        AppSettings settings,
        WgIngressSyncRequest request,
        CancellationToken ct = default)
    {
        var args = BuildAwgIngressSyncArgs(request);

        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args, ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseWgIngressSync(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"awg ingress-sync failed (exit {exitCode}).");
        return result;
    }

    public async Task<WgDeleteResult> DeleteAwgInterfaceAsync(
        Server server,
        AppSettings settings,
        string interfaceName,
        CancellationToken ct = default)
    {
        var args = $"awg delete --iface {ShellQuote(interfaceName)} --json";
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args, ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseWgDelete(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"awg delete failed (exit {exitCode}).");
        return result;
    }

    public async Task<AwgStatusResult> GetAwgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default)
    {
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, "awg status --json", ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseAwgStatus(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"awg status failed (exit {exitCode}).");
        return result;
    }

    public async Task<RouteSyncResult> SyncRoutesAsync(
        Server server,
        AppSettings settings,
        string manifest,
        CancellationToken ct = default)
    {
        var manifestB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(manifest ?? string.Empty));
        var args = $"route sync --manifest-b64 {ShellQuote(manifestB64)} --json";

        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args, ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseRouteSync(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"route sync failed (exit {exitCode}).");
        return result;
    }

    public async Task<RouteStatusResult> GetRouteStatusAsync(
        Server server,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, "route status --json", ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseRouteStatus(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"route status failed (exit {exitCode}).");
        return result;
    }

    public async Task<RouteClearResult> ClearRoutesAsync(
        Server server,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, "route clear --json", ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseRouteClear(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"route clear failed (exit {exitCode}).");
        return result;
    }

    internal static string BuildIngressPeersPayload(IReadOnlyList<WgIngressPeerSpec> peers)
    {
        if (peers.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        foreach (var peer in peers)
        {
            sb.Append(peer.PublicKey.Trim())
              .Append(' ').Append(peer.Ipv4Allowed.Trim())
              .Append(' ').Append(peer.Ipv6Allowed.Trim());

            if (!string.IsNullOrWhiteSpace(peer.Endpoint))
                sb.Append(" endpoint=").Append(peer.Endpoint.Trim());
            if (peer.KeepaliveSeconds.HasValue && peer.KeepaliveSeconds.Value > 0)
                sb.Append(" keepalive=").Append(peer.KeepaliveSeconds.Value);
            if (!string.IsNullOrWhiteSpace(peer.ExtraAllowedIps))
                sb.Append(" extra_allowed=").Append(peer.ExtraAllowedIps.Trim().Replace(" ", ""));
            if (!string.IsNullOrWhiteSpace(peer.PresharedKey))
                sb.Append(" psk=").Append(peer.PresharedKey.Trim());

            sb.Append('\n');
        }
        return sb.ToString();
    }

    public async Task<PingResult> PingAsync(
        Server server,
        AppSettings settings,
        string targetIp,
        int count = 2,
        CancellationToken ct = default)
    {
        var args = $"ping --target {ShellQuote(targetIp.Trim())} --count {Math.Clamp(count, 1, 10)} --timeout 2 --json";
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args, ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParsePing(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"ping failed (exit {exitCode}).");
        return result;
    }

    public async Task<Iperf3ServerStartResult> StartIperf3ServerAsync(
        Server server,
        AppSettings settings,
        string bindIp,
        int port,
        int timeoutSec,
        CancellationToken ct = default)
    {
        var args = $"iperf3-server --bind {ShellQuote(bindIp.Trim())} --port {port} --timeout {Math.Clamp(timeoutSec, 5, 300)} --json";
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args, ct);
        EnsureStdout(stdout, stderr, exitCode);

        var result = MasterScriptParser.ParseIperf3ServerStart(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"iperf3-server failed (exit {exitCode}).");
        return result;
    }

    public async Task<string> RunIperf3ClientAsync(
        Server server,
        AppSettings settings,
        Iperf3ClientRequest request,
        CancellationToken ct = default)
    {
        var proto = request.Protocol == BenchmarkProtocol.Udp ? "udp" : "tcp";
        var args = new StringBuilder("iperf3-client");
        args.Append(" --target ").Append(ShellQuote(request.TargetIp.Trim()));
        if (!string.IsNullOrWhiteSpace(request.BindIp))
            args.Append(" --bind ").Append(ShellQuote(request.BindIp.Trim()));
        args.Append(" --port ").Append(request.Port);
        args.Append(" --protocol ").Append(proto);
        args.Append(" --direction ").Append(ShellQuote(request.Direction));
        args.Append(" --duration ").Append(Math.Clamp(request.DurationSeconds, 1, 60));
        args.Append(" --parallel ").Append(Math.Clamp(request.ParallelStreams, 1, 16));
        if (!string.IsNullOrWhiteSpace(request.PacketLength))
            args.Append(" --length ").Append(ShellQuote(request.PacketLength.Trim()));
        if (!string.IsNullOrWhiteSpace(request.TargetBitrate))
            args.Append(" --bitrate ").Append(ShellQuote(request.TargetBitrate.Trim()));
        args.Append(" --json");

        var cmdTimeout = TimeSpan.FromSeconds(Math.Clamp(request.DurationSeconds, 1, 60) + 35);
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args.ToString(), ct, cmdTimeout);
        EnsureStdout(stdout, stderr, exitCode);

        // If awg-master returned an error wrapper {"ok":false,"error":"..."}, surface it cleanly.
        if (stdout.Contains("\"ok\":false", StringComparison.OrdinalIgnoreCase) && !stdout.Contains("\"end\"", StringComparison.Ordinal))
        {
            var errObj = MasterScriptParser.ParseIperf3ServerStart(stdout);
            throw new InvalidOperationException(errObj.Error ?? $"iperf3-client failed (exit {exitCode}).");
        }

        return stdout;
    }

    public void DisconnectAll()
    {
        foreach (var (_, session) in _sessions)
            session.DisposeClient();
        _sessions.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisconnectAll();
    }

    private static void EnsureStdout(string stdout, string stderr, int exitCode)
    {
        if (string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"Command failed (exit {exitCode}): {stderr.Trim()}");
    }

    internal static string GetMasterScriptPath(Server server) =>
        server.Backend == ServerBackend.MikroTik
            ? AppSettings.MikroTikMasterScriptPath
            : AppSettings.MasterScriptPath;

    internal static string BuildMasterCommand(Server server, string args) =>
        $"sudo -n {ShellQuote(GetMasterScriptPath(server))} {args}";

    private async Task<(int ExitCode, string Stdout, string Stderr)> ExecuteMasterCommandAsync(
        Server server,
        AppSettings settings,
        string args,
        CancellationToken ct,
        TimeSpan? commandTimeoutOverride = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var username = settings.SshUsername.Trim();
        if (string.IsNullOrWhiteSpace(username))
            throw new InvalidOperationException("SSH username is not configured in Settings.");

        var fullCommand = BuildMasterCommand(server, args);
        var effectiveTimeout = commandTimeoutOverride ?? CommandTimeout;
        var sessionKey = GetSessionKey(server);
        var fingerprint = BuildFingerprint(server, settings);
        var session = _sessions.GetOrAdd(sessionKey, _ => new PooledSession());
        var sw = Stopwatch.StartNew();

        await session.Lock.WaitAsync(ct);
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var reusedExisting = session.Client is not null &&
                                     session.Client.IsConnected &&
                                     string.Equals(session.Fingerprint, fingerprint, StringComparison.Ordinal);
                try
                {
                    var client = await EnsureConnectedClientAsync(session, server, settings, username, fingerprint, ct);

                    using var cmd = client.CreateCommand(fullCommand);
                    cmd.CommandTimeout = effectiveTimeout;
                    using var cmdCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cmdCts.CancelAfter(effectiveTimeout);

                    await cmd.ExecuteAsync(cmdCts.Token);
                    var stdout = cmd.Result;
                    var stderr = cmd.Error;
                    var exitCode = cmd.ExitStatus ?? -1;

                    sw.Stop();
                    Log(server.Slug, fullCommand, exitCode == 0, exitCode,
                        string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}".Trim(),
                        sw.ElapsedMilliseconds);

                    return (exitCode, stdout, stderr);
                }
                catch (Exception ex) when (attempt == 0 && reusedExisting && IsConnectionDrop(ex, ct))
                {
                    // Stale pooled session dropped or timed out mid-command; discard and reconnect once.
                    session.DisposeClient();
                }
            }

            throw new InvalidOperationException("SSH command failed after reconnect retry.");
        }
        catch (Exception ex)
        {
            sw.Stop();
            var targetInfo = session.ConnectedAddress is not null ? $" (via {session.ConnectedAddress})" : string.Empty;
            var isInternalTimeout = ex is OperationCanceledException && !ct.IsCancellationRequested;
            var loggedMessage = isInternalTimeout
                ? $"SSH command timed out after {effectiveTimeout.TotalSeconds:0}s."
                : ex.Message;

            if (IsConnectionDrop(ex, ct))
                session.DisposeClient();

            Log(server.Slug, fullCommand, false, null, $"{loggedMessage}{targetInfo}", sw.ElapsedMilliseconds);

            if (isInternalTimeout)
                throw new TimeoutException($"{loggedMessage}{targetInfo}", ex);
            throw;
        }
        finally
        {
            session.Lock.Release();
        }
    }

    private static async Task<SshClient> EnsureConnectedClientAsync(
        PooledSession session,
        Server server,
        AppSettings settings,
        string username,
        string fingerprint,
        CancellationToken ct)
    {
        if (session.Client is not null &&
            session.Client.IsConnected &&
            string.Equals(session.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return session.Client;
        }

        session.DisposeClient();

        var candidates = await SshEndpointResolver.ResolveCandidateIpsAsync(server, ct);
        var perAttemptTimeout = candidates.Count > 1 ? MultiConnectTimeout : SingleConnectTimeout;
        var failures = new List<string>(candidates.Count);

        foreach (var ip in candidates)
        {
            using var keyStream = settings.SshAuthMode == SshAuthMode.InlinePrivateKey
                ? new MemoryStream(Encoding.UTF8.GetBytes(settings.SshPrivateKeyText ?? string.Empty))
                : null;

            var keyFile = CreatePrivateKeyFile(settings, keyStream);
            var auth = new PrivateKeyAuthenticationMethod(username, keyFile);
            var connInfo = new ConnectionInfo(ip.ToString(), server.SshPort, username, auth)
            {
                Timeout = perAttemptTimeout
            };

            var client = new SshClient(connInfo)
            {
                KeepAliveInterval = KeepAliveInterval
            };
            try
            {
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(perAttemptTimeout);

                await client.ConnectAsync(attemptCts.Token);

                session.Client = client;
                session.ConnectedAddress = ip;
                session.Fingerprint = fingerprint;
                return client;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                client.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                client.Dispose();
                failures.Add($"{ip}:{server.SshPort} -> {ex.Message}");
            }
        }

        throw new InvalidOperationException($"SSH connection failed for '{server.Slug}': {string.Join(" | ", failures)}");
    }

    private static bool IsConnectionDrop(Exception ex, CancellationToken callerCt) =>
        ex is SshConnectionException or SshOperationTimeoutException or SocketException or ObjectDisposedException or IOException ||
        (ex is OperationCanceledException && !callerCt.IsCancellationRequested);

    private static string GetSessionKey(Server server) =>
        server.Id != Guid.Empty ? server.Id.ToString("N") : server.EffectiveSshHost;

    private static string BuildFingerprint(Server server, AppSettings settings)
    {
        var hosts = string.Join(",", SshEndpointResolver.GetOrderedHostCandidates(server));
        var keyHint = settings.SshAuthMode == SshAuthMode.InlinePrivateKey
            ? $"inline:{settings.SshPrivateKeyText?.Length ?? 0}:{settings.SshPrivateKeyText?.GetHashCode() ?? 0}"
            : $"file:{settings.SshPrivateKeyPath?.Trim() ?? string.Empty}";
        return $"{hosts}|{server.SshPort}|{settings.SshUsername.Trim()}|{(int)settings.SshAuthMode}|{keyHint}|{settings.SshKeyPassphrase?.Length ?? 0}";
    }

    private static PrivateKeyFile CreatePrivateKeyFile(AppSettings settings, MemoryStream? inlineStream)
    {
        var hasPassphrase = !string.IsNullOrEmpty(settings.SshKeyPassphrase);

        if (settings.SshAuthMode == SshAuthMode.InlinePrivateKey)
        {
            if (inlineStream is null || inlineStream.Length == 0)
                throw new InvalidOperationException("Inline private SSH key is empty. Configure it in Settings.");

            return hasPassphrase
                ? new PrivateKeyFile(inlineStream, settings.SshKeyPassphrase)
                : new PrivateKeyFile(inlineStream);
        }

        if (string.IsNullOrWhiteSpace(settings.SshPrivateKeyPath))
            throw new InvalidOperationException("SSH private key path is not set. Configure it in Settings.");

        var expandedPath = Environment.ExpandEnvironmentVariables(settings.SshPrivateKeyPath.Trim());
        if (!File.Exists(expandedPath))
            throw new FileNotFoundException($"SSH private key file not found: {expandedPath}", expandedPath);

        return hasPassphrase
            ? new PrivateKeyFile(expandedPath, settings.SshKeyPassphrase)
            : new PrivateKeyFile(expandedPath);
    }

    private void Log(string slug, string command, bool success, int? exitCode, string output, long durationMs)
    {
        CommandLogged?.Invoke(new CommandLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            ServerSlug = string.IsNullOrWhiteSpace(slug) ? "new" : slug,
            Command = command,
            Success = success,
            ExitCode = exitCode,
            Output = output.Trim(),
            DurationMs = durationMs
        });
    }

    private static string ShellQuote(string value) =>
        $"'{value.Replace("'", "'\\''")}'";

    private sealed class PooledSession
    {
        public SemaphoreSlim Lock { get; } = new(1, 1);
        public SshClient? Client { get; set; }
        public IPAddress? ConnectedAddress { get; set; }
        public string? Fingerprint { get; set; }

        public void DisposeClient()
        {
            var c = Client;
            Client = null;
            ConnectedAddress = null;
            Fingerprint = null;
            if (c is null) return;
            try
            {
                if (c.IsConnected) c.Disconnect();
            }
            catch
            {
                // ignore disconnect errors during cleanup
            }
            c.Dispose();
        }
    }
}
