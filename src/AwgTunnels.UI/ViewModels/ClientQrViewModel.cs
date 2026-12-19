using System.Text;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;

namespace AwgTunnels.UI.ViewModels;

public sealed partial class ClientQrViewModel : ObservableObject, IDisposable
{
    private readonly Func<string, Task> _copyToClipboardAsync;
    private readonly Func<string, Task<string?>> _pickSaveConfPathAsync;

    public string WindowTitle { get; }
    public string HeaderText { get; }
    public string SuggestedFileName { get; }
    public string ConfigText { get; }
    public Bitmap? QrBitmap { get; private set; }

    [ObservableProperty] private string _feedbackMessage = string.Empty;
    public bool HasFeedback => !string.IsNullOrWhiteSpace(FeedbackMessage);

    public event Action? CloseRequested;

    public ClientQrViewModel(
        string clientName,
        string nodeInterfaceName,
        string serverSlug,
        string configText,
        Func<string, Task> copyToClipboardAsync,
        Func<string, Task<string?>> pickSaveConfPathAsync)
    {
        _copyToClipboardAsync = copyToClipboardAsync;
        _pickSaveConfPathAsync = pickSaveConfPathAsync;
        ConfigText = configText;
        WindowTitle = $"QR-код и конфиг: {clientName}";
        HeaderText = $"{serverSlug} · {nodeInterfaceName} · {clientName}";
        SuggestedFileName = $"{SanitizeFileName(serverSlug)}-{SanitizeFileName(nodeInterfaceName)}-{SanitizeFileName(clientName)}.conf";

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(configText, QRCodeGenerator.ECCLevel.Q);
        var pngQr = new PngByteQRCode(data);
        var bytes = pngQr.GetGraphic(8);
        using var ms = new MemoryStream(bytes);
        QrBitmap = new Bitmap(ms);
    }

    partial void OnFeedbackMessageChanged(string value) => OnPropertyChanged(nameof(HasFeedback));

    [RelayCommand]
    private async Task CopyConfigAsync()
    {
        await _copyToClipboardAsync(ConfigText);
        FeedbackMessage = "Конфигурация скопирована в буфер обмена.";
    }

    [RelayCommand]
    private async Task SaveConfigAsync()
    {
        var path = await _pickSaveConfPathAsync(SuggestedFileName);
        if (string.IsNullOrWhiteSpace(path)) return;

        var lfText = ConfigText.Replace("\r\n", "\n");
        await File.WriteAllTextAsync(path, lfText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        FeedbackMessage = $"Сохранено: {path}";
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    public void Dispose()
    {
        QrBitmap?.Dispose();
        QrBitmap = null;
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var clean = new string(value.Trim().Select(ch => invalid.Contains(ch) || char.IsWhiteSpace(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "client" : clean;
    }
}
