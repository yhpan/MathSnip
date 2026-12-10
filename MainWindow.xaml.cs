using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MathSnip.Models;
using MathSnip.Services;
using MathSnip.Views;
using Microsoft.Web.WebView2.Core;
using DrawingColor = System.Drawing.Color;
using MediaColor = System.Windows.Media.Color;

namespace MathSnip;

public partial class MainWindow : Window
{
    private AppConfig _config = new();
    private readonly HistoryService _history = new();
    private readonly GlobalHotkeyService _hotkey = new();
    private LocalOnnxRecognizer? _localRecognizer;
    private System.Windows.Forms.NotifyIcon? _trayIcon;

    private int _currentIndex = -1;
    private string _currentLatex = string.Empty;
    private string _currentMathMl = string.Empty;
    private bool _webViewReady;
    private bool _forceExit;
    private CancellationTokenSource? _ocrCts;

    private System.Windows.Controls.TextBox[] RowBoxes => [Row0Box, Row1Box, Row2Box, Row3Box];

    public MainWindow()
    {
        InitializeComponent();
        _config = ConfigService.Load();
        _history.Load();
        _localRecognizer = new LocalOnnxRecognizer(_config);

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateEngineUi();
        RegisterConfiguredHotkey();
        SetupTrayIcon();

        await InitializeWebViewAsync();

        if (_history.Items.Count > 0)
        {
            NavigateHistory(_history.Items.Count - 1);
        }
        else
        {
            UpdateHistoryUi();
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            Directory.CreateDirectory(PortablePaths.WebView2Dir);
            var env = await CoreWebView2Environment.CreateAsync(null, PortablePaths.WebView2Dir);
            await FormulaWebView.EnsureCoreWebView2Async(env);

            var core = FormulaWebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;

            core.AddWebResourceRequestedFilter("https://app.local/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += Core_WebResourceRequested;

            var tcs = new TaskCompletionSource();
            void OnCompleted(object? s, CoreWebView2NavigationCompletedEventArgs args)
            {
                core.NavigationCompleted -= OnCompleted;
                tcs.TrySetResult();
            }
            core.NavigationCompleted += OnCompleted;

            core.Navigate("https://app.local/render.html");
            await tcs.Task;
            _webViewReady = true;

            if (!string.IsNullOrEmpty(_currentLatex))
                await RenderLatexInWebViewAsync(_currentLatex);
        }
        catch (Exception ex)
        {
            SetStatus($"公式渲染器初始化失败: {ex.Message}", isError: true);
        }
    }

    private void Core_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri))
            return;

        string relPath = uri.AbsolutePath.TrimStart('/');
        if (string.IsNullOrEmpty(relPath)) relPath = "render.html";

        // Embedded resource names use dots instead of slashes: MathSnip.Assets.katex.<path>
        string resourceName = "MathSnip.Assets.katex." + relPath.Replace('/', '.');
        var asm = Assembly.GetExecutingAssembly();
        var stream = asm.GetManifestResourceStream(resourceName);

        if (stream is null)
        {
            e.Response = FormulaWebView.CoreWebView2.Environment.CreateWebResourceResponse(
                Stream.Null, 404, "Not Found", "");
            return;
        }

        string mime = Path.GetExtension(relPath).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "application/javascript; charset=utf-8",
            ".woff2" => "font/woff2",
            ".woff" => "font/woff",
            ".ttf" => "font/ttf",
            _ => "application/octet-stream"
        };

        e.Response = FormulaWebView.CoreWebView2.Environment.CreateWebResourceResponse(
            stream, 200, "OK", $"Content-Type: {mime}");
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "MathSnip - 公式识别",
            Icon = SystemIcons.Application,
            Visible = true
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("截图识别", null, (_, _) => Dispatcher.Invoke(StartSnip));
        menu.Items.Add("显示主窗口", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Dispatcher.Invoke(() =>
        {
            _forceExit = true;
            Close();
        }));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void RegisterConfiguredHotkey()
    {
        _hotkey.HotkeyPressed -= OnGlobalHotkeyPressed;
        _hotkey.HotkeyPressed += OnGlobalHotkeyPressed;

        bool ok = _hotkey.Register(this, _config.HotkeyModifiers, _config.HotkeyKey);
        string display = FormatHotkeyDisplay(_config.HotkeyModifiers, _config.HotkeyKey);
        HotkeyHintText.Text = ok
            ? $"全局截图快捷键: {display}"
            : $"快捷键 {display} 已被占用（可在设置中修改）";
    }

    private static string FormatHotkeyDisplay(string mods, string key)
    {
        string cleanMods = mods.Replace("Control", "Ctrl").Replace(",", " +").Replace("  ", " ").Trim();
        return string.IsNullOrEmpty(cleanMods) ? key : $"{cleanMods} + {key}";
    }

    private void OnGlobalHotkeyPressed()
    {
        StartSnip();
    }

    private void SnipBtn_Click(object sender, RoutedEventArgs e) => StartSnip();

    private async void StartSnip()
    {
        bool wasVisible = IsVisible;
        if (_config.HideWindowDuringSnip && wasVisible)
        {
            Hide();
            await Task.Delay(160);
        }

        byte[]? captured = null;
        try
        {
            var snipWin = new SnipWindow();
            if (snipWin.ShowDialog() == true)
                captured = snipWin.CapturedPngBytes;
        }
        finally
        {
            if (_config.HideWindowDuringSnip && wasVisible)
            {
                Show();
                Activate();
            }
        }

        if (captured is not null && captured.Length > 0)
        {
            await RecognizeImageBytesAsync(captured);
        }
    }

    private async void OpenImageBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择包含公式的图片",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|所有文件 (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) != true) return;

        try
        {
            byte[] bytes = ToPngBytes(File.ReadAllBytes(dlg.FileName));
            await RecognizeImageBytesAsync(bytes);
        }
        catch (Exception ex)
        {
            SetStatus($"读取图片失败: {ex.Message}", isError: true);
        }
    }

    private async void PasteImageBtn_Click(object sender, RoutedEventArgs e)
    {
        await PasteAndRecognizeClipboardImageAsync();
    }

    private async void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            // Do not hijack Ctrl+V when user is typing inside an editable TextBox
            if (Keyboard.FocusedElement is System.Windows.Controls.TextBox tb && !tb.IsReadOnly)
                return;

            if (System.Windows.Clipboard.ContainsImage())
            {
                e.Handled = true;
                await PasteAndRecognizeClipboardImageAsync();
            }
        }
    }

    private async Task PasteAndRecognizeClipboardImageAsync()
    {
        if (!System.Windows.Clipboard.ContainsImage())
        {
            SetStatus("剪贴板中没有图片", isError: true);
            return;
        }

        var imgSource = System.Windows.Clipboard.GetImage();
        if (imgSource is null) return;

        byte[] pngBytes = BitmapSourceToPngBytes(imgSource);
        await RecognizeImageBytesAsync(pngBytes);
    }

    private async Task RecognizeImageBytesAsync(byte[] pngBytes, bool addToHistory = true)
    {
        _ocrCts?.Cancel();
        _ocrCts?.Dispose();
        _ocrCts = new CancellationTokenSource();
        var ct = _ocrCts.Token;

        DisplayOriginalImageBytes(pngBytes);
        LoadingOverlay.Visibility = Visibility.Visible;
        SetStatus("正在识别公式...", isBusy: true);
        ElapsedText.Text = string.Empty;

        try
        {
            IFormulaRecognizer recognizer = _config.Engine == RecognitionEngineType.LocalOnnx
                ? _localRecognizer!
                : new CloudVisionRecognizer(_config);

            var res = await recognizer.RecognizeAsync(pngBytes, ct);
            _currentLatex = res.RawLatex;

            if (addToHistory)
            {
                _history.Add(pngBytes, res.RawLatex, res.EngineLabel, res.ElapsedMs, _config.MaxHistoryItems);
                _currentIndex = _history.Items.Count - 1;
            }
            else if (_currentIndex >= 0 && _currentIndex < _history.Items.Count)
            {
                _history.UpdateLatex(_currentIndex, res.RawLatex);
            }

            UpdateHistoryUi();
            PopulateFormatRows(_currentLatex);
            await RenderLatexInWebViewAsync(_currentLatex);

            if (_config.AutoCopyFirstFormat && !string.IsNullOrWhiteSpace(_currentLatex))
            {
                ClipboardHelper.CopyText(_currentLatex);
                SetStatus($"识别完成（已自动复制纯 LaTeX）· {res.EngineLabel}");
            }
            else
            {
                SetStatus($"识别完成 · {res.EngineLabel}");
            }
            ElapsedText.Text = $"{res.ElapsedMs} ms";
        }
        catch (OperationCanceledException)
        {
            SetStatus("识别已取消");
        }
        catch (Exception ex)
        {
            SetStatus($"识别失败: {ex.Message}", isError: true);
        }
        finally
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void PopulateFormatRows(string innerLatex)
    {
        for (int i = 0; i < RowBoxes.Length; i++)
        {
            RowBoxes[i].Text = LatexCleaner.FormatRow(innerLatex, i);
        }
    }

    private async Task RenderLatexInWebViewAsync(string innerLatex)
    {
        if (!_webViewReady) return;

        string jsonArg = JsonSerializer.Serialize(innerLatex ?? string.Empty);
        string resultJson = await FormulaWebView.CoreWebView2.ExecuteScriptAsync($"window.renderFormula({jsonArg});");
        try
        {
            var node = JsonNode.Parse(resultJson);
            _currentMathMl = node?["mathml"]?.GetValue<string>() ?? string.Empty;
        }
        catch
        {
            _currentMathMl = string.Empty;
        }
    }

    private async void RetryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentIndex < 0 || _currentIndex >= _history.Items.Count) return;
        string? imgPath = _history.GetImagePath(_history.Items[_currentIndex]);
        if (imgPath is null) return;

        byte[] bytes = await File.ReadAllBytesAsync(imgPath);
        await RecognizeImageBytesAsync(bytes, addToHistory: false);
    }

    private void DeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentIndex < 0 || _currentIndex >= _history.Items.Count) return;

        _history.RemoveAt(_currentIndex);
        if (_history.Items.Count == 0)
        {
            _currentIndex = -1;
            _currentLatex = string.Empty;
            _currentMathMl = string.Empty;
            PopulateFormatRows(string.Empty);
            OriginalThumbImage.Source = null;
            OriginalFullImage.Source = null;
            _ = RenderLatexInWebViewAsync(string.Empty);
            UpdateHistoryUi();
            SetStatus("已清空当前记录");
            return;
        }

        int nextIdx = Math.Clamp(_currentIndex, 0, _history.Items.Count - 1);
        NavigateHistory(nextIdx);
    }

    private void FirstBtn_Click(object sender, RoutedEventArgs e) => NavigateHistory(0);
    private void PrevBtn_Click(object sender, RoutedEventArgs e) => NavigateHistory(_currentIndex - 1);
    private void NextBtn_Click(object sender, RoutedEventArgs e) => NavigateHistory(_currentIndex + 1);
    private void LastBtn_Click(object sender, RoutedEventArgs e) => NavigateHistory(_history.Items.Count - 1);

    private async void NavigateHistory(int index)
    {
        if (index < 0 || index >= _history.Items.Count) return;

        _currentIndex = index;
        var item = _history.Items[index];
        _currentLatex = item.RawLatex;

        PopulateFormatRows(_currentLatex);
        UpdateHistoryUi();

        string? imgPath = _history.GetImagePath(item);
        if (imgPath is not null)
            DisplayOriginalImageBytes(await File.ReadAllBytesAsync(imgPath));
        else
        {
            OriginalThumbImage.Source = null;
            OriginalFullImage.Source = null;
        }

        await RenderLatexInWebViewAsync(_currentLatex);
        SetStatus($"历史记录 · {item.EngineLabel}");
        ElapsedText.Text = $"{item.ElapsedMs} ms";
    }

    private void UpdateHistoryUi()
    {
        int count = _history.Items.Count;
        HistoryCounterText.Text = count == 0 ? "0 / 0" : $"{_currentIndex + 1} / {count}";

        FirstBtn.IsEnabled = count > 0 && _currentIndex > 0;
        PrevBtn.IsEnabled = count > 0 && _currentIndex > 0;
        NextBtn.IsEnabled = count > 0 && _currentIndex < count - 1;
        LastBtn.IsEnabled = count > 0 && _currentIndex < count - 1;
        RetryBtn.IsEnabled = count > 0;
        DeleteBtn.IsEnabled = count > 0;
    }

    private void DisplayOriginalImageBytes(byte[] pngBytes)
    {
        using var ms = new MemoryStream(pngBytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();

        OriginalThumbImage.Source = bmp;
        OriginalFullImage.Source = bmp;
    }

    private void ViewTab_Changed(object sender, RoutedEventArgs e)
    {
        if (OcrViewGrid is null || OriginalViewGrid is null) return;
        bool showOcr = TabOcr.IsChecked == true;
        OcrViewGrid.Visibility = showOcr ? Visibility.Visible : Visibility.Collapsed;
        OriginalViewGrid.Visibility = showOcr ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowOriginalToggle_Changed(object sender, RoutedEventArgs e)
    {
        bool show = ShowOriginalToggle.IsChecked == true;
        OriginalThumbBorder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ShowOriginalLabel.Text = show ? "Hide Original ⌃" : "Show Original ⌄";
    }

    private async void CopyRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || !int.TryParse(btn.Tag?.ToString(), out int idx))
            return;

        string text = RowBoxes[idx].Text;
        if (string.IsNullOrWhiteSpace(text)) return;

        ClipboardHelper.CopyText(text);
        SetStatus($"已复制第 {idx + 1} 种格式到剪贴板");

        object oldContent = btn.Content;
        btn.Content = "✓";
        btn.Foreground = new SolidColorBrush(MediaColor.FromRgb(22, 163, 74));
        await Task.Delay(1100);
        btn.Content = oldContent;
        btn.Foreground = new SolidColorBrush(MediaColor.FromRgb(51, 65, 85));
    }

    private void EditRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || !int.TryParse(btn.Tag?.ToString(), out int idx))
            return;

        var box = RowBoxes[idx];
        box.IsReadOnly = false;
        box.Focus();
        box.SelectAll();
        SetStatus("编辑模式：按 Enter 确认并重新渲染");
    }

    private async void RowBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is System.Windows.Controls.TextBox box && !box.IsReadOnly)
        {
            e.Handled = true;
            await CommitRowEditAsync(box);
        }
    }

    private async void RowBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox box && !box.IsReadOnly)
        {
            await CommitRowEditAsync(box);
        }
    }

    private async Task CommitRowEditAsync(System.Windows.Controls.TextBox box)
    {
        box.IsReadOnly = true;
        if (!int.TryParse(box.Tag?.ToString(), out int idx)) return;

        string updatedInner = LatexCleaner.ExtractFromFormattedRow(box.Text, idx);
        _currentLatex = updatedInner;
        PopulateFormatRows(_currentLatex);

        if (_currentIndex >= 0 && _currentIndex < _history.Items.Count)
            _history.UpdateLatex(_currentIndex, _currentLatex);

        await RenderLatexInWebViewAsync(_currentLatex);
        SetStatus("公式已更新并重新渲染");
    }

    private async void ZoomRow_Click(object sender, RoutedEventArgs e)
    {
        var editor = new FormulaEditorWindow(_currentLatex) { Owner = this };
        if (editor.ShowDialog() == true)
        {
            _currentLatex = editor.EditedLatex;
            PopulateFormatRows(_currentLatex);
            if (_currentIndex >= 0 && _currentIndex < _history.Items.Count)
                _history.UpdateLatex(_currentIndex, _currentLatex);

            await RenderLatexInWebViewAsync(_currentLatex);
            SetStatus("公式已更新并重新渲染");
        }
    }

    private void CopyWordBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentLatex)) return;
        ClipboardHelper.CopyMathMlForWord(_currentMathMl, _currentLatex);
        SetStatus("已复制 MS Word 公式格式（在 Word 中按 Ctrl+V 即可粘贴为原生可编辑公式）");
    }

    private void CopyMathMlBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentMathMl)) return;
        ClipboardHelper.CopyText(_currentMathMl);
        SetStatus("已复制 MathML XML 到剪贴板");
    }

    private async void CopyPngBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentLatex) || !_webViewReady) return;
        try
        {
            byte[] png = await CaptureRenderedFormulaPngAsync();
            ClipboardHelper.CopyPng(png);
            SetStatus("已复制渲染后的公式 PNG 图片到剪贴板");
        }
        catch (Exception ex)
        {
            SetStatus($"导出 PNG 失败: {ex.Message}", isError: true);
        }
    }

    private async void SavePngBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentLatex) || !_webViewReady) return;

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存渲染公式为 PNG",
            Filter = "PNG 图片 (*.png)|*.png",
            FileName = $"formula_{DateTime.Now:yyyyMMdd_HHmmss}.png"
        };

        if (dlg.ShowDialog(this) != true) return;

        try
        {
            byte[] png = await CaptureRenderedFormulaPngAsync();
            await File.WriteAllBytesAsync(dlg.FileName, png);
            SetStatus($"已保存 PNG 至 {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            SetStatus($"保存 PNG 失败: {ex.Message}", isError: true);
        }
    }

    private async Task<byte[]> CaptureRenderedFormulaPngAsync()
    {
        string boundsJson = await FormulaWebView.CoreWebView2.ExecuteScriptAsync("window.getFormulaBounds();");
        using var fullMs = new MemoryStream();
        await FormulaWebView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fullMs);
        fullMs.Position = 0;

        using var fullBmp = new Bitmap(fullMs);
        var bounds = JsonNode.Parse(boundsJson);
        int x = bounds?["x"]?.GetValue<int>() ?? 0;
        int y = bounds?["y"]?.GetValue<int>() ?? 0;
        int w = bounds?["width"]?.GetValue<int>() ?? fullBmp.Width;
        int h = bounds?["height"]?.GetValue<int>() ?? fullBmp.Height;

        const int pad = 18;
        int cx = Math.Clamp(x - pad, 0, Math.Max(0, fullBmp.Width - 1));
        int cy = Math.Clamp(y - pad, 0, Math.Max(0, fullBmp.Height - 1));
        int cw = Math.Clamp(w + pad * 2, 1, fullBmp.Width - cx);
        int ch = Math.Clamp(h + pad * 2, 1, fullBmp.Height - cy);

        using var cropped = fullBmp.Clone(new System.Drawing.Rectangle(cx, cy, cw, ch), System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using var outMs = new MemoryStream();
        cropped.Save(outMs, ImageFormat.Png);
        return outMs.ToArray();
    }

    private void EnginePillBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.Engine = _config.Engine == RecognitionEngineType.CloudApi
            ? RecognitionEngineType.LocalOnnx
            : RecognitionEngineType.CloudApi;
        ConfigService.Save(_config);
        UpdateEngineUi();

        if (_config.Engine == RecognitionEngineType.LocalOnnx)
        {
            string dir = PortablePaths.ResolveModelDir(_config.LocalModelDir);
            if (!LocalOnnxRecognizer.AreModelsPresent(dir))
            {
                SetStatus("已切换至本地离线模式，但尚未检测到模型文件，请在「设置」中一键下载", isError: true);
                return;
            }
        }
        SetStatus($"已切换识别引擎：{EnginePillText.Text}");
    }

    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_config) { Owner = this };
        if (win.ShowDialog() == true)
        {
            UpdateEngineUi();
            RegisterConfiguredHotkey();
            SetStatus("设置已保存");
        }
    }

    private void UpdateEngineUi()
    {
        if (_config.Engine == RecognitionEngineType.LocalOnnx)
        {
            EnginePillText.Text = "离线 ONNX";
            EnginePillBtn.Background = new SolidColorBrush(MediaColor.FromRgb(239, 246, 255));
            EnginePillBtn.BorderBrush = new SolidColorBrush(MediaColor.FromRgb(191, 219, 254));
            EnginePillText.Foreground = new SolidColorBrush(MediaColor.FromRgb(29, 78, 216));
        }
        else
        {
            EnginePillText.Text = $"云端 · {_config.CloudProvider}";
            EnginePillBtn.Background = new SolidColorBrush(MediaColor.FromRgb(240, 253, 250));
            EnginePillBtn.BorderBrush = new SolidColorBrush(MediaColor.FromRgb(153, 246, 228));
            EnginePillText.Foreground = new SolidColorBrush(MediaColor.FromRgb(15, 118, 110));
        }
    }

    private void SetStatus(string message, bool isError = false, bool isBusy = false)
    {
        StatusText.Text = message;
        if (isError)
        {
            StatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(220, 38, 38));
            StatusBarFill.Background = new SolidColorBrush(MediaColor.FromRgb(239, 68, 68));
        }
        else if (isBusy)
        {
            StatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(15, 118, 110));
            StatusBarFill.Background = new SolidColorBrush(MediaColor.FromRgb(245, 158, 11));
        }
        else
        {
            StatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(71, 85, 105));
            StatusBarFill.Background = new SolidColorBrush(MediaColor.FromRgb(34, 197, 94));
        }
    }

    private static byte[] ToPngBytes(byte[] inputBytes)
    {
        using var inMs = new MemoryStream(inputBytes);
        using var bmp = new Bitmap(inMs);
        using var outMs = new MemoryStream();
        bmp.Save(outMs, ImageFormat.Png);
        return outMs.ToArray();
    }

    private static byte[] BitmapSourceToPngBytes(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_forceExit && _config.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _ocrCts?.Cancel();
        _ocrCts?.Dispose();
        _hotkey.Dispose();
        _localRecognizer?.Dispose();
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
    }
}
