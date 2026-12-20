using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class MasterScriptParserTests
{
    [Fact]
    public void ParseInfo_ValidJson_ParsesAllFields()
    {
        var json = """{"ok":true,"version":"0.3.0","hostname":"de1","os":"Ubuntu 24.04.5 LTS","kernel":"6.8.0","tools":{"wg":true,"wg_quick":true,"awg":false,"iperf3":true},"wg_public_key":"abc123="}""";

        var res = MasterScriptParser.ParseInfo(json);

        Assert.True(res.Ok);
        Assert.Equal("0.3.0", res.Version);
        Assert.Equal("de1", res.Hostname);
        Assert.Equal("Ubuntu 24.04.5 LTS", res.Os);
        Assert.Equal("6.8.0", res.Kernel);
        Assert.NotNull(res.Tools);
        Assert.True(res.Tools.Wg);
        Assert.True(res.Tools.WgQuick);
        Assert.False(res.Tools.Awg);
        Assert.True(res.Tools.Iperf3);
        Assert.Equal("abc123=", res.WgPublicKey);
    }

    [Fact]
    public void ParseInfo_WithNoisyPrefix_ExtractsJsonLine()
    {
        var output = "warning: some motd line\n" +
                     """{"ok":true,"version":"0.3.0","hostname":"nl1","os":"Ubuntu 24.04","kernel":"6.8","tools":{"wg":false,"wg_quick":false,"awg":false,"iperf3":false},"wg_public_key":null}""";

        var res = MasterScriptParser.ParseInfo(output);

        Assert.True(res.Ok);
        Assert.Equal("nl1", res.Hostname);
        Assert.Null(res.WgPublicKey);
    }

    [Fact]
    public void ParseSelfUpdate_ValidJson_ParsesVersions()
    {
        var json = """{"ok":true,"previous_version":"0.2.0","new_version":"0.3.0"}""";
        var res = MasterScriptParser.ParseSelfUpdate(json);

        Assert.True(res.Ok);
        Assert.Equal("0.2.0", res.PreviousVersion);
        Assert.Equal("0.3.0", res.NewVersion);
    }

    [Fact]
    public void ParseWgKeyEnsure_ErrorPayload_ReturnsOkFalseAndError()
    {
        var json = """{"ok":false,"error":"wireguard-tools (wg) is not installed"}""";

        var res = MasterScriptParser.ParseWgKeyEnsure(json);

        Assert.False(res.Ok);
        Assert.Contains("wg", res.Error);
    }

    [Fact]
    public void ParseWgKeyEnsure_CreatedTrue_ParsesPublicKey()
    {
        var json = """{"ok":true,"created":true,"public_key":"pubkeyXYZ="}""";

        var res = MasterScriptParser.ParseWgKeyEnsure(json);

        Assert.True(res.Ok);
        Assert.True(res.Created);
        Assert.Equal("pubkeyXYZ=", res.PublicKey);
    }

    [Fact]
    public void ParseWgCreateAndDelete_ValidJson_ParsesFields()
    {
        var create = MasterScriptParser.ParseWgCreate(
            """{"ok":true,"iface":"wg-nl1-4o1","listen_port":51820,"public_key":"pubA="}""");
        Assert.True(create.Ok);
        Assert.Equal("wg-nl1-4o1", create.InterfaceName);
        Assert.Equal(51820, create.ListenPort);
        Assert.Equal("pubA=", create.PublicKey);

        var del = MasterScriptParser.ParseWgDelete(
            """{"ok":true,"iface":"wg-nl1-4o1","deleted":true}""");
        Assert.True(del.Ok);
        Assert.True(del.Deleted);
    }

    [Fact]
    public void ParseWgStatus_MultiInterfaceAndPeer_ParsesCorrectly()
    {
        var json = """{"ok":true,"wg_installed":true,"interfaces":[{"iface":"wg-nl1-4o1","public_key":"pubA=","listen_port":51820,"peers":[{"public_key":"pubB=","endpoint":"5.6.7.8:51820","allowed_ips":"10.200.0.2/32,fd42::2/128","latest_handshake_unix":1766090000,"rx_bytes":1024,"tx_bytes":2048,"keepalive":25}]},{"iface":"wg-us1-6i1","public_key":"pubA=","listen_port":51821,"peers":[]}]}""";

        var res = MasterScriptParser.ParseWgStatus(json);

        Assert.True(res.Ok);
        Assert.True(res.WgInstalled);
        Assert.Equal(2, res.Interfaces.Count);
        Assert.Equal("wg-nl1-4o1", res.Interfaces[0].InterfaceName);
        Assert.Single(res.Interfaces[0].Peers);
        Assert.Equal("5.6.7.8:51820", res.Interfaces[0].Peers[0].Endpoint);
        Assert.Equal(1024, res.Interfaces[0].Peers[0].RxBytes);
        Assert.Equal(2048, res.Interfaces[0].Peers[0].TxBytes);
        Assert.Equal(51821, res.Interfaces[1].ListenPort);
    }

    [Fact]
    public void ParsePing_ReachableAndUnreachable_ParsesCorrectly()
    {
        var ok = MasterScriptParser.ParsePing(
            """{"ok":true,"target":"10.200.0.2","reachable":true,"avg_rtt_ms":21.4,"packet_loss_pct":0}""");
        Assert.True(ok.Ok);
        Assert.True(ok.Reachable);
        Assert.Equal(21.4, ok.AvgRttMs);
        Assert.Equal(0, ok.PacketLossPct);

        var fail = MasterScriptParser.ParsePing(
            """{"ok":true,"target":"fd42::2","reachable":false,"avg_rtt_ms":null,"packet_loss_pct":100}""");
        Assert.True(fail.Ok);
        Assert.False(fail.Reachable);
        Assert.Null(fail.AvgRttMs);
        Assert.Equal(100, fail.PacketLossPct);
    }

    [Fact]
    public void ParseV050Responses_ParsesAllNewFields()
    {
        var info = MasterScriptParser.ParseInfo(
            """{"ok":true,"version":"0.5.0","hostname":"s1","os":"Ubuntu 24.04","kernel":"6.8","tools":{"wg":true,"wg_quick":true,"awg":false,"iperf3":true,"nft":true,"ip":true},"wg_public_key":"k=","default_wan_v4":"eth0","default_wan_v6":"eth0"}""");
        Assert.True(info.Ok);
        Assert.True(info.Tools!.Nft);
        Assert.True(info.Tools.Ip);
        Assert.Equal("eth0", info.DefaultWanV4);
        Assert.Equal("eth0", info.DefaultWanV6);

        var transit = MasterScriptParser.ParseWgSetTransit(
            """{"ok":true,"iface":"wg-nl1-4o1","transit":true,"changed":true}""");
        Assert.True(transit.Ok);
        Assert.True(transit.Transit);
        Assert.True(transit.Changed);

        var ingress = MasterScriptParser.ParseWgIngressSync(
            """{"ok":true,"iface":"wg-in-1","listen_port":51850,"public_key":"srvPub=","peer_count":3,"reloaded_live":true}""");
        Assert.True(ingress.Ok);
        Assert.Equal(3, ingress.PeerCount);
        Assert.True(ingress.ReloadedLive);

        var routeSync = MasterScriptParser.ParseRouteSync(
            """{"ok":true,"return_count":4,"forward_count":2,"exit_count":2,"mss":true,"warnings":["UFW warning"]}""");
        Assert.True(routeSync.Ok);
        Assert.Equal(4, routeSync.ReturnCount);
        Assert.True(routeSync.Mss);
        Assert.Single(routeSync.Warnings);

        var routeStatus = MasterScriptParser.ParseRouteStatus(
            """{"ok":true,"has_config":true,"ip_forward_v4":true,"ip_forward_v6":true,"nft_table_present":true,"service_enabled":true,"rule_count_v4":2,"rule_count_v6":2,"default_wan_v4":"eth0","default_wan_v6":null,"warnings":[]}""");
        Assert.True(routeStatus.HasConfig);
        Assert.True(routeStatus.NftTablePresent);
        Assert.Null(routeStatus.DefaultWanV6);

        var routeClear = MasterScriptParser.ParseRouteClear("""{"ok":true,"cleared":true}""");
        Assert.True(routeClear.Cleared);
    }

    [Fact]
    public void ParseV060AwgResponses_ParsesAwgInfoAndStatus()
    {
        var info = MasterScriptParser.ParseInfo(
            """{"ok":true,"version":"0.6.0","hostname":"s1","os":"Ubuntu 24.04","kernel":"6.8","tools":{"wg":true,"wg_quick":true,"awg":true,"awg_quick":true,"iperf3":true,"nft":true,"ip":true},"wg_public_key":"wgk=","awg_public_key":"awgk=","awg_version":"amneziawg-tools v3.1","default_wan_v4":"eth0","default_wan_v6":null}""");
        Assert.True(info.Ok);
        Assert.True(info.Tools!.Awg);
        Assert.True(info.Tools.AwgQuick);
        Assert.Equal("awgk=", info.AwgPublicKey);
        Assert.Equal("amneziawg-tools v3.1", info.AwgVersion);

        var awgStatus = MasterScriptParser.ParseAwgStatus(
            """{"ok":true,"awg_installed":true,"interfaces":[{"iface":"awg-in-1","public_key":"awgk=","listen_port":51855,"peers":[{"public_key":"cliPub=","endpoint":"1.2.3.4:55555","allowed_ips":"10.210.1.2/32,fd42::2/128","latest_handshake_unix":1766090000,"rx_bytes":512,"tx_bytes":1024,"keepalive":0}]}]}""");
        Assert.True(awgStatus.Ok);
        Assert.True(awgStatus.AwgInstalled);
        Assert.Single(awgStatus.Interfaces);
        Assert.Equal("awg-in-1", awgStatus.Interfaces[0].InterfaceName);
        Assert.Single(awgStatus.Interfaces[0].Peers);
        Assert.Equal(512, awgStatus.Interfaces[0].Peers[0].RxBytes);
    }
}
