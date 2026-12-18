using FluentAssertions;
using Werewolves.Core.GameLogic.Models.InternalMessages;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Models.Simulation;
using Werewolves.Core.StateModels.Resources;
using Werewolves.Core.Tests.Helpers;
using Xunit;
using static Werewolves.Core.StateModels.Enums.MainRoleType;
using static Werewolves.Core.StateModels.Enums.ModeratorInstructionSemantic;
using static Werewolves.Core.Tests.Helpers.InstructionAssert;

namespace Werewolves.Core.Tests.Integration;

public sealed class CupidHeartbreakTests
{
	[Theory]
	[InlineData(Actor, false)]
	[InlineData(Actor, true)]
	[InlineData(Cupid, false)]
	[InlineData(Cupid, true)]
	public void WolfAttacksOneLover_BothDieOnceBeforeDebate(
		MainRoleType matchmaker, bool restore)
	{
		var game = StartNightOne(matchmaker);
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		var (wolf, holder, a, b) = (seats[0], seats[1], seats[2], seats[3]);

		var wake = WakeMatchmaker(game, matchmaker, holder);
		var selection = ExpectSuccessWithType<SelectPlayersInstruction>(
			game.Process(wake.CreateResponse()));
		selection.Semantic.Should().Be(SelectCupidLovers);
		var recognition = ExpectSuccessWithType<ConfirmationInstruction>(
			game.Process(selection.CreateResponse([a, b])));
		recognition.Semantic.Should().Be(RecognizeLovers);
		if (restore)
		{
			game = Restore(game);
			recognition = ExpectType<ConfirmationInstruction>(game.GetCurrentInstruction());
		}

		recognition.PublicAnnouncement.Should().BeNull();
		recognition.AffectedPlayerIds.Should().BeEquivalentTo([a, b]);
		var session = game.GetGameState()!;
		session.GetPlayerState(holder).CurrentRole.Should().Be(matchmaker);
		session.GetPlayers().Where(player => player.State.HasStatusEffect(StatusEffectTypes.Lovers))
			.Select(player => player.Id).Should().BeEquivalentTo([a, b]);
		var sleep = ExpectSuccessWithType<ConfirmationInstruction>(
			game.Process(recognition.CreateResponse()));
		game.Process(sleep.CreateResponse()).IsSuccess.Should().BeTrue();

		var partnerReveal = ExpectSuccessWithType<AssignRolesInstruction>(
			AttackAndRevealVillager(game, wolf, a));
		partnerReveal.Semantic.Should().Be(AssignEliminationCascadeRoles);
		partnerReveal.AffectedPlayerIds.Should().Equal(b);
		session.GetPlayerState(a).Health.Should().Be(PlayerHealth.Dead);
		session.GetPlayerState(b).Health.Should().Be(PlayerHealth.Alive);
		var debate = ExpectSuccessWithType<ConfirmationInstruction>(
			game.Process(partnerReveal.CreateResponse([])));
		debate.Semantic.Should().Be(StartDayDebate);
		session.GetPlayerState(b).Health.Should().Be(PlayerHealth.Dead);

		if (restore)
		{
			game = Restore(game);
		}
		var pendingDebate = ExpectType<ConfirmationInstruction>(game.GetCurrentInstruction());
		var vote = ExpectSuccessWithType<SelectPlayersInstruction>(
			game.Process(pendingDebate.CreateResponse()));
		vote.Semantic.Should().Be(RecordDayVote);
		session = game.GetGameState()!;
		session.GetPlayers().Where(player => player.State.Health == PlayerHealth.Dead)
			.Select(player => player.Id).Should().BeEquivalentTo([a, b]);
		session.RequireKnownFactionBeneficiary(a).Should().Be(Faction.Villager);
		session.RequireKnownFactionBeneficiary(b).Should().Be(Faction.Villager);
		session.GameHistoryLog.OfType<ActorSetupCardSpendCommittedLogEntry>()
			.Should().HaveCount(matchmaker == Actor ? 1 : 0);
		session.GameHistoryLog.OfType<RoleRevealLogEntry>()
			.SelectMany(entry => entry.RevealedRoles.Keys).Should().Equal(a, b);
		session.GameHistoryLog.OfType<EliminationCascadeReactionCompletedLogEntry>()
			.SelectMany(entry => entry.AdmittedEliminations)
			.Should().ContainSingle(entry => entry.PlayerId == b &&
				entry.Reason == EliminationReason.LoversHeartbreak);
		session.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
			.Select(entry => (entry.PlayerId, entry.Reason)).Should().Equal(
				(a, EliminationReason.WerewolfAttack), (b, EliminationReason.LoversHeartbreak));
	}

