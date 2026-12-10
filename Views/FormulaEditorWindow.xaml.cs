using System.Windows;
using MathSnip.Services;

namespace MathSnip.Views;

public partial class FormulaEditorWindow : Window
{
    public string EditedLatex { get; private set; }

    public FormulaEditorWindow(string initialLatex)
    {
        InitializeComponent();
        EditedLatex = initialLatex;
        LatexBox.Text = initialLatex;
        Loaded += (_, _) =>
        {
            LatexBox.Focus();
            LatexBox.CaretIndex = LatexBox.Text.Length;
        };
    }

    private void CopyBtn_Click(object sender, RoutedEventArgs e)
    {
        ClipboardHelper.CopyText(LatexBox.Text);
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ApplyBtn_Click(object sender, RoutedEventArgs e)
    {
        EditedLatex = LatexCleaner.CleanInnerLatex(LatexBox.Text);
        DialogResult = true;
        Close();
    }
}
