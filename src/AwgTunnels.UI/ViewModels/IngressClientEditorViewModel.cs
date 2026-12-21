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

    public bool IsNew { get; }
    public bool IsAmneziaWg { get; }
    public bool IsAwg31 { get; }
    public string WindowTitle => IsNew ? $"Новое устройство ({_node.InterfaceName})" : $"Устройство: {_draft.Name}";
    public string NodeHeader => $"{_server.Slug} · {_node.InterfaceName} ({_node.Ipv4Subnet})";
    public string SaveButtonText => IsNew ? "Добавить и применить" : "Сохранить и применить";

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _ipv4Address = string.Empty;
    [ObservableProperty] private string _ipv6Address = string.Empty;
    [ObservableProperty] private string _publicKey = string.Empty;
    [ObservableProperty] private string _presharedKey = string.Empty;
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
        IngressClient? editingClient = null)
    {
        _node = node;
        _server = server;
        _settings = settings;
        _orchestrator = orchestrator;
        IsNew = editingClient is null;
        IsAmneziaWg = node.Protocol == TunnelProtocol.AmneziaWg;
        _nodeAwg = IsAmneziaWg ? AwgObfuscationParams.TryParse(node.AwgParamsJson) : null;
        IsAwg31 = IsAmneziaWg && _nodeAwg?.Version == AwgVersion.V3_1;

        _draft = editingClient is not null
            ? editingClient.Clone()
            : IngressOrchestrator.BuildClientDraft(node, string.Empty, existingClients);
        _otherClients = existingClients.Where(c => c.Id != _draft.Id).ToList();

        Name = _draft.Name;
        Ipv4Address = _draft.Ipv4Address;
        Ipv6Address = _draft.Ipv6Address;
        PublicKey = _draft.PublicKey;
        PresharedKey = _draft.PresharedKey ?? string.Empty;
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

        if (IsAmneziaWg && UseCustomAwgParams)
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
