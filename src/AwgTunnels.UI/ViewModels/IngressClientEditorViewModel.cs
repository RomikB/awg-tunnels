using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AwgTunnels.UI.ViewModels;

public sealed partial class IngressClientEditorViewModel : ObservableObject
{
    private readonly IngressNode _node;
    private readonly Server _server;
    private readonly IReadOnlyList<IngressClient> _otherClients;
    private readonly AppSettings _settings;
    private readonly IngressOrchestrator _orchestrator;
    private readonly IngressClient _draft;
    private readonly AwgObfuscationParams? _nodeAwg;
    private readonly Func<string, Task>? _copyToClipboard;

    public bool IsNew { get; }
    public bool IsOutbound { get; }
    public bool IsInbound => !IsOutbound;
    public bool IsAmneziaWg { get; }
    public bool IsAwg31 { get; }
    public bool ShowClientAwgOverrides => IsAmneziaWg && !IsOutbound;
    public string WindowTitle => IsOutbound
        ? (IsNew ? $"Внешний сервер ({_node.InterfaceName})" : $"Пир: {_draft.Name}")
        : (IsNew ? $"Новое устройство ({_node.InterfaceName})" : $"Устройство: {_draft.Name}");
    public string NodeHeader => $"{_server.Slug} · {_node.InterfaceName} ({_node.Ipv4Subnet} · {_node.Ipv6Subnet})";
    public string NameLabel => IsOutbound ? "Имя пира *" : "Имя устройства *";
    public string PublicKeyLabel => IsOutbound ? "PublicKey пира *" : "PublicKey";
    public string PublicKeyWatermark => IsOutbound ? "Вставьте публичный ключ внешнего сервера" : string.Empty;
    public string ServerPublicKeyDisplay { get; }
    public bool HasServerPublicKey { get; }
    public string ServerGatewayDisplay => $"{_node.Ipv4Gateway} · {_node.Ipv6Gateway}";
    public string FooterHintText => IsOutbound
        ? "Скопируйте PublicKey нашего сервера в конфиг внешнего сервера."
        : "Приватный ключ остаётся только локально (на сервер идёт только PublicKey).";
    public string SaveButtonText => IsNew ? "Добавить и применить" : "Сохранить и применить";

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _ipv4Address = string.Empty;
    [ObservableProperty] private string _ipv6Address = string.Empty;
    [ObservableProperty] private string _publicKey = string.Empty;
    [ObservableProperty] private string _presharedKey = string.Empty;
    [ObservableProperty] private string _remoteEndpoint = string.Empty;
    [ObservableProperty] private int _keepaliveSeconds = 25;
    [ObservableProperty] private string _extraAllowedIps = string.Empty;
    [ObservableProperty] private string _copyStatusText = string.Empty;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string _comment = string.Empty;
    [ObservableProperty] private string _validationMessage = string.Empty;
    [ObservableProperty] private bool _isSaving;

    // Optional per-client AmneziaWG overrides
    [ObservableProperty] private bool _useCustomAwgParams;
    [ObservableProperty] private int _awgJc = 4;
    [ObservableProperty] private int _awgJmin = 40;
    [ObservableProperty] private int _awgJmax = 180;
    [ObservableProperty] private string _awgI1 = string.Empty;
    [ObservableProperty] private string _awgContentPaddingAddition = string.Empty;

    public bool HasValidationMessage => !string.IsNullOrWhiteSpace(ValidationMessage);
    public event Action<IngressClient?>? CloseRequested;

