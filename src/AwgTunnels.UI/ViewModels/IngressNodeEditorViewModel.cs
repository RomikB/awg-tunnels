using System.Collections.ObjectModel;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AwgTunnels.UI.ViewModels;

public sealed record EndpointModeOption(int Index, string Label);

public sealed partial class IngressNodeEditorViewModel : ObservableObject
{
    private const int CustomEndpointModeIndex = 3;

    private readonly IReadOnlyList<Tunnel> _existingTunnels;
    private readonly IReadOnlyList<IngressNode> _existingNodes;
    private readonly AppSettings _settings;
    private readonly IngressOrchestrator _orchestrator;
    private readonly IngressNode? _editingOriginal;
    private IngressNode? _draft;
    private bool _suppressAwgRegen;
    private bool _suppressEndpointDefaults;
    private int _previousEndpointFamilyIndex;

    public bool IsNew => _editingOriginal is null;
    public bool CanSelectServer => IsNew;
    public string WindowTitle => IsNew ? "Создать входной узел (Ingress)" : $"Редактировать {InterfaceName}";
    public string SaveButtonText => IsNew ? "Создать узел" : "Сохранить и применить";

    public ObservableCollection<Server> AvailableServers { get; } = [];
    public ObservableCollection<EndpointModeOption> AvailableEndpointModes { get; } =
    [
        new(0, "IPv4 (адрес сервера)"),
        new(1, "IPv6 (адрес сервера)"),
        new(2, "Домен (доменное имя сервера)")
    ];

    [ObservableProperty] private Server? _selectedServer;
    [ObservableProperty] private int _protocolIndex; // 0: WireGuard, 1: AmneziaWG
    [ObservableProperty] private int _directionIndex; // 0: InboundListener (Hub), 1: OutboundInitiator (1-to-1)
    [ObservableProperty] private string _interfaceName = string.Empty;
    [ObservableProperty] private int _endpointFamilyIndex; // 0: IPv4, 1: IPv6, 2: Domain, 3: Custom (MikroTik only)
    [ObservableProperty] private string _customEndpointHost = string.Empty;
    [ObservableProperty] private bool _openFirewallPort = true;
    [ObservableProperty] private int _listenPort = 51850;
    [ObservableProperty] private string _dnsV4 = "1.1.1.1";
    [ObservableProperty] private string _dnsV6 = "2606:4700:4700::1111";
    [ObservableProperty] private string _mtuText = string.Empty;
    [ObservableProperty] private bool _usePresharedKeys;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string _comment = string.Empty;
    [ObservableProperty] private string _ipv4Subnet = string.Empty;
    [ObservableProperty] private string _ipv4Gateway = string.Empty;
    [ObservableProperty] private string _ipv6Subnet = string.Empty;
    [ObservableProperty] private string _ipv6Gateway = string.Empty;
    [ObservableProperty] private string _endpointPreview = "—";
    [ObservableProperty] private string _validationMessage = string.Empty;
    [ObservableProperty] private bool _isSaving;

    // AmneziaWG 2.0 / 3.1 obfuscation parameters
    [ObservableProperty] private int _awgVersionIndex; // 0: 3.1 (default), 1: 2.0
    [ObservableProperty] private int _awgJc = 4;
    [ObservableProperty] private int _awgJmin = 40;
    [ObservableProperty] private int _awgJmax = 180;
    [ObservableProperty] private int _awgS1 = 30;
    [ObservableProperty] private int _awgS2 = 45;
    [ObservableProperty] private int _awgS3 = 25;
    [ObservableProperty] private int _awgS4 = 16;
    [ObservableProperty] private string _awgH1 = "1";
    [ObservableProperty] private string _awgH2 = "2";
    [ObservableProperty] private string _awgH3 = "3";
    [ObservableProperty] private string _awgH4 = "4";
    [ObservableProperty] private string _awgHeaderProtectionKey = string.Empty;
    [ObservableProperty] private bool _awgRandomTrailers;
    [ObservableProperty] private bool _awgDisableCookies;
    [ObservableProperty] private string _awgContentPaddingAddition = string.Empty;
    [ObservableProperty] private string _awgI1 = string.Empty;

