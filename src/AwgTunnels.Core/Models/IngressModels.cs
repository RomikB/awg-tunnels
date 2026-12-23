using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AwgTunnels.Core.Models;

public sealed class AwgObfuscationParams
{
    public const string PresetQuicI1 = "<b 0xc00000000108><r 8><b 0x000044><r 1200>";
    public const string PresetDnsI1 = "<b 0x00000100000100000000000006676f6f676c6503636f6d0000010001>";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public AwgVersion Version { get; set; } = AwgVersion.V3_1;
    public int Jc { get; set; }
    public int Jmin { get; set; }
    public int Jmax { get; set; }
    public int S1 { get; set; }
    public int S2 { get; set; }
    public int S3 { get; set; }
    public int S4 { get; set; }
    public string H1 { get; set; } = "1";
    public string H2 { get; set; } = "2";
    public string H3 { get; set; } = "3";
    public string H4 { get; set; } = "4";

    // AWG 3.1 header encryption key (32-byte Base64, shared between server and clients)
    public string? HeaderProtectionKey { get; set; }

    // AWG 3.1 basic anti-DPI options
    public bool RandomTrailers { get; set; }
    public bool DisableCookies { get; set; }
    public string? ContentPaddingAddition { get; set; }

    // Client-side CPS decoy packets (sent in client .conf / QR, not required on server)
    public string? I1 { get; set; }
    public string? I2 { get; set; }
    public string? I3 { get; set; }
    public string? I4 { get; set; }
    public string? I5 { get; set; }

    public static string GenerateHeaderProtectionKey()
    {
        Span<byte> key = stackalloc byte[32];
        RandomNumberGenerator.Fill(key);
        return Convert.ToBase64String(key);
    }

    public static AwgObfuscationParams GenerateRandom(AwgVersion version = AwgVersion.V3_1, AppSettings? settings = null)
    {
        var jcMin = Math.Clamp(settings?.AwgJcMin ?? 3, 0, 128);
        var jcMax = Math.Clamp(settings?.AwgJcMax ?? 6, jcMin, 128);
        var jminMin = Math.Clamp(settings?.AwgJminMin ?? 40, 1, 1278);
        var jminMax = Math.Clamp(settings?.AwgJminMax ?? 80, jminMin, 1278);
        var jmaxMin = Math.Clamp(settings?.AwgJmaxMin ?? 120, jminMax + 1, 1280);
        var jmaxMax = Math.Clamp(settings?.AwgJmaxMax ?? 300, jmaxMin, 1280);

        var minSAllowed = version == AwgVersion.V3_1 ? 12 : 0;
        var sPadMin = Math.Clamp(settings?.AwgSPaddingMin ?? 15, minSAllowed, 1132);
        var sPadMax = Math.Clamp(settings?.AwgSPaddingMax ?? 64, sPadMin, 1132);
        var s4Min = Math.Clamp(settings?.AwgS4Min ?? 12, minSAllowed, 1188);
        var s4Max = Math.Clamp(settings?.AwgS4Max ?? 28, s4Min, 1188);

        var jc = NextInclusive(jcMin, jcMax);
        var jmin = NextInclusive(jminMin, jminMax);
        var jmax = NextInclusive(Math.Max(jmin + 1, jmaxMin), jmaxMax);

        var s1 = NextInclusive(sPadMin, sPadMax);
        var s2 = NextInclusive(sPadMin, sPadMax);
        if (s1 + 56 == s2)
            s2 = s2 < 1188 ? s2 + 1 : Math.Max(minSAllowed, s2 - 1);
        var s3 = NextInclusive(sPadMin, sPadMax);
        var s4 = NextInclusive(s4Min, s4Max);

        string h1, h2, h3, h4;
        string? hpk;
        if (version == AwgVersion.V3_1)
        {
            // Recommended values when HeaderProtectionKey is enabled
            h1 = "1";
            h2 = "2";
            h3 = "3";
            h4 = "4";
            hpk = GenerateHeaderProtectionKey();
        }
        else
        {
            // 4 guaranteed non-overlapping ranges for AWG 2.0
            var ranges = new[]
            {
                PickRange(100_000_000, 500_000_000),
                PickRange(550_000_000, 950_000_000),
                PickRange(1_000_000_000, 1_450_000_000),
                PickRange(1_500_000_000, 2_000_000_000)
            };
            // Fisher-Yates shuffle
            for (var i = ranges.Length - 1; i > 0; i--)
            {
                var j = RandomNumberGenerator.GetInt32(i + 1);
                (ranges[i], ranges[j]) = (ranges[j], ranges[i]);
            }
            h1 = ranges[0];
            h2 = ranges[1];
            h3 = ranges[2];
            h4 = ranges[3];
            hpk = null;
        }

        return new AwgObfuscationParams
        {
            Version = version,
            Jc = jc,
            Jmin = jmin,
            Jmax = jmax,
            S1 = s1,
            S2 = s2,
            S3 = s3,
            S4 = s4,
            H1 = h1,
            H2 = h2,
            H3 = h3,
            H4 = h4,
            HeaderProtectionKey = hpk,
            RandomTrailers = version == AwgVersion.V3_1 && (settings?.AwgDefaultRandomTrailers ?? false),
            DisableCookies = version == AwgVersion.V3_1 && (settings?.AwgDefaultDisableCookies ?? false),
            ContentPaddingAddition = version == AwgVersion.V3_1 && !string.IsNullOrWhiteSpace(settings?.AwgDefaultContentPaddingAddition)
                ? settings.AwgDefaultContentPaddingAddition.Trim()
                : null,
            I1 = string.IsNullOrWhiteSpace(settings?.AwgDefaultI1) ? null : settings.AwgDefaultI1.Trim()
        };
    }

