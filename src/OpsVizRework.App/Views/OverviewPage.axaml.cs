using Avalonia.Controls;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

public partial class OverviewPage : UserControl
{
    private readonly MainViewModel _vm;

    public OverviewPage(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
    }
}

