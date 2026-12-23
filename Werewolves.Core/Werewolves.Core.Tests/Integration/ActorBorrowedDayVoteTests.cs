using System.Collections.Immutable;
using FluentAssertions;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Models.Simulation;
using Werewolves.Core.StateModels.Resources;
using Werewolves.Core.Tests.Helpers;
using Xunit;

namespace Werewolves.Core.Tests.Integration;

public sealed class ActorBorrowedDayVoteTests
{
	[Theory]
	[InlineData(MainRoleType.Scapegoat, 0)]
	[InlineData(MainRoleType.Scapegoat, 1)]
	[InlineData(MainRoleType.Scapegoat, 2)]
	[InlineData(MainRoleType.StutteringJudge, 0)]
	[InlineData(MainRoleType.StutteringJudge, 1)]
	[InlineData(MainRoleType.StutteringJudge, 2)]
	public void ActorEliminatedAtDawn_DebateLeadsDirectlyToOneOrdinaryTiedVote(
		MainRoleType source, int restores)
	{
		var (game, seats) = StartDebate(source);
		game = Restore(game, restores);
		var session = game.GetGameState()!;
		var actor = session.GetPlayer(seats[1]);
		actor.State.CurrentRole.Should().Be(MainRoleType.Actor);
		actor.State.Health.Should().Be(PlayerHealth.Dead);
		actor.State.PubliclyRevealedRole.Should().Be(MainRoleType.Actor);
		var expectedSignalSetups = source == MainRoleType.StutteringJudge ? 1 : 0;

		Confirm(game, ModeratorInstructionSemantic.StartDayDebate);
		var vote = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		vote.SelectablePlayerIds.Should().BeEquivalentTo(seats.Except([actor.Id]));
		game.Process(vote.CreateResponse([])).IsSuccess.Should().BeTrue();

		Current<ConfirmationInstruction>(game, ModeratorInstructionSemantic.StartNight);
		session.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>().Should().ContainSingle()
			.Which.ReportedOutcomePlayerId.Should().Be(Guid.Empty);
		session.GameHistoryLog.OfType<PlayerEliminatedLogEntry>().Should().ContainSingle()
			.Which.PlayerId.Should().Be(actor.Id);
		session.GameHistoryLog.OfType<ActorBorrowedRolePowerCommittedLogEntry>()
			.Should().HaveCount(expectedSignalSetups);
		session.GetModeratorActiveActorBorrowedRolePowerActivation()!.SourceRole.Should().Be(source);
		Confirm(game, ModeratorInstructionSemantic.StartNight);
		session.GetModeratorActiveActorBorrowedRolePowerActivation().Should().BeNull();
		session.GetModeratorSpentActorSetupCards().Should().ContainSingle().Which.PrintedRole.Should().Be(source);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void BorrowedScapegoat_DeadBeforeConsecutiveTie_CannotReplaceIt(bool killedAtDawn)
	{
		var (game, seats) = StartDebate(MainRoleType.Scapegoat, nativeJudge: true, killedAtDawn: killedAtDawn);
		var (wolf, actor, judge) = (seats[0], seats[1], seats[2]);
		RecordSignal(game, judge);
		var dawnVictim = killedAtDawn ? actor : seats[^1];
		var target = killedAtDawn ? wolf : actor;
		VoteOut(game, target, killedAtDawn ? MainRoleType.SimpleWerewolf : MainRoleType.Actor);

		game = Restore(game, 2);
		var second = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		second.SelectablePlayerIds.Should().BeEquivalentTo(seats.Except([dawnVictim, target]));
		game.Process(second.CreateResponse([])).IsSuccess.Should().BeTrue();
		var history = game.GetGameState()!.GameHistoryLog;
		history.OfType<VoteOutcomeReportedLogEntry>().Select(entry => entry.ReportedOutcomePlayerId)
			.Should().Equal(target, Guid.Empty);
		history.OfType<PlayerEliminatedLogEntry>().Select(entry => entry.PlayerId)
			.Should().Equal(dawnVictim, target);
		history.OfType<ActorBorrowedRolePowerCommittedLogEntry>().Should().BeEmpty();
		if (killedAtDawn)
			AssertVillagerVictory(game);
		else
			Current<ConfirmationInstruction>(game, ModeratorInstructionSemantic.StartNight);
	}

	[Fact]
	public void BorrowedJudge_EliminatedByFirstVote_StillGrantsOneConsecutiveVote()
	{
		var (game, seats) = StartDebate(MainRoleType.StutteringJudge, killedAtDawn: false);
		var (wolf, actor) = (seats[0], seats[1]);
		RecordSignal(game, actor);
		VoteOut(game, actor, MainRoleType.Actor);

		game = Restore(game, 1);
		VoteOut(game, wolf, MainRoleType.SimpleWerewolf);
		AssertVillagerVictory(game);
		game.GetGameState()!.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>()
			.Select(entry => entry.ReportedOutcomePlayerId).Should().Equal(actor, wolf);
	}

	[Fact]
	public void BorrowedScapegoat_TwoTies_OneSacrificeRestrictsOnlyTheFollowingDay()
	{
		var (game, seats) = StartDebate(MainRoleType.Scapegoat, nativeJudge: true, killedAtDawn: false);
		var (actor, judge, nextVictim) = (seats[1], seats[2], seats[^2]);
		RecordSignal(game, judge);
		var first = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		var tie = first.CreateResponse([]);
		game.Process(tie).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.RevealScapegoatForTie);

		game = Restore(game, 1);
		var selection = Current<SelectPlayersInstruction>(
			game, ModeratorInstructionSemantic.SelectScapegoatPermittedVoters);
		selection.SelectablePlayerIds.Should().BeEquivalentTo(seats.Except([actor, seats[^1]]));
		var chosen = selection.CreateResponse([judge, nextVictim]);
		game.Process(chosen).IsSuccess.Should().BeTrue();
		game = Restore(game, 2);
		var announcement = Current<ConfirmationInstruction>(
			game, ModeratorInstructionSemantic.AnnounceScapegoatPermittedVoters);
		var session = game.GetGameState()!;
		var voter = session.GetPlayer(judge).Name;
		announcement.AffectedPlayerIds.Should().BeEquivalentTo([judge, nextVictim]);
		announcement.PublicAnnouncement.Should().Contain(voter).And.Contain(session.GetPlayer(nextVictim).Name)
			.And.NotContain(GameStrings.ScapegoatRoleName);
		var before = game.SerializeSession();
		Action stale = () => game.Process(chosen);
		stale.Should().Throw<InvalidOperationException>();
		game.SerializeSession().Should().Be(before);
		game.Process(announcement.CreateResponse()).IsSuccess.Should().BeTrue();

		game = Restore(game, 2);
		var second = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		second.PrivateInstruction.Should().Be(GameStrings.VoteStartsModeratorInstruction);
		var pending = game.SerializeSession();
		Action repeatedTie = () => game.Process(tie);
		repeatedTie.Should().Throw<InvalidOperationException>();
		game.SerializeSession().Should().Be(pending);
		game.Process(second.CreateResponse([])).IsSuccess.Should().BeTrue();
		session = game.GetGameState()!;
		session.GetPlayerState(actor).PubliclyRevealedRole.Should().Be(MainRoleType.Actor);
		session.GameHistoryLog.OfType<PlayerEliminatedLogEntry>().Select(entry => entry.PlayerId)
			.Should().Equal(seats[^1], actor);
		session.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>().Select(entry => entry.ReportedOutcomePlayerId)
			.Should().Equal(Guid.Empty, Guid.Empty);

		var restricted = FollowingDayVote(nextVictim);
		restricted.PrivateInstruction.Should().Be(GameStrings.ScapegoatEffectiveVotersInstruction.Format(voter) +
			Environment.NewLine + GameStrings.VoteStartsModeratorInstruction);
		restricted.SelectablePlayerIds.Should().BeEquivalentTo([seats[0], judge, seats[3], seats[4]]);
		game.Process(restricted.CreateResponse([])).IsSuccess.Should().BeTrue();
		FollowingDayVote(seats[4]).PrivateInstruction.Should().Be(GameStrings.VoteStartsModeratorInstruction);

		SelectPlayersInstruction FollowingDayVote(Guid victim)
		{
			Confirm(game, ModeratorInstructionSemantic.StartNight);
			game.CompleteWerewolfNightActionSubsequentNight(victim).IsSuccess.Should().BeTrue();
			game.CompleteDawnPhase(new() { [victim] = MainRoleType.SimpleVillager }).IsSuccess.Should().BeTrue();
			Confirm(game, ModeratorInstructionSemantic.StartDayDebate);
			return Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		}
	}