    public bool IsAmneziaWg => ProtocolIndex == 1;
    public bool IsAwg31 => IsAmneziaWg && AwgVersionIndex == 0;
    public bool IsOutbound => DirectionIndex == 1;
    public bool IsInbound => DirectionIndex == 0;
    public bool IsMikroTik => SelectedServer?.Backend == ServerBackend.MikroTik;
    public bool IsMikroTikInbound => IsMikroTik && IsInbound;
    public bool IsCustomEndpoint => IsMikroTikInbound && EndpointFamilyIndex == CustomEndpointModeIndex;
    public string AwgJunkSectionHeader => IsOutbound
        ? "Параметры инициатора (отправляются на наш сервер)"
        : "Шаблон для клиентов (в .conf / QR, на сервер не отправляется)";
    public string AwgJunkSectionHint => IsOutbound
        ? "Jc = 0 отключает junk-пакеты. DisableCookies не используется на стороне инициатора."
        : "Можно переопределить индивидуально в настройках каждого устройства. Jc = 0 отключает junk-пакеты.";
    public bool HasValidationMessage => !string.IsNullOrWhiteSpace(ValidationMessage);
    public event Action<IngressNode?>? CloseRequested;

    public IngressNodeEditorViewModel(
        IReadOnlyList<Server> servers,
        IReadOnlyList<Tunnel> existingTunnels,
        IReadOnlyList<IngressNode> existingNodes,
        AppSettings settings,
        IngressOrchestrator orchestrator,
        IngressNode? editingNode = null)
    {
        _existingTunnels = existingTunnels;
        _existingNodes = existingNodes;
        _settings = settings;
        _orchestrator = orchestrator;
        _editingOriginal = editingNode;

        foreach (var s in servers)
            AvailableServers.Add(s);

        if (editingNode is not null)
        {
            _draft = editingNode.Clone();
            _suppressEndpointDefaults = true;
            try
            {
                SelectedServer = AvailableServers.FirstOrDefault(s => s.Id == editingNode.ServerId);
                SyncAvailableEndpointModes();
                ProtocolIndex = editingNode.Protocol == TunnelProtocol.AmneziaWg ? 1 : 0;
                DirectionIndex = editingNode.Direction == IngressDirection.OutboundInitiator ? 1 : 0;
                InterfaceName = editingNode.InterfaceName;
                if (IsMikroTik && !string.IsNullOrWhiteSpace(editingNode.CustomEndpointHost))
                {
                    EndpointFamilyIndex = CustomEndpointModeIndex;
                    CustomEndpointHost = editingNode.CustomEndpointHost.Trim();
                }
                else
                {
                    EndpointFamilyIndex = (int)editingNode.EndpointFamily;
                    CustomEndpointHost = string.Empty;
                }
                _previousEndpointFamilyIndex = EndpointFamilyIndex;
                OpenFirewallPort = !editingNode.SkipFirewall;
            }
            finally
            {
                _suppressEndpointDefaults = false;
            }
            ListenPort = editingNode.ListenPort;
            DnsV4 = editingNode.DnsV4;
            DnsV6 = editingNode.DnsV6;
            MtuText = editingNode.Mtu?.ToString() ?? string.Empty;
            UsePresharedKeys = editingNode.UsePresharedKeys;
            IsEnabled = editingNode.IsEnabled;
            Comment = editingNode.Comment ?? string.Empty;
            Ipv4Subnet = editingNode.Ipv4Subnet;
            Ipv4Gateway = editingNode.Ipv4Gateway;
            Ipv6Subnet = editingNode.Ipv6Subnet;
            Ipv6Gateway = editingNode.Ipv6Gateway;

            var existingAwg = AwgObfuscationParams.TryParse(editingNode.AwgParamsJson);
            _suppressAwgRegen = true;
            try
            {
                LoadAwgParams(existingAwg ?? AwgObfuscationParams.GenerateRandom(settings.DefaultAwgVersion, settings));
            }
            finally
            {
                _suppressAwgRegen = false;
            }
            UpdateEndpointPreview();
        }
        else
        {
            DnsV4 = settings.DefaultClientDnsV4;
            DnsV6 = settings.DefaultClientDnsV6;
            _suppressAwgRegen = true;
            try
            {
                AwgVersionIndex = settings.DefaultAwgVersion == AwgVersion.V2_0 ? 1 : 0;
                LoadAwgParams(AwgObfuscationParams.GenerateRandom(settings.DefaultAwgVersion, settings));
            }
            finally
            {
                _suppressAwgRegen = false;
            }
            SelectedServer = AvailableServers.FirstOrDefault();
            SyncAvailableEndpointModes();
            _previousEndpointFamilyIndex = EndpointFamilyIndex;
            OpenFirewallPort = true;
            RebuildDraftForNewServer();
        }
    }

