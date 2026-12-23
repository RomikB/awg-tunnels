using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AwgTunnels.UI.ViewModels;

public sealed partial class ServerEditorViewModel : ObservableObject
{
    private readonly ISshMasterClient _sshClient;
    private readonly AppSettings _settings;
    private readonly Server _original;
    private readonly bool _isNew;

    public string WindowTitle => _isNew ? "Добавить сервер" : $"Редактировать сервер: {_original.Slug}";

    [ObservableProperty] private string _slug = string.Empty;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _domain = string.Empty;
    [ObservableProperty] private string _ipv4Address = string.Empty;
    [ObservableProperty] private string _ipv6Address = string.Empty;
    [ObservableProperty] private string _sshHost = string.Empty;
    [ObservableProperty] private int _sshPort = 22;
    [ObservableProperty] private int _backendIndex; // 0: Linux, 1: MikroTik (via Linux relay)
    [ObservableProperty] private string _notes = string.Empty;

    [ObservableProperty] private string _validationMessage = string.Empty;
    [ObservableProperty] private string _testStatusMessage = string.Empty;
    [ObservableProperty] private bool _testSucceeded;
    [ObservableProperty] private bool _isTesting;
    [ObservableProperty] private string _bootstrapCopiedHint = string.Empty;
    [ObservableProperty] private string _bootstrapCommand = string.Empty;

    private ServerInfoResult? _lastProbeResult;
    private readonly string? _extractedPubKey;

    public bool IsMikroTik => BackendIndex == 1;
    public string SshHostWatermark => IsMikroTik
        ? "IP/домен Linux-посредника (обязательно для MikroTik)"
        : "Если пусто — домен → IPv4 → IPv6";
    public string BootstrapTitle => IsMikroTik
        ? "Инициализация Linux-посредника для MikroTik (от root по SSH)"
        : "Инициализация сервера (выполнить от root по SSH)";
    public bool HasBootstrapPublicKey { get; }
    public bool HasBootstrapCopiedHint => !string.IsNullOrWhiteSpace(BootstrapCopiedHint);

    public bool HasValidationMessage => !string.IsNullOrWhiteSpace(ValidationMessage);
    public bool HasTestStatus => !string.IsNullOrWhiteSpace(TestStatusMessage);
    public string TestStatusColor => TestSucceeded ? "#4ADE80" : "#F87171";

    public Func<string, Task>? CopyToClipboardAsync { get; set; }
    public event Action<Server?>? CloseRequested;

    public ServerEditorViewModel(Server server, bool isNew, AppSettings settings, ISshMasterClient sshClient)
    {
        _original = server.Clone();
        _isNew = isNew;
        _settings = settings.Clone();
        _sshClient = sshClient;

        Slug = _original.Slug;
        Name = _original.Name;
        Domain = _original.Domain ?? string.Empty;
        Ipv4Address = _original.Ipv4Address ?? string.Empty;
        Ipv6Address = _original.Ipv6Address ?? string.Empty;
        SshHost = _original.SshHost ?? string.Empty;
        SshPort = _original.SshPort;
        BackendIndex = _original.Backend == ServerBackend.MikroTik ? 1 : 0;
        Notes = _original.Notes ?? string.Empty;

        _extractedPubKey = SshKeyService.TryExtractPublicKey(_settings);
        HasBootstrapPublicKey = !string.IsNullOrWhiteSpace(_extractedPubKey);
        BootstrapCommand = BootstrapCommandBuilder.BuildInitCommand(_settings, _extractedPubKey, CurrentBackend);
    }

    private ServerBackend CurrentBackend => BackendIndex == 1 ? ServerBackend.MikroTik : ServerBackend.Linux;