	[Theory]
	[InlineData(0)]
	[InlineData(2)]
	public void ServantTakesActor_ConsecutiveTieSkipsTheOldPowerAndNextNightWakesTheNewActor(int restores)
	{
		var (game, seats) = StartDebate(MainRoleType.Scapegoat,
			nativeJudge: true, killedAtDawn: false, devotedServant: true);
		var (actor, judge, servant) = (seats[1], seats[2], seats[3]);
		RecordSignal(game, judge);
		var first = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		game.Process(first.CreateResponse([actor])).IsSuccess.Should().BeTrue();
		var window = Current<DevotedServantVoteWindowInstruction>(
			game, ModeratorInstructionSemantic.ResolveDevotedServantVoteWindow);
		game.Process(window.CreatePublicSelfRevealResponse(servant)).IsSuccess.Should().BeTrue();
		var transfer = Current<AssignRolesInstruction>(
			game, ModeratorInstructionSemantic.RecordDevotedServantAcquiredCard);
		game.Process(transfer.CreateResponse(new() { [actor] = MainRoleType.Actor })).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.AnnounceDayElimination);

		game = Restore(game, restores);
		var second = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		game.Process(second.CreateResponse([])).IsSuccess.Should().BeTrue();
		var session = game.GetGameState()!;
		session.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>()
			.Select(entry => entry.ReportedOutcomePlayerId).Should().Equal(actor, Guid.Empty);
		session.GameHistoryLog.OfType<PlayerEliminatedLogEntry>().Select(entry => entry.PlayerId)
			.Should().Equal(seats[^1], actor);
		session.GetPlayerState(actor).PubliclyRevealedRole.Should().BeNull();
		session.GetPlayerState(servant).CurrentRole.Should().Be(MainRoleType.Actor);
		session.GetPlayerState(servant).PubliclyRevealedRole.Should().Be(MainRoleType.DevotedServant);
		session.GetModeratorActiveActorBorrowedRolePowerActivation()!.ActingPlayerId.Should().Be(actor);

