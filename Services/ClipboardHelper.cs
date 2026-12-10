using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;

namespace MathSnip.Services;

public static class ClipboardHelper
{
    public static void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        RetryClipboard(() => System.Windows.Clipboard.SetText(text, System.Windows.TextDataFormat.UnicodeText));
    }

    public static void CopyPng(byte[] pngBytes)
    {
        using var ms = new MemoryStream(pngBytes);
        var decoder = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        frame.Freeze();

        RetryClipboard(() =>
        {
            var data = new System.Windows.DataObject();
            data.SetImage(frame);
            data.SetData("PNG", new MemoryStream(pngBytes));
            System.Windows.Clipboard.SetDataObject(data, true);
        });
    }

    /// <summary>
    /// Places MathML onto the Windows clipboard in CF_HTML, MathML, and UnicodeText formats
    /// so Microsoft Word converts it into a native editable equation on Ctrl+V.
    /// </summary>
    public static void CopyMathMlForWord(string mathml, string fallbackLatex)
    {
        if (string.IsNullOrWhiteSpace(mathml))
        {
            CopyText(fallbackLatex);
            return;
        }

        string cfHtml = BuildCfHtml(mathml);
        byte[] mathmlBytes = Encoding.UTF8.GetBytes(mathml);

        RetryClipboard(() =>
        {
            var data = new System.Windows.DataObject();
            data.SetData(System.Windows.DataFormats.Html, cfHtml);
            data.SetData("MathML", new MemoryStream(mathmlBytes));
            data.SetData("MathML Presentation", new MemoryStream(mathmlBytes));
            data.SetData(System.Windows.DataFormats.UnicodeText, mathml);
            System.Windows.Clipboard.SetDataObject(data, true);
        });
    }

    private static string BuildCfHtml(string fragmentHtml)
    {
        const string headerTemplate =
            "Version:0.9\r\n" +
            "StartHTML:{0:D10}\r\n" +
            "EndHTML:{1:D10}\r\n" +
            "StartFragment:{2:D10}\r\n" +
            "EndFragment:{3:D10}\r\n";

        const string prefix = "<html>\r\n<body>\r\n<!--StartFragment-->";
        const string suffix = "<!--EndFragment-->\r\n</body>\r\n</html>";

        // Compute exact UTF-8 byte offsets using a dummy header of identical length
        string dummyHeader = string.Format(headerTemplate, 0, 0, 0, 0);
        int startHtml = Encoding.UTF8.GetByteCount(dummyHeader);
        int startFragment = startHtml + Encoding.UTF8.GetByteCount(prefix);
        int endFragment = startFragment + Encoding.UTF8.GetByteCount(fragmentHtml);
        int endHtml = endFragment + Encoding.UTF8.GetByteCount(suffix);

        string header = string.Format(headerTemplate, startHtml, endHtml, startFragment, endFragment);
        return header + prefix + fragmentHtml + suffix;
    }

    private static void RetryClipboard(Action action)
    {
        for (int i = 0; i < 6; i++)
        {
            try
            {
                action();
                return;
            }
            catch
            {
                Thread.Sleep(40);
            }
        }
        action();
    }
}
