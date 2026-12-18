using System.Security.Cryptography;

namespace AwgTunnels.Core.Models;

public sealed class AppSettings
{
    public const string MasterScriptPath = "/usr/local/sbin/awg-master";

    public string SshUsername { get; set; } = "awg-agent";
    public SshAuthMode SshAuthMode { get; set; } = SshAuthMode.KeyFile;
    public string? SshPrivateKeyPath { get; set; }
    public string? SshPrivateKeyText { get; set; }
    public string? SshKeyPassphrase { get; set; }

    public string Ipv4PoolCidr { get; set; } = "10.200.0.0/16";
    public string Ipv6PoolPrefix { get; set; } = GenerateRandomUlaPrefix();
    public int PortRangeStart { get; set; } = 51820;
    public int PortRangeEnd { get; set; } = 52820;
    public string ThemeVariant { get; set; } = "Dark";

    public AppSettings Clone() => new()
    {
        SshUsername = SshUsername,
        SshAuthMode = SshAuthMode,
        SshPrivateKeyPath = SshPrivateKeyPath,
        SshPrivateKeyText = SshPrivateKeyText,
        SshKeyPassphrase = SshKeyPassphrase,
        Ipv4PoolCidr = Ipv4PoolCidr,
        Ipv6PoolPrefix = Ipv6PoolPrefix,
        PortRangeStart = PortRangeStart,
        PortRangeEnd = PortRangeEnd,
        ThemeVariant = ThemeVariant
    };

    public static string GenerateRandomUlaPrefix()
    {
        Span<byte> bytes = stackalloc byte[5];
        RandomNumberGenerator.Fill(bytes);
        return $"fd{bytes[0]:x2}:{bytes[1]:x2}{bytes[2]:x2}:{bytes[3]:x2}{bytes[4]:x2}::/48";
    }
}
