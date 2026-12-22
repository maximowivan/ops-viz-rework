using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OpsVizRework.Views;

public partial class ErrorDialog : Window
{
    private string _title = "";
    private string _details = "";

    public ErrorDialog() : this("Сообщение", "") { }

    public ErrorDialog(string title, string details)
    {
        InitializeComponent();
        SetContent(title, details);
    }

    public void SetContent(string title, string details)
    {
        _title = title;
        _details = details;
        Title = title;
        TitleText.Text = title;
        DetailsBox.Text = details;
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(_details);
                CopyButton.Content = "Скопировано";
            }
        }
        catch
        {
            // не критично
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}

