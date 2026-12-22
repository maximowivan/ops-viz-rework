using Avalonia.Controls;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

public partial class TrendsPage : UserControl
{
    private readonly MainViewModel _vm;

    public TrendsPage(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
    }

    public void FocusSearch()
    {
    }
}

