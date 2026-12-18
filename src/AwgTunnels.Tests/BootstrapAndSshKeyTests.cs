using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class BootstrapAndSshKeyTests
{
    [Fact]
    public void BuildInitCommand_DefaultUserWithPubkey_OmitsUserFlag()
    {
        var settings = new AppSettings { SshUsername = "awg-agent" };
        var cmd = BootstrapCommandBuilder.BuildInitCommand(settings, "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAItest");

        Assert.Contains("| sudo bash -s -- --pubkey \"ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAItest\"", cmd);
        Assert.DoesNotContain("--user", cmd);
    }

    [Fact]
    public void BuildInitCommand_CustomUserWithPubkey_IncludesBothFlags()
    {
        var settings = new AppSettings { SshUsername = "ops-awg" };
        var cmd = BootstrapCommandBuilder.BuildInitCommand(settings, "ssh-ed25519 AAAATEST");

        Assert.Contains("--user \"ops-awg\"", cmd);
        Assert.Contains("--pubkey \"ssh-ed25519 AAAATEST\"", cmd);
    }

    [Fact]
    public void BuildInitCommand_DefaultUserWithoutKey_ReturnsPlainCommand()
    {
        var settings = new AppSettings { SshUsername = "awg-agent" };
        var cmd = BootstrapCommandBuilder.BuildInitCommand(settings, publicKey: null);

        Assert.Equal($"curl -fsSL {BootstrapCommandBuilder.DefaultInitScriptUrl} | sudo bash", cmd);
    }

    [Fact]
    public async Task GenerateEd25519InlineAsync_AndExtractPublicKey_MatchOpenSshFormat()
    {
        var generated = await SshKeyService.GenerateEd25519InlineAsync();

        Assert.StartsWith("-----BEGIN OPENSSH PRIVATE KEY-----", generated.PrivateKeyText);
        Assert.StartsWith("ssh-ed25519 ", generated.PublicKey);

        var settings = new AppSettings
        {
            SshAuthMode = SshAuthMode.InlinePrivateKey,
            SshPrivateKeyText = generated.PrivateKeyText
        };

        var extracted = SshKeyService.TryExtractPublicKey(settings, out var error);
        Assert.Null(error);
        Assert.NotNull(extracted);

        // Compare "<algo> <base64>" ignoring optional trailing comment
        var expectedParts = generated.PublicKey.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var extractedParts = extracted.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(expectedParts[0], extractedParts[0]);
        Assert.Equal(expectedParts[1], extractedParts[1]);
    }
}
