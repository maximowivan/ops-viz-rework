using Avalonia.Controls;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

public partial class OperationsPage : UserControl
{
    private readonly MainViewModel _vm;

    public OperationsPage(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
    }

    public void FocusSearch()
    {
    }
}

