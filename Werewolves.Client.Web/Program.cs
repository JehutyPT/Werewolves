using System.Globalization;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Web;
using Werewolves.Client.Web.Device;
using Werewolves.Client.Web.Rehearsal;
using Werewolves.Client.Web.Screening;
using Werewolves.Client.Web.Storage;
using Werewolves.Core.GameLogic.Simulation;
using Werewolves.Core.StateModels.Resources;

[assembly: SupportedOSPlatform("browser")]

var builder = WebAssemblyHostBuilder.CreateDefault(args);
var culture = CultureInfo.GetCultureInfo("pt-PT");
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
ClientStrings.Culture = GameStrings.Culture = culture;

builder.RootComponents.Add<App>("#app");
var services = builder.Services;
services.AddSingleton(TimeProvider.System);
services.AddScoped(provider => (IJSInProcessRuntime)provider.GetRequiredService<IJSRuntime>());
services.AddBrowserDeviceServices();
services.AddSingleton(new LobbyEvaluationSettings(
	SimulatorCapability.SafetyScreening, LobbyEvaluationDepth.DegenerateScreeningOnly));
services.AddScoped<ILobbyTerminalEvaluator, BrowserLobbyEvaluator>();

// Select the store graph once, before any session service can try to resume a save.
PreviewRehearsal? scenario;
using (var location = JSHost.GlobalThis.GetPropertyAsJSObject("location")!)
{
	scenario = PreviewScenario.FromUri(location.GetPropertyAsString("href")!);
}
if (scenario is not null)
{
	services.AddScoped<IGameSessionSaveStore, RehearsalSave>();
	services.AddScoped<IRecentSetupStore, InMemoryRecentSetupStore>();
	services.AddScoped<ILocalTerminalLobbyCacheStore, InMemoryTerminalLobbyCacheStore>();
}
else
{
	services.AddScoped<IGameSessionSaveStore, BrowserGameSessionSaveStore>();
	services.AddScoped<IRecentSetupStore, BrowserRecentSetupStore>();
	services.AddScoped<ILocalTerminalLobbyCacheStore, BrowserTerminalLobbyCacheStore>();
}

services.AddModeratorSessionAndLobbyServices(ServiceLifetime.Scoped, metadata => new LobbySetupState(metadata));
#if DEBUG
services.AddScoped<BenchmarkClientManager>();
#endif
services.AddSingleton(new PreviewLaunch(scenario));
var host = builder.Build();
if (scenario is { } rehearsal)
{
	PreviewScenario.Seed(rehearsal, host.Services.GetRequiredService<LobbySetupState>(),
		host.Services.GetRequiredService<GameClientManager>());
}
await host.RunAsync();

internal sealed record PreviewLaunch(PreviewRehearsal? Scenario);

internal sealed class RehearsalSave : IGameSessionSaveStore
{
	private string? _payload;
	public string? Load() => _payload;
	public void Save(string serializedSession) => _payload = serializedSession;
	public void Clear() => _payload = null;
}
