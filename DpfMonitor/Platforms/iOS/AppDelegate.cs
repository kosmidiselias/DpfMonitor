using CarPlay;
using DpfMonitor.Platforms.iOS.CarPlay;
using Foundation;
using UIKit;

namespace DpfMonitor;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
	private const string MauiSceneConfiguration = "__MAUI_DEFAULT_SCENE_CONFIGURATION__";

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

	/// <summary>Routes CarPlay scenes to the CarPlay delegate and phone scenes to MAUI.</summary>
	public override UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options)
	{
		if (connectingSceneSession.Role == UIWindowSceneSessionRole.CarTemplateApplication)
		{
			return new UISceneConfiguration("CarPlay", connectingSceneSession.Role)
			{
				SceneType = typeof(CPTemplateApplicationScene),
				DelegateType = typeof(CarPlaySceneDelegate),
			};
		}
		return new UISceneConfiguration(MauiSceneConfiguration, connectingSceneSession.Role)
		{
			DelegateType = typeof(SceneDelegate),
		};
	}
}
