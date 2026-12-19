using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AwgTunnels.UI.ViewModels;

public sealed partial class IngressClientEditorViewModel : ObservableObject
{
    private readonly IngressNode _node;
    private readonly Server _server;
    private readonly AppSettings _settings;
    private readonly IngressOrchestrator _orchestrator;
    private readonly IngressClient _draft;

    public bool IsNew { get; }
    public string WindowTitle => IsNew ? $"Новое устройство ({_node.InterfaceName})" : $"Устройство: {_draft.Name}";
    public string NodeHeader => $"{_server.Slug} · {_node.InterfaceName} ({_node.Ipv4Subnet})";
    public string SaveButtonText => IsNew ? "Добавить и применить" : "Сохранить и применить";

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _ipv4Address = string.Empty;
    [ObservableProperty] private string _ipv6Address = string.Empty;
    [ObservableProperty] private string _publicKey = string.Empty;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string _comment = string.Empty;
    [ObservableProperty] private string _validationMessage = string.Empty;
    [ObservableProperty] private bool _isSaving;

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

        _draft = editingClient is not null
            ? editingClient.Clone()
            : IngressOrchestrator.BuildClientDraft(node, string.Empty, existingClients);

        Name = _draft.Name;
        Ipv4Address = _draft.Ipv4Address;
        Ipv6Address = _draft.Ipv6Address;
        PublicKey = _draft.PublicKey;
        IsEnabled = _draft.IsEnabled;
        Comment = _draft.Comment ?? string.Empty;
    }

    partial void OnValidationMessageChanged(string value) => OnPropertyChanged(nameof(HasValidationMessage));

    [RelayCommand]
    private void RegenerateKeys()
    {
        var (priv, pub) = WgKeyGenerator.GenerateKeyPair();
        _draft.PrivateKey = priv;
        _draft.PublicKey = pub;
        PublicKey = pub;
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

        _draft.Name = Name.Trim();
        _draft.IsEnabled = IsEnabled;
        _draft.Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim();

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
