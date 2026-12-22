using Avalonia.Controls;
using OpsVizRework.ViewModels;

namespace OpsVizRework.Views;

public partial class InspectorView : UserControl
{
    private readonly MainViewModel _vm;

    public InspectorView(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
    }
}