	[Theory]
	[InlineData(Hunter, false)]
	[InlineData(Hunter, true)]
	[InlineData(Actor, true)]
	public void HunterEliminatedByHeartbreak_LiveAndRestoredShotsResolveOnce(
		MainRoleType shooterRole, bool dayVote)
	{
		var (live, seats) = PendingHeartbreakShot(shooterRole, dayVote);
		var (wolf, shooter, partner) = (seats[0], seats[3], seats[4]);
		var expected = new List<(Guid PlayerId, EliminationReason Reason)>();
		if (dayVote)
		{
			expected.Add((seats[5], EliminationReason.WerewolfAttack));
		}
		expected.Add((partner, dayVote
			? EliminationReason.DayVote
			: EliminationReason.WerewolfAttack));
		expected.Add((shooter, EliminationReason.LoversHeartbreak));
		var living = seats.Except(expected.Select(entry => entry.PlayerId)).ToArray();
		expected.Add((wolf, shooterRole == Actor
			? EliminationReason.EventElimination
			: EliminationReason.HunterShot));

		var restored = Restore(live);
		foreach (var game in new[] { live, restored, Restore(restored) })
		{
			var shot = ExpectType<SelectPlayersInstruction>(game.GetCurrentInstruction());
			shot.Semantic.Should().Be(SelectHunterFinalShotTarget);
			shot.CountConstraint.Should().Be(NumberRangeConstraint.Single);
			shot.AffectedPlayerIds.Should().Equal(shooter);
			shot.SelectablePlayerIds.Should().BeEquivalentTo(living);
			shot.PublicAnnouncement.Should().Be(shooterRole == Actor
				? GameStrings.ActorBorrowedHunterFinalShotSelectionInstruction
				: GameStrings.HunterFinalShotSelectionInstruction);
			shot.PrivateInstruction.Should().BeNull();

			var state = game.GetGameState()!;
			var before = state.GameHistoryLog.ToArray();
			var illegal = () => game.Process(new ModeratorResponse
			{
				InstructionId = shot.InstructionId,
				Type = ExpectedInputType.PlayerSelection,
				SelectedPlayerIds = new HashSet<Guid> { partner }
			});
			illegal.Should().Throw<InvalidOperationException>();
			state.GameHistoryLog.Should().Equal(before);
			game.GetCurrentInstruction().Should().BeEquivalentTo(shot);

			var target = ExpectSuccessWithType<AssignRolesInstruction>(
				game.Process(shot.CreateResponse([wolf])));
			target.Semantic.Should().Be(AssignEliminationCascadeRoles);
			target.AffectedPlayerIds.Should().Equal(wolf);
			state.GetPlayerState(wolf).Health.Should().Be(PlayerHealth.Alive);
			state.GetCurrentPhase().Should().Be(dayVote ? GamePhase.Day : GamePhase.Dawn);
			state.GameHistoryLog.OfType<EliminationCascadeCompletedLogEntry>()
				.Should().HaveCount(dayVote ? 1 : 0);
			var next = ExpectSuccessWithType<ConfirmationInstruction>(
				game.Process(target.CreateObservedRoleResponse(new() { [wolf] = SimpleWerewolf })));
			next.Semantic.Should().Be(dayVote ? StartNight : StartDayDebate);
			state.GetPlayerState(wolf).Health.Should().Be(PlayerHealth.Dead);
			state.GameHistoryLog.OfType<EliminationCascadeCompletedLogEntry>()
				.Should().HaveCount(dayVote ? 2 : 1);
			state.GameHistoryLog.OfType<RoleRevealLogEntry>()
				.SelectMany(entry => entry.RevealedRoles.Keys)
				.Should().Equal(expected.Select(entry => entry.PlayerId));
			state.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
				.Select(entry => (entry.PlayerId, entry.Reason)).Should().Equal(expected);
		}
	}

