using Werewolves.Client.Fixtures;
using Werewolves.Client.Services;
using Werewolves.Core.StateModels.Enums;

namespace Werewolves.Client.Web.Rehearsal;

internal enum PreviewRehearsal { Lobby, Dashboard, Victory, Victim }

internal static class PreviewScenario
{
	// An absent, unknown or ambiguous query always opens ordinary play.
	public static PreviewRehearsal? FromUri(string uri) =>
		Uri.TryCreate(uri, UriKind.Absolute, out var address) ? address.Query switch
		{
			"?qa=lobby" => PreviewRehearsal.Lobby,
			"?qa=dashboard" => PreviewRehearsal.Dashboard,
			"?qa=victory" => PreviewRehearsal.Victory,
			"?qa=victim" => PreviewRehearsal.Victim,
			_ => null
		} : null;

	// Run only on a fresh in-memory graph. Never clear or replace a restored session.
	public static void Seed(PreviewRehearsal scenario, LobbySetupState lobby, GameClientManager game)
	{
		if (game.HasActiveSession || lobby.PlayerRoster.Count != 0 || lobby.GetSelectedRoles().Count != 0)
		{
			throw new InvalidOperationException("Rehearsals require an empty Lobby and Game Session.");
		}

		string[] names = ["Ana", "Bruno", "Catarina", "Diana", "Eduardo"];
		switch (scenario)
		{
			case PreviewRehearsal.Lobby:
				foreach (var name in names)
				{
					lobby.AddPlayer(name);
				}

				lobby.IncrementRole(MainRoleType.SimpleWerewolf);
				for (var i = 1; i < names.Length; i++)
				{
					lobby.IncrementRole(MainRoleType.SimpleVillager);
				}
				break;
			case PreviewRehearsal.Dashboard:
				WerewolfNightFixture.StartNight(game, names);
				break;
			case PreviewRehearsal.Victim:
				WerewolfNightFixture.StartAtVictimChoice(game, names);
				break;
			case PreviewRehearsal.Victory:
				WerewolfNightFixture.StartAtVictory(game, names);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(scenario));
		}
	}
}
