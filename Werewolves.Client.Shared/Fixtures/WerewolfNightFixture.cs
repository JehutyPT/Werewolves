using Werewolves.Client.Services;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;

namespace Werewolves.Client.Fixtures;

/// <summary>Prepared first Night with two Simple Werewolves followed by three Simple Villagers.</summary>
public static class WerewolfNightFixture
{
	public static void StartNight(GameClientManager game, IReadOnlyList<string> names)
	{
		if (game.HasActiveSession)
		{
			throw new InvalidOperationException("A prepared Night requires an empty Game Session.");
		}

		var start = game.StartPreparedGame(names, [
			MainRoleType.SimpleWerewolf, MainRoleType.SimpleWerewolf,
			MainRoleType.SimpleVillager, MainRoleType.SimpleVillager, MainRoleType.SimpleVillager
		]);
		Advance(game, start.CreateResponse());
	}

	public static void StartAtVictimChoice(GameClientManager game, IReadOnlyList<string> names)
	{
		StartNight(game, names);
		var night = Require<ConfirmationInstruction>(game, ModeratorInstructionSemantic.StartNight);
		Advance(game, night.CreateResponse());

		var observation = Require<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
		var agents = game.CurrentSession!.GetPlayers().Take(2).Select(player => player.Id).ToHashSet();
		Advance(game, observation.CreateResponse(agents));
	}

	public static void StartAtVictory(GameClientManager game, IReadOnlyList<string> names)
	{
		StartAtVictimChoice(game, names);
		var attack = Require<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.SelectWerewolfVictim);
		var victim = game.CurrentSession!.GetPlayers().ElementAt(2);
		Advance(game, attack.CreateResponse([victim.Id]));

		// Follow the engine through sleep and Dawn, stopping before the finished acknowledgment.
		for (var step = 0; step < 20; step++)
		{
			switch (game.CurrentInstruction)
			{
				case FinishedGameConfirmationInstruction:
					return;
				case AssignRolesInstruction reveal:
					Advance(game, reveal.CreateResponse(reveal.PlayersForAssignment.ToDictionary(
						playerId => playerId, _ => MainRoleType.SimpleVillager)));
					break;
				case ConfirmationInstruction confirmation:
					Advance(game, confirmation.CreateResponse());
					break;
				default:
					throw new InvalidOperationException("Unexpected instruction during prepared Dawn.");
			}
		}

		throw new InvalidOperationException("Prepared Dawn did not reach Victory.");
	}

	private static T Require<T>(GameClientManager game, ModeratorInstructionSemantic expected)
		where T : ModeratorInstruction =>
		game.CurrentInstruction is T instruction && instruction.Semantic == expected
			? instruction
			: throw new InvalidOperationException($"Expected {expected} during prepared Night.");

	private static void Advance(GameClientManager game, ModeratorResponse response)
	{
		if (!game.ProcessInput(response).IsSuccess)
		{
			throw new InvalidOperationException("Prepared Night response rejected.");
		}
	}
}