	[Theory]
	[InlineData(Hunter, false)]
	[InlineData(Hunter, true)]
	[InlineData(Actor, false)]
	[InlineData(Actor, true)]
	public void DayHeartbreakShot_PublicTargetResolvesWithoutAnotherReveal(
		MainRoleType shooterRole, bool restore)
	{
		var (game, seats) = PendingHeartbreakShot(shooterRole, dayVote: true, publicTarget: true);
		if (restore)
		{
			game = Restore(game);
		}
		var target = seats[7];
		var state = game.GetGameState()!;
		state.GetPlayerState(target).PubliclyRevealedRole.Should().Be(VillagerVillager);
		var shot = ExpectType<SelectPlayersInstruction>(game.GetCurrentInstruction());
		shot.Semantic.Should().Be(SelectHunterFinalShotTarget);
		var response = shot.CreateResponse([target]);

		var finished = ExpectSuccessWithType<FinishedGameConfirmationInstruction>(
			game.Process(response));

		finished.VictoryCheckWindow.Should().Be(VictoryCheckWindow.PreNight);
		finished.GameResult.Should().Be(new SingleFactionGameResult(Faction.Werewolf));
		state.GetPlayerState(target).Health.Should().Be(PlayerHealth.Dead);
		state.GameHistoryLog.OfType<RoleRevealLogEntry>()
			.SelectMany(entry => entry.RevealedRoles.Keys)
			.Should().Equal(seats[5], seats[4], seats[3]);
		state.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
			.Select(entry => (entry.PlayerId, entry.Reason)).Should().Equal(
				(seats[5], EliminationReason.WerewolfAttack),
				(seats[4], EliminationReason.DayVote),
				(seats[3], EliminationReason.LoversHeartbreak),
				(target, shooterRole == Actor
					? EliminationReason.EventElimination
					: EliminationReason.HunterShot));
		var recovered = Restore(game);
		recovered.Process(response).IsSuccess.Should().BeFalse();
		recovered.GetGameState()!.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
			.Should().ContainSingle(entry => entry.PlayerId == target);
	}

	[Theory]
	[InlineData(Hunter, false)]
	[InlineData(Actor, true)]
	public void CommittedHeartbreakShot_CannotBeReopenedAtTheTargetReveal(
		MainRoleType shooterRole, bool dayVote)
	{
		var (game, seats) = PendingHeartbreakShot(shooterRole, dayVote);
		var shot = ExpectType<SelectPlayersInstruction>(game.GetCurrentInstruction());
		var reveal = ExpectSuccessWithType<AssignRolesInstruction>(
			game.Process(shot.CreateResponse([seats[0]])));
		reveal.AffectedPlayerIds.Should().Equal(seats[0]);

		var payload = RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.WithPendingInstruction(shot).Serialize();
		AssertShotRejected(payload, seats[1]);
	}

	[Fact]
	public void PendingHeartbreakShot_ChangedPresentationIsRejected()
	{
		var (game, seats) = PendingHeartbreakShot(Hunter, dayVote: false);
		var payload = RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.RewritePendingPlayerSelectionPresentation(
				GameStrings.HunterFinalShotSelectionInstruction, GameStrings.HunterRoleName, null)
			.Serialize();
		AssertShotRejected(payload, seats[0]);
	}

	[Fact]
	public void DawnHeartbreakShot_CannotBeClaimedByALaterVote()
	{
		var (game, seats) = PendingHeartbreakShot(Hunter, dayVote: false);
		var shot = ExpectType<SelectPlayersInstruction>(game.GetCurrentInstruction());
		var target = ExpectSuccessWithType<AssignRolesInstruction>(
			game.Process(shot.CreateResponse([seats[0]])));
		var debate = ExpectSuccessWithType<ConfirmationInstruction>(
			game.Process(target.CreateObservedRoleResponse(new() { [seats[0]] = SimpleWerewolf })));
		var vote = ExpectSuccessWithType<SelectPlayersInstruction>(
			game.Process(debate.CreateResponse()));
		var reveal = ExpectSuccessWithType<AssignRolesInstruction>(
			game.Process(vote.CreateResponse([seats[5]])));
		var announcement = ExpectSuccessWithType<ConfirmationInstruction>(
			game.Process(reveal.CreateObservedRoleResponse(new() { [seats[5]] = SimpleVillager })));
		announcement.Semantic.Should().Be(AnnounceDayElimination);

		// Even a selector updated to match the new living roster has no Hunter in this Vote.
		var misplaced = new SelectPlayersInstruction(
			SelectHunterFinalShotTarget, [seats[1], seats[2], seats[6], seats[7]],
			NumberRangeConstraint.Single, shot.PublicAnnouncement,
			affectedPlayerIds: shot.AffectedPlayerIds, instructionId: shot.InstructionId);
		var payload = RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.WithPendingInstruction(misplaced).Serialize();
		AssertShotRejected(payload, seats[1]);
	}

