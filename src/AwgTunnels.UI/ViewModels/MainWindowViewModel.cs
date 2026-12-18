using System.Collections.ObjectModel;
using Avalonia.Threading;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using AwgTunnels.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AwgTunnels.UI.ViewModels;

public enum AppSection
{
    Dashboard,
    Topology,
    Benchmarks,
    Settings
}

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly AppDatabase _db;
    private readonly ServerRepository _serverRepo;
    private readonly SettingsRepository _settingsRepo;
    private readonly WorkspaceTransferService _transferService;
    private readonly ISshMasterClient _sshClient;
    private readonly Action<string> _applyTheme;

    private readonly List<ServerItemViewModel> _allServers = [];

    [ObservableProperty] private AppSection _activeSection = AppSection.Dashboard;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private ServerItemViewModel? _selectedServer;
    [ObservableProperty] private string _statusBanner = "Готово";
    [ObservableProperty] private bool _isBusy;

    // Global SSH settings
    [ObservableProperty] private string _sshUsername = "awg-agent";
    [ObservableProperty] private int _sshAuthModeIndex;
    [ObservableProperty] private string _sshPrivateKeyPath = string.Empty;
    [ObservableProperty] private string _sshPrivateKeyText = string.Empty;
    [ObservableProperty] private string _sshKeyPassphrase = string.Empty;
    [ObservableProperty] private string _sshPublicKeyPreview = string.Empty;
    [ObservableProperty] private bool _hasSshPublicKey;

    // Pools & Theme
    [ObservableProperty] private string _ipv4PoolCidr = "10.200.0.0/16";
    [ObservableProperty] private string _ipv6PoolPrefix = string.Empty;
    [ObservableProperty] private int _portRangeStart = 51820;
    [ObservableProperty] private int _portRangeEnd = 52820;
    [ObservableProperty] private int _themeIndex;
    [ObservableProperty] private bool _includeSecretsInExport;

    public ObservableCollection<ServerItemViewModel> Servers { get; } = [];
    public ObservableCollection<CommandLogEntry> CommandLogs { get; } = [];

    public int TotalServersCount => _allServers.Count;
    public int OnlineServersCount => _allServers.Count(s => s.Status == ServerStatus.Online);
    public int ErrorServersCount => _allServers.Count(s => s.Status == ServerStatus.Error);
    public string DatabasePath => _db.DbPath;
    public string ManualKeygenCommand => SshKeyService.ManualKeygenCommand;

    public bool IsSshKeyFileMode => SshAuthModeIndex == 0;
    public bool IsSshInlineKeyMode => SshAuthModeIndex == 1;

    public bool IsDashboardActive => ActiveSection == AppSection.Dashboard;
    public bool IsTopologyActive => ActiveSection == AppSection.Topology;
    public bool IsBenchmarksActive => ActiveSection == AppSection.Benchmarks;
    public bool IsSettingsActive => ActiveSection == AppSection.Settings;
    public bool HasSelectedServer => SelectedServer is not null;

    // UI dialog/clipboard hooks wired by MainWindow code-behind
    public Func<Server, bool, AppSettings, Task<Server?>>? OpenServerEditorAsync { get; set; }
    public Func<string, Task<bool>>? ConfirmDeleteAsync { get; set; }
    public Func<string, Task>? CopyToClipboardAsync { get; set; }
    public Func<string, Task<string?>>? PickSaveJsonPathAsync { get; set; }
    public Func<Task<string?>>? PickOpenJsonPathAsync { get; set; }
    public Func<Task<string?>>? PickOpenKeyPathAsync { get; set; }
    public Func<string, Task<string?>>? PickSaveKeyPathAsync { get; set; }

    public MainWindowViewModel(
        AppDatabase db,
        ServerRepository serverRepo,
        SettingsRepository settingsRepo,
        WorkspaceTransferService transferService,
        ISshMasterClient sshClient,
        Action<string> applyTheme)
    {
        _db = db;
        _serverRepo = serverRepo;
        _settingsRepo = settingsRepo;
        _transferService = transferService;
        _sshClient = sshClient;
        _applyTheme = applyTheme;

        _sshClient.CommandLogged += OnCommandLogged;
    }

    partial void OnActiveSectionChanged(AppSection value)
    {
        OnPropertyChanged(nameof(IsDashboardActive));
        OnPropertyChanged(nameof(IsTopologyActive));
        OnPropertyChanged(nameof(IsBenchmarksActive));
        OnPropertyChanged(nameof(IsSettingsActive));
    }

    partial void OnSshAuthModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsSshKeyFileMode));
        OnPropertyChanged(nameof(IsSshInlineKeyMode));
        RefreshPublicKeyPreview();
    }

    partial void OnSshPrivateKeyPathChanged(string value) => RefreshPublicKeyPreview();
    partial void OnSshPrivateKeyTextChanged(string value) => RefreshPublicKeyPreview();
    partial void OnSshKeyPassphraseChanged(string value) => RefreshPublicKeyPreview();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedServerChanged(ServerItemViewModel? value) =>
        OnPropertyChanged(nameof(HasSelectedServer));

    [RelayCommand]
    private void Navigate(string section)
    {
        ActiveSection = section switch
        {
            "Topology" => AppSection.Topology,
            "Benchmarks" => AppSection.Benchmarks,
            "Settings" => AppSection.Settings,
            _ => AppSection.Dashboard
        };
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            await _db.InitializeAsync();
            var settings = await _settingsRepo.GetAsync();
            LoadSettingsToVm(settings);
            _applyTheme(settings.ThemeVariant);

            var dbServers = await _serverRepo.GetAllAsync();
            _allServers.Clear();
            foreach (var s in dbServers)
                _allServers.Add(new ServerItemViewModel(s, settings.SshUsername));

            ApplyFilter();
            UpdateCounts();
            StatusBanner = $"Загружено серверов: {_allServers.Count}";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка загрузки БД: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task AddServerAsync()
    {
        if (OpenServerEditorAsync is null) return;

        var template = new Server();
        var saved = await OpenServerEditorAsync(template, true, BuildCurrentSettings());
        if (saved is null) return;

        try
        {
            await _serverRepo.UpsertAsync(saved);
            var vm = new ServerItemViewModel(saved, SshUsername);
            if (saved.LastCheckedUtc.HasValue && !string.IsNullOrWhiteSpace(saved.MasterVersion))
                vm.Status = ServerStatus.Online;

            _allServers.Add(vm);
            ApplyFilter();
            SelectedServer = vm;
            UpdateCounts();
            StatusBanner = $"Сервер '{saved.Slug}' добавлен.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка сохранения: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task EditServerAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null || OpenServerEditorAsync is null) return;

        var updated = await OpenServerEditorAsync(item.Model, false, BuildCurrentSettings());
        if (updated is null) return;

        try
        {
            await _serverRepo.UpsertAsync(updated);
            item.UpdateModel(updated, SshUsername);
            ApplyFilter();
            UpdateCounts();
            StatusBanner = $"Сервер '{updated.Slug}' обновлён.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка обновления: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DeleteServerAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null) return;

        if (ConfirmDeleteAsync is not null)
        {
            var confirmed = await ConfirmDeleteAsync($"Удалить сервер '{item.Slug}' ({item.Name})?");
            if (!confirmed) return;
        }

        try
        {
            await _serverRepo.DeleteAsync(item.Id);
            _allServers.Remove(item);
            ApplyFilter();
            UpdateCounts();
            StatusBanner = $"Сервер '{item.Slug}' удалён.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка удаления: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ProbeServerAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null) return;

        var settings = BuildCurrentSettings();
        var sshErrors = ServerValidator.ValidateSshSettings(settings);
        if (sshErrors.Count > 0)
        {
            item.Status = ServerStatus.Error;
            item.LastError = string.Join(" ", sshErrors);
            StatusBanner = item.LastError;
            UpdateCounts();
            return;
        }

        item.Status = ServerStatus.Checking;
        item.LastError = null;
        UpdateCounts();

        try
        {
            var info = await _sshClient.ProbeServerAsync(item.Model, settings);
            var now = DateTimeOffset.UtcNow;
            await _serverRepo.UpdateProbeInfoAsync(item.Id, info, now);

            item.Model.MasterVersion = info.Version;
            item.Model.OsName = info.Os;
            item.Model.KernelVersion = info.Kernel;
            item.Model.HasWg = info.Tools?.Wg == true;
            item.Model.HasWgQuick = info.Tools?.WgQuick == true;
            item.Model.HasAwg = info.Tools?.Awg == true;
            item.Model.HasIperf3 = info.Tools?.Iperf3 == true;
            if (!string.IsNullOrWhiteSpace(info.WgPublicKey))
                item.Model.WgPublicKey = info.WgPublicKey;
            item.Model.LastCheckedUtc = now;

            item.RefreshFromModel(settings.SshUsername);
            item.Status = ServerStatus.Online;
            StatusBanner = $"[{item.Slug}] ONLINE — awg-master {info.Version}";
        }
        catch (Exception ex)
        {
            item.Status = ServerStatus.Error;
            item.LastError = ex.Message;
            StatusBanner = $"[{item.Slug}] Ошибка: {ex.Message}";
        }
        finally
        {
            UpdateCounts();
        }
    }

    [RelayCommand]
    private async Task ProbeAllServersAsync()
    {
        if (_allServers.Count == 0) return;

        IsBusy = true;
        StatusBanner = $"Опрос {_allServers.Count} серверов...";
        try
        {
            await Task.WhenAll(_allServers.Select(ProbeServerAsync));
            StatusBanner = $"Опрос завершён: {OnlineServersCount}/{TotalServersCount} онлайн.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task EnsureWgKeyAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null) return;

        var settings = BuildCurrentSettings();
        var sshErrors = ServerValidator.ValidateSshSettings(settings);
        if (sshErrors.Count > 0)
        {
            item.LastError = string.Join(" ", sshErrors);
            StatusBanner = item.LastError;
            return;
        }

        try
        {
            StatusBanner = $"[{item.Slug}] Проверка/генерация WG-ключа...";
            var res = await _sshClient.EnsureWgKeyAsync(item.Model, settings);
            if (!string.IsNullOrWhiteSpace(res.PublicKey))
            {
                await _serverRepo.UpdateWgPublicKeyAsync(item.Id, res.PublicKey);
                item.Model.WgPublicKey = res.PublicKey;
                item.RefreshFromModel(settings.SshUsername);
                StatusBanner = res.Created
                    ? $"[{item.Slug}] Создан новый WG-ключ сервера."
                    : $"[{item.Slug}] WG-ключ уже существовал, публичный ключ обновлён.";
            }
        }
        catch (Exception ex)
        {
            item.LastError = ex.Message;
            StatusBanner = $"[{item.Slug}] Ошибка WG-ключа: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CopyWgPublicKeyAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null || !item.HasWgPublicKey || CopyToClipboardAsync is null) return;

        await CopyToClipboardAsync(item.Model.WgPublicKey!);
        StatusBanner = $"[{item.Slug}] WG PublicKey скопирован в буфер обмена.";
    }

    [RelayCommand]
    private async Task BrowseSshKeyAsync()
    {
        if (PickOpenKeyPathAsync is null) return;
        var path = await PickOpenKeyPathAsync();
        if (!string.IsNullOrWhiteSpace(path))
            SshPrivateKeyPath = path;
    }

    [RelayCommand]
    private async Task GenerateSshKeyAsync()
    {
        try
        {
            var passphrase = string.IsNullOrEmpty(SshKeyPassphrase) ? null : SshKeyPassphrase;

            if (IsSshKeyFileMode)
            {
                if (PickSaveKeyPathAsync is null) return;
                var targetPath = await PickSaveKeyPathAsync("awg_tunnels_ed25519");
                if (string.IsNullOrWhiteSpace(targetPath)) return;

                StatusBanner = "Генерация ed25519 ключа через ssh-keygen...";
                var generated = await SshKeyService.GenerateEd25519KeyFileAsync(targetPath, passphrase);
                SshPrivateKeyPath = generated.PrivateKeyPath;
                SshPublicKeyPreview = generated.PublicKey;
                HasSshPublicKey = true;

                await _settingsRepo.SaveAsync(BuildCurrentSettings());
                StatusBanner = $"Ключ создан и сохранён: {Path.GetFileName(generated.PrivateKeyPath)} (+ .pub)";
            }
            else
            {
                StatusBanner = "Генерация ed25519 ключа через ssh-keygen...";
                var generated = await SshKeyService.GenerateEd25519InlineAsync(passphrase);
                SshPrivateKeyText = generated.PrivateKeyText;
                SshPublicKeyPreview = generated.PublicKey;
                HasSshPublicKey = true;

                await _settingsRepo.SaveAsync(BuildCurrentSettings());
                StatusBanner = "Inline ed25519 ключ создан и сохранён в настройках.";
            }
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка ssh-keygen: {ex.Message} (можно использовать кнопку «Копировать команду ssh-keygen»).";
        }
    }

    [RelayCommand]
    private async Task CopyKeygenCommandAsync()
    {
        if (CopyToClipboardAsync is null) return;
        await CopyToClipboardAsync(SshKeyService.ManualKeygenCommand);
        StatusBanner = "Команда ssh-keygen скопирована в буфер обмена.";
    }

    [RelayCommand]
    private async Task CopySshPublicKeyAsync()
    {
        if (!HasSshPublicKey || CopyToClipboardAsync is null) return;
        await CopyToClipboardAsync(SshPublicKeyPreview);
        StatusBanner = "Публичный SSH-ключ скопирован в буфер обмена.";
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        var settings = BuildCurrentSettings();
        if (string.IsNullOrWhiteSpace(settings.SshUsername))
            settings.SshUsername = "awg-agent";

        await _settingsRepo.SaveAsync(settings);
        _applyTheme(settings.ThemeVariant);
        RefreshPublicKeyPreview();
        foreach (var s in _allServers)
            s.RefreshFromModel(settings.SshUsername);

        StatusBanner = "Настройки сохранены.";
    }

    [RelayCommand]
    private async Task ExportJsonAsync()
    {
        if (PickSaveJsonPathAsync is null) return;
        var path = await PickSaveJsonPathAsync("awg-tunnels-export.json");
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var json = await _transferService.ExportToJsonAsync(IncludeSecretsInExport);
            await File.WriteAllTextAsync(path, json);
            StatusBanner = $"Экспортировано в {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка экспорта: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ImportJsonAsync()
    {
        if (PickOpenJsonPathAsync is null) return;
        var path = await PickOpenJsonPathAsync();
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var json = await File.ReadAllTextAsync(path);
            var summary = await _transferService.ImportFromJsonAsync(json);
            await LoadAsync();
            StatusBanner = $"Импорт: +{summary.ServersAdded} добавлено, {summary.ServersUpdated} обновлено, {summary.SkippedInvalid} пропущено.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка импорта: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ClearLogs() => CommandLogs.Clear();

    private AppSettings BuildCurrentSettings() => new()
    {
        SshUsername = SshUsername.Trim(),
        SshAuthMode = SshAuthModeIndex == 1 ? SshAuthMode.InlinePrivateKey : SshAuthMode.KeyFile,
        SshPrivateKeyPath = string.IsNullOrWhiteSpace(SshPrivateKeyPath) ? null : SshPrivateKeyPath.Trim(),
        SshPrivateKeyText = string.IsNullOrWhiteSpace(SshPrivateKeyText) ? null : SshPrivateKeyText.Trim(),
        SshKeyPassphrase = string.IsNullOrEmpty(SshKeyPassphrase) ? null : SshKeyPassphrase,
        Ipv4PoolCidr = Ipv4PoolCidr.Trim(),
        Ipv6PoolPrefix = Ipv6PoolPrefix.Trim(),
        PortRangeStart = PortRangeStart,
        PortRangeEnd = PortRangeEnd,
        ThemeVariant = ThemeIndex == 1 ? "Light" : "Dark"
    };

    private void LoadSettingsToVm(AppSettings s)
    {
        SshUsername = s.SshUsername;
        SshAuthModeIndex = s.SshAuthMode == SshAuthMode.InlinePrivateKey ? 1 : 0;
        SshPrivateKeyPath = s.SshPrivateKeyPath ?? string.Empty;
        SshPrivateKeyText = s.SshPrivateKeyText ?? string.Empty;
        SshKeyPassphrase = s.SshKeyPassphrase ?? string.Empty;

        Ipv4PoolCidr = s.Ipv4PoolCidr;
        Ipv6PoolPrefix = s.Ipv6PoolPrefix;
        PortRangeStart = s.PortRangeStart;
        PortRangeEnd = s.PortRangeEnd;
        ThemeIndex = string.Equals(s.ThemeVariant, "Light", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        RefreshPublicKeyPreview();
    }

    private void RefreshPublicKeyPreview()
    {
        var pub = SshKeyService.TryExtractPublicKey(BuildCurrentSettings(), out var error);
        if (!string.IsNullOrWhiteSpace(pub))
        {
            SshPublicKeyPreview = pub;
            HasSshPublicKey = true;
        }
        else
        {
            SshPublicKeyPreview = !string.IsNullOrWhiteSpace(error)
                ? $"не удалось извлечь: {error}"
                : "ключ не задан";
            HasSshPublicKey = false;
        }
    }

    private void ApplyFilter()
    {
        var selectedId = SelectedServer?.Id;
        var query = SearchText.Trim();

        Servers.Clear();
        foreach (var s in _allServers.OrderBy(x => x.Slug, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(query) ||
                s.Slug.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Addresses.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                Servers.Add(s);
            }
        }

        if (selectedId.HasValue)
            SelectedServer = Servers.FirstOrDefault(x => x.Id == selectedId.Value) ?? Servers.FirstOrDefault();
        else if (SelectedServer is null)
            SelectedServer = Servers.FirstOrDefault();
    }

    private void UpdateCounts()
    {
        OnPropertyChanged(nameof(TotalServersCount));
        OnPropertyChanged(nameof(OnlineServersCount));
        OnPropertyChanged(nameof(ErrorServersCount));
    }

    private void OnCommandLogged(CommandLogEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            CommandLogs.Insert(0, entry);
            while (CommandLogs.Count > 200)
                CommandLogs.RemoveAt(CommandLogs.Count - 1);
        });
    }
}