    public IngressClientEditorViewModel(
        IngressNode node,
        Server server,
        IReadOnlyList<IngressClient> existingClients,
        AppSettings settings,
        IngressOrchestrator orchestrator,
        IngressClient? editingClient = null,
        Func<string, Task>? copyToClipboard = null)
    {
        _node = node;
        _server = server;
        _settings = settings;
        _orchestrator = orchestrator;
        _copyToClipboard = copyToClipboard;
        IsNew = editingClient is null;
        IsOutbound = node.Direction == IngressDirection.OutboundInitiator;
        IsAmneziaWg = node.Protocol == TunnelProtocol.AmneziaWg;
        _nodeAwg = IsAmneziaWg ? AwgObfuscationParams.TryParse(node.AwgParamsJson) : null;
        IsAwg31 = IsAmneziaWg && _nodeAwg?.Version == AwgVersion.V3_1;

        var serverPub = !string.IsNullOrWhiteSpace(node.PublicKey)
            ? node.PublicKey
            : (node.Protocol == TunnelProtocol.AmneziaWg ? server.AwgPublicKey : server.WgPublicKey);
        HasServerPublicKey = !string.IsNullOrWhiteSpace(serverPub);
        ServerPublicKeyDisplay = HasServerPublicKey
            ? serverPub!.Trim()
            : "(будет создан автоматически при сохранении ноды)";

        _draft = editingClient is not null
            ? editingClient.Clone()
            : IngressOrchestrator.BuildClientDraft(node, string.Empty, existingClients);
        _otherClients = existingClients.Where(c => c.Id != _draft.Id).ToList();

        Name = _draft.Name;
        Ipv4Address = _draft.Ipv4Address;
        Ipv6Address = _draft.Ipv6Address;
        PublicKey = _draft.PublicKey;
        PresharedKey = _draft.PresharedKey ?? string.Empty;
        RemoteEndpoint = _draft.RemoteEndpoint ?? string.Empty;
        KeepaliveSeconds = _draft.KeepaliveSeconds ?? 25;
        ExtraAllowedIps = _draft.ExtraAllowedIps ?? string.Empty;
        IsEnabled = _draft.IsEnabled;
        Comment = _draft.Comment ?? string.Empty;

        var existingOverrides = AwgClientOverrides.TryParse(_draft.AwgClientOverridesJson);
        if (IsAmneziaWg && existingOverrides is not null)
        {
            UseCustomAwgParams = true;
            AwgJc = existingOverrides.Jc;
            AwgJmin = existingOverrides.Jmin;
            AwgJmax = existingOverrides.Jmax;
            AwgI1 = existingOverrides.I1 ?? string.Empty;
            AwgContentPaddingAddition = existingOverrides.ContentPaddingAddition ?? string.Empty;
        }
        else
        {
            UseCustomAwgParams = false;
            ResetAwgOverridesToNode();
        }
    }

    partial void OnValidationMessageChanged(string value) => OnPropertyChanged(nameof(HasValidationMessage));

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

    [RelayCommand]
    private void ResetAwgOverridesToNode()
    {
        AwgJc = _nodeAwg?.Jc ?? 0;
        AwgJmin = _nodeAwg is { Jmin: > 0 } ? _nodeAwg.Jmin : 40;
        AwgJmax = _nodeAwg is { Jmax: > 0 } ? _nodeAwg.Jmax : 180;
        AwgI1 = _nodeAwg?.I1 ?? string.Empty;
        AwgContentPaddingAddition = IsAwg31 ? (_nodeAwg?.ContentPaddingAddition ?? string.Empty) : string.Empty;
    }

    [RelayCommand]
    private void RegenerateKeys()
    {
        var (priv, pub) = WgKeyGenerator.GenerateKeyPair();
        _draft.PrivateKey = priv;
        _draft.PublicKey = pub;
        PublicKey = pub;
    }

    [RelayCommand]
    private void GeneratePresharedKey()
    {
        PresharedKey = WgKeyGenerator.GeneratePresharedKey();
        ValidationMessage = string.Empty;
    }

    [RelayCommand]
    private async Task CopyServerPublicKeyAsync()
    {
        if (!HasServerPublicKey || _copyToClipboard is null)
            return;
        await _copyToClipboard(ServerPublicKeyDisplay);
        CopyStatusText = "Скопировано";
    }

