using DpfMonitor.ViewModels;

namespace DpfMonitor.Views;

public partial class ConnectPage : ContentPage
{
    public ConnectPage(ConnectViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }
}
