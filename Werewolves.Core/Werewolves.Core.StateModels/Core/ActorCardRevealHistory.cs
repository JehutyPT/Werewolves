using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Log;

namespace Werewolves.Core.StateModels.Core;

/// <summary>
/// Whether committed history shows that a Player's held Actor card was publicly
/// revealed before a Vote consequence. The Actor card is shown only once, so a
/// later borrowed consequence relies on that earlier committed reveal.
/// </summary>
internal static class ActorCardRevealHistory
{
	/// <summary>
	/// True when a Day Role Reveal of Actor for the Player is committed after the
	/// Vote and before <paramref name="exclusiveUpperLogIndex"/>, or, failing that,
	/// when the Player's latest Role Reveal before the Vote showed Actor and no
	/// Permanent Role Swap has involved the Player since.
	/// </summary>
	internal static bool IsShownBefore(
		IReadOnlyList<GameLogEntryBase> history,
		Guid playerId,
		int turnNumber,
		int voteOutcomeLogIndex,
		int exclusiveUpperLogIndex)
	{
		if (voteOutcomeLogIndex < 0 ||
			exclusiveUpperLogIndex > history.Count ||
			voteOutcomeLogIndex >= exclusiveUpperLogIndex)
		{
			return false;
		}

		for (var index = voteOutcomeLogIndex + 1;
			index < exclusiveUpperLogIndex;
			index++)
		{
			if (history[index] is RoleRevealLogEntry
				{
					CurrentPhase: GamePhase.Day
				} reveal &&
				reveal.TurnNumber == turnNumber &&
				reveal.RevealedRoles.TryGetValue(playerId, out var role) &&
				role == MainRoleType.Actor)
			{
				return true;
			}
		}

		for (var index = voteOutcomeLogIndex - 1; index >= 0; index--)
		{
			switch (history[index])
			{
				case IPermanentRoleSwapCommittedLogEntry swap
					when swap.PlayerId == playerId:
				case DevotedServantRoleTakenCommittedLogEntry take
					when take.VoteTargetId == playerId:
					return false;
				case RoleRevealLogEntry reveal
					when reveal.RevealedRoles.TryGetValue(playerId, out var role):
					return role == MainRoleType.Actor;
			}
		}

		return false;
	}
}
