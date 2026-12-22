using System.Windows;

namespace MuroPlayer;

/// <summary>Простой диалог ввода строки (название проекта, страницы, блока).</summary>
public partial class InputDialog : Window
{
    public InputDialog()
    {
        InitializeComponent();
        WindowChromeHelper.Apply(this, allowMinimize: false);
    }

    /// <summary>Возвращает введённый текст или null, если нажата «Отмена» или строка пустая.</summary>
    public static string? Ask(Window owner, string title, string prompt, string initial)
    {
        var dlg = new InputDialog { Owner = owner, Title = title };
        dlg.PromptText.Text = prompt;
        dlg.InputBox.Text = initial;
        dlg.Loaded += (_, _) =>
        {
            dlg.InputBox.Focus();
            dlg.InputBox.SelectAll();
        };
        return dlg.ShowDialog() == true ? dlg.InputBox.Text.Trim() : null;
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InputBox.Text)) return;
        DialogResult = true;
    }
}