	[Fact]
	public void ActorDeclines_WolfAttackCausesNoHeartbreak()
	{
		var game = StartNightOne(Actor);
		var session = game.GetGameState()!;
		var seats = session.GetPlayers().Select(player => player.Id).ToArray();
		var (wolf, actor, victim) = (seats[0], seats[1], seats[2]);

		var observation = ExpectSuccessWithType<SelectPlayersInstruction>(
			game.CompleteActorNightAction(actor, setupCardId: null));
		observation.Semantic.Should().Be(ObserveWerewolfFactionAgentGroup);
		var debate = ExpectSuccessWithType<ConfirmationInstruction>(
			AttackAndRevealVillager(game, wolf, victim));

		debate.Semantic.Should().Be(StartDayDebate);
		session.GetModeratorSpentActorSetupCards().Should().BeEmpty();
		session.GetPlayers().Should().NotContain(player =>
			player.State.HasStatusEffect(StatusEffectTypes.Lovers));
		var elimination = session.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
			.Should().ContainSingle().Subject;
		elimination.PlayerId.Should().Be(victim);
		elimination.Reason.Should().Be(EliminationReason.WerewolfAttack);
	}

	private static void AssertShotRejected(string payload, Guid targetId)
	{
		var service = new GameService();
		var id = service.RehydrateSession(payload);
		var shot = ExpectType<SelectPlayersInstruction>(service.GetCurrentInstruction(id));
		var response = shot.CreateResponse([targetId]);
		var before = service.SerializeSession(id);
		var state = service.GetGameStateView(id)!;
		var phase = state.GetCurrentPhase();
		var history = state.GameHistoryLog.ToArray();

		var process = () => service.ProcessInstruction(id, response);

		process.Should().Throw<InvalidOperationException>();
		service.SerializeSession(id).Should().Be(before);
		state.GetCurrentPhase().Should().Be(phase);
		state.GameHistoryLog.OfType<RoleRevealLogEntry>()
			.Should().Equal(history.OfType<RoleRevealLogEntry>());
		state.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
			.Should().Equal(history.OfType<PlayerEliminatedLogEntry>());
		service.GetCurrentInstruction(id).Should().BeEquivalentTo(shot);
	}

