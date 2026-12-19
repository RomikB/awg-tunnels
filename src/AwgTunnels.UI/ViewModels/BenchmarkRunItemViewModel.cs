using AwgTunnels.Core.Models;

namespace AwgTunnels.UI.ViewModels;

public sealed class BenchmarkRunItemViewModel
{
    public BenchmarkRun Model { get; }
    public string TunnelDisplay { get; }
    public string TimeDisplay { get; }
    public string DirectionDisplay { get; }
    public string ProtocolDisplay { get; }
    public string AddressFamilyDisplay { get; }
    public string PacketSizeDisplay { get; }
    public string TargetRateDisplay { get; }
    public string BitrateDisplay { get; }
    public string RetransmitsDisplay { get; }
    public string JitterDisplay { get; }
    public string LossDisplay { get; }

    public BenchmarkRunItemViewModel(BenchmarkRun model, string tunnelDisplay, string slugA, string slugB)
    {
        Model = model;
        TunnelDisplay = tunnelDisplay;
        TimeDisplay = model.CreatedUtc.ToLocalTime().ToString("dd.MM HH:mm:ss");
        DirectionDisplay = model.Direction switch
        {
            "reverse" => $"{slugB} → {slugA}",
            "bidir" => $"{slugA} ↔ {slugB}",
            _ => $"{slugA} → {slugB}"
        };
        ProtocolDisplay = model.Protocol.ToUpperInvariant();
        AddressFamilyDisplay = model.AddressFamily;
        PacketSizeDisplay = string.IsNullOrWhiteSpace(model.PacketSize) ? "auto" : model.PacketSize;
        TargetRateDisplay = string.IsNullOrWhiteSpace(model.TargetRate) ? "max" : model.TargetRate;
        BitrateDisplay = model.BitrateMbps.HasValue ? $"{model.BitrateMbps.Value:0.#} Mbps" : "—";
        RetransmitsDisplay = model.Retransmits.HasValue ? model.Retransmits.Value.ToString() : "—";
        JitterDisplay = model.JitterMs.HasValue ? $"{model.JitterMs.Value:0.00} ms" : "—";
        LossDisplay = model.LossPercent.HasValue ? $"{model.LossPercent.Value:0.#}%" : "—";
    }
}
