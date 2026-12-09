using DpfMonitor.ViewModels;

namespace DpfMonitor.Views;

public partial class EmissionsPage : ContentPage
{
    public EmissionsPage(EmissionsViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EmissionsViewModel.SmogTitle))
                _ = Controls.Fx.PopAsync(SmogLamp, 1.25);
        };
    }

    private bool _entered;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_entered)
        {
            _entered = true;
            Controls.Fx.StaggerIn(Stack);
        }
#if DEBUG
        // Dev/test hook for headless screenshots: DPF_SCROLL=<y> scrolls the page after it loads.
        if (double.TryParse(Environment.GetEnvironmentVariable("DPF_SCROLL"), System.Globalization.CultureInfo.InvariantCulture, out var y))
        {
            await Task.Delay(1500);
            await Scroller.ScrollToAsync(0, y, false);
        }
#endif
    }
}