    [RelayCommand]
    private void ClearPresharedKey()
    {
        PresharedKey = string.Empty;
        ValidationMessage = string.Empty;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        ValidationMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(Name))
        {
            ValidationMessage = "Укажите имя устройства (например, phone или laptop).";
            return;
        }

        var addrErrors = IngressAllocator.ValidateAndNormalizeClientAddresses(
            _node,
            Ipv4Address,
            Ipv6Address,
            _otherClients,
            out var hostIndex,
            out var normV4,
            out var normV6);
        if (addrErrors.Count > 0)
        {
            ValidationMessage = string.Join(" ", addrErrors);
            return;
        }

        if (!string.IsNullOrWhiteSpace(PresharedKey) && !WgKeyGenerator.IsValidKey32(PresharedKey))
        {
            ValidationMessage = "PresharedKey должен быть корректным 32-байтовым Base64 ключом (или оставьте поле пустым).";
            return;
        }

        string? normalizedExtraAllowed = null;
        if (IsOutbound)
        {
            if (!WgKeyGenerator.IsValidKey32(PublicKey))
            {
                ValidationMessage = "Укажите корректный 32-байтовый Base64 PublicKey внешнего сервера.";
                return;
            }
            if (!IngressAllocator.IsValidRemoteEndpoint(RemoteEndpoint))
            {
                ValidationMessage = "Укажите корректный Endpoint внешнего сервера (IPv4:порт, [IPv6]:порт или домен:порт без пробелов).";
                return;
            }
            if (KeepaliveSeconds is < 0 or > 65535)
            {
                ValidationMessage = "Keepalive должен быть в диапазоне 0–65535 сек.";
                return;
            }
            if (!IngressAllocator.IsValidExtraAllowedIps(ExtraAllowedIps, out var extraNorm))
            {
                ValidationMessage = "Extra AllowedIPs должен быть списком CIDR через запятую без пробелов внутри адресов.";
                return;
            }
            normalizedExtraAllowed = string.IsNullOrWhiteSpace(extraNorm) ? null : extraNorm;
        }

        if (ShowClientAwgOverrides && UseCustomAwgParams)
        {
            var ov = new AwgClientOverrides
            {
                Jc = AwgJc,
                Jmin = AwgJmin,
                Jmax = AwgJmax,
                I1 = string.IsNullOrWhiteSpace(AwgI1) ? null : AwgI1.Trim(),
                ContentPaddingAddition = IsAwg31 && !string.IsNullOrWhiteSpace(AwgContentPaddingAddition)
                    ? AwgContentPaddingAddition.Trim()
                    : null
            };
            var errors = ov.Validate(_nodeAwg?.Version ?? AwgVersion.V3_1);
            if (errors.Count > 0)
            {
                ValidationMessage = string.Join(" ", errors);
                return;
            }
            _draft.AwgClientOverridesJson = ov.ToJson();
        }
        else
        {
            _draft.AwgClientOverridesJson = null;
        }

        _draft.Name = Name.Trim();
        if (IsOutbound)
        {
            _draft.PublicKey = PublicKey.Trim();
            _draft.RemoteEndpoint = RemoteEndpoint.Trim();
            _draft.KeepaliveSeconds = KeepaliveSeconds > 0 ? KeepaliveSeconds : null;
            _draft.ExtraAllowedIps = normalizedExtraAllowed;
        }
        _draft.PresharedKey = string.IsNullOrWhiteSpace(PresharedKey) ? null : PresharedKey.Trim();
        _draft.HostIndex = hostIndex;
        _draft.Ipv4Address = normV4;
        _draft.Ipv6Address = normV6;
        _draft.IsEnabled = IsEnabled;
        _draft.Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim();

        Ipv4Address = normV4;
        Ipv6Address = normV6;

        IsSaving = true;
        try
        {
            await _orchestrator.SaveClientAndSyncAsync(_node, _draft, _server, _settings);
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
