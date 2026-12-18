using Werewolves.Core.GameLogic.Queries;
using Werewolves.Core.StateModels.Core;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Resources;

namespace Werewolves.Core.GameLogic.Services;

internal static class DayPhaseHandlers
{
    internal static bool CanConductVote(GameSession session)
        => DayVoteRules.GetEffectiveVoters(session).Count > 0;

    internal static ModeratorInstruction StartDebate(GameSession session, ModeratorResponse input)
        => new ConfirmationInstruction(
			ModeratorInstructionSemantic.StartDayDebate,
            publicAnnouncement: GameStrings.DebateStartsPrompt,
            privateInstruction: GameStrings.DebateModeratorInstructions);

    internal static ModeratorInstruction RequestNormalVoteOutcome(
        GameSession session,
        ModeratorResponse input) => CreateRecordDayVoteInstruction(session);

    internal static SelectPlayersInstruction CreateRecordDayVoteInstruction(
        GameSession session)
    {
        var alivePlayers = session.GetPlayers().WithHealth(PlayerHealth.Alive);
        var hasPendingJudgeObservation =
            GameSessionQueries.HasUnreportedStutteringJudgeSignalObservation(
                session);

        return new SelectPlayersInstruction(
            ModeratorInstructionSemantic.RecordDayVote,
            alivePlayers.ToIdSet(),
            NumberRangeConstraint.SingleOptional,
            publicAnnouncement: hasPendingJudgeObservation
                ? null
                : GameStrings.VoteStartsPublicInstruction,
            privateInstruction: GetVoteGuidance(
                session, GameStrings.VoteStartsModeratorInstruction))
        {
            EmptySelectionOptionLabel = GameStrings.DayVoteNoEliminationOption
        };
    }

    internal static string GetVoteGuidance(GameSession session, string instruction)
    {
        if (DayVoteRules.GetActiveVoterEligibilityRestriction(session) == null)
        {
            return instruction;
        }

        var voters = FormatVoterNames(DayVoteRules.GetEffectiveVoters(session));
        return GameStrings.ScapegoatEffectiveVotersInstruction.Format(voters) +
            Environment.NewLine + instruction;
    }

    internal static string FormatVoterNames(IEnumerable<IPlayer> voters) =>
        string.Join(", ", voters.Select(player =>
            player.Name.IndexOfAny([',', '«', '»']) < 0
                ? player.Name
                : $"«{player.Name.Replace("«", "««").Replace("»", "»»")}»"));

    internal static void ExpireVoterEligibilityRestriction(
        GameSession session,
        ModeratorResponse input)
        => DayVoteRules.ExpireActiveVoterEligibilityRestriction(session);

    internal static Guid? RecordNormalVoteOutcome(GameSession session, ModeratorResponse input)
    {
        var selectedPlayer = input.SelectedPlayerIds!;

        if (selectedPlayer.Count == 0)
        {
            session.PerformDayVote(null);
            return null;
        }

        var playerId = selectedPlayer.First();
        session.PerformDayVote(playerId);

        return playerId;
    }

}
