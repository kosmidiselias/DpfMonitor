using DpfMonitor.ViewModels;

namespace DpfMonitor.Views;

public partial class DashboardPage : ContentPage
{
    public DashboardPage(DashboardViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
        vm.PropertyChanged += (_, e) =>
        {
            // Regen just started: kick the banner and buzz.
            if (e.PropertyName == nameof(DashboardViewModel.RegenActive) && vm.RegenActive)
            {
                _ = Controls.Fx.PopAsync(RegenBanner, 1.05);
                Controls.Fx.Haptic(HapticFeedbackType.LongPress);
            }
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
        // Dev/test hook for headless screenshots: DPF_SCROLL=<y> scrolls the dashboard after it loads.
        if (double.TryParse(Environment.GetEnvironmentVariable("DPF_SCROLL"), System.Globalization.CultureInfo.InvariantCulture, out var y))
        {
            await Task.Delay(1500);
            await Scroller.ScrollToAsync(0, y, false);
        }
#endif
    }
}
