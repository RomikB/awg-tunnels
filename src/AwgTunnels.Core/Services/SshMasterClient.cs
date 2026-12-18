using System.Diagnostics;
using System.Text;
using AwgTunnels.Core.Models;
using Renci.SshNet;

namespace AwgTunnels.Core.Services;

public sealed class SshMasterClient : ISshMasterClient
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    public event Action<CommandLogEntry>? CommandLogged;

    public async Task<ServerInfoResult> ProbeServerAsync(Server server, AppSettings settings, CancellationToken ct = default)
    {
        var args = "info --json";
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args, ct);

        if (string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"Command failed (exit {exitCode}): {stderr.Trim()}");

        var result = MasterScriptParser.ParseInfo(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"Master script returned ok=false (exit {exitCode}).");

        return result;
    }

    public async Task<WgKeyEnsureResult> EnsureWgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default)
    {
        var args = "wg key-ensure --json";
        var (exitCode, stdout, stderr) = await ExecuteMasterCommandAsync(server, settings, args, ct);

        if (string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"Command failed (exit {exitCode}): {stderr.Trim()}");

        var result = MasterScriptParser.ParseWgKeyEnsure(stdout);
        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? $"Master script returned ok=false (exit {exitCode}).");

        return result;
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> ExecuteMasterCommandAsync(
        Server server,
        AppSettings settings,
        string args,
        CancellationToken ct)
    {
        var host = server.EffectiveSshHost;
        if (string.IsNullOrWhiteSpace(host))
            throw new InvalidOperationException("No SSH host, domain, or IP address configured.");

        var username = settings.SshUsername.Trim();
        if (string.IsNullOrWhiteSpace(username))
            throw new InvalidOperationException("SSH username is not configured in Settings.");

        var fullCommand = $"sudo -n {ShellQuote(AppSettings.MasterScriptPath)} {args}";
        var sw = Stopwatch.StartNew();

        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                using var keyStream = settings.SshAuthMode == SshAuthMode.InlinePrivateKey
                    ? new MemoryStream(Encoding.UTF8.GetBytes(settings.SshPrivateKeyText ?? string.Empty))
                    : null;

                var keyFile = CreatePrivateKeyFile(settings, keyStream);
                var auth = new PrivateKeyAuthenticationMethod(username, keyFile);
                var connInfo = new ConnectionInfo(host, server.SshPort, username, auth)
                {
                    Timeout = DefaultTimeout
                };

                using var client = new SshClient(connInfo);
                client.Connect();
                try
                {
                    using var cmd = client.CreateCommand(fullCommand);
                    cmd.CommandTimeout = DefaultTimeout;
                    var stdout = cmd.Execute();
                    var stderr = cmd.Error;
                    var exitCode = cmd.ExitStatus ?? -1;

                    sw.Stop();
                    Log(server.Slug, fullCommand, exitCode == 0, exitCode,
                        string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}".Trim(),
                        sw.ElapsedMilliseconds);

                    return (exitCode, stdout, stderr);
                }
                finally
                {
                    if (client.IsConnected)
                        client.Disconnect();
                }
            }, ct);
        }
        catch (Exception ex)
        {
            sw.Stop();
            Log(server.Slug, fullCommand, false, null, ex.Message, sw.ElapsedMilliseconds);
            throw;
        }
    }

    private static PrivateKeyFile CreatePrivateKeyFile(AppSettings settings, MemoryStream? inlineStream)
    {
        var hasPassphrase = !string.IsNullOrEmpty(settings.SshKeyPassphrase);

        if (settings.SshAuthMode == SshAuthMode.InlinePrivateKey)
        {
            if (inlineStream is null || inlineStream.Length == 0)
                throw new InvalidOperationException("Inline private SSH key is empty. Configure it in Settings.");

            return hasPassphrase
                ? new PrivateKeyFile(inlineStream, settings.SshKeyPassphrase)
                : new PrivateKeyFile(inlineStream);
        }

        if (string.IsNullOrWhiteSpace(settings.SshPrivateKeyPath))
            throw new InvalidOperationException("SSH private key path is not set. Configure it in Settings.");

        var expandedPath = Environment.ExpandEnvironmentVariables(settings.SshPrivateKeyPath.Trim());
        if (!File.Exists(expandedPath))
            throw new FileNotFoundException($"SSH private key file not found: {expandedPath}", expandedPath);

        return hasPassphrase
            ? new PrivateKeyFile(expandedPath, settings.SshKeyPassphrase)
            : new PrivateKeyFile(expandedPath);
    }

    private void Log(string slug, string command, bool success, int? exitCode, string output, long durationMs)
    {
        CommandLogged?.Invoke(new CommandLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            ServerSlug = string.IsNullOrWhiteSpace(slug) ? "new" : slug,
            Command = command,
            Success = success,
            ExitCode = exitCode,
            Output = output.Trim(),
            DurationMs = durationMs
        });
    }

    private static string ShellQuote(string value) =>
        $"'{value.Replace("'", "'\\''")}'";
}