    public static bool TryParsePaddingAdditionRange(string? raw, out int min, out int max)
    {
        min = 0;
        max = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        var dash = trimmed.IndexOf('-');
        if (dash < 0)
        {
            if (!int.TryParse(trimmed, out var single) || single is < 0 or > 1280)
                return false;
            min = single;
            max = single;
            return true;
        }

        var left = trimmed[..dash].Trim();
        var right = trimmed[(dash + 1)..].Trim();
        if (!int.TryParse(left, out min) || !int.TryParse(right, out max))
            return false;
        return min >= 0 && max <= 1280 && min <= max;
    }

    public static bool TryParseHeaderRange(string? raw, out uint min, out uint max)
    {
        min = 0;
        max = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        var dash = trimmed.IndexOf('-');
        if (dash < 0)
        {
            if (!uint.TryParse(trimmed, out var single))
                return false;
            min = single;
            max = single;
            return true;
        }

        var left = trimmed[..dash].Trim();
        var right = trimmed[(dash + 1)..].Trim();
        if (!uint.TryParse(left, out min) || !uint.TryParse(right, out max) || min > max)
            return false;
        return true;
    }

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (!Enum.IsDefined(Version))
            errors.Add("Поддерживаются только AmneziaWG 2.0 и 3.1.");
        if (Jc is < 0 or > 128) errors.Add("Jc должен быть в диапазоне 0–128.");
        if (Jc > 0)
        {
            if (Jmin is < 1 or >= 1280) errors.Add("Jmin должен быть в диапазоне 1–1279.");
            if (Jmax <= Jmin || Jmax > 1280) errors.Add("Jmax должен быть больше Jmin и не превышать 1280.");
        }
        if (S1 is < 0 or > 1132) errors.Add("S1 должен быть в диапазоне 0–1132.");
        if (S2 is < 0 or > 1188) errors.Add("S2 должен быть в диапазоне 0–1188.");
        if (S1 + 56 == S2) errors.Add("S1 + 56 не должно равняться S2.");
        if (S3 is < 0 or > 1132) errors.Add("S3 должен быть в диапазоне 0–1132.");
        if (S4 is < 0 or > 1188) errors.Add("S4 должен быть в диапазоне 0–1188.");