    partial void OnProtocolIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsAmneziaWg));
        OnPropertyChanged(nameof(IsAwg31));
        if (IsNew && SelectedServer is not null)
        {
            var usedIfaces = _existingNodes
                .Where(n => n.ServerId == SelectedServer.Id)
                .Select(n => n.InterfaceName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            InterfaceName = IngressAllocator.GenerateInterfaceName(CurrentProtocol, usedIfaces);
            if (IsAmneziaWg)
            {
                if (string.IsNullOrWhiteSpace(MtuText) && _settings.DefaultAwgMtu.HasValue)
                    MtuText = _settings.DefaultAwgMtu.Value.ToString();
                LoadAwgParams(AwgObfuscationParams.GenerateRandom(CurrentAwgVersion, _settings));
            }
        }
    }

    partial void OnDirectionIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsOutbound));
        OnPropertyChanged(nameof(IsInbound));
        OnPropertyChanged(nameof(IsMikroTikInbound));
        OnPropertyChanged(nameof(IsCustomEndpoint));
        OnPropertyChanged(nameof(AwgJunkSectionHeader));
        OnPropertyChanged(nameof(AwgJunkSectionHint));
        if (IsNew && SelectedServer is not null)
        {
            if (IsOutbound)
                ListenPort = 0;
            else if (ListenPort <= 0)
            {
                var used = IngressAllocator.GetUsedPortsOnServer(SelectedServer.Id, _existingTunnels, _existingNodes);
                ListenPort = TunnelAllocator.AllocatePort(_settings.PortRangeStart, _settings.PortRangeEnd, used);
            }
            UpdateEndpointPreview();
        }
    }

    partial void OnAwgVersionIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsAwg31));
        if (!_suppressAwgRegen)
            LoadAwgParams(AwgObfuscationParams.GenerateRandom(CurrentAwgVersion, _settings));
    }

    private TunnelProtocol CurrentProtocol => ProtocolIndex == 1 ? TunnelProtocol.AmneziaWg : TunnelProtocol.WireGuard;
    private IngressDirection CurrentDirection => DirectionIndex == 1 ? IngressDirection.OutboundInitiator : IngressDirection.InboundListener;
    private AwgVersion CurrentAwgVersion => AwgVersionIndex == 1 ? AwgVersion.V2_0 : AwgVersion.V3_1;

    partial void OnSelectedServerChanged(Server? value)
    {
        OnPropertyChanged(nameof(IsMikroTik));
        OnPropertyChanged(nameof(IsMikroTikInbound));
        SyncAvailableEndpointModes();
        if (IsNew && !IsMikroTik && EndpointFamilyIndex == CustomEndpointModeIndex)
        {
            _suppressEndpointDefaults = true;
            try
            {
                EndpointFamilyIndex = 0;
                _previousEndpointFamilyIndex = 0;
                CustomEndpointHost = string.Empty;
                OpenFirewallPort = true;
            }
            finally
            {
                _suppressEndpointDefaults = false;
            }
        }
        OnPropertyChanged(nameof(IsCustomEndpoint));

        if (IsNew)
            RebuildDraftForNewServer();
        else
            UpdateEndpointPreview();
    }

    partial void OnEndpointFamilyIndexChanged(int value)
    {
        if (!_suppressEndpointDefaults && value >= 0)
        {
            if (value == CustomEndpointModeIndex && _previousEndpointFamilyIndex != CustomEndpointModeIndex)
                OpenFirewallPort = false;
            else if (value != CustomEndpointModeIndex && _previousEndpointFamilyIndex == CustomEndpointModeIndex)
                OpenFirewallPort = true;
        }
        if (value >= 0)
            _previousEndpointFamilyIndex = value;

        OnPropertyChanged(nameof(IsCustomEndpoint));
        UpdateEndpointPreview();
    }

    partial void OnCustomEndpointHostChanged(string value) => UpdateEndpointPreview();
    partial void OnListenPortChanged(int value) => UpdateEndpointPreview();
    partial void OnValidationMessageChanged(string value) => OnPropertyChanged(nameof(HasValidationMessage));

    private void SyncAvailableEndpointModes()
    {
        var hasCustom = AvailableEndpointModes.Any(o => o.Index == CustomEndpointModeIndex);
        if (IsMikroTik && !hasCustom)
            AvailableEndpointModes.Add(new(CustomEndpointModeIndex, "Вручную (локальный IP / домен)"));
        else if (!IsMikroTik && hasCustom)
        {
            var idx = -1;
            for (var i = 0; i < AvailableEndpointModes.Count; i++)
            {
                if (AvailableEndpointModes[i].Index == CustomEndpointModeIndex)
                {
                    idx = i;
                    break;
                }
            }
            if (idx >= 0)
                AvailableEndpointModes.RemoveAt(idx);
        }
    }

    private TransportAddressFamily CurrentEndpointFamily => EndpointFamilyIndex switch
    {
        1 => TransportAddressFamily.Ipv6,
        2 => TransportAddressFamily.Domain,
        _ => TransportAddressFamily.Ipv4
    };

    private void RebuildDraftForNewServer()
    {
        ValidationMessage = string.Empty;
        if (SelectedServer is null)
        {
            _draft = null;
            return;
        }

        try
        {
            _draft = IngressOrchestrator.BuildNodeDraft(
                SelectedServer,
                CurrentProtocol,
                CurrentEndpointFamily,
                _settings,
                _existingTunnels,
                _existingNodes,
                CurrentDirection);

            InterfaceName = _draft.InterfaceName;
            ListenPort = _draft.ListenPort;
            Ipv4Subnet = _draft.Ipv4Subnet;
            Ipv4Gateway = _draft.Ipv4Gateway;
            Ipv6Subnet = _draft.Ipv6Subnet;
            Ipv6Gateway = _draft.Ipv6Gateway;
            UpdateEndpointPreview();
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }
    }

    private void UpdateEndpointPreview()
    {
        if (SelectedServer is null)
        {
            EndpointPreview = "—";
            return;
        }

        if (IsCustomEndpoint)
        {
            EndpointPreview = TunnelOrchestrator.IsValidHostOrDomain(CustomEndpointHost)
                ? TunnelOrchestrator.FormatEndpoint(CustomEndpointHost, ListenPort)
                : "Введите корректный IPv4, IPv6 или домен без порта.";
            return;
        }

        var family = CurrentEndpointFamily;
        var host = TunnelOrchestrator.ResolveOuterHost(SelectedServer, family);
        EndpointPreview = host is not null
            ? TunnelOrchestrator.FormatEndpoint(host, ListenPort)
            : $"У сервера '{SelectedServer.Slug}' не задан {TunnelOrchestrator.GetTransportDisplayName(family)}!";
    }

    [RelayCommand]
    private void RandomizePort()
    {
        if (SelectedServer is null) return;
        try
        {
            var otherNodes = _editingOriginal is null
                ? _existingNodes
                : _existingNodes.Where(n => n.Id != _editingOriginal.Id).ToList();
            var used = IngressAllocator.GetUsedPortsOnServer(SelectedServer.Id, _existingTunnels, otherNodes);
            ListenPort = TunnelAllocator.AllocateRandomPort(_settings.PortRangeStart, _settings.PortRangeEnd, used, ListenPort);
            ValidationMessage = string.Empty;
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void RandomizeAwgParams()
    {
        LoadAwgParams(AwgObfuscationParams.GenerateRandom(CurrentAwgVersion, _settings));
        ValidationMessage = string.Empty;
    }

    [RelayCommand]
    private void RegenerateHeaderKey()
    {
        AwgHeaderProtectionKey = AwgObfuscationParams.GenerateHeaderProtectionKey();
        ValidationMessage = string.Empty;
    }

    [RelayCommand]
    private void SetI1Preset(string preset)
    {
        AwgI1 = preset switch
        {
            "QUIC" => AwgObfuscationParams.PresetQuicI1,
            "DNS" => AwgObfuscationParams.PresetDnsI1,
            _ => string.Empty
        };
    }

    private void LoadAwgParams(AwgObfuscationParams p)
    {
        var prev = _suppressAwgRegen;
        _suppressAwgRegen = true;
        try
        {
            AwgVersionIndex = p.Version == AwgVersion.V2_0 ? 1 : 0;
            AwgJc = p.Jc;
            AwgJmin = p.Jmin;
            AwgJmax = p.Jmax;
            AwgS1 = p.S1;
            AwgS2 = p.S2;
            AwgS3 = p.S3;
            AwgS4 = p.S4;
            AwgH1 = p.H1;
            AwgH2 = p.H2;
            AwgH3 = p.H3;
            AwgH4 = p.H4;
            AwgHeaderProtectionKey = p.HeaderProtectionKey ?? string.Empty;
            AwgRandomTrailers = p.Version == AwgVersion.V3_1 && p.RandomTrailers;
            AwgDisableCookies = p.Version == AwgVersion.V3_1 && p.DisableCookies;
            AwgContentPaddingAddition = p.Version == AwgVersion.V3_1 ? (p.ContentPaddingAddition ?? string.Empty) : string.Empty;
            AwgI1 = p.I1 ?? string.Empty;
        }
        finally
        {
            _suppressAwgRegen = prev;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        ValidationMessage = string.Empty;
        if (SelectedServer is null)
        {
            ValidationMessage = "Выберите сервер.";
            return;
        }

        if (CurrentProtocol == TunnelProtocol.AmneziaWg && SelectedServer.Backend == ServerBackend.MikroTik)
        {
            ValidationMessage = "AmneziaWG не поддерживается нативно на MikroTik RouterOS. Выберите WireGuard.";
            return;
        }

        var iface = InterfaceName.Trim();
        if (string.IsNullOrWhiteSpace(iface) || iface.Length > TunnelAllocator.MaxLinuxInterfaceLength)
        {
            ValidationMessage = "Имя интерфейса должно быть длиной 1–15 символов.";
            return;
        }

        if (!IsOutbound && ListenPort is < 1 or > 65535)
        {
            ValidationMessage = "Порт должен быть в диапазоне 1–65535.";
            return;
        }

        int? mtu = null;
        if (!string.IsNullOrWhiteSpace(MtuText))
        {
            if (!int.TryParse(MtuText.Trim(), out var parsedMtu) || parsedMtu < 1200 || parsedMtu > 1500)
            {
                ValidationMessage = "MTU должен быть числом от 1200 до 1500 (или оставьте поле пустым).";
                return;
            }
            mtu = parsedMtu;
        }

        if (!IsOutbound)
        {
            if (IsCustomEndpoint)
            {
                if (!TunnelOrchestrator.IsValidHostOrDomain(CustomEndpointHost))
                {
                    ValidationMessage = "Укажите корректный IPv4, IPv6 или домен (без схемы и без порта).";
                    return;
                }
            }
            else if (TunnelOrchestrator.ResolveOuterHost(SelectedServer, CurrentEndpointFamily) is null)
            {
                ValidationMessage = $"У сервера '{SelectedServer.Slug}' не задан {TunnelOrchestrator.GetTransportDisplayName(CurrentEndpointFamily)}.";
                return;
            }
        }

        if (_draft is null)
        {
            ValidationMessage = "Не удалось подготовить параметры входного узла.";
            return;
        }

        var otherNodes = _existingNodes.Where(n => n.Id != _draft.Id);
        var otherV4Subnets = otherNodes.Select(n => n.Ipv4Subnet)
            .Concat(_existingTunnels.Select(t => t.Ipv4Subnet));
        var otherV6Subnets = otherNodes.Select(n => n.Ipv6Subnet)
            .Concat(_existingTunnels.Select(t => t.Ipv6Subnet));

        var addrErrors = IngressAllocator.ValidateAndNormalizeNodeAddresses(
            Ipv4Subnet,
            Ipv4Gateway,
            Ipv6Subnet,
            Ipv6Gateway,
            otherV4Subnets,
            otherV6Subnets,
            out var normV4Subnet,
            out var normV4Gateway,
            out var normV6Subnet,
            out var normV6Gateway);
        if (addrErrors.Count > 0)
        {
            ValidationMessage = string.Join(" ", addrErrors);
            return;
        }

        string? awgParamsJson = null;
        if (CurrentProtocol == TunnelProtocol.AmneziaWg)
        {
            var awg = new AwgObfuscationParams
            {
                Version = CurrentAwgVersion,
                Jc = AwgJc,
                Jmin = AwgJmin,
                Jmax = AwgJmax,
                S1 = AwgS1,
                S2 = AwgS2,
                S3 = AwgS3,
                S4 = AwgS4,
                H1 = AwgH1.Trim(),
                H2 = AwgH2.Trim(),
                H3 = AwgH3.Trim(),
                H4 = AwgH4.Trim(),
                HeaderProtectionKey = CurrentAwgVersion == AwgVersion.V3_1
                    ? (string.IsNullOrWhiteSpace(AwgHeaderProtectionKey) ? null : AwgHeaderProtectionKey.Trim())
                    : null,
                RandomTrailers = CurrentAwgVersion == AwgVersion.V3_1 && AwgRandomTrailers,
                DisableCookies = !IsOutbound && CurrentAwgVersion == AwgVersion.V3_1 && AwgDisableCookies,
                ContentPaddingAddition = CurrentAwgVersion == AwgVersion.V3_1 && !string.IsNullOrWhiteSpace(AwgContentPaddingAddition)
                    ? AwgContentPaddingAddition.Trim()
                    : null,
                I1 = string.IsNullOrWhiteSpace(AwgI1) ? null : AwgI1.Trim()
            };
            var awgErrors = awg.Validate();
            if (awgErrors.Count > 0)
            {
                ValidationMessage = string.Join(" ", awgErrors);
                return;
            }
            awgParamsJson = awg.ToJson();
        }

        _draft.InterfaceName = iface;
        _draft.Protocol = CurrentProtocol;
        _draft.Direction = CurrentDirection;
        _draft.AwgParamsJson = awgParamsJson;
        _draft.EndpointFamily = IsCustomEndpoint ? TransportAddressFamily.Ipv4 : CurrentEndpointFamily;
        _draft.CustomEndpointHost = IsCustomEndpoint ? CustomEndpointHost.Trim() : null;
        _draft.SkipFirewall = IsMikroTikInbound && !OpenFirewallPort;
        _draft.ListenPort = IsOutbound ? 0 : ListenPort;
        _draft.Ipv4Subnet = normV4Subnet;
        _draft.Ipv4Gateway = normV4Gateway;
        _draft.Ipv6Subnet = normV6Subnet;
        _draft.Ipv6Gateway = normV6Gateway;
        _draft.DnsV4 = DnsV4.Trim();
        _draft.DnsV6 = DnsV6.Trim();
        _draft.Mtu = mtu;
        _draft.UsePresharedKeys = UsePresharedKeys;
        _draft.IsEnabled = IsEnabled;
        _draft.Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim();

        Ipv4Subnet = normV4Subnet;
        Ipv4Gateway = normV4Gateway;
        Ipv6Subnet = normV6Subnet;
        Ipv6Gateway = normV6Gateway;

        IsSaving = true;
        try
        {
            await _orchestrator.SyncNodeAndRecalculateAsync(_draft, SelectedServer, _settings, recalculateClientsOnSubnetChange: true);
            CloseRequested?.Invoke(_draft);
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
