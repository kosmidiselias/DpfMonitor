using DpfMonitor.Services;
using DpfMonitor.ViewModels;
using DpfMonitor.Views;
using Microsoft.Extensions.Logging;

namespace DpfMonitor;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			});

		builder.Services.AddSingleton<ProfileStore>();
		builder.Services.AddSingleton<VehicleSession>();
		builder.Services.AddSingleton<ObdDeviceScanner>();

		builder.Services.AddSingleton<ConnectViewModel>();
		builder.Services.AddSingleton<DashboardViewModel>();
		builder.Services.AddSingleton<EmissionsViewModel>();
		builder.Services.AddSingleton<SettingsViewModel>();

		builder.Services.AddTransient<ConnectPage>();
		builder.Services.AddTransient<DashboardPage>();
		builder.Services.AddTransient<EmissionsPage>();
		builder.Services.AddTransient<SettingsPage>();

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
