using AwgTunnels.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AwgTunnels.UI.ViewModels;

public sealed record RouteHighlightHop(Guid TunnelId, Guid FromServerId, Guid ToServerId);

public sealed record RouteChainHighlight(
    Guid ChainId,
    string Name,
    Guid EntryServerId,
    Guid ExitServerId,
    IReadOnlyList<RouteHighlightHop> Hops);

public sealed record TopologyRouteHighlightOption(string Label, RouteChainHighlight? Highlight);

public sealed partial class RouteChainItemViewModel : ObservableObject
{
    public RouteChain Model { get; private set; }

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _ingressDisplay = string.Empty;
    [ObservableProperty] private string _pathDisplay = string.Empty;
    [ObservableProperty] private string _exitModeDisplay = string.Empty;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string _lastAppliedDisplay = "—";
    [ObservableProperty] private bool _isPending;

    public Guid Id => Model.Id;
    public Guid IngressNodeId => Model.IngressNodeId;
    public Guid EntryServerId { get; private set; }
    public Guid ExitServerId { get; private set; }

    public string StatusSymbol => !IsEnabled ? "○" : IsPending ? "◐" : "●";
    public string StatusText => !IsEnabled ? "OFF" : IsPending ? "PENDING" : "APPLIED";
    public string StatusColor => !IsEnabled ? "#94A3B8" : IsPending ? "#FACC15" : "#4ADE80";
    public string ToggleIcon => IsEnabled ? "⏸" : "▶";
    public string ToggleTooltip => IsEnabled ? "Отключить маршрут" : "Включить маршрут";

    public RouteChainItemViewModel(
        RouteChain model,
        IReadOnlyDictionary<Guid, Server> serversById,
        IReadOnlyDictionary<Guid, IngressNode> ingressById)
    {
        Model = model;
        UpdateFromModel(model, serversById, ingressById);
    }

    partial void OnIsEnabledChanged(bool value) => NotifyStatusChanged();
    partial void OnIsPendingChanged(bool value) => NotifyStatusChanged();

    private void NotifyStatusChanged()
    {
        OnPropertyChanged(nameof(StatusSymbol));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusColor));
        OnPropertyChanged(nameof(ToggleIcon));
        OnPropertyChanged(nameof(ToggleTooltip));
    }

    public void UpdateFromModel(
        RouteChain model,
        IReadOnlyDictionary<Guid, Server> serversById,
        IReadOnlyDictionary<Guid, IngressNode> ingressById)
    {
        Model = model;
        Name = model.Name;
        IsEnabled = model.IsEnabled;
        ExitModeDisplay = model.ExitIpv6Enabled ? "v4 + v6 (NAT66)" : "Только v4";
        IsPending = model.IsEnabled && !model.LastAppliedUtc.HasValue;
        LastAppliedDisplay = model.LastAppliedUtc.HasValue
            ? model.LastAppliedUtc.Value.ToLocalTime().ToString("dd.MM HH:mm:ss")
            : "не применён";

        if (ingressById.TryGetValue(model.IngressNodeId, out var ingress))
        {
            EntryServerId = ingress.ServerId;
            var entrySlug = serversById.TryGetValue(ingress.ServerId, out var es) ? es.Slug : "?";
            IngressDisplay = $"{entrySlug} · {ingress.InterfaceName}";

            var orderedHops = model.Hops.OrderBy(h => h.HopOrder).ToList();
            if (orderedHops.Count == 0)
            {
                ExitServerId = ingress.ServerId;
                PathDisplay = $"{entrySlug} ({ingress.InterfaceName}) → [Прямой выход]";
            }
            else
            {
                var segments = new List<string> { $"{entrySlug} ({ingress.InterfaceName})" };
                foreach (var hop in orderedHops)
                {
                    var toSlug = serversById.TryGetValue(hop.ToServerId, out var ts) ? ts.Slug : "?";
                    segments.Add(toSlug);
                    ExitServerId = hop.ToServerId;
                }
                PathDisplay = $"{string.Join(" → ", segments)} [Exit]";
            }
        }
        else
        {
            EntryServerId = Guid.Empty;
            ExitServerId = Guid.Empty;
            IngressDisplay = "(узел удалён)";
            PathDisplay = "—";
        }
    }

    public RouteChainHighlight? ToHighlight()
    {
        if (EntryServerId == Guid.Empty)
            return null;

        var hops = Model.Hops
            .OrderBy(h => h.HopOrder)
            .Select(h => new RouteHighlightHop(h.TunnelId, h.FromServerId, h.ToServerId))
            .ToList();

        return new RouteChainHighlight(Id, Name, EntryServerId, ExitServerId, hops);
    }

    public HashSet<Guid> GetInvolvedServerIds()
    {
        var ids = new HashSet<Guid>();
        if (EntryServerId != Guid.Empty) ids.Add(EntryServerId);
        if (ExitServerId != Guid.Empty) ids.Add(ExitServerId);
        foreach (var h in Model.Hops)
        {
            ids.Add(h.FromServerId);
            ids.Add(h.ToServerId);
        }
        return ids;
    }
}
