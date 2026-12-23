using System.Collections.ObjectModel;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using AwgTunnels.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AwgTunnels.UI.ViewModels;

public sealed record IngressNodeOption(IngressNode Node, string Display);

public sealed record NextHopOption(Tunnel Tunnel, Guid FromServerId, Guid ToServerId, string Display);

public sealed record RouteHopDisplayItem(int Number, Guid TunnelId, Guid FromServerId, Guid ToServerId, string Display);

public sealed partial class RouteChainEditorViewModel : ObservableObject
{
    private readonly Dictionary<Guid, Server> _serversById;
    private readonly Dictionary<Guid, Tunnel> _tunnelsById;
    private readonly Dictionary<Guid, IngressNode> _ingressById;
    private readonly RouteChainRepository _routeChainRepo;
    private readonly RouteChain? _editingOriginal;

    public bool IsNew => _editingOriginal is null;
    public string WindowTitle => IsNew ? "Создать маршрут (цепочку)" : $"Редактировать маршрут: {_editingOriginal!.Name}";
    public string SaveButtonText => IsNew ? "Сохранить маршрут" : "Сохранить изменения";

    public ObservableCollection<IngressNodeOption> AvailableIngressNodes { get; } = [];
    public ObservableCollection<RouteHopDisplayItem> AddedHops { get; } = [];
    public ObservableCollection<NextHopOption> AvailableNextHops { get; } = [];

    [ObservableProperty] private IngressNodeOption? _selectedIngressNode;
    [ObservableProperty] private NextHopOption? _selectedNextHop;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private bool _exitIpv6Enabled = true;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string _comment = string.Empty;
    [ObservableProperty] private string _pathPreview = "Выберите входной узел.";
    [ObservableProperty] private string _validationMessage = string.Empty;
    [ObservableProperty] private bool _isSaving;

    public bool HasValidationMessage => !string.IsNullOrWhiteSpace(ValidationMessage);
    public bool CanAddHop => SelectedNextHop is not null;
    public bool HasAddedHops => AddedHops.Count > 0;
    public bool HasAvailableNextHops => AvailableNextHops.Count > 0;
    public bool CanSelectIngress => IsNew;

    public event Action<RouteChain?>? CloseRequested;

    public RouteChainEditorViewModel(
        IReadOnlyList<Server> servers,
        IReadOnlyList<Tunnel> tunnels,
        IReadOnlyList<IngressNode> ingressNodes,
        RouteChainRepository routeChainRepo,
        RouteChain? editingChain = null,
        RouteFinderSelection? initialSelection = null)
    {
        _serversById = servers.ToDictionary(s => s.Id);
        _tunnelsById = tunnels.ToDictionary(t => t.Id);
        _ingressById = ingressNodes.ToDictionary(n => n.Id);
        _routeChainRepo = routeChainRepo;
        _editingOriginal = editingChain;

        foreach (var node in ingressNodes.OrderBy(n => n.SubnetIndex))
        {
            var slug = _serversById.TryGetValue(node.ServerId, out var s) ? s.Slug : "?";
            AvailableIngressNodes.Add(new IngressNodeOption(node, $"{slug} · {node.InterfaceName} ({node.Ipv4Subnet})"));
        }

        if (editingChain is not null)
        {
            Name = editingChain.Name;
            ExitIpv6Enabled = editingChain.ExitIpv6Enabled;
            IsEnabled = editingChain.IsEnabled;
            Comment = editingChain.Comment ?? string.Empty;
            SelectedIngressNode = AvailableIngressNodes.FirstOrDefault(o => o.Node.Id == editingChain.IngressNodeId);

            foreach (var hop in editingChain.Hops.OrderBy(h => h.HopOrder))
                AppendHopDisplayItem(hop.TunnelId, hop.FromServerId, hop.ToServerId);
        }
        else if (initialSelection is not null)
        {
            SelectedIngressNode = AvailableIngressNodes.FirstOrDefault(o => o.Node.Id == initialSelection.IngressNodeId)
                ?? AvailableIngressNodes.FirstOrDefault();

            if (SelectedIngressNode is not null)
            {
                Name = $"Маршрут {SelectedIngressNode.Node.InterfaceName}";
                if (initialSelection.Hops.Count > 0 && initialSelection.Hops[0].FromServerId == SelectedIngressNode.Node.ServerId)
                {
                    foreach (var hop in initialSelection.Hops)
                        AppendHopDisplayItem(hop.TunnelId, hop.FromServerId, hop.ToServerId);
                }
            }
        }
        else
        {
            SelectedIngressNode = AvailableIngressNodes.FirstOrDefault();
            if (SelectedIngressNode is not null)
                Name = $"Маршрут {SelectedIngressNode.Node.InterfaceName}";
        }

        RefreshNextHopsAndPreview();
    }

    partial void OnSelectedIngressNodeChanged(IngressNodeOption? value)
    {
        if (IsNew)
        {
            AddedHops.Clear();
            if (value is not null && (string.IsNullOrWhiteSpace(Name) || Name.StartsWith("Маршрут ", StringComparison.Ordinal)))
                Name = $"Маршрут {value.Node.InterfaceName}";
        }
        RefreshNextHopsAndPreview();
    }

    partial void OnSelectedNextHopChanged(NextHopOption? value) =>
        OnPropertyChanged(nameof(CanAddHop));

