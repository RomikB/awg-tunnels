using System.Security.Cryptography;

namespace AwgTunnels.Core.Models;

public sealed class AppSettings
{
    public const string MasterScriptPath = "/usr/local/sbin/awg-master";
    public const string MikroTikMasterScriptPath = "/usr/local/sbin/awg-master-mikrotik";

    public string SshUsername { get; set; } = "awg-agent";
    public SshAuthMode SshAuthMode { get; set; } = SshAuthMode.KeyFile;
    public string? SshPrivateKeyPath { get; set; }
    public string? SshPrivateKeyText { get; set; }
    public string? SshKeyPassphrase { get; set; }

    public string Ipv4PoolCidr { get; set; } = "10.200.0.0/16";
    public string IngressIpv4PoolCidr { get; set; } = "10.210.0.0/16";
    public string Ipv6PoolPrefix { get; set; } = GenerateRandomUlaPrefix56();
    public string IngressIpv6PoolPrefix { get; set; } = GenerateRandomUlaPrefix56();
    public string DefaultClientDnsV4 { get; set; } = "1.1.1.1";
    public string DefaultClientDnsV6 { get; set; } = "2606:4700:4700::1111";
    public int PortRangeStart { get; set; } = 51820;
    public int PortRangeEnd { get; set; } = 52820;
    public string ThemeVariant { get; set; } = "Dark";

    // AmneziaWG generation defaults (new ingress nodes; minimum supported version is 2.0)
    public AwgVersion DefaultAwgVersion { get; set; } = AwgVersion.V3_1;
    public int AwgJcMin { get; set; } = 3;
    public int AwgJcMax { get; set; } = 6;
    public int AwgJminMin { get; set; } = 40;
    public int AwgJminMax { get; set; } = 80;
    public int AwgJmaxMin { get; set; } = 120;
    public int AwgJmaxMax { get; set; } = 300;
    public int AwgSPaddingMin { get; set; } = 15;
    public int AwgSPaddingMax { get; set; } = 64;
    public int AwgS4Min { get; set; } = 12;
    public int AwgS4Max { get; set; } = 28;
    public int? DefaultAwgMtu { get; set; } = 1360;
    public string? AwgDefaultI1 { get; set; }
    public bool AwgDefaultRandomTrailers { get; set; }
    public bool AwgDefaultDisableCookies { get; set; }
    public string? AwgDefaultContentPaddingAddition { get; set; }

    public AppSettings Clone() => new()
    {
        SshUsername = SshUsername,
        SshAuthMode = SshAuthMode,
        SshPrivateKeyPath = SshPrivateKeyPath,
        SshPrivateKeyText = SshPrivateKeyText,
        SshKeyPassphrase = SshKeyPassphrase,
        Ipv4PoolCidr = Ipv4PoolCidr,
        IngressIpv4PoolCidr = IngressIpv4PoolCidr,
        Ipv6PoolPrefix = Ipv6PoolPrefix,
        IngressIpv6PoolPrefix = IngressIpv6PoolPrefix,
        DefaultClientDnsV4 = DefaultClientDnsV4,
        DefaultClientDnsV6 = DefaultClientDnsV6,
        PortRangeStart = PortRangeStart,
        PortRangeEnd = PortRangeEnd,
        ThemeVariant = ThemeVariant,
        DefaultAwgVersion = DefaultAwgVersion,
        AwgJcMin = AwgJcMin,
        AwgJcMax = AwgJcMax,
        AwgJminMin = AwgJminMin,
        AwgJminMax = AwgJminMax,
        AwgJmaxMin = AwgJmaxMin,
        AwgJmaxMax = AwgJmaxMax,
        AwgSPaddingMin = AwgSPaddingMin,
        AwgSPaddingMax = AwgSPaddingMax,
        AwgS4Min = AwgS4Min,
        AwgS4Max = AwgS4Max,
        DefaultAwgMtu = DefaultAwgMtu,
        AwgDefaultI1 = AwgDefaultI1,
        AwgDefaultRandomTrailers = AwgDefaultRandomTrailers,
        AwgDefaultDisableCookies = AwgDefaultDisableCookies,
        AwgDefaultContentPaddingAddition = AwgDefaultContentPaddingAddition
    };

    public static string GenerateRandomUlaPrefix() => GenerateRandomUlaPrefix56();

    public static string GenerateRandomUlaPrefix56()
    {
        Span<byte> bytes = stackalloc byte[6];
        RandomNumberGenerator.Fill(bytes);
        return $"fd{bytes[0]:x2}:{bytes[1]:x2}{bytes[2]:x2}:{bytes[3]:x2}{bytes[4]:x2}:{bytes[5]:x2}00::/56";
    }
}
