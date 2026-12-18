using System.Diagnostics;
using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public sealed record GeneratedKeyFileResult(string PrivateKeyPath, string PublicKey);
public sealed record GeneratedInlineKeyResult(string PrivateKeyText, string PublicKey);

public static class SshKeyService
{
    public const string ManualKeygenCommand =
        "ssh-keygen -t ed25519 -C \"awg-tunnels\" -f \"~/.ssh/awg_tunnels_ed25519\"";

    public static async Task<GeneratedKeyFileResult> GenerateEd25519KeyFileAsync(
        string targetPrivateKeyPath,
        string? passphrase = null,
        CancellationToken ct = default)
    {
        var expandedPath = Environment.ExpandEnvironmentVariables(targetPrivateKeyPath.Trim());
        var parentDir = Path.GetDirectoryName(expandedPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
            Directory.CreateDirectory(parentDir);

        var pubPath = expandedPath + ".pub";
        // Avoid ssh-keygen blocking on interactive "Overwrite (y/n)?" prompt
        if (File.Exists(expandedPath))
            File.Delete(expandedPath);
        if (File.Exists(pubPath))
            File.Delete(pubPath);

        await RunSshKeygenGenerateAsync(expandedPath, passphrase ?? string.Empty, ct);

        if (!File.Exists(expandedPath) || !File.Exists(pubPath))
            throw new InvalidOperationException("ssh-keygen finished, but key files were not created.");

        var pubKey = (await File.ReadAllTextAsync(pubPath, ct))
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim()
            ?? throw new InvalidOperationException("Generated public key file is empty.");

        return new GeneratedKeyFileResult(expandedPath, pubKey);
    }

    public static async Task<GeneratedInlineKeyResult> GenerateEd25519InlineAsync(
        string? passphrase = null,
        CancellationToken ct = default)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"awg-keygen-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var keyPath = Path.Combine(tempDir, "id_ed25519");
            await RunSshKeygenGenerateAsync(keyPath, passphrase ?? string.Empty, ct);

            var privText = (await File.ReadAllTextAsync(keyPath, ct)).TrimEnd();
            var pubKey = (await File.ReadAllTextAsync(keyPath + ".pub", ct))
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.Trim()
                ?? throw new InvalidOperationException("Generated public key is empty.");

            return new GeneratedInlineKeyResult(privText, pubKey);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    public static string? TryExtractPublicKey(AppSettings settings) =>
        TryExtractPublicKey(settings, out _);

    public static string? TryExtractPublicKey(AppSettings settings, out string? error)
    {
        error = null;

        try
        {
            if (settings.SshAuthMode == SshAuthMode.KeyFile)
            {
                if (string.IsNullOrWhiteSpace(settings.SshPrivateKeyPath))
                    return null;

                var expandedPath = Environment.ExpandEnvironmentVariables(settings.SshPrivateKeyPath.Trim());
                var pubPath = expandedPath + ".pub";
                if (File.Exists(pubPath))
                {
                    var line = File.ReadLines(pubPath)
                        .Select(l => l.Trim())
                        .FirstOrDefault(l => !string.IsNullOrEmpty(l));
                    if (!string.IsNullOrEmpty(line))
                        return line;
                }

                if (!File.Exists(expandedPath))
                {
                    error = "Файл приватного ключа не найден.";
                    return null;
                }

                return ExtractPublicKeyWithSshKeygen(expandedPath, settings.SshKeyPassphrase ?? string.Empty);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(settings.SshPrivateKeyText))
                    return null;

                var tempDir = Path.Combine(Path.GetTempPath(), $"awg-pub-{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempDir);
                try
                {
                    var tempKeyPath = Path.Combine(tempDir, "id_key");
                    var normalized = settings.SshPrivateKeyText.Replace("\r\n", "\n").Trim() + "\n";
                    File.WriteAllText(tempKeyPath, normalized);
                    return ExtractPublicKeyWithSshKeygen(tempKeyPath, settings.SshKeyPassphrase ?? string.Empty);
                }
                finally
                {
                    TryDeleteDirectory(tempDir);
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static string ExtractPublicKeyWithSshKeygen(string keyPath, string passphrase)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "ssh-keygen",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-P");
        psi.ArgumentList.Add(passphrase);
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add(keyPath);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start ssh-keygen process.");

        var stdout = process.StandardOutput.ReadToEnd().Trim();
        var stderr = process.StandardError.ReadToEnd().Trim();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            var details = !string.IsNullOrEmpty(stderr) ? stderr : stdout;
            throw new InvalidOperationException(details);
        }

        var line = stdout
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim();

        if (string.IsNullOrEmpty(line))
            throw new InvalidOperationException("ssh-keygen returned empty public key.");

        return line;
    }

    private static async Task RunSshKeygenGenerateAsync(string targetPath, string passphrase, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "ssh-keygen",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-t");
        psi.ArgumentList.Add("ed25519");
        psi.ArgumentList.Add("-N");
        psi.ArgumentList.Add(passphrase);
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add("awg-tunnels");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add(targetPath);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start ssh-keygen process.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        var stderr = (await stderrTask).Trim();
        var stdout = (await stdoutTask).Trim();

        if (process.ExitCode != 0)
        {
            var details = !string.IsNullOrEmpty(stderr) ? stderr : stdout;
            throw new InvalidOperationException($"ssh-keygen exited with code {process.ExitCode}: {details}");
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            try { Directory.Delete(path, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }
}
