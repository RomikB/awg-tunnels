using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class MasterScriptParserTests
{
    [Fact]
    public void ParseInfo_ValidJson_ParsesAllFields()
    {
        var json = """{"ok":true,"version":"0.2.0","hostname":"de1","os":"Ubuntu 24.04.5 LTS","kernel":"6.8.0","tools":{"wg":true,"wg_quick":true,"awg":false,"iperf3":true},"wg_public_key":"abc123="}""";

        var res = MasterScriptParser.ParseInfo(json);

        Assert.True(res.Ok);
        Assert.Equal("0.2.0", res.Version);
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
                     """{"ok":true,"version":"0.2.0","hostname":"nl1","os":"Ubuntu 24.04","kernel":"6.8","tools":{"wg":false,"wg_quick":false,"awg":false,"iperf3":false},"wg_public_key":null}""";

        var res = MasterScriptParser.ParseInfo(output);

        Assert.True(res.Ok);
        Assert.Equal("nl1", res.Hostname);
        Assert.Null(res.WgPublicKey);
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
}
