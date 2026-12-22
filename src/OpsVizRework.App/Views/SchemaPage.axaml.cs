using Avalonia.Controls;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

public partial class SchemaPage : UserControl
{
    private readonly MainViewModel _vm;

    public SchemaPage(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
    }

    public void FocusSearch()
    {
    }
}