	private static (GameTestBuilder Game, Guid[] Seats) PendingHeartbreakShot(
		MainRoleType shooterRole, bool dayVote, bool publicTarget = false)
	{
		var game = GameTestBuilder.Create().WithPlayers(8).WithRoles(
			SimpleWerewolf, SimpleWerewolf, Cupid, shooterRole,
			SimpleVillager, SimpleVillager, SimpleVillager, publicTarget ? VillagerVillager : SimpleVillager);
		if (shooterRole == Actor)
		{
			game.WithActorSetupCards(new ActorSetupCards([Hunter, Seer, Defender]));
		}
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		var (cupid, shooter, partner) = (seats[2], seats[3], seats[4]);
		var start = game.ConfirmGameStart();
		if (publicTarget)
		{
			var observation = ExpectSuccessWithType<SelectPlayersInstruction>(start);
			observation.Semantic.Should().Be(ObserveVillagerVillagerFromDeal);
			game.Process(observation.CreateResponse([seats[7]])).IsSuccess.Should().BeTrue();
		}
		game.ConfirmNightStart().IsSuccess.Should().BeTrue();
		if (shooterRole == Actor)
		{
			var hunter = game.GetGameState()!.GetModeratorActorSetupCards().Cards
				.Single(card => card.PrintedRole == Hunter);
			game.CompleteActorNightAction(shooter, hunter.Id).IsSuccess.Should().BeTrue();
		}
		var wake = WakeMatchmaker(game, Cupid, cupid);
		var selection = ExpectSuccessWithType<SelectPlayersInstruction>(
			game.Process(wake.CreateResponse()));
		var recognition = ExpectSuccessWithType<ConfirmationInstruction>(
			game.Process(selection.CreateResponse([shooter, partner])));
		var sleep = ExpectSuccessWithType<ConfirmationInstruction>(
			game.Process(recognition.CreateResponse()));
		game.Process(sleep.CreateResponse()).IsSuccess.Should().BeTrue();

		var victim = dayVote ? seats[5] : partner;
		var finish = ExpectSuccessWithType<ConfirmationInstruction>(
			game.CompleteWerewolfNightAction([seats[0], seats[1]], victim));
		var reveal = ExpectSuccessWithType<AssignRolesInstruction>(
			game.Process(finish.CreateResponse()));
		var result = game.Process(reveal.CreateObservedRoleResponse(
			new() { [victim] = SimpleVillager }));
		if (dayVote)
		{
			var debate = ExpectSuccessWithType<ConfirmationInstruction>(result);
			var vote = ExpectSuccessWithType<SelectPlayersInstruction>(
				game.Process(debate.CreateResponse()));
			var voted = ExpectSuccessWithType<AssignRolesInstruction>(
				game.Process(vote.CreateResponse([partner])));
			var announce = ExpectSuccessWithType<ConfirmationInstruction>(
				game.Process(voted.CreateObservedRoleResponse(new() { [partner] = SimpleVillager })));
			result = game.Process(announce.CreateResponse());
		}

		var heartbreak = ExpectSuccessWithType<ModeratorInstruction>(result);
		heartbreak.Semantic.Should().Be(AssignEliminationCascadeRoles);
		heartbreak.AffectedPlayerIds.Should().Equal(shooter);
		var response = shooterRole == Actor
			? ExpectType<ConfirmationInstruction>(heartbreak).CreateResponse()
			: ExpectType<AssignRolesInstruction>(heartbreak)
				.CreateObservedRoleResponse(new() { [shooter] = Hunter });
		game.Process(response).IsSuccess.Should().BeTrue();
		return (game, seats);
	}

	private static GameTestBuilder StartNightOne(MainRoleType matchmaker)
	{
		var service = new GameService();
		var first = service.StartNewGame(new GameSessionConfig(
			["Wolf", "Matchmaker", "A", "B", "C", "D", "E"],
			[SimpleWerewolf, matchmaker, SimpleVillager, SimpleVillager,
				SimpleVillager, SimpleVillager, SimpleVillager],
			matchmaker == Actor ? new ActorSetupCards([Cupid, Seer, Defender]) : null));
		var game = GameTestBuilder.ForExistingGame(service, first.GameGuid);
		game.Process(first.CreateResponse()).IsSuccess.Should().BeTrue();
		game.ConfirmNightStart().IsSuccess.Should().BeTrue();
		return game;
	}

	private static ConfirmationInstruction WakeMatchmaker(
		GameTestBuilder game, MainRoleType matchmaker, Guid holder)
	{
		if (matchmaker == Actor)
		{
			var cupid = game.GetGameState()!.GetModeratorActorSetupCards().Cards
				.Single(card => card.PrintedRole == Cupid);
			return ExpectSuccessWithType<ConfirmationInstruction>(
				game.CompleteActorNightAction(holder, cupid.Id));
		}

		var identify = ExpectType<SelectPlayersInstruction>(game.GetCurrentInstruction());
		identify.RoleIdentification.Should().Be(Cupid);
		return ExpectSuccessWithType<ConfirmationInstruction>(
			game.Process(identify.CreateResponse([holder])));
	}

	private static ProcessResult AttackAndRevealVillager(
		GameTestBuilder game, Guid wolf, Guid victim)
	{
		var finish = ExpectSuccessWithType<ConfirmationInstruction>(
			game.CompleteWerewolfNightAction([wolf], victim));
		var reveal = ExpectSuccessWithType<AssignRolesInstruction>(
			game.Process(finish.CreateResponse()));
		reveal.AffectedPlayerIds.Should().Equal(victim);
		return game.Process(reveal.CreateResponse([]));
	}

	private static GameTestBuilder Restore(GameTestBuilder game)
	{
		var service = new GameService();
		var id = service.RehydrateSession(game.SerializeSession());
		service.GetCurrentInstruction(id).Should().BeEquivalentTo(game.GetCurrentInstruction());
		return GameTestBuilder.ForExistingGame(service, id);
	}
}
