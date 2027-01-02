using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.JSInterop;
using Werewolves.Client.Services;

namespace Werewolves.Client.Web.Device;

public static class BrowserDeviceServices
{
	public static IServiceCollection AddBrowserDeviceServices(this IServiceCollection services)
	{
		services.TryAddScoped(provider => new HttpClient
		{
			BaseAddress = new Uri(provider.GetRequiredService<NavigationManager>().BaseUri)
		});
		services.AddScoped<IAudioMap, AudioMap>();
		services.AddScoped<IAudioAssetLoader, BrowserAudioAssetLoader>();
		services.AddScoped<IAudioPlayerFactory, BrowserAudioPlayerFactory>();
		services.AddScoped<IInstructionAudioPlayback, InstructionAudioPlayback>();
		services.AddScoped<IHapticFeedbackService, BrowserHaptics>();
		services.AddScoped<IScreenWakeLock, BrowserScreenWakeLock>();
		services.AddScoped<GameplayWakeLockController>();
		return services;
	}

	private sealed class BrowserHaptics(IJSInProcessRuntime js) : IHapticFeedbackService
	{
		public void Click() => js.InvokeVoid("werewolvesDevice.vibrate", 15);
		public void LongPress() => js.InvokeVoid("werewolvesDevice.vibrate", 40);
	}

	private sealed class BrowserScreenWakeLock(IJSInProcessRuntime js) : IScreenWakeLock
	{
		public bool KeepScreenOn
		{
			get;
			set
			{
				field = value;
				js.InvokeVoid("werewolvesDevice.keepAwake", value);
			}
		}
	}
}
