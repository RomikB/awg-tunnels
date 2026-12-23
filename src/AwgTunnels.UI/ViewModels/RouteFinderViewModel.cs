using System.Collections.ObjectModel;
using System.Globalization;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AwgTunnels.UI.ViewModels;

public sealed record RouteFinderServerOption(Server Server, string Display);

public sealed record OptimalRouteResultItem(
    int Rank,
    OptimalRouteCandidate Candidate,
    string RankBadge,
    string TotalPingText,
    string HopCountText,
    string PathSummary,
    IReadOnlyList<string> HopDetails);

public sealed record RouteFinderSelection(
    Guid IngressNodeId,
    IReadOnlyList<OptimalRouteHop> Hops);

public sealed partial class RouteFinderViewModel : ObservableObject
{
    private readonly Dictionary<Guid, Server> _serversById;
    private readonly Dictionary<Guid, Tunnel> _tunnelsById;
    private readonly IReadOnlyList<Tunnel> _tunnels;
    private readonly IReadOnlyList<IngressNode> _ingressNodes;
    private readonly HashSet<Guid> _occupiedIngressNodeIds;

    public ObservableCollection<RouteFinderServerOption> Servers { get; } = [];
    public ObservableCollection<OptimalRouteResultItem> FoundRoutes { get; } = [];

    [ObservableProperty] private RouteFinderServerOption? _selectedStartServer;
    [ObservableProperty] private RouteFinderServerOption? _selectedEndServer;
    [ObservableProperty] private OptimalRouteResultItem? _selectedRoute;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _ignoredInfoMessage = string.Empty;
    [ObservableProperty] private string _missingIngressWarning = string.Empty;

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasFoundRoutes => FoundRoutes.Count > 0;
    public bool HasIgnoredInfo => !string.IsNullOrWhiteSpace(IgnoredInfoMessage);
    public bool HasMissingIngressWarning => !string.IsNullOrWhiteSpace(MissingIngressWarning);
    public bool CanCreateRoute => SelectedRoute is not null && FindDefaultIngressNode(SelectedStartServer?.Server.Id) is not null;

    public event Action<RouteFinderSelection?>? CloseRequested;

    public RouteFinderViewModel(
        IReadOnlyList<Server> servers,
        IReadOnlyList<Tunnel> tunnels,
        IReadOnlyList<IngressNode> ingressNodes,
        IReadOnlyCollection<Guid>? occupiedIngressNodeIds = null,
        Guid? initialStartServerId = null,
        Guid? initialEndServerId = null)
    {
        _serversById = servers.ToDictionary(s => s.Id);
        _tunnelsById = tunnels.ToDictionary(t => t.Id);
        _tunnels = tunnels;
        _ingressNodes = ingressNodes;
        _occupiedIngressNodeIds = occupiedIngressNodeIds is not null
            ? new HashSet<Guid>(occupiedIngressNodeIds)
            : [];

        foreach (var server in servers.OrderBy(s => s.Slug, StringComparer.OrdinalIgnoreCase))
        {
            var label = string.IsNullOrWhiteSpace(server.Name) ? server.Slug : $"{server.Name} ({server.Slug})";
            Servers.Add(new RouteFinderServerOption(server, label));
        }

        if (Servers.Count > 0)
        {
            _selectedStartServer = initialStartServerId.HasValue
                ? Servers.FirstOrDefault(o => o.Server.Id == initialStartServerId.Value) ?? Servers[0]
                : Servers[0];

            if (initialEndServerId.HasValue && initialEndServerId.Value != _selectedStartServer.Server.Id)
            {
                _selectedEndServer = Servers.FirstOrDefault(o => o.Server.Id == initialEndServerId.Value)
                    ?? Servers.FirstOrDefault(o => o.Server.Id != _selectedStartServer.Server.Id)
                    ?? Servers[0];
            }
            else
            {
                _selectedEndServer = Servers.FirstOrDefault(o => o.Server.Id != _selectedStartServer.Server.Id)
                    ?? Servers[0];
            }
        }

        Recalculate();
    }

    partial void OnSelectedStartServerChanged(RouteFinderServerOption? value) => Recalculate();
    partial void OnSelectedEndServerChanged(RouteFinderServerOption? value) => Recalculate();

