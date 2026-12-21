using AwgTunnels.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AwgTunnels.UI.ViewModels;

public sealed partial class ServerItemViewModel : ObservableObject
{
    public Server Model { get; private set; }

    [ObservableProperty]
    private ServerStatus _status = ServerStatus.Unknown;

    [ObservableProperty]
    private string? _lastError;

    [ObservableProperty]
    private string _slug = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _addresses = "—";

    [ObservableProperty]
    private string _sshEndpoint = string.Empty;

    [ObservableProperty]
    private string _masterVersion = "—";

    [ObservableProperty]
    private string _osName = "—";

    [ObservableProperty]
    private string _kernelVersion = "—";

    [ObservableProperty]
    private string _toolsSummary = "—";

    [ObservableProperty]
    private string _wgPublicKey = "—";

    [ObservableProperty]
    private string _wgPublicKeyShort = "—";

    [ObservableProperty]
    private string _lastCheckedDisplay = "—";

    public Guid Id => Model.Id;
    public bool HasWgPublicKey => !string.IsNullOrWhiteSpace(Model.WgPublicKey);

    public string StatusSymbol => Status switch
    {
        ServerStatus.Online => "●",
        ServerStatus.Checking => "◐",
        ServerStatus.Error => "●",
        _ => "○"
    };

    public string StatusText => Status switch
    {
        ServerStatus.Online => "ONLINE",
        ServerStatus.Checking => "CHECK…",
        ServerStatus.Error => "ERROR",
        _ => "UNKNOWN"
    };

    public string StatusColor => Status switch
    {
        ServerStatus.Online => "#4ADE80",
        ServerStatus.Checking => "#FACC15",
        ServerStatus.Error => "#F87171",
        _ => "#94A3B8"
    };

    public ServerItemViewModel(Server model, string sshUsername)
    {
        Model = model;
        RefreshFromModel(sshUsername);
    }

    public void UpdateModel(Server model, string sshUsername)
    {
        Model = model;
        RefreshFromModel(sshUsername);
    }

    partial void OnStatusChanged(ServerStatus value)
    {
        OnPropertyChanged(nameof(StatusSymbol));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusColor));
    }

    public void RefreshFromModel(string sshUsername)
    {
        Slug = Model.Slug;
        Name = Model.Name;
        Addresses = Model.DisplayAddresses;
        var user = string.IsNullOrWhiteSpace(sshUsername) ? "awg-agent" : sshUsername.Trim();
        SshEndpoint = $"{user}@{Model.EffectiveSshHost}:{Model.SshPort}";
        MasterVersion = string.IsNullOrWhiteSpace(Model.MasterVersion) ? "—" : Model.MasterVersion;
        OsName = string.IsNullOrWhiteSpace(Model.OsName) ? "—" : Model.OsName;
        KernelVersion = string.IsNullOrWhiteSpace(Model.KernelVersion) ? "—" : Model.KernelVersion;

        var tools = new List<string>(5);
        if (Model.Backend == ServerBackend.MikroTik) tools.Add("MT");
        if (Model.HasWg && Model.HasWgQuick) tools.Add("WG");
        else if (Model.HasWg) tools.Add("wg");
        if (Model.HasAwg && Model.HasAwgQuick) tools.Add("AWG");
        else if (Model.HasAwg) tools.Add("awg");
        if (Model.HasIperf3) tools.Add("iperf3");
        if (Model.HasNft) tools.Add("nft");
        ToolsSummary = tools.Count > 0 ? string.Join(" · ", tools) : "—";

        if (string.IsNullOrWhiteSpace(Model.WgPublicKey))
        {
            WgPublicKey = "не создан";
            WgPublicKeyShort = "—";
        }
        else
        {
            WgPublicKey = Model.WgPublicKey;
            WgPublicKeyShort = Model.WgPublicKey.Length > 12
                ? $"{Model.WgPublicKey[..8]}…{Model.WgPublicKey[^3..]}"
                : Model.WgPublicKey;
        }

        LastCheckedDisplay = Model.LastCheckedUtc.HasValue
            ? Model.LastCheckedUtc.Value.ToLocalTime().ToString("dd.MM HH:mm:ss")
            : "—";

        OnPropertyChanged(nameof(HasWgPublicKey));
    }
}
