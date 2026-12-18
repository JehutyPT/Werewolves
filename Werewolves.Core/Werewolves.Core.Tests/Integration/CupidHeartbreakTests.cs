using FluentAssertions;
using Werewolves.Core.GameLogic.Models.InternalMessages;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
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