    partial void OnValidationMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasValidationMessage));

    [RelayCommand]
    private void AddHop()
    {
        if (SelectedNextHop is null) return;

        var hop = SelectedNextHop;
        AppendHopDisplayItem(hop.Tunnel.Id, hop.FromServerId, hop.ToServerId);
        RefreshNextHopsAndPreview();
    }

    private void AppendHopDisplayItem(Guid tunnelId, Guid fromServerId, Guid toServerId)
    {
        var fromSlug = _serversById.TryGetValue(fromServerId, out var fs) ? fs.Slug : "?";
        var toSlug = _serversById.TryGetValue(toServerId, out var ts) ? ts.Slug : "?";
        var ifacePair = _tunnelsById.TryGetValue(tunnelId, out var t)
            ? $"{RoutingPlanner.GetInterfaceOnServer(t, fromServerId)} ↔ {RoutingPlanner.GetInterfaceOnServer(t, toServerId)}"
            : "?";
        AddedHops.Add(new RouteHopDisplayItem(
            AddedHops.Count + 1,
            tunnelId,
            fromServerId,
            toServerId,
            $"#{AddedHops.Count + 1}: {fromSlug} → {toSlug} ({ifacePair})"));
    }

    [RelayCommand]
    private void RemoveLastHop()
    {
        if (AddedHops.Count == 0) return;
        AddedHops.RemoveAt(AddedHops.Count - 1);
        RefreshNextHopsAndPreview();
    }

    [RelayCommand]
    private void ClearHops()
    {
        AddedHops.Clear();
        RefreshNextHopsAndPreview();
    }

    private void RefreshNextHopsAndPreview()
    {
        AvailableNextHops.Clear();
        OnPropertyChanged(nameof(HasAddedHops));

        if (SelectedIngressNode is null)
        {
            PathPreview = "Выберите входной узел.";
            OnPropertyChanged(nameof(HasAvailableNextHops));
            SelectedNextHop = null;
            return;
        }

        var ingress = SelectedIngressNode.Node;
        var visited = new HashSet<Guid> { ingress.ServerId };
        var currentServerId = ingress.ServerId;
        var entrySlug = _serversById.TryGetValue(ingress.ServerId, out var es) ? es.Slug : "?";
        var segments = new List<string> { $"{entrySlug} ({ingress.InterfaceName})" };

        foreach (var hop in AddedHops)
        {
            visited.Add(hop.ToServerId);
            currentServerId = hop.ToServerId;
            var slug = _serversById.TryGetValue(hop.ToServerId, out var s) ? s.Slug : "?";
            segments.Add(slug);
        }

        PathPreview = AddedHops.Count == 0
            ? $"{segments[0]} → [Прямой выход с {entrySlug}]"
            : $"{string.Join(" → ", segments)} → [Exit / Интернет]";

        foreach (var t in _tunnelsById.Values.OrderBy(x => x.SubnetIndex))
        {
            Guid nextServerId;
            if (t.ServerAId == currentServerId) nextServerId = t.ServerBId;
            else if (t.ServerBId == currentServerId) nextServerId = t.ServerAId;
            else continue;

            if (visited.Contains(nextServerId))
                continue;

            var fromSlug = _serversById.TryGetValue(currentServerId, out var fs) ? fs.Slug : "?";
            var toSlug = _serversById.TryGetValue(nextServerId, out var ts) ? ts.Slug : "?";
            var fromIface = RoutingPlanner.GetInterfaceOnServer(t, currentServerId);
            var pingText = t.FormatLastPing();
            var pingTag = pingText is not null ? $"  [{pingText}]" : string.Empty;
            AvailableNextHops.Add(new NextHopOption(
                t,
                currentServerId,
                nextServerId,
                $"{fromSlug} → {toSlug}  ({fromIface} · {t.Ipv4Subnet}){pingTag}"));
        }

        SelectedNextHop = AvailableNextHops.FirstOrDefault();
        OnPropertyChanged(nameof(HasAvailableNextHops));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        ValidationMessage = string.Empty;
        if (SelectedIngressNode is null)
        {
            ValidationMessage = "Выберите входной узел.";
            return;
        }
        if (string.IsNullOrWhiteSpace(Name))
        {
            ValidationMessage = "Укажите название маршрута.";
            return;
        }

        var chain = _editingOriginal is not null ? _editingOriginal.Clone() : new RouteChain();
        chain.IngressNodeId = SelectedIngressNode.Node.Id;
        chain.Name = Name.Trim();
        chain.IsDefault = true;
        chain.ExitIpv6Enabled = ExitIpv6Enabled;
        chain.IsEnabled = IsEnabled;
        chain.Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim();
        chain.LastAppliedUtc = null; // Mark pending until user clicks "Применить маршруты"
        chain.Hops = AddedHops
            .Select((h, idx) => new RouteHop
            {
                Id = Guid.NewGuid(),
                RouteChainId = chain.Id,
                HopOrder = idx,
                TunnelId = h.TunnelId,
                FromServerId = h.FromServerId,
                ToServerId = h.ToServerId
            })
            .ToList();

        var errors = RoutingPlanner.ValidateChain(chain, _serversById, _tunnelsById, _ingressById);
        if (errors.Count > 0)
        {
            ValidationMessage = string.Join(" ", errors);
            return;
        }

        IsSaving = true;
        try
        {
            await _routeChainRepo.UpsertAsync(chain);
            CloseRequested?.Invoke(chain);
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);
}
