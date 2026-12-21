using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public static class BootstrapCommandBuilder
{
    public const string DefaultInitScriptUrl =
        "https://raw.githubusercontent.com/RomikB/awg-tunnels/main/scripts/init.sh";

    public const string DefaultMikroTikInitScriptUrl =
        "https://raw.githubusercontent.com/RomikB/awg-tunnels/main/scripts/init-mikrotik.sh";

    public const string DefaultServiceUser = "awg-agent";

    public static string BuildInitCommand(AppSettings settings, string? publicKey = null, ServerBackend backend = ServerBackend.Linux)
    {
        var resolvedPubKey = publicKey ?? SshKeyService.TryExtractPublicKey(settings);

        var args = new List<string>(4);
        var user = settings.SshUsername?.Trim();
        if (!string.IsNullOrEmpty(user) && !string.Equals(user, DefaultServiceUser, StringComparison.Ordinal))
        {
            args.Add("--user");
            args.Add($"\"{EscapeDoubleQuoted(user)}\"");
        }

        if (!string.IsNullOrWhiteSpace(resolvedPubKey))
        {
            args.Add("--pubkey");
            args.Add($"\"{EscapeDoubleQuoted(resolvedPubKey.Trim())}\"");
        }

        var url = backend == ServerBackend.MikroTik ? DefaultMikroTikInitScriptUrl : DefaultInitScriptUrl;
        var baseCmd = $"curl -fsSL {url} | sudo bash";
        return args.Count == 0
            ? baseCmd
            : $"{baseCmd} -s -- {string.Join(' ', args)}";
    }

    private static string EscapeDoubleQuoted(string value) =>
        value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("$", "\\$")
            .Replace("`", "\\`");
}
