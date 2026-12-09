using Microsoft.Extensions.DependencyInjection;

namespace DpfMonitor;

public partial class App : Application
{
	public App()
	{
		InitializeComponent();
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		// The intro plays the engine-start sound and animation, then swaps in AppShell.
		return new Window(new Views.IntroPage());
	}
}