using DpfMonitor.ViewModels;

namespace DpfMonitor.Views;

public partial class SettingsPage : ContentPage
{
    public SettingsPage(SettingsViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }

    private bool _entered;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_entered) return;
        _entered = true;
        Controls.Fx.StaggerIn(Stack);
    }
}