    partial void OnBackendIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsMikroTik));
        OnPropertyChanged(nameof(SshHostWatermark));
        OnPropertyChanged(nameof(BootstrapTitle));
        BootstrapCommand = BootstrapCommandBuilder.BuildInitCommand(_settings, _extractedPubKey, CurrentBackend);
    }

    partial void OnValidationMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasValidationMessage));

    partial void OnTestStatusMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasTestStatus));

    partial void OnTestSucceededChanged(bool value) =>
        OnPropertyChanged(nameof(TestStatusColor));

    partial void OnBootstrapCopiedHintChanged(string value) =>
        OnPropertyChanged(nameof(HasBootstrapCopiedHint));

    [RelayCommand]
    private async Task CopyBootstrapCommandAsync()
    {
        if (CopyToClipboardAsync is null) return;
        await CopyToClipboardAsync(BootstrapCommand);
        BootstrapCopiedHint = "Команда скопирована в буфер обмена.";
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        ValidationMessage = string.Empty;
        TestStatusMessage = string.Empty;

        var candidate = BuildServer();
        var errors = ServerValidator.Validate(candidate);
        errors.AddRange(ServerValidator.ValidateSshSettings(_settings));
        if (errors.Count > 0)
        {
            ValidationMessage = string.Join("\n", errors);
            return;
        }

        IsTesting = true;
        try
        {
            var info = await _sshClient.ProbeServerAsync(candidate, _settings);
            _lastProbeResult = info;
            TestSucceeded = true;
            var wgStatus = string.IsNullOrWhiteSpace(info.WgPublicKey) ? "WG-ключ ещё не создан" : "WG-ключ найден";
            TestStatusMessage = $"OK: {info.Os ?? info.Hostname}, awg-master {info.Version}, {wgStatus}";
        }
        catch (Exception ex)
        {
            TestSucceeded = false;
            TestStatusMessage = $"Ошибка: {ex.Message}";
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private void Save()
    {
        var candidate = BuildServer();
        var errors = ServerValidator.Validate(candidate);
        if (errors.Count > 0)
        {
            ValidationMessage = string.Join("\n", errors);
            return;
        }

        if (_lastProbeResult is not null)
        {
            candidate.MasterVersion = _lastProbeResult.Version;
            candidate.OsName = _lastProbeResult.Os;
            candidate.KernelVersion = _lastProbeResult.Kernel;
            candidate.HasWg = _lastProbeResult.Tools?.Wg == true;
            candidate.HasWgQuick = _lastProbeResult.Tools?.WgQuick == true;
            candidate.HasAwg = _lastProbeResult.Tools?.Awg == true;
            candidate.HasIperf3 = _lastProbeResult.Tools?.Iperf3 == true;
            if (!string.IsNullOrWhiteSpace(_lastProbeResult.WgPublicKey))
                candidate.WgPublicKey = _lastProbeResult.WgPublicKey;
            candidate.LastCheckedUtc = DateTimeOffset.UtcNow;
        }

        CloseRequested?.Invoke(candidate);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    private Server BuildServer() => new()
    {
        Id = _original.Id == Guid.Empty ? Guid.NewGuid() : _original.Id,
        Slug = Slug.Trim().ToLowerInvariant(),
        Name = Name.Trim(),
        Domain = NullIfBlank(Domain),
        Ipv4Address = NullIfBlank(Ipv4Address),
        Ipv6Address = NullIfBlank(Ipv6Address),
        SshHost = NullIfBlank(SshHost),
        SshPort = SshPort,
        Backend = CurrentBackend,
        WgPublicKey = _original.WgPublicKey,
        AwgPublicKey = _original.AwgPublicKey,
        MasterVersion = _original.MasterVersion,
        OsName = _original.OsName,
        KernelVersion = _original.KernelVersion,
        HasWg = _original.HasWg,
        HasWgQuick = _original.HasWgQuick,
        HasAwg = _original.HasAwg,
        HasIperf3 = _original.HasIperf3,
        Notes = NullIfBlank(Notes),
        TopologyX = _original.TopologyX,
        TopologyY = _original.TopologyY,
        LastCheckedUtc = _original.LastCheckedUtc,
        CreatedUtc = _original.CreatedUtc
    };

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
