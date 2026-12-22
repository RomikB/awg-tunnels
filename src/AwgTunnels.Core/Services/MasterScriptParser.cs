using System.Text.Json;
using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public static class MasterScriptParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static ServerInfoResult ParseInfo(string output) =>
        Deserialize<ServerInfoResult>(output, "server info");

    public static SelfUpdateResult ParseSelfUpdate(string output) =>
        Deserialize<SelfUpdateResult>(output, "self-update");

    public static WgKeyEnsureResult ParseWgKeyEnsure(string output) =>
        Deserialize<WgKeyEnsureResult>(output, "wg key-ensure");

    public static WgCreateResult ParseWgCreate(string output) =>
        Deserialize<WgCreateResult>(output, "wg create");

    public static WgSetPeerResult ParseWgSetPeer(string output) =>
        Deserialize<WgSetPeerResult>(output, "wg set-peer");

    public static WgSetTransitResult ParseWgSetTransit(string output) =>
        Deserialize<WgSetTransitResult>(output, "wg set-transit");

    public static WgIngressSyncResult ParseWgIngressSync(string output) =>
        Deserialize<WgIngressSyncResult>(output, "wg ingress-sync");

    public static WgDeleteResult ParseWgDelete(string output) =>
        Deserialize<WgDeleteResult>(output, "wg delete");

    public static WgStatusResult ParseWgStatus(string output) =>
        Deserialize<WgStatusResult>(output, "wg status");

    public static AwgStatusResult ParseAwgStatus(string output) =>
        Deserialize<AwgStatusResult>(output, "awg status");

    public static RouteSyncResult ParseRouteSync(string output) =>
        Deserialize<RouteSyncResult>(output, "route sync");

    public static RouteStatusResult ParseRouteStatus(string output) =>
        Deserialize<RouteStatusResult>(output, "route status");

    public static RouteClearResult ParseRouteClear(string output) =>
        Deserialize<RouteClearResult>(output, "route clear");

    public static PingResult ParsePing(string output) =>
        Deserialize<PingResult>(output, "ping");

    public static Iperf3ServerStartResult ParseIperf3ServerStart(string output) =>
        Deserialize<Iperf3ServerStartResult>(output, "iperf3-server");

    private static T Deserialize<T>(string output, string label) where T : class
    {
        var json = ExtractJsonObject(output);
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
               ?? throw new InvalidDataException($"Empty {label} JSON payload.");
    }

    public static string ExtractJsonObject(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            throw new InvalidDataException("Master script produced empty output.");

        // Prefer the last line starting with '{' in case warnings or motd precede JSON.
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
                return trimmed;
        }

        var firstBrace = output.IndexOf('{');
        var lastBrace = output.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
            return output[firstBrace..(lastBrace + 1)];

        throw new InvalidDataException($"No JSON object found in master script output: {output.Trim()}");
    }
}
