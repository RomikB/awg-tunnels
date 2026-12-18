using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public static partial class ServerValidator
{
    [GeneratedRegex("^[a-z][a-z0-9]{1,4}$", RegexOptions.Compiled)]
    private static partial Regex SlugRegex();

    public static bool IsValidSlug(string? slug) =>
        !string.IsNullOrWhiteSpace(slug) && SlugRegex().IsMatch(slug.Trim().ToLowerInvariant());

    public static List<string> Validate(Server server)
    {
        var errors = new List<string>();

        if (!IsValidSlug(server.Slug))
            errors.Add("Slug должен быть 2–5 символов: строчная латинская буква, затем буквы/цифры (например: de1, nl2, s105).");

        if (string.IsNullOrWhiteSpace(server.Name))
            errors.Add("Укажите отображаемое имя сервера.");

        var hasAnyAddress =
            !string.IsNullOrWhiteSpace(server.Domain) ||
            !string.IsNullOrWhiteSpace(server.Ipv4Address) ||
            !string.IsNullOrWhiteSpace(server.Ipv6Address) ||
            !string.IsNullOrWhiteSpace(server.SshHost);

        if (!hasAnyAddress)
            errors.Add("Укажите хотя бы один адрес: домен, IPv4, IPv6 или SSH-хост.");

        if (!string.IsNullOrWhiteSpace(server.Ipv4Address))
        {
            if (!IPAddress.TryParse(server.Ipv4Address.Trim(), out var ip) ||
                ip.AddressFamily != AddressFamily.InterNetwork)
            {
                errors.Add("Некорректный IPv4-адрес.");
            }
        }

        if (!string.IsNullOrWhiteSpace(server.Ipv6Address))
        {
            if (!IPAddress.TryParse(server.Ipv6Address.Trim(), out var ip) ||
                ip.AddressFamily != AddressFamily.InterNetworkV6)
            {
                errors.Add("Некорректный IPv6-адрес.");
            }
        }

        if (server.SshPort is < 1 or > 65535)
            errors.Add("SSH-порт должен быть в диапазоне 1–65535.");

        return errors;
    }

    public static List<string> ValidateSshSettings(AppSettings settings)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(settings.SshUsername))
            errors.Add("Укажите имя пользователя SSH в общих настройках.");

        if (settings.SshAuthMode == SshAuthMode.KeyFile && string.IsNullOrWhiteSpace(settings.SshPrivateKeyPath))
            errors.Add("Укажите путь к файлу приватного SSH-ключа в разделе «Настройки».");
        else if (settings.SshAuthMode == SshAuthMode.InlinePrivateKey && string.IsNullOrWhiteSpace(settings.SshPrivateKeyText))
            errors.Add("Вставьте текст приватного SSH-ключа в разделе «Настройки».");

        return errors;
    }
}
