using System.Text.Json;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;

namespace AwgTunnels.Core.Storage;

public sealed class WorkspaceTransferService(
    ServerRepository serverRepo,
    SettingsRepository settingsRepo,
    TunnelRepository? tunnelRepo = null)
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
        var tunnels = tunnelRepo is not null ? await tunnelRepo.GetAllAsync(ct) : [];

        var dto = new WorkspaceExportDto
        {
            SchemaVersion = 1,
            ExportedUtc = DateTimeOffset.UtcNow,
            Settings = settings,
            Servers = servers.Select(s => s.Clone()).ToList(),
            Tunnels = tunnels.Select(t => t.Clone()).ToList()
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

        var serverIdMap = new Dictionary<Guid, Guid>();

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

                var originalId = incoming.Id;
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

                if (originalId != Guid.Empty)
                    serverIdMap[originalId] = incoming.Id;
            }
        }

        if (tunnelRepo is not null && dto.Tunnels is not null)
        {
            var existingServerIds = (await serverRepo.GetAllAsync(ct)).Select(s => s.Id).ToHashSet();

            foreach (var incoming in dto.Tunnels)
            {
                var mappedA = serverIdMap.TryGetValue(incoming.ServerAId, out var a) ? a : incoming.ServerAId;
                var mappedB = serverIdMap.TryGetValue(incoming.ServerBId, out var b) ? b : incoming.ServerBId;

                if (mappedA == mappedB ||
                    !existingServerIds.Contains(mappedA) ||
                    !existingServerIds.Contains(mappedB) ||
                    string.IsNullOrWhiteSpace(incoming.InterfaceA) ||
                    string.IsNullOrWhiteSpace(incoming.InterfaceB))
                {
                    summary.SkippedInvalid++;
                    continue;
                }

                incoming.ServerAId = mappedA;
                incoming.ServerBId = mappedB;
                incoming.Id = incoming.Id == Guid.Empty ? Guid.NewGuid() : incoming.Id;

                var existingTunnel = await tunnelRepo.GetByIdAsync(incoming.Id, ct);
                await tunnelRepo.UpsertAsync(incoming, ct);
                if (existingTunnel is not null)
                    summary.TunnelsUpdated++;
                else
                    summary.TunnelsAdded++;
            }
        }

        return summary;
    }
}
