using Microsoft.AspNetCore.WebUtilities;
using Werewolves.Client.Fixtures;
using Werewolves.Client.Services;

namespace Werewolves.Client.BrowserQaHost;

public enum BrowserQaScenario
{
	Lobby,
	Probability,
	Degenerate,
	Dashboard,
	Victory
}

public static class BrowserQaScenarioSelection
{
	public static BrowserQaScenario FromUri(string uri)
	{
		var query = QueryHelpers.ParseQuery(new Uri(uri).Query);
		var rawScenario = query.TryGetValue("qa", out var qaValue)
			? qaValue.ToString()
			: query.TryGetValue("scenario", out var scenarioValue)
				? scenarioValue.ToString()
				: null;

		return Enum.TryParse<BrowserQaScenario>(rawScenario, ignoreCase: true, out var scenario)
			? scenario
			: BrowserQaScenario.Lobby;
	}
}

public static class BrowserQaScenarioSeeder
{
	public static void Apply(BrowserQaScenario scenario, LobbySetupState lobby, GameClientManager game)
	{
		ResetToDefaultLobby(lobby);
		game.ClearSession();

		switch (scenario)
		{
			case BrowserQaScenario.Dashboard:
				WerewolfNightFixture.StartNight(game, lobby.PlayerNames);
				break;
			case BrowserQaScenario.Victory:
				WerewolfNightFixture.StartAtVictory(game, lobby.PlayerNames);
				break;
		}
	}

	private static void ResetToDefaultLobby(LobbySetupState lobby)
	{
		lobby.Reset();

		foreach (var playerName in BrowserQaFixtures.DefaultPlayerNames)
		{
			lobby.AddPlayer(playerName);
		}

		foreach (var role in BrowserQaFixtures.DefaultRoles)
		{
			lobby.IncrementRole(role);
		}
	}
}