		Confirm(game, ModeratorInstructionSemantic.StartNight);
		Confirm(game, ModeratorInstructionSemantic.WakeRole);
		var choice = Current<SelectOptionsInstruction>(game, ModeratorInstructionSemantic.ChooseActorSetupCard);
		choice.AffectedPlayerIds.Should().Equal(servant);
		session.GetModeratorActiveActorBorrowedRolePowerActivation().Should().BeNull();
		var remaining = session.GetModeratorRemainingActorSetupCards();
		remaining.Select(card => card.PrintedRole).Should().BeEquivalentTo([MainRoleType.Seer, MainRoleType.Fox]);
		choice.Options.Select(option => option.Id).Should()
			.BeEquivalentTo(remaining.Select(card => card.Id.ToString()));
		var seer = remaining.Single(card => card.PrintedRole == MainRoleType.Seer);
		game.Process(choice.CreateResponse(seer.Id.ToString())).IsSuccess.Should().BeTrue();
		var activation = session.GetModeratorActiveActorBorrowedRolePowerActivation()!;
		activation.ActingPlayerId.Should().Be(servant);
		activation.SourceRole.Should().Be(MainRoleType.Seer);
		Confirm(game, ModeratorInstructionSemantic.PutRoleToSleep);
		game.CompleteWerewolfNightActionSubsequentNight(seats[^2]).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.WakeRole);
		var check = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.SelectSeerTarget);
		check.AffectedPlayerIds.Should().Equal(servant);
	}

	[Theory]
	[InlineData(MainRoleType.Scapegoat)]
	[InlineData(MainRoleType.Elder)]
	[InlineData(MainRoleType.VillageIdiot)]
	public void ServantTakesActor_LaterDayBorrowedPower_ShowsActorAloneBeforeTheOrdinaryConsequence(
		MainRoleType source)
	{
		var (game, seats, cards) = TakeActorThenBorrowOnNightTwo(
			[MainRoleType.Seer, MainRoleType.Fox, source], source);
		var (formerActor, servant) = (seats[1], seats[2]);
		var vote = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		var voteResponse = vote.CreateResponse(source == MainRoleType.Scapegoat ? [] : [servant]);
		game.Process(voteResponse).IsSuccess.Should().BeTrue();

		var reveal = Current<ConfirmationInstruction>(game, source == MainRoleType.Scapegoat
			? ModeratorInstructionSemantic.RevealScapegoatForTie
			: ModeratorInstructionSemantic.AssignDayVoteTargetRole);
		reveal.AffectedPlayerIds.Should().Equal(servant);
		var session = game.GetGameState()!;
		session.GetPlayerState(servant).PubliclyRevealedRole.Should().Be(MainRoleType.DevotedServant);
		session.GameHistoryLog.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry => entry.RevealedRoles.ContainsKey(servant));
		var pending = game.SerializeSession();
		Action stale = () => game.Process(voteResponse);
		stale.Should().Throw<InvalidOperationException>();
		game.SerializeSession().Should().Be(pending);

		if (source == MainRoleType.Scapegoat)
		{
			// As for an ordinary Actor, an unaccepted tie reopens at the Day debate.
			game = RestoreAt(game, ModeratorInstructionSemantic.StartDayDebate);
			Confirm(game, ModeratorInstructionSemantic.StartDayDebate);
			var replayed = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
			game.Process(replayed.CreateResponse([])).IsSuccess.Should().BeTrue();
			Current<ConfirmationInstruction>(game, ModeratorInstructionSemantic.RevealScapegoatForTie)
				.AffectedPlayerIds.Should().Equal(servant);
			game.GetGameState()!.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>()
				.Select(entry => entry.ReportedOutcomePlayerId).Should().Equal(formerActor, Guid.Empty);
		}
		else
		{
			game = Restore(game, 1);
		}

		Action generic = () => game.Process(new ModeratorResponse
		{
			InstructionId = game.GetCurrentInstruction()!.InstructionId,
			Type = ExpectedInputType.AssignPlayerRoles,
			AssignedPlayerRoles = new Dictionary<Guid, MainRoleType> { [servant] = source }.ToImmutableDictionary()
		});
		generic.Should().Throw<InvalidOperationException>(
			"a role assignment cannot replace the physical Actor card");
		game.GetGameState()!.GameHistoryLog.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry => entry.RevealedRoles.ContainsKey(servant));
		game.Process(game.GetCurrentInstruction().Should().BeOfType<ConfirmationInstruction>()
			.Subject.CreateResponse()).IsSuccess.Should().BeTrue();
		game = Restore(game, 1);
		session = game.GetGameState()!;
		switch (source)
		{
			case MainRoleType.Scapegoat:
				var voters = Current<SelectPlayersInstruction>(
					game, ModeratorInstructionSemantic.SelectScapegoatPermittedVoters);
				game.Process(voters.CreateResponse([seats[3]])).IsSuccess.Should().BeTrue();
				Confirm(game, ModeratorInstructionSemantic.AnnounceScapegoatPermittedVoters);
				// A borrowed sacrifice is recorded as an event elimination, as for an ordinary Actor.
				session.GameHistoryLog.OfType<PlayerEliminatedLogEntry>().Should().Contain(entry =>
					entry.PlayerId == servant && entry.Reason == EliminationReason.EventElimination);
				session.GameHistoryLog.OfType<ActorBorrowedRolePowerCommittedLogEntry>()
					.Should().HaveCount(2, "the tie replacement and the voter restriction each commit once");
				break;
			case MainRoleType.Elder:
				AdvanceTo(game, ModeratorInstructionSemantic.AnnounceVillagerRolePowerSuppression);
				session.GameHistoryLog.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
					.Should().ContainSingle();
				session.GetPlayerState(servant).Health.Should().Be(PlayerHealth.Dead);
				break;
			default:
				Current<ConfirmationInstruction>(game, ModeratorInstructionSemantic.AnnounceVillageIdiotPardon);
				session.GameHistoryLog.OfType<ActorBorrowedRolePowerCommittedLogEntry>()
					.Should().ContainSingle();
				session.GameHistoryLog.OfType<VotingRightChangedLogEntry>().Should().ContainSingle()
					.Which.PlayerId.Should().Be(servant);
				session.GetPlayerState(servant).Health.Should().Be(PlayerHealth.Alive);
				session.GetPlayerState(servant).HasVotingRight.Should().BeFalse();
				game = Restore(game, 1);
				Confirm(game, ModeratorInstructionSemantic.AnnounceVillageIdiotPardon);
				game = Restore(game, 1);
				Current<ConfirmationInstruction>(game, ModeratorInstructionSemantic.StartNight);
				session = game.GetGameState()!;
				break;
		}

		AssertActorShownAloneOnce(session, servant, formerActor);
		session.GetModeratorSpentActorSetupCards().Select(card => card.PrintedRole)
			.Should().Equal(source);
	}

	[Fact]
	public void ServantTakesActor_RevealedByPardon_LaterBorrowedHunterDeathDoesNotRevealAgain()
	{
		var (game, seats, cards) = TakeActorThenBorrowOnNightTwo(
			[MainRoleType.Hunter, MainRoleType.Fox, MainRoleType.VillageIdiot],
			MainRoleType.VillageIdiot);
		var (formerActor, servant, shotTarget) = (seats[1], seats[2], seats[5]);
		var vote = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		game.Process(vote.CreateResponse([servant])).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.AssignDayVoteTargetRole);
		Confirm(game, ModeratorInstructionSemantic.AnnounceVillageIdiotPardon);

		Confirm(game, ModeratorInstructionSemantic.StartNight);
		Confirm(game, ModeratorInstructionSemantic.WakeRole);
		var choice = Current<SelectOptionsInstruction>(game, ModeratorInstructionSemantic.ChooseActorSetupCard);
		choice.AffectedPlayerIds.Should().Equal(servant);
		var hunter = cards.Cards.Single(card => card.PrintedRole == MainRoleType.Hunter);
		game.Process(choice.CreateResponse(hunter.Id.ToString())).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.PutRoleToSleep);
		game.CompleteWerewolfNightActionSubsequentNight(servant).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.FinishNightActions);

		game = Restore(game, 2);
		var dawn = Current<ConfirmationInstruction>(game, ModeratorInstructionSemantic.AnnounceDawnVictims);
		dawn.AffectedPlayerIds.Should().Equal(servant);
		game.Process(dawn.CreateResponse()).IsSuccess.Should().BeTrue();
		game = Restore(game, 1);
		var shot = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.SelectHunterFinalShotTarget);
		shot.AffectedPlayerIds.Should().Equal(servant);
		game.Process(shot.CreateResponse([shotTarget])).IsSuccess.Should().BeTrue();
		var shotCard = Current<AssignRolesInstruction>(game, ModeratorInstructionSemantic.AssignEliminationCascadeRoles);
		game.Process(shotCard.CreateResponse(shotCard.PlayersForAssignment
			.ToDictionary(playerId => playerId, _ => MainRoleType.SimpleVillager))).IsSuccess.Should().BeTrue();
		Current<ConfirmationInstruction>(game, ModeratorInstructionSemantic.StartDayDebate);

		var session = game.GetGameState()!;
		session.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
			.Where(entry => entry.PlayerId == shotTarget)
			.Should().ContainSingle();
		session.GetPlayerState(shotTarget).Health.Should().Be(PlayerHealth.Dead);
		session.GetPlayerState(servant).Health.Should().Be(PlayerHealth.Dead);
		AssertActorShownAloneOnce(session, servant, formerActor);
	}

	[Theory]
	[InlineData(MainRoleType.Scapegoat, false, false)]
	[InlineData(MainRoleType.Scapegoat, false, true)]
	[InlineData(MainRoleType.Scapegoat, true, false)]
	[InlineData(MainRoleType.Scapegoat, true, true)]
	[InlineData(MainRoleType.Elder, false, false)]
	[InlineData(MainRoleType.Elder, false, true)]
	[InlineData(MainRoleType.Elder, true, false)]
	[InlineData(MainRoleType.Elder, true, true)]
	public void ActorShownByBorrowedPardon_LaterBorrowedScapegoatOrElder_CompletesWithoutShowingActorAgain(
		MainRoleType source, bool transferred, bool restoreEveryStep)
	{
		var (game, seats, actor, voter) = PardonThenBorrow(source, transferred);
		var session = game.GetGameState()!;
		session.GetPlayerState(actor).PubliclyRevealedRole.Should().Be(MainRoleType.Actor);
		session.GetPlayerState(actor).HasVotingRight.Should().BeFalse();
		var vote = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		game.Process(vote.CreateResponse(source == MainRoleType.Scapegoat ? [] : [actor]))
			.IsSuccess.Should().BeTrue();

		var trace = new List<ModeratorInstructionSemantic>();
		while (game.GetCurrentInstruction()!.Semantic != ModeratorInstructionSemantic.StartNight)
		{
			if (restoreEveryStep)
				game = Restore(game, 1);
			var instruction = game.GetCurrentInstruction()!;
			trace.Add(instruction.Semantic);
			var response = instruction switch
			{
				ConfirmationInstruction confirmation => confirmation.CreateResponse(),
				SelectPlayersInstruction { Semantic: ModeratorInstructionSemantic.SelectScapegoatPermittedVoters }
					selection => selection.CreateResponse([voter]),
				_ => throw new InvalidOperationException($"Unexpected {instruction.Semantic}.")
			};
			game.Process(response).IsSuccess.Should().BeTrue();
		}

		trace.Should().Equal(source == MainRoleType.Scapegoat
			? [ModeratorInstructionSemantic.SelectScapegoatPermittedVoters,
				ModeratorInstructionSemantic.AnnounceScapegoatPermittedVoters]
			: [ModeratorInstructionSemantic.AnnounceDayElimination,
				ModeratorInstructionSemantic.AnnounceVillagerRolePowerSuppression]);
		game = Restore(game, 1);
		session = game.GetGameState()!;
		var history = session.GameHistoryLog;
		session.GetPlayerState(actor).Health.Should().Be(PlayerHealth.Dead);
		history.OfType<PlayerEliminatedLogEntry>().Last().Should().Match<PlayerEliminatedLogEntry>(entry =>
			entry.PlayerId == actor && entry.Reason == (source == MainRoleType.Scapegoat
				? EliminationReason.EventElimination
				: EliminationReason.DayVote));
		history.OfType<ActorBorrowedRolePowerCommittedLogEntry>().Should().HaveCount(
			source == MainRoleType.Scapegoat ? 3 : 2,
			"the earlier pardon and each later borrowed consequence commit once");
		if (source == MainRoleType.Elder)
			history.OfType<VillagerRolePowerSuppressionCommittedLogEntry>().Should().ContainSingle();
		history.OfType<RoleRevealLogEntry>().Where(entry => entry.RevealedRoles.ContainsKey(actor))
			.Should().ContainSingle().Which.RevealedRoles[actor].Should().Be(MainRoleType.Actor);
		if (transferred)
			AssertActorShownAloneOnce(session, actor, seats[1]);
		session.GetModeratorSpentActorSetupCards().Select(card => card.PrintedRole)
			.Should().BeEquivalentTo([MainRoleType.VillageIdiot, source]);

		Confirm(game, ModeratorInstructionSemantic.StartNight);
		game = Restore(game, 1);
		game.GetCurrentInstruction()!.Semantic.Should().NotBe(ModeratorInstructionSemantic.FinishedGame);
	}

	// The Actor is shown by a borrowed Village Idiot pardon, survives, and
	// borrows the source on the following Night.
	private static (GameTestBuilder Game, Guid[] Seats, Guid Actor, Guid Voter) PardonThenBorrow(
		MainRoleType source, bool transferred)
	{
		GameTestBuilder game;
		Guid[] seats;
		ActorSetupCards cards;
		Guid actor;
		Guid nightVictim;
		if (transferred)
		{
			(game, seats, cards) = TakeActorThenBorrowOnNightTwo(
				[MainRoleType.VillageIdiot, MainRoleType.Fox, source], MainRoleType.VillageIdiot);
			actor = seats[2];
			nightVictim = seats[5];
		}
		else
		{
			cards = new ActorSetupCards([MainRoleType.VillageIdiot, MainRoleType.Fox, source]);
			var roles = Enumerable.Repeat(MainRoleType.SimpleVillager, 8).ToArray();
			roles[0] = MainRoleType.SimpleWerewolf;
			roles[1] = MainRoleType.Actor;
			game = GameTestBuilder.Create().WithPlayers(roles.Length)
				.WithRoles(roles).WithActorSetupCards(cards);
			game.StartGame();
			seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
			actor = seats[1];
			nightVictim = seats[6];
			game.ConfirmGameStart().IsSuccess.Should().BeTrue();
			game.ConfirmNightStart().IsSuccess.Should().BeTrue();
			var pardonCard = cards.Cards.Single(card => card.PrintedRole == MainRoleType.VillageIdiot);
			game.CompleteActorNightAction(actor, pardonCard.Id).IsSuccess.Should().BeTrue();
			game.CompleteWerewolfNightAction([seats[0]], seats[7]).IsSuccess.Should().BeTrue();
			game.CompleteDawnPhase(new() { [seats[7]] = MainRoleType.SimpleVillager }).IsSuccess.Should().BeTrue();
			Confirm(game, ModeratorInstructionSemantic.StartDayDebate);
		}

		var vote = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		game.Process(vote.CreateResponse([actor])).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.AssignDayVoteTargetRole);
		Confirm(game, ModeratorInstructionSemantic.AnnounceVillageIdiotPardon);
		Confirm(game, ModeratorInstructionSemantic.StartNight);
		Confirm(game, ModeratorInstructionSemantic.WakeRole);
		var choice = Current<SelectOptionsInstruction>(game, ModeratorInstructionSemantic.ChooseActorSetupCard);
		choice.AffectedPlayerIds.Should().Equal(actor);
		var card = cards.Cards.Single(card => card.PrintedRole == source);
		game.Process(choice.CreateResponse(card.Id.ToString())).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.PutRoleToSleep);
		game.CompleteWerewolfNightActionSubsequentNight(nightVictim).IsSuccess.Should().BeTrue();
		game.CompleteDawnPhase(new() { [nightVictim] = MainRoleType.SimpleVillager }).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.StartDayDebate);
		return (game, seats, actor, seats[3]);
	}

	private static GameTestBuilder RestoreAt(GameTestBuilder game, ModeratorInstructionSemantic semantic)
	{
		var service = new GameService();
		var id = service.RehydrateSession(game.SerializeSession());
		service.GetCurrentInstruction(id)!.Semantic.Should().Be(semantic);
		return GameTestBuilder.ForExistingGame(service, id);
	}

	private static void AssertActorShownAloneOnce(
		Werewolves.Core.StateModels.Core.IGameSession session, Guid servant, Guid formerActor)
	{
		session.GetPlayerState(servant).PubliclyRevealedRole.Should().Be(MainRoleType.Actor);
		session.GameHistoryLog.OfType<RoleRevealLogEntry>()
			.Where(entry => entry.RevealedRoles.ContainsKey(servant))
			.Should().ContainSingle()
			.Which.RevealedRoles[servant].Should().Be(MainRoleType.Actor);
		session.GameHistoryLog.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry => entry.RevealedRoles.ContainsKey(formerActor));
		session.GameHistoryLog.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().ContainSingle();
	}

	private static (GameTestBuilder Game, Guid[] Seats, ActorSetupCards Cards) TakeActorThenBorrowOnNightTwo(
		MainRoleType[] setupCards, MainRoleType source)
	{
		var cards = new ActorSetupCards(setupCards);
		var roles = Enumerable.Repeat(MainRoleType.SimpleVillager, 8).ToArray();
		roles[0] = MainRoleType.SimpleWerewolf;
		roles[1] = MainRoleType.Actor;
		roles[2] = MainRoleType.DevotedServant;
		var game = GameTestBuilder.Create().WithPlayers(roles.Length)
			.WithRoles(roles).WithActorSetupCards(cards);
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		var (actor, servant) = (seats[1], seats[2]);
		game.ConfirmGameStart().IsSuccess.Should().BeTrue();
		game.ConfirmNightStart().IsSuccess.Should().BeTrue();
		game.CompleteActorNightAction(actor, null).IsSuccess.Should().BeTrue();
		game.CompleteWerewolfNightAction([seats[0]], seats[7]).IsSuccess.Should().BeTrue();
		game.CompleteDawnPhase(new() { [seats[7]] = MainRoleType.SimpleVillager }).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.StartDayDebate);
		var first = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		game.Process(first.CreateResponse([actor])).IsSuccess.Should().BeTrue();
		var window = Current<DevotedServantVoteWindowInstruction>(
			game, ModeratorInstructionSemantic.ResolveDevotedServantVoteWindow);
		game.Process(window.CreatePublicSelfRevealResponse(servant)).IsSuccess.Should().BeTrue();
		var transfer = Current<AssignRolesInstruction>(
			game, ModeratorInstructionSemantic.RecordDevotedServantAcquiredCard);
		game.Process(transfer.CreateResponse(new() { [actor] = MainRoleType.Actor })).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.AnnounceDayElimination);

		game = Restore(game, 1);
		Confirm(game, ModeratorInstructionSemantic.StartNight);
		Confirm(game, ModeratorInstructionSemantic.WakeRole);
		var choice = Current<SelectOptionsInstruction>(game, ModeratorInstructionSemantic.ChooseActorSetupCard);
		choice.AffectedPlayerIds.Should().Equal(servant);
		var card = cards.Cards.Single(card => card.PrintedRole == source);
		game.Process(choice.CreateResponse(card.Id.ToString())).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.PutRoleToSleep);
		game.CompleteWerewolfNightActionSubsequentNight(seats[6]).IsSuccess.Should().BeTrue();
		game.CompleteDawnPhase(new() { [seats[6]] = MainRoleType.SimpleVillager }).IsSuccess.Should().BeTrue();
		Confirm(game, ModeratorInstructionSemantic.StartDayDebate);
		return (game, seats, cards);
	}

	private static void AdvanceTo(GameTestBuilder game, ModeratorInstructionSemantic semantic)
	{
		while (game.GetCurrentInstruction()!.Semantic != semantic)
		{
			var confirmation = InstructionAssert.ExpectType<ConfirmationInstruction>(game.GetCurrentInstruction());
			confirmation.Semantic.Should().NotBe(ModeratorInstructionSemantic.StartNight);
			game.Process(confirmation.CreateResponse()).IsSuccess.Should().BeTrue();
		}
	}

	private static void AssertVillagerVictory(GameTestBuilder game)
	{
		var finished = Current<FinishedGameConfirmationInstruction>(
			game, ModeratorInstructionSemantic.FinishedGame);
		finished.VictoryCheckWindow.Should().Be(VictoryCheckWindow.PreNight);
		finished.GameResult.Should().Be(new SingleFactionGameResult(Faction.Villager));
	}

	private static void RecordSignal(GameTestBuilder game, Guid holder)
	{
		Confirm(game, ModeratorInstructionSemantic.StartDayDebate);
		Confirm(game, ModeratorInstructionSemantic.ConductDayVote);
		var signal = Current<SelectOptionsInstruction>(
			game, ModeratorInstructionSemantic.ObserveStutteringJudgeSignal);
		signal.AffectedPlayerIds.Should().Equal(holder);
		signal.PublicAnnouncement.Should().BeNull();
		game.Process(signal.CreateResponse(StutteringJudgeSignalOptionIds.Occurred)).IsSuccess.Should().BeTrue();
	}

	private static void VoteOut(GameTestBuilder game, Guid target, MainRoleType role)
	{
		var vote = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.RecordDayVote);
		game.Process(vote.CreateResponse([target])).IsSuccess.Should().BeTrue();
		if (role == MainRoleType.Actor)
			Confirm(game, ModeratorInstructionSemantic.AssignDayVoteTargetRole);
		else
		{
			var reveal = Current<AssignRolesInstruction>(game, ModeratorInstructionSemantic.AssignDayVoteTargetRole);
			game.Process(reveal.CreateObservedRoleResponse(new() { [target] = role })).IsSuccess.Should().BeTrue();
		}
		Confirm(game, ModeratorInstructionSemantic.AnnounceDayElimination);
		var victim = game.GetGameState()!.GetPlayerState(target);
		victim.PubliclyRevealedRole.Should().Be(role);
		victim.Health.Should().Be(PlayerHealth.Dead);
	}

	private static (GameTestBuilder Game, Guid[] Seats) StartDebate(
		MainRoleType source, bool nativeJudge = false, bool killedAtDawn = true, bool devotedServant = false)
	{
		var cards = new ActorSetupCards([MainRoleType.Seer, MainRoleType.Fox, source]);
		var roles = Enumerable.Repeat(MainRoleType.SimpleVillager, nativeJudge ? 7 : 5).ToArray();
		roles[0] = MainRoleType.SimpleWerewolf;
		roles[1] = MainRoleType.Actor;
		if (nativeJudge)
			roles[2] = MainRoleType.StutteringJudge;
		if (devotedServant)
			roles[3] = MainRoleType.DevotedServant;
		var game = GameTestBuilder.Create().WithPlayers(roles.Length)
			.WithRoles(roles).WithActorSetupCards(cards);
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		game.ConfirmGameStart().IsSuccess.Should().BeTrue();
		game.ConfirmNightStart().IsSuccess.Should().BeTrue();
		var card = cards.Cards.Single(card => card.PrintedRole == source);
		game.CompleteActorNightAction(seats[1], card.Id).IsSuccess.Should().BeTrue();
		if (source == MainRoleType.StutteringJudge)
		{
			Confirm(game, ModeratorInstructionSemantic.WakeRole);
			Confirm(game, ModeratorInstructionSemantic.EstablishStutteringJudgeSignal);
			Confirm(game, ModeratorInstructionSemantic.PutRoleToSleep);
		}
		if (nativeJudge)
		{
			var identify = Current<SelectPlayersInstruction>(game, ModeratorInstructionSemantic.IdentifyRoleHolders);
			game.Process(identify.CreateResponse([seats[2]])).IsSuccess.Should().BeTrue();
			Confirm(game, ModeratorInstructionSemantic.EstablishStutteringJudgeSignal);
		}
		var victim = killedAtDawn ? 1 : seats.Length - 1;
		game.CompleteWerewolfNightAction([seats[0]], seats[victim]).IsSuccess.Should().BeTrue();
		game.CompleteDawnPhase(new() { [seats[victim]] = roles[victim] }).IsSuccess.Should().BeTrue();
		return (game, seats);
	}

	private static T Current<T>(GameTestBuilder game, ModeratorInstructionSemantic semantic)
		where T : ModeratorInstruction
	{
		var instruction = InstructionAssert.ExpectType<T>(game.GetCurrentInstruction());
		instruction.Semantic.Should().Be(semantic);
		return instruction;
	}

	private static void Confirm(GameTestBuilder game, ModeratorInstructionSemantic semantic) =>
		game.Process(Current<ConfirmationInstruction>(game, semantic).CreateResponse()).IsSuccess.Should().BeTrue();

	private static GameTestBuilder Restore(GameTestBuilder game, int restores)
	{
		for (var i = 0; i < restores; i++)
		{
			var service = new GameService();
			var id = service.RehydrateSession(game.SerializeSession());
			service.GetCurrentInstruction(id).Should().BeEquivalentTo(game.GetCurrentInstruction());
			game = GameTestBuilder.ForExistingGame(service, id);
		}
		return game;
	}
}
