using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MathSnip.Models;
using MathSnip.Services;

namespace MathSnip.Views;

public partial class SettingsWindow : Window
{
    private readonly AppConfig _config;
    private CancellationTokenSource? _downloadCts;
    private bool _initializing = true;

    public SettingsWindow(AppConfig config)
    {
        InitializeComponent();
        _config = config;
        LoadConfigToUi();
        _initializing = false;
    }

    private void LoadConfigToUi()
    {
        if (_config.Engine == RecognitionEngineType.LocalOnnx)
            RadioLocal.IsChecked = true;
        else
            RadioCloud.IsChecked = true;

        foreach (ComboBoxItem item in ProviderCombo.Items)
        {
            if (item.Tag?.ToString() == _config.CloudProvider.ToString())
            {
                ProviderCombo.SelectedItem = item;
                break;
            }
        }
        if (ProviderCombo.SelectedIndex < 0) ProviderCombo.SelectedIndex = 0;

        BaseUrlBox.Text = _config.ApiBaseUrl;
        ModelBox.Text = _config.ModelName;
        ApiKeyBox.Password = _config.ApiKey;
        UpdateProviderTip(_config.CloudProvider);

        string hotkeyTag = $"{_config.HotkeyModifiers.Replace(" ", "")}|{_config.HotkeyKey}";
        foreach (ComboBoxItem item in HotkeyCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), hotkeyTag, StringComparison.OrdinalIgnoreCase))
            {
                HotkeyCombo.SelectedItem = item;
                break;
            }
        }
        if (HotkeyCombo.SelectedIndex < 0) HotkeyCombo.SelectedIndex = 0;

        HideOnSnipCheck.IsChecked = _config.HideWindowDuringSnip;
        AutoCopyCheck.IsChecked = _config.AutoCopyFirstFormat;
        TrayOnCloseCheck.IsChecked = _config.MinimizeToTrayOnClose;
        ModelDirBox.Text = string.IsNullOrWhiteSpace(_config.LocalModelDir)
            ? @"models\rapid_latex_ocr"
            : _config.LocalModelDir;

        RefreshLocalModelStatus();
        UpdateEnginePanels();
    }

    private void EngineRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        UpdateEnginePanels();
    }

    private void UpdateEnginePanels()
    {
        bool isCloud = RadioCloud.IsChecked == true;
        CloudPanel.Opacity = isCloud ? 1.0 : 0.55;
        LocalPanel.Opacity = isCloud ? 0.8 : 1.0;
    }

    private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || ProviderCombo.SelectedItem is not ComboBoxItem item) return;
        if (!Enum.TryParse<CloudProviderPreset>(item.Tag?.ToString(), out var preset)) return;

        BaseUrlBox.Text = CloudVisionRecognizer.ResolveOpenAiBaseUrl(new AppConfig
        {
            CloudProvider = preset,
            ApiBaseUrl = preset == CloudProviderPreset.OpenAiCompatible ? "http://localhost:11434/v1" : ""
        });
        ModelBox.Text = preset == CloudProviderPreset.OpenAiCompatible
            ? "qwen2.5vl"
            : CloudVisionRecognizer.GetDefaultModel(preset);

        UpdateProviderTip(preset);
    }

    private void UpdateProviderTip(CloudProviderPreset preset)
    {
        ProviderTipText.Text = preset switch
        {
            CloudProviderPreset.Gemini => "提示：前往 aistudio.google.com 即可免费申请 Gemini API Key，免费额度足以满足日常公式识别。",
            CloudProviderPreset.SiliconFlow => "提示：前往 cloud.siliconflow.cn 注册，部分 Qwen-VL 模型免费或仅需极低费用，国内直连无需代理。",
            CloudProviderPreset.AliyunBailian => "提示：前往阿里云百炼控制台获取 API Key，支持 qwen-vl-plus / qwen2.5-vl-7b-instruct。",
            _ => "提示：可对接本地 Ollama (http://localhost:11434/v1，无需 Key)、LM Studio 或任意 OpenAI 兼容接口。"
        };
    }

    private string GetConfiguredModelDirInput()
    {
        string raw = ModelDirBox.Text.Trim();
        return string.IsNullOrWhiteSpace(raw) ? @"models\rapid_latex_ocr" : raw;
    }

    private void ModelDirBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing) return;
        RefreshLocalModelStatus();
    }

    private void BrowseModelDirBtn_Click(object sender, RoutedEventArgs e)
    {
        string currentDir = PortablePaths.ResolveModelDir(GetConfiguredModelDirInput());
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择离线模型文件夹",
            InitialDirectory = Directory.Exists(currentDir) ? currentDir : PortablePaths.AppDir
        };

        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            ModelDirBox.Text = dlg.FolderName;
            RefreshLocalModelStatus();
        }
    }

    private void ResetModelDirBtn_Click(object sender, RoutedEventArgs e)
    {
        ModelDirBox.Text = @"models\rapid_latex_ocr";
        RefreshLocalModelStatus();
    }

    private void RefreshLocalModelStatus()
    {
        string dir = PortablePaths.ResolveModelDir(GetConfiguredModelDirInput());
        ModelResolvedPathText.Text = $"实际路径：{dir}";
        bool ready = LocalOnnxRecognizer.AreModelsPresent(dir);
        if (ready)
        {
            ModelStatusText.Text = "状态：已就绪（4/4 模型文件完整，可完全离线运行）";
            ModelStatusText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74));
            DownloadModelBtn.Content = "模型已完整";
        }
        else
        {
            int count = Directory.Exists(dir)
                ? LocalOnnxRecognizer.RequiredFiles.Count(f => File.Exists(Path.Combine(dir, f)))
                : 0;
            ModelStatusText.Text = $"状态：未就绪（已找到 {count}/4 个文件，需 image_resizer.onnx, encoder.onnx, decoder.onnx, tokenizer.json）";
            ModelStatusText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 119, 6));
            DownloadModelBtn.Content = "一键下载离线模型 (~179MB)";
        }
    }

    private async void DownloadModelBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is not null)
        {
            _downloadCts.Cancel();
            return;
        }

        string dir = PortablePaths.ResolveModelDir(GetConfiguredModelDirInput());
        bool useChinaMirror = ChinaMirrorCheck.IsChecked == true;

        _downloadCts = new CancellationTokenSource();
        DownloadModelBtn.Content = "取消下载";
        DownloadProgressBar.Visibility = Visibility.Visible;
        DownloadDetailText.Visibility = Visibility.Visible;
        DownloadProgressBar.Value = 0;

        var progress = new Progress<DownloadProgressInfo>(info =>
        {
            double pct = info.TotalBytes is > 0
                ? Math.Min(100.0, info.BytesRead * 100.0 / info.TotalBytes.Value)
                : 0;
            DownloadProgressBar.Value = pct;
            double mbRead = info.BytesRead / (1024.0 * 1024.0);
            string totalStr = info.TotalBytes is > 0 ? $" / {info.TotalBytes.Value / (1024.0 * 1024.0):F1} MB" : "";
            DownloadDetailText.Text = $"[{info.FileIndex}/{info.TotalFiles}] 正在下载 {info.FileName}：{mbRead:F1} MB{totalStr}";
        });

        try
        {
            await ModelDownloader.DownloadRapidLatexOcrAsync(dir, useChinaMirror, progress, _downloadCts.Token);
            DownloadDetailText.Text = "离线模型下载完成！";
            RefreshLocalModelStatus();
        }
        catch (OperationCanceledException)
        {
            DownloadDetailText.Text = "已取消下载。";
        }
        catch (Exception ex)
        {
            DownloadDetailText.Text = $"下载失败：{ex.Message}";
            System.Windows.MessageBox.Show(this, $"模型下载失败：{ex.Message}", "下载错误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _downloadCts.Dispose();
            _downloadCts = null;
            RefreshLocalModelStatus();
        }
    }

    private void OpenModelDirBtn_Click(object sender, RoutedEventArgs e)
    {
        string dir = PortablePaths.ResolveModelDir(GetConfiguredModelDirInput());
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        DialogResult = false;
        Close();
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.Engine = RadioLocal.IsChecked == true ? RecognitionEngineType.LocalOnnx : RecognitionEngineType.CloudApi;

        if (ProviderCombo.SelectedItem is ComboBoxItem pItem &&
            Enum.TryParse<CloudProviderPreset>(pItem.Tag?.ToString(), out var preset))
        {
            _config.CloudProvider = preset;
        }

        _config.ApiBaseUrl = BaseUrlBox.Text.Trim();
        _config.ModelName = ModelBox.Text.Trim();
        _config.ApiKey = ApiKeyBox.Password.Trim();

        if (HotkeyCombo.SelectedItem is ComboBoxItem hItem && hItem.Tag is string tag)
        {
            var parts = tag.Split('|');
            _config.HotkeyModifiers = parts[0].Replace(",", ", ");
            _config.HotkeyKey = parts.Length > 1 ? parts[1] : "M";
        }

        _config.HideWindowDuringSnip = HideOnSnipCheck.IsChecked == true;
        _config.AutoCopyFirstFormat = AutoCopyCheck.IsChecked == true;
        _config.MinimizeToTrayOnClose = TrayOnCloseCheck.IsChecked == true;
        _config.LocalModelDir = GetConfiguredModelDirInput();

        ConfigService.Save(_config);
        DialogResult = true;
        Close();
    }
}
