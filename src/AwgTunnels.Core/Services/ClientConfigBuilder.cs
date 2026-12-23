using System.Text;
using System.Text.Json;
using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public static class ClientConfigBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static string Build(IngressNode node, IngressClient client, Server server)
    {
        if (node.Direction == IngressDirection.OutboundInitiator)
            throw new InvalidOperationException("Для обратной входной ноды (1-к-1) приватный ключ хранится на внешнем сервере — клиентский .conf/QR не формируется.");

        var host = TunnelOrchestrator.ResolveIngressEndpointHost(node, server)
            ?? throw new InvalidOperationException(
                !string.IsNullOrWhiteSpace(node.CustomEndpointHost)
                    ? $"Некорректный ручной Endpoint для входного узла '{node.InterfaceName}'."
                    : $"У сервера '{server.Slug}' не задан внешний адрес ({TunnelOrchestrator.GetTransportDisplayName(node.EndpointFamily)}).");

        var serverPubKey = !string.IsNullOrWhiteSpace(node.PublicKey)
            ? node.PublicKey
            : (node.Protocol == TunnelProtocol.AmneziaWg ? server.AwgPublicKey : server.WgPublicKey);

        if (string.IsNullOrWhiteSpace(serverPubKey))
        {
            var protoLabel = node.Protocol == TunnelProtocol.AmneziaWg ? "AmneziaWG" : "WireGuard";
            throw new InvalidOperationException($"У сервера '{server.Slug}' отсутствует публичный ключ {protoLabel}.");
        }

        if (string.IsNullOrWhiteSpace(client.PrivateKey))
            throw new InvalidOperationException($"У устройства '{client.Name}' отсутствует приватный ключ.");

        var sb = new StringBuilder();
        sb.Append("[Interface]\n");
        sb.Append("PrivateKey = ").Append(client.PrivateKey.Trim()).Append('\n');
        sb.Append("Address = ").Append(client.Ipv4Address.Trim()).Append(", ").Append(client.Ipv6Address.Trim()).Append('\n');

        var dnsList = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(node.DnsV4)) dnsList.Add(node.DnsV4.Trim());
        if (!string.IsNullOrWhiteSpace(node.DnsV6)) dnsList.Add(node.DnsV6.Trim());
        if (dnsList.Count > 0)
            sb.Append("DNS = ").Append(string.Join(", ", dnsList)).Append('\n');

        if (node.Mtu.HasValue && node.Mtu.Value > 0)
            sb.Append("MTU = ").Append(node.Mtu.Value).Append('\n');

        if (node.Protocol == TunnelProtocol.AmneziaWg && !string.IsNullOrWhiteSpace(node.AwgParamsJson))
        {
            var awg = JsonSerializer.Deserialize<AwgObfuscationParams>(node.AwgParamsJson, JsonOptions);
            var ov = AwgClientOverrides.TryParse(client.AwgClientOverridesJson);
            if (awg is not null)
            {
                var jc = ov is not null ? ov.Jc : awg.Jc;
                var jmin = ov is not null ? ov.Jmin : awg.Jmin;
                var jmax = ov is not null ? ov.Jmax : awg.Jmax;
                var i1 = ov is not null ? ov.I1 : awg.I1;
                var contentPadding = ov is not null ? ov.ContentPaddingAddition : awg.ContentPaddingAddition;

                if (jc > 0)
                {
                    sb.Append("Jc = ").Append(jc).Append('\n');
                    sb.Append("Jmin = ").Append(jmin).Append('\n');
                    sb.Append("Jmax = ").Append(jmax).Append('\n');
                }
                sb.Append("S1 = ").Append(awg.S1).Append('\n');
                sb.Append("S2 = ").Append(awg.S2).Append('\n');
                sb.Append("S3 = ").Append(awg.S3).Append('\n');
                sb.Append("S4 = ").Append(awg.S4).Append('\n');
                sb.Append("H1 = ").Append(awg.H1.Trim()).Append('\n');
                sb.Append("H2 = ").Append(awg.H2.Trim()).Append('\n');
                sb.Append("H3 = ").Append(awg.H3.Trim()).Append('\n');
                sb.Append("H4 = ").Append(awg.H4.Trim()).Append('\n');
                if (awg.Version == AwgVersion.V3_1)
                {
                    if (!string.IsNullOrWhiteSpace(awg.HeaderProtectionKey))
                        sb.Append("HeaderProtectionKey = ").Append(awg.HeaderProtectionKey.Trim()).Append('\n');
                    if (awg.RandomTrailers)
                        sb.Append("RandomTrailers = on\n");
                    if (!string.IsNullOrWhiteSpace(contentPadding))
                        sb.Append("ContentPaddingAddition = ").Append(contentPadding.Trim()).Append('\n');
                }
                if (!string.IsNullOrWhiteSpace(i1)) sb.Append("I1 = ").Append(i1.Trim()).Append('\n');
                if (!string.IsNullOrWhiteSpace(awg.I2)) sb.Append("I2 = ").Append(awg.I2.Trim()).Append('\n');
                if (!string.IsNullOrWhiteSpace(awg.I3)) sb.Append("I3 = ").Append(awg.I3.Trim()).Append('\n');
                if (!string.IsNullOrWhiteSpace(awg.I4)) sb.Append("I4 = ").Append(awg.I4.Trim()).Append('\n');
                if (!string.IsNullOrWhiteSpace(awg.I5)) sb.Append("I5 = ").Append(awg.I5.Trim()).Append('\n');
            }
        }

        sb.Append('\n');
        sb.Append("[Peer]\n");
        sb.Append("PublicKey = ").Append(serverPubKey.Trim()).Append('\n');
        if (!string.IsNullOrWhiteSpace(client.PresharedKey))
            sb.Append("PresharedKey = ").Append(client.PresharedKey.Trim()).Append('\n');
        sb.Append("AllowedIPs = 0.0.0.0/0, ::/0\n");
        sb.Append("Endpoint = ").Append(TunnelOrchestrator.FormatEndpoint(host, node.ListenPort)).Append('\n');
        sb.Append("PersistentKeepalive = 25\n");

        return sb.ToString();
    }
}