        uint minAllowedH = 5;
        if (Version == AwgVersion.V3_1)
        {
            minAllowedH = 1;
            if (string.IsNullOrWhiteSpace(HeaderProtectionKey) || !IsValidBase64Key32(HeaderProtectionKey))
                errors.Add("Для AmneziaWG 3.1 требуется 32-байтовый Base64 ключ HeaderProtectionKey.");
            if (S1 < 12 || S2 < 12 || S3 < 12 || S4 < 12)
                errors.Add("Для AmneziaWG 3.1 (HeaderProtectionKey) значения S1, S2, S3 и S4 должны быть не менее 12.");
            if (!string.IsNullOrWhiteSpace(ContentPaddingAddition) && !TryParsePaddingAdditionRange(ContentPaddingAddition, out _, out _))
                errors.Add("ContentPaddingAddition должно быть числом или диапазоном min-max (0–1280).");
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(HeaderProtectionKey))
                errors.Add("HeaderProtectionKey поддерживается только в профиле AmneziaWG 3.1.");
            if (RandomTrailers || DisableCookies || !string.IsNullOrWhiteSpace(ContentPaddingAddition))
                errors.Add("Параметры RandomTrailers, DisableCookies и ContentPaddingAddition поддерживаются только в AmneziaWG 3.1.");
        }

        var hValues = new[] { H1, H2, H3, H4 };
        var parsedRanges = new List<(uint Min, uint Max)>(4);
        for (var i = 0; i < hValues.Length; i++)
        {
            if (!TryParseHeaderRange(hValues[i], out var hMin, out var hMax) || hMin < minAllowedH)
                errors.Add($"H{i + 1} должно быть числом или диапазоном min-max (>= {minAllowedH}).");
            else
                parsedRanges.Add((hMin, hMax));
        }

        if (parsedRanges.Count >= 2)
        {
            for (var i = 0; i < parsedRanges.Count; i++)
            {
                for (var j = i + 1; j < parsedRanges.Count; j++)
                {
                    if (parsedRanges[i].Min <= parsedRanges[j].Max && parsedRanges[j].Min <= parsedRanges[i].Max)
                    {
                        errors.Add("Значения/диапазоны H1, H2, H3 и H4 не должны пересекаться.");
                        i = parsedRanges.Count;
                        break;
                    }
                }
            }
        }

        return errors;
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static AwgObfuscationParams? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<AwgObfuscationParams>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static int NextInclusive(int min, int max) =>
        min >= max ? min : RandomNumberGenerator.GetInt32(min, max + 1);

    private static string PickRange(int bandStart, int bandEnd)
    {
        var width = RandomNumberGenerator.GetInt32(1_000, 50_000);
        var min = RandomNumberGenerator.GetInt32(bandStart, bandEnd - width);
        return $"{min}-{min + width}";
    }

    private static bool IsValidBase64Key32(string value)
    {
        try
        {
            return Convert.FromBase64String(value.Trim()).Length == 32;
        }
        catch
        {
            return false;
        }
    }
}

public sealed class IngressNode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ServerId { get; set; }
    public string InterfaceName { get; set; } = string.Empty;
    public string? PublicKey { get; set; }
    public TunnelProtocol Protocol { get; set; } = TunnelProtocol.WireGuard;
    public string? AwgParamsJson { get; set; }
    public IngressDirection Direction { get; set; } = IngressDirection.InboundListener;
    public TransportAddressFamily EndpointFamily { get; set; } = TransportAddressFamily.Ipv4;
    public string? CustomEndpointHost { get; set; }
    public bool SkipFirewall { get; set; }
    public int ListenPort { get; set; }
    public int SubnetIndex { get; set; }
    public string Ipv4Subnet { get; set; } = string.Empty;
    public string Ipv4Gateway { get; set; } = string.Empty;
    public string Ipv6Subnet { get; set; } = string.Empty;
    public string Ipv6Gateway { get; set; } = string.Empty;
    public string DnsV4 { get; set; } = "1.1.1.1";
    public string DnsV6 { get; set; } = "2606:4700:4700::1111";
    public int? Mtu { get; set; }
    public bool UsePresharedKeys { get; set; }
    public bool IsEnabled { get; set; } = true;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public string Ipv4GatewayHost => Tunnel.StripCidr(Ipv4Gateway);
    public string Ipv6GatewayHost => Tunnel.StripCidr(Ipv6Gateway);

    public IngressNode Clone() => new()
    {
        Id = Id,
        ServerId = ServerId,
        InterfaceName = InterfaceName,
        PublicKey = PublicKey,
        Protocol = Protocol,
        AwgParamsJson = AwgParamsJson,
        Direction = Direction,
        EndpointFamily = EndpointFamily,
        CustomEndpointHost = CustomEndpointHost,
        SkipFirewall = SkipFirewall,
        ListenPort = ListenPort,
        SubnetIndex = SubnetIndex,
        Ipv4Subnet = Ipv4Subnet,
        Ipv4Gateway = Ipv4Gateway,
        Ipv6Subnet = Ipv6Subnet,
        Ipv6Gateway = Ipv6Gateway,
        DnsV4 = DnsV4,
        DnsV6 = DnsV6,
        Mtu = Mtu,
        UsePresharedKeys = UsePresharedKeys,
        IsEnabled = IsEnabled,
        Comment = Comment,
        CreatedUtc = CreatedUtc
    };
}