    partial void OnSelectedRouteChanged(OptimalRouteResultItem? value) => UpdateCreateAvailability();
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatusMessage));
    partial void OnIgnoredInfoMessageChanged(string value) => OnPropertyChanged(nameof(HasIgnoredInfo));
    partial void OnMissingIngressWarningChanged(string value) => OnPropertyChanged(nameof(HasMissingIngressWarning));

    private void Recalculate()
    {
        FoundRoutes.Clear();
        SelectedRoute = null;
        StatusMessage = string.Empty;
        IgnoredInfoMessage = string.Empty;

        if (Servers.Count < 2)
        {
            StatusMessage = "Для поиска маршрута нужно минимум два сервера.";
            OnPropertyChanged(nameof(HasFoundRoutes));
            UpdateCreateAvailability();
            return;
        }

        if (SelectedStartServer is null || SelectedEndServer is null)
        {
            StatusMessage = "Выберите начальный и конечный серверы.";
            OnPropertyChanged(nameof(HasFoundRoutes));
            UpdateCreateAvailability();
            return;
        }

        var result = OptimalRouteFinder.FindTopRoutes(
            _tunnels,
            SelectedStartServer.Server.Id,
            SelectedEndServer.Server.Id,
            maxRoutes: 4);

        if (result.SameEndpoints)
        {
            StatusMessage = "Начальный и конечный серверы совпадают. Выберите разные серверы.";
            OnPropertyChanged(nameof(HasFoundRoutes));
            UpdateCreateAvailability();
            return;
        }

        if (result.IgnoredTunnelsWithoutPing > 0)
            IgnoredInfoMessage = $"В расчёте не учтено туннелей без сохранённого пинга: {result.IgnoredTunnelsWithoutPing}.";

        if (result.Routes.Count == 0)
        {
            StatusMessage = "Маршруты между выбранными серверами не найдены по туннелям с сохранённым пингом.";
            OnPropertyChanged(nameof(HasFoundRoutes));
            UpdateCreateAvailability();
            return;
        }

        for (var i = 0; i < result.Routes.Count; i++)
        {
            var candidate = result.Routes[i];
            var pathSlugs = new List<string>(candidate.Hops.Count + 1)
            {
                GetServerSlug(SelectedStartServer.Server.Id)
            };
            var hopDetails = new List<string>(candidate.Hops.Count);

            for (var h = 0; h < candidate.Hops.Count; h++)
            {
                var hop = candidate.Hops[h];
                var fromSlug = GetServerSlug(hop.FromServerId);
                var toSlug = GetServerSlug(hop.ToServerId);
                pathSlugs.Add(toSlug);

                var iface = _tunnelsById.TryGetValue(hop.TunnelId, out var tunnel)
                    ? RoutingPlanner.GetInterfaceOnServer(tunnel, hop.FromServerId)
                    : "?";
                var pingDetail = tunnel?.FormatLastPing();
                var avgText = $"{FormatMs(hop.AveragePingMs)} ms";
                var metricText = pingDetail is not null
                    ? $"{pingDetail} · avg {avgText}"
                    : $"avg {avgText}";

                hopDetails.Add($"{h + 1}. {fromSlug} → {toSlug}  ({iface} · {metricText})");
            }

            FoundRoutes.Add(new OptimalRouteResultItem(
                Rank: i + 1,
                Candidate: candidate,
                RankBadge: $"#{i + 1}",
                TotalPingText: $"{FormatMs(candidate.TotalPingMs)} ms",
                HopCountText: FormatHopCount(candidate.Hops.Count),
                PathSummary: string.Join(" → ", pathSlugs),
                HopDetails: hopDetails));
        }

        SelectedRoute = FoundRoutes[0];
        OnPropertyChanged(nameof(HasFoundRoutes));
        UpdateCreateAvailability();
    }

    private void UpdateCreateAvailability()
    {
        if (SelectedRoute is not null && SelectedStartServer is not null)
        {
            var serverId = SelectedStartServer.Server.Id;
            var hasAnyIngress = _ingressNodes.Any(n => n.ServerId == serverId);
            if (!hasAnyIngress)
                MissingIngressWarning = $"На сервере «{SelectedStartServer.Server.Slug}» нет входного узла — создайте его в разделе «Клиенты», чтобы сохранить маршрут.";
            else if (FindDefaultIngressNode(serverId) is null)
                MissingIngressWarning = $"На сервере «{SelectedStartServer.Server.Slug}» нет свободных входных узлов (все уже используются маршрутами) — создайте новый узел в разделе «Клиенты» или удалите лишний маршрут.";
            else
                MissingIngressWarning = string.Empty;
        }
        else
        {
            MissingIngressWarning = string.Empty;
        }

        OnPropertyChanged(nameof(CanCreateRoute));
    }

    private IngressNode? FindDefaultIngressNode(Guid? serverId)
    {
        if (!serverId.HasValue) return null;
        return _ingressNodes
            .Where(n => n.ServerId == serverId.Value && !_occupiedIngressNodeIds.Contains(n.Id))
            .OrderByDescending(n => n.IsEnabled)
            .ThenBy(n => n.SubnetIndex)
            .FirstOrDefault();
    }

    private string GetServerSlug(Guid serverId) =>
        _serversById.TryGetValue(serverId, out var server) ? server.Slug : "?";

    private static string FormatMs(double ms) =>
        ms.ToString("0.#", CultureInfo.InvariantCulture);

    private static string FormatHopCount(int count)
    {
        var mod10 = count % 10;
        var mod100 = count % 100;
        if (mod10 == 1 && mod100 != 11) return $"{count} хоп";
        if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14) return $"{count} хопа";
        return $"{count} хопов";
    }

    [RelayCommand]
    private void CreateRoute()
    {
        if (SelectedRoute is null || SelectedStartServer is null) return;
        var ingress = FindDefaultIngressNode(SelectedStartServer.Server.Id);
        if (ingress is null)
        {
            UpdateCreateAvailability();
            return;
        }

        CloseRequested?.Invoke(new RouteFinderSelection(ingress.Id, SelectedRoute.Candidate.Hops));
    }
}
