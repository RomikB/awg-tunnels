using System.Text.Json;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;

namespace AwgTunnels.Core.Storage;

public sealed class WorkspaceTransferService(
    ServerRepository serverRepo,
    SettingsRepository settingsRepo)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public async Task<string> ExportToJsonAsync(bool includeSecrets = false, CancellationToken ct = default)
    {
        var settings = (await settingsRepo.GetAsync(ct)).Clone();
        if (!includeSecrets)
        {
            settings.SshPrivateKeyText = null;
            settings.SshKeyPassphrase = null;
        }

        var servers = await serverRepo.GetAllAsync(ct);

        var dto = new WorkspaceExportDto
        {
            SchemaVersion = 1,
            ExportedUtc = DateTimeOffset.UtcNow,
            Settings = settings,
            Servers = servers.Select(s => s.Clone()).ToList(),
            Tunnels = []
        };

        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    public async Task<ImportSummary> ImportFromJsonAsync(string json, CancellationToken ct = default)
    {
        var dto = JsonSerializer.Deserialize<WorkspaceExportDto>(json, JsonOptions)
                  ?? throw new InvalidDataException("Invalid workspace JSON.");

        var summary = new ImportSummary();

        if (dto.Settings is not null &&
            !string.IsNullOrWhiteSpace(dto.Settings.Ipv4PoolCidr) &&
            !string.IsNullOrWhiteSpace(dto.Settings.Ipv6PoolPrefix))
        {
            var existingSettings = await settingsRepo.GetAsync(ct);
            var incomingSettings = dto.Settings.Clone();
            if (string.IsNullOrWhiteSpace(incomingSettings.SshPrivateKeyText))
                incomingSettings.SshPrivateKeyText = existingSettings.SshPrivateKeyText;
            if (string.IsNullOrEmpty(incomingSettings.SshKeyPassphrase))
                incomingSettings.SshKeyPassphrase = existingSettings.SshKeyPassphrase;
            if (string.IsNullOrWhiteSpace(incomingSettings.SshUsername))
                incomingSettings.SshUsername = existingSettings.SshUsername;

            await settingsRepo.SaveAsync(incomingSettings, ct);
            summary.SettingsUpdated = true;
        }

        if (dto.Servers is not null)
        {
            foreach (var incoming in dto.Servers)
            {
                var errors = ServerValidator.Validate(incoming);
                if (errors.Count > 0)
                {
                    summary.SkippedInvalid++;
                    continue;
                }

                var existing = await serverRepo.GetBySlugAsync(incoming.Slug, ct);
                if (existing is not null)
                {
                    incoming.Id = existing.Id;
                    incoming.CreatedUtc = existing.CreatedUtc;
                    if (string.IsNullOrWhiteSpace(incoming.WgPublicKey))
                        incoming.WgPublicKey = existing.WgPublicKey;

                    await serverRepo.UpsertAsync(incoming, ct);
                    summary.ServersUpdated++;
                }
                else
                {
                    incoming.Id = incoming.Id == Guid.Empty ? Guid.NewGuid() : incoming.Id;
                    await serverRepo.UpsertAsync(incoming, ct);
                    summary.ServersAdded++;
                }
            }
        }

        return summary;
    }
}