public sealed class AwgClientOverrides
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public int Jc { get; set; }
    public int Jmin { get; set; } = 40;
    public int Jmax { get; set; } = 180;
    public string? I1 { get; set; }
    public string? ContentPaddingAddition { get; set; }

    public List<string> Validate(AwgVersion version)
    {
        var errors = new List<string>();
        if (Jc is < 0 or > 128)
            errors.Add("Jc должен быть в диапазоне 0–128.");
        if (Jc > 0)
        {
            if (Jmin is < 1 or >= 1280)
                errors.Add("Jmin должен быть в диапазоне 1–1279.");
            if (Jmax <= Jmin || Jmax > 1280)
                errors.Add("Jmax должен быть больше Jmin и не превышать 1280.");
        }
        if (!string.IsNullOrWhiteSpace(ContentPaddingAddition))
        {
            if (version != AwgVersion.V3_1)
                errors.Add("ContentPaddingAddition поддерживается только в AmneziaWG 3.1.");
            else if (!AwgObfuscationParams.TryParsePaddingAdditionRange(ContentPaddingAddition, out _, out _))
                errors.Add("ContentPaddingAddition должно быть числом или диапазоном min-max (0–1280).");
        }
        return errors;
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static AwgClientOverrides? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<AwgClientOverrides>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}

public sealed class IngressClient
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid IngressNodeId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string PrivateKey { get; set; } = string.Empty;
    public string PublicKey { get; set; } = string.Empty;
    public string? PresharedKey { get; set; }
    public int HostIndex { get; set; }
    public string Ipv4Address { get; set; } = string.Empty;
    public string Ipv6Address { get; set; } = string.Empty;

    // Reserved for OutboundInitiator ingress nodes
    public string? RemoteEndpoint { get; set; }
    public int? KeepaliveSeconds { get; set; }
    public string? ExtraAllowedIps { get; set; }

    // Optional per-client AmneziaWG overrides (Jc/Jmin/Jmax/I1/ContentPaddingAddition)
    public string? AwgClientOverridesJson { get; set; }

    public bool IsEnabled { get; set; } = true;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public string Ipv4Host => Tunnel.StripCidr(Ipv4Address);
    public string Ipv6Host => Tunnel.StripCidr(Ipv6Address);

    public IngressClient Clone() => new()
    {
        Id = Id,
        IngressNodeId = IngressNodeId,
        Name = Name,
        PrivateKey = PrivateKey,
        PublicKey = PublicKey,
        PresharedKey = PresharedKey,
        HostIndex = HostIndex,
        Ipv4Address = Ipv4Address,
        Ipv6Address = Ipv6Address,
        RemoteEndpoint = RemoteEndpoint,
        KeepaliveSeconds = KeepaliveSeconds,
        ExtraAllowedIps = ExtraAllowedIps,
        AwgClientOverridesJson = AwgClientOverridesJson,
        IsEnabled = IsEnabled,
        Comment = Comment,
        CreatedUtc = CreatedUtc
    };
}
