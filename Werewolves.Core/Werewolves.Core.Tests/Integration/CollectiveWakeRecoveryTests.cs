using System.Text.Json.Nodes;
using FluentAssertions;
using Werewolves.Core.GameLogic.RolePowers;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.StateModels.Core;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Resources;
using Werewolves.Core.Tests.Helpers;
using Xunit;
using static Werewolves.Core.StateModels.Enums.MainRoleType;
using static Werewolves.Core.StateModels.Enums.ModeratorInstructionSemantic;

namespace Werewolves.Core.Tests.Integration;

public sealed class CollectiveWakeRecoveryTests
{
	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	public void LoneWolfFather_AfterProtection_ActsWithThePackThenIndividually(int restores)
	{
		var (game, seats) = StartAtSecondCollectiveWake();
		game = Resume(game, restores);
		game.GetCurrentInstruction()!.SoundEffects.Should().Equal(SoundEffectsEnum.WolfHowl);
		Attack(game, seats[0], seats[3]);
		var individual = Confirm(game, WakeRole);
		individual.AffectedPlayerIds.Should().Equal(seats[0]);
		individual.SoundEffects.Should().BeEmpty();
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Decline);
		Confirm(game, PutRoleToSleep);
		RevealVillagerAtDawn(game, seats[3]);
		var state = game.GetGameState()!;
		state.GetPlayers().Where(p => p.State.Health == PlayerHealth.Dead)
			.Select(p => p.Id).Should().Equal(seats[3]);
		state.GameHistoryLog.OfType<NightActionLogEntry>().Where(entry => entry.TurnNumber == 2)
			.Select(entry => (entry.ActionType, entry.TargetIds!.Single()))
			.Should().Equal((NightActionType.DefenderProtect, seats[0]),
				(NightActionType.WerewolfVictimSelection, seats[3]));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	public void BigBadWolf_AfterProtection_SeparatesTheTwoAttacks(int restores)
	{
		var (game, seats) = StartAfterFirstCollectiveAttack(BigBadWolf);
		Select(game, SelectBigBadWolfTarget, seats[4]);
		Confirm(game, PutRoleToSleep);
		RevealVillagerAtDawn(game, seats[4]);
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote);
		BeginNightWithProtection(game, seats[1]);
		game = Resume(game, restores);
		Attack(game, seats[0], seats[3]);
		var individual = Confirm(game, WakeRole);
		individual.PublicAnnouncement.Should().Be(GameStrings.RoleWakesUp.Format(GameStrings.BigBadWolfRoleName));
		Select(game, SelectBigBadWolfTarget, seats[1]);
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.WithRecoveryCursors().WithPendingInstruction(individual));
		game = Resume(game, restores);
		Confirm(game, PutRoleToSleep).PublicAnnouncement.Should().Be(
			GameStrings.RoleGoesToSleepSingle.Format(GameStrings.BigBadWolfRoleName));
		RevealVillagerAtDawn(game, seats[3]);
		game.GetGameState()!.GetPlayerState(seats[1]).Health.Should().Be(PlayerHealth.Alive);
		game.GetGameState()!.GameHistoryLog.OfType<NightActionLogEntry>()
			.Where(entry => entry.TurnNumber == 2).Select(entry => entry.ActionType)
			.Should().Equal(NightActionType.DefenderProtect, NightActionType.WerewolfVictimSelection,
				NightActionType.BigBadWolfVictimSelection);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	public void WhiteWerewolf_WithNoOtherAgent_StillWakesAndSleepsAlone(int restores)
	{
		var (game, seats) = StartAtWhiteWerewolfCollectiveWake();
		game = Resume(game, restores);
		Attack(game, seats[0], seats[3]);
		Confirm(game, WakeRole).PublicAnnouncement.Should().Be(
			GameStrings.RoleWakesUp.Format(GameStrings.WhiteWerewolfRoleName));
		Confirm(game, PutRoleToSleep).PublicAnnouncement.Should().Be(
			GameStrings.RoleGoesToSleepSingle.Format(GameStrings.WhiteWerewolfRoleName));
		Confirm(game, FinishNightActions);
		game.GetCurrentInstruction()!.Semantic.Should().Be(StartDayDebate);
		game.GetGameState()!.GetPlayers().Where(p => p.State.Health == PlayerHealth.Dead)
			.Select(p => p.Id).Should().Equal(seats[2]);
	}

	[Theory]
	[InlineData(Defender, 0)]
	[InlineData(Defender, 1)]
	[InlineData(Defender, 2)]
	[InlineData(Witch, 0)]
	[InlineData(Witch, 1)]
	[InlineData(Witch, 2)]
	public void InfectedLastAgent_AfterProtection_KeepsTheirIndividualCall(MainRoleType holder, int restores)
	{
		var infectedSeat = holder == Defender ? 1 : 2;
		var (game, seats) = StartAfterFirstCollectiveAttack(AccursedWolfFather,
			holder == Witch ? Witch : SimpleVillager, infectedSeat);
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Infect);
		Confirm(game, PutRoleToSleep);
		if (holder == Witch)
		{
			Select(game, IdentifyRoleHolders, seats[2]);
			Select(game, SelectWitchHealingTarget);
			Select(game, SelectWitchPoisonTarget);
			Confirm(game, PutRoleToSleep);
		}
		Confirm(game, FinishNightActions);
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote, seats[0]);
		Confirm(game, AssignDayVoteTargetRole);
		Confirm(game, AnnounceDayElimination);
		BeginNightWithProtection(game, seats[3]);
		game = Resume(game, restores);
		Attack(game, seats[infectedSeat], seats[3]);
		if (holder == Witch)
		{
			Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[2]);
			Select(game, SelectWitchHealingTarget, seats[3]);
			Select(game, SelectWitchPoisonTarget);
			Confirm(game, PutRoleToSleep);
		}
		Confirm(game, FinishNightActions);
		game.GetCurrentInstruction()!.Semantic.Should().Be(StartDayDebate);
		var state = game.GetGameState()!;
		state.GetPlayerState(seats[infectedSeat]).HasStatusEffect(StatusEffectTypes.LycanthropyInfection)
			.Should().BeTrue();
		state.GetPlayers().Where(p => p.State.Health == PlayerHealth.Dead)
			.Select(p => p.Id).Should().Equal(seats[0]);
		NightActionType[] expected = holder == Witch
			? [NightActionType.DefenderProtect, NightActionType.WerewolfVictimSelection, NightActionType.WitchSave]
			: [NightActionType.DefenderProtect, NightActionType.WerewolfVictimSelection];
		state.GameHistoryLog.OfType<NightActionLogEntry>().Where(entry => entry.TurnNumber == 2)
			.Select(entry => entry.ActionType).Should().Equal(expected);
	}

	[Theory]
	[InlineData(Piper)]
	[InlineData(Fox)]
	[InlineData(Witch)]
	public void InfectedLastAgent_CannotRepeatASpentIndividualCall(MainRoleType holder)
	{
		var game = GameTestBuilder.Create().WithPlayers(7)
			.WithRoles(AccursedWolfFather, Defender, holder,
				SimpleVillager, SimpleVillager, SimpleVillager, SimpleVillager);
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		game.ConfirmGameStart();
		game.ConfirmNightStart();
		Select(game, IdentifyRoleHolders, seats[1]);
		Select(game, SelectDefenderTarget, seats[2]);
		Confirm(game, PutRoleToSleep);
		Select(game, ObserveWerewolfFactionAgentGroup, seats[0]);
		Select(game, SelectWerewolfVictim, seats[2]);
		Confirm(game, PutRoleToSleep);
		if (holder == Fox)
		{
			Select(game, IdentifyRoleHolders, seats[2]);
			Confirm(game, WakeRole);
			Select(game, SelectFoxCenter);
			Confirm(game, PutRoleToSleep);
		}
		Select(game, IdentifyRoleHolders, seats[0]);
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Infect);
		Confirm(game, PutRoleToSleep);
		if (holder == Witch)
		{
			Select(game, IdentifyRoleHolders, seats[2]);
			Select(game, SelectWitchHealingTarget);
			Select(game, SelectWitchPoisonTarget);
			Confirm(game, PutRoleToSleep);
		}
		if (holder == Piper)
		{
			Select(game, IdentifyRoleHolders, seats[2]);
			Confirm(game, WakeRole);
			Select(game, SelectPiperTargets, seats[0], seats[3]);
			Confirm(game, PutRoleToSleep);
			Confirm(game, RecognizeCharmedPlayers);
		}
		Confirm(game, FinishNightActions);
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote, seats[0]);
		Confirm(game, AssignDayVoteTargetRole);
		Confirm(game, AnnounceDayElimination);
		BeginNightWithProtection(game, seats[3]);
		game = Resume(game, 2);
		Attack(game, seats[2], seats[3]);
		var wake = Confirm(game, WakeRole);
		wake.AffectedPlayerIds.Should().Equal(seats[2]);
		if (holder == Fox)
		{
			Select(game, SelectFoxCenter, seats[5]);
			Confirm(game, RevealFoxResult).PrivateInstruction.Should().Be(GameStrings.FoxNegativeFeedbackInstruction);
		}
		else if (holder == Witch)
		{
			Select(game, SelectWitchHealingTarget, seats[3]);
			AssertRejected(game, RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
				.WithRecoveryCursors().WithPendingInstruction(wake));
			Select(game, SelectWitchPoisonTarget, seats[6]);
		}
		else
		{
			Select(game, SelectPiperTargets, seats[4], seats[5]);
		}

		AssertRejected(game, RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors().WithPendingInstruction(wake));
		Confirm(game, PutRoleToSleep);
		if (holder == Piper)
		{
			Confirm(game, RecognizeCharmedPlayers);
			Confirm(game, FinishNightActions);
			game.GetCurrentInstruction()!.Semantic.Should().Be(StartDayDebate);
			return;
		}

		if (holder == Witch)
		{
			RevealVillagerAtDawn(game, seats[6]);
		}
		else
		{
			Confirm(game, FinishNightActions);
		}
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote);
		BeginNightWithProtection(game, seats[4]);
		Attack(game, seats[2], seats[4]);
		game.GetCurrentInstruction()!.Semantic.Should().Be(FinishNightActions);
		AssertRejected(game, RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors().WithPendingInstruction(wake));
	}

	[Fact]
	public void AfterTheAttack_TheInfectedActorCannotReopenTheirEarlierCall()
	{
		var game = GameTestBuilder.Create().WithPlayers(7)
			.WithRoles(AccursedWolfFather, Defender, Actor,
				SimpleVillager, SimpleVillager, SimpleVillager, SimpleVillager)
			.WithActorSetupCards(new ActorSetupCards([Seer, Fox, Witch]));
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		game.ConfirmGameStart();
		game.ConfirmNightStart();
		Select(game, IdentifyRoleHolders, seats[2]);
		Choose(game, ChooseActorSetupCard);
		Confirm(game, PutRoleToSleep);
		Select(game, IdentifyRoleHolders, seats[1]);
		Select(game, SelectDefenderTarget, seats[2]);
		Confirm(game, PutRoleToSleep);
		Select(game, ObserveWerewolfFactionAgentGroup, seats[0]);
		Select(game, SelectWerewolfVictim, seats[2]);
		Confirm(game, PutRoleToSleep);
		Select(game, IdentifyRoleHolders, seats[0]);
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Infect);
		Confirm(game, PutRoleToSleep);
		Confirm(game, FinishNightActions);
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote, seats[0]);
		Confirm(game, AssignDayVoteTargetRole);
		Confirm(game, AnnounceDayElimination);
		Confirm(game, StartNight);
		var actor = Confirm(game, WakeRole);
		actor.AffectedPlayerIds.Should().Equal(seats[2]);
		Choose(game, ChooseActorSetupCard);
		Confirm(game, PutRoleToSleep);
		Confirm(game, WakeRole);
		Select(game, SelectDefenderTarget, seats[3]);
		Confirm(game, PutRoleToSleep);
		game = Resume(game, 2);
		Attack(game, seats[2], seats[3]);
		game.GetCurrentInstruction()!.Semantic.Should().Be(FinishNightActions);
		AssertRejected(game, RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors().WithPendingInstruction(actor));
	}

	[Theory]
	[InlineData(false, 0)]
	[InlineData(false, 1)]
	[InlineData(false, 2)]
	[InlineData(true, 2)]
	public void ActorBorrowsSeer_TheFatherStillActsWithTheGroupFirst(bool nativeDefender, int restores)
	{
		var (game, seats) = StartAfterSpendingActorCard(Seer, nativeDefender);
		var afterSpend = game.SerializeSession();
		game = Resume(game, restores);
		if (nativeDefender)
		{
			Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[4]);
			Select(game, SelectDefenderTarget, seats[1]);
			var defenderSleep = Confirm(game, PutRoleToSleep);
			AssertRejected(game, RecoveryPayloadTestDriver.Parse(afterSpend).WithPendingInstruction(defenderSleep));
			game = Resume(game, restores);
		}

		var beforeAttack = game.SerializeSession();
		var collective = Confirm(game, WakeRole);
		collective.PublicAnnouncement.Should().Be(GameStrings.RoleHoldersWakeUp.Format(GameStrings.WerewolvesGroupName));
		collective.AffectedPlayerIds.Should().Equal(seats[0]);
		if (nativeDefender)
		{
			AssertRejected(game, RecoveryPayloadTestDriver.Parse(afterSpend).WithPendingInstruction(collective));
		}
		var victim = Select(game, SelectWerewolfVictim, seats[2]);
		if (nativeDefender)
		{
			AssertRejected(game, RecoveryPayloadTestDriver.Parse(afterSpend).WithPendingInstruction(victim))
				.Should().Be(GameStrings.ActorBorrowedRolePowerInvalidResponse);
		}
		Confirm(game, PutRoleToSleep);
		var father = Confirm(game, WakeRole);
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(beforeAttack).WithPendingInstruction(father));
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Decline);
		Confirm(game, PutRoleToSleep);
		var actor = Confirm(game, WakeRole);
		actor.AffectedPlayerIds.Should().Equal(seats[1]);
		actor.PublicAnnouncement.Should().Be(GameStrings.RoleWakesUp.Format(GameStrings.ActorRoleName));
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(beforeAttack).WithPendingInstruction(actor))
			.Should().Be(GameStrings.ActorBorrowedRolePowerInvalidResponse);
		if (nativeDefender)
		{
			AssertRejected(game, RecoveryPayloadTestDriver.Parse(afterSpend).WithPendingInstruction(actor))
				.Should().Be(GameStrings.ActorBorrowedRolePowerInvalidResponse);
		}
		var seer = Select(game, SelectSeerTarget, seats[0]);
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(beforeAttack).WithPendingInstruction(seer))
			.Should().Be(GameStrings.ActorBorrowedRolePowerInvalidResponse);
		Confirm(game, RevealSeerResult);
		Confirm(game, PutRoleToSleep);
		RevealVillagerAtDawn(game, seats[2]);
		var state = game.GetGameState()!;
		state.GetModeratorActiveActorBorrowedRolePowerActivation()!.SourceRole.Should().Be(Seer);
		state.GameHistoryLog.OfType<NightActionLogEntry>().Should().ContainSingle(entry =>
			entry.ActionType == NightActionType.WerewolfVictimSelection && entry.TurnNumber == 2)
			.Which.TargetIds.Should().Equal(seats[2]);
	}

	[Fact]
	public void ActorSpend_DefenderWithoutChoiceRestoresAndSleepsBeforeTheGroup()
	{
		var policy = new LaterDefenderDeniedPolicy();
		var (game, seats) = StartAfterSpendingActorCard(Seer, nativeDefender: true, policy);
		var wake = Confirm(game, WakeRole);
		wake.AffectedPlayerIds.Should().Equal(seats[4]);
		var sleep = InstructionAssert.ExpectType<ConfirmationInstruction>(game.GetCurrentInstruction());
		sleep.Semantic.Should().Be(PutRoleToSleep);
		var payload = game.SerializeSession();

		// A save at the no-choice sleep keeps the Defender wake, and the
		// same denied power sleeps again in a fresh service.
		var fresh = new GameService(policy);
		fresh.RehydrateSession(payload).Should().Be(game.GameId);
		game = GameTestBuilder.ForExistingGame(fresh, game.GameId);
		game.GetCurrentInstruction().Should().BeEquivalentTo(wake);
		game.SerializeSession().Should().Be(payload);
		Confirm(game, WakeRole);
		Confirm(game, PutRoleToSleep);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[0]);
		game.GetGameState()!.GameHistoryLog.OfType<NightActionLogEntry>()
			.Should().NotContain(entry => entry.ActionType == NightActionType.DefenderProtect && entry.TurnNumber == 2);
	}

	[Theory]
	[InlineData(TwoSisters)]
	[InlineData(ThreeBrothers)]
	public void ThirdNight_ActorSpendCannotSkipSiblingCommunication(MainRoleType family)
	{
		var cards = new ActorSetupCards([Seer, Fox, Witch]);
		var game = GameTestBuilder.Create().WithPlayers(8)
			.WithRoles(AccursedWolfFather, Actor, family, family,
				family == ThreeBrothers ? family : SimpleVillager, SimpleVillager, SimpleVillager, SimpleVillager)
			.WithActorSetupCards(cards);
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		game.ConfirmGameStart();
		for (var night = 1; night <= 2; night++)
		{
			Confirm(game, StartNight);
			game.CompleteActorNightAction(seats[1], null).IsSuccess.Should().BeTrue();
			if (night == 1)
			{
				Select(game, IdentifyRoleHolders,
					family == ThreeBrothers ? [seats[2], seats[3], seats[4]] : [seats[2], seats[3]]);
				Confirm(game, RecognizeRoleHolders);
				Confirm(game, PutRoleToSleep);
			}
			game.CompleteWerewolfNightAction([seats[0]], seats[4 + night]).IsSuccess.Should().BeTrue();
			game.CompleteAccursedWolfFatherNightAction(seats[0], false).IsSuccess.Should().BeTrue();
			RevealVillagerAtDawn(game, seats[4 + night]);
			Confirm(game, StartDayDebate);
			Select(game, RecordDayVote);
		}

		Confirm(game, StartNight);
		var seer = cards.Cards.Single(card => card.PrintedRole == Seer);
		game.CompleteActorNightAction(seats[1], seer.Id).IsSuccess.Should().BeTrue();
		var save = game.SerializeSession();
		game = Resume(game, 2);
		var communication = Confirm(game, CommunicateAsRoleHolders);

		// A save at the sibling sleep keeps the scheduled communication.
		var fresh = new GameService();
		fresh.RehydrateSession(game.SerializeSession()).Should().Be(game.GameId);
		game = GameTestBuilder.ForExistingGame(fresh, game.GameId);
		game.GetCurrentInstruction().Should().BeEquivalentTo(communication);
		Confirm(game, CommunicateAsRoleHolders);
		Confirm(game, PutRoleToSleep);
		var group = Confirm(game, WakeRole);
		group.AffectedPlayerIds.Should().Equal(seats[0]);
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(save).WithPendingInstruction(group));
		Select(game, SelectWerewolfVictim, seats[7]);
		Confirm(game, PutRoleToSleep);
		game.CompleteAccursedWolfFatherNightAction(seats[0], false).IsSuccess.Should().BeTrue();
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[1]);
		Select(game, SelectSeerTarget, seats[0]);
		Confirm(game, RevealSeerResult);
		Confirm(game, PutRoleToSleep);
		RevealVillagerAtDawn(game, seats[7]);
	}

	[Theory]
	[InlineData(StutteringJudge)]
	[InlineData(Cupid)]
	public void BorrowedSetup_ComesBeforeTheCollective(MainRoleType source)
	{
		var (game, seats) = StartAfterSpendingActorCard(source);
		var afterSpend = game.SerializeSession();
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(afterSpend).ReplacePendingConfirmationWithPlayerSelection())
			.Should().Be(GameStrings.ActorBorrowedRolePowerInvalidResponse);
		game = Resume(game, 2);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[1]);
		if (source == StutteringJudge)
		{
			Confirm(game, EstablishStutteringJudgeSignal);
		}
		else
		{
			Select(game, SelectCupidLovers, seats[1], seats[4]);
			Confirm(game, RecognizeLovers);
		}
		game = Resume(game, 2);
		Confirm(game, PutRoleToSleep);
		var collective = Confirm(game, WakeRole);
		collective.AffectedPlayerIds.Should().Equal(seats[0]);
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(afterSpend).WithPendingInstruction(collective));
		Select(game, SelectWerewolfVictim, seats[2]);
		Confirm(game, PutRoleToSleep);
		Confirm(game, WakeRole);
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Decline);
		Confirm(game, PutRoleToSleep);
		RevealVillagerAtDawn(game, seats[2]);
	}

	[Fact]
	public void BorrowedDefender_AfterProtection_PreservesTheLittleGirlGuidance()
	{
		var (game, seats) = StartAfterSpendingActorCard(Defender);
		var afterSpend = game.SerializeSession();
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(afterSpend).ReplacePendingConfirmationWithPlayerSelection())
			.Should().Be(GameStrings.ActorBorrowedRolePowerInvalidResponse);
		game = Resume(game, 2);
		var actorWake = Confirm(game, WakeRole);
		actorWake.AffectedPlayerIds.Should().Equal(seats[1]);
		var protect = Select(game, SelectDefenderTarget, seats[2]);
		var sleep = Confirm(game, PutRoleToSleep);
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.WithPendingInstruction(protect));
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(afterSpend).WithPendingInstruction(sleep));

		game = Resume(game, 2);
		var collective = Confirm(game, WakeRole);
		collective.PrivateInstruction.Should().Be(GameStrings.LittleGirlOpeningGuidance);
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(afterSpend).WithPendingInstruction(collective));
		Select(game, SelectWerewolfVictim, seats[2]);
		AssertRejected(game, RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors().WithPendingInstruction(actorWake))
			.Should().Be(GameStrings.ActorBorrowedRolePowerInvalidResponse);
		Confirm(game, PutRoleToSleep).PrivateInstruction.Should().Be(GameStrings.LittleGirlClosingGuidance);
		Confirm(game, WakeRole);
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Decline);
		Confirm(game, PutRoleToSleep);
		Confirm(game, FinishNightActions);
		game.GetCurrentInstruction()!.Semantic.Should().Be(StartDayDebate);
		game.GetGameState()!.GetPlayerState(seats[2]).Health.Should().Be(PlayerHealth.Alive);
	}

	[Fact]
	public void PrivateVictimSelection_CannotAcquireAPublicCueFromSavedPresentation()
	{
		var game = GameTestBuilder.Create().WithSimpleGame(5, 1, includeSeer: false);
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		game.ConfirmGameStart();
		game.ConfirmNightStart();
		Select(game, ObserveWerewolfFactionAgentGroup, seats[0]);
		var save = JsonNode.Parse(game.SerializeSession())!;
		save["PendingInstruction"]![nameof(ModeratorInstruction.SoundEffects)] = new JsonArray(nameof(SoundEffectsEnum.WolfHowl));

		var fresh = new GameService();
		fresh.RehydrateSession(save.ToJsonString()).Should().Be(game.GameId);
		game = GameTestBuilder.ForExistingGame(fresh, game.GameId);
		game.GetCurrentInstruction()!.SoundEffects.Should().BeEmpty();
		Select(game, SelectWerewolfVictim, seats[2]);
		Confirm(game, PutRoleToSleep);
	}

	[Fact]
	public void CollectiveWake_SavedBeforeHowlsWereAvailable_StillAdvancesToVictimSelection()
	{
		var (game, seats) = StartAtSecondCollectiveWake();
		var legacy = RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.RewritePendingConfirmationPresentation(null, []);
		var fresh = new GameService();
		fresh.RehydrateSession(legacy.Serialize()).Should().Be(game.GameId);
		game = GameTestBuilder.ForExistingGame(fresh, game.GameId);

		Attack(game, seats[0], seats[3]);
	}

	[Fact]
	public void AfterProtection_RejectsContradictoryEvidenceOrAnotherCallForTheSameAgent()
	{
		var (game, seats) = StartAtSecondCollectiveWake();
		var save = game.SerializeSession();
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(save)
			.DowngradeLatestRecurringCommitToLegacyNightAction());
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(save)
			.RemoveLatestNightAction(NightActionType.DefenderProtect));
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationAffectedPlayer(seats[1]));
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationLocalizedText(
				GameStrings.RoleWakesUp.Format(GameStrings.AccursedWolfFatherRoleName), null));
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationPresentation(GameStrings.LittleGirlOpeningGuidance, null));
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationPresentation(null, [SoundEffectsEnum.BearGrowl]));
		var wake = InstructionAssert.ExpectType<ConfirmationInstruction>(game.GetCurrentInstruction());
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(save).WithPendingInstruction(new ConfirmationInstruction(
			wake.Semantic, wake.PublicAnnouncement, wake.PrivateInstruction, [], wake.InstructionId)));
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(save).WithPendingInstruction(new ConfirmationInstruction(
			wake.Semantic, wake.PublicAnnouncement, wake.PrivateInstruction, null, wake.InstructionId)));
	}

	[Fact]
	public void WhiteWerewolf_RejectsSubstitutionsAtTheLaterIndividualWake()
	{
		var (game, seats) = StartAtWhiteWerewolfCollectiveWake();
		Attack(game, seats[0], seats[3]);
		var individual = RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors().Serialize();
		var fresh = new GameService();
		fresh.RehydrateSession(individual).Should().Be(game.GameId);
		game = GameTestBuilder.ForExistingGame(fresh, game.GameId);
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(individual).RewritePendingConfirmationLocalizedText(
			GameStrings.RoleWakesUp.Format(GameStrings.DefenderRoleName), null));
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(individual)
			.RewritePendingConfirmationPresentation(GameStrings.LittleGirlOpeningGuidance, null));
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(individual)
			.RewritePendingConfirmationPresentation(null, [SoundEffectsEnum.BearGrowl]));
		var wake = Confirm(game, WakeRole);
		Confirm(game, PutRoleToSleep);
		Confirm(game, FinishNightActions);
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote);

		BeginNightWithProtection(game, seats[4]);
		Attack(game, seats[0], seats[4]);
		game.GetGameState()!.TurnNumber.Should().Be(3);
		game.GetCurrentInstruction()!.Semantic.Should().Be(FinishNightActions);
		AssertRejected(game, RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors().WithPendingInstruction(wake));
	}

	[Fact]
	public void AfterProtection_CannotSkipTheCollectiveAttackByPresentingSleep()
	{
		var (game, seats) = StartAtSecondCollectiveWake();
		var save = game.SerializeSession();
		Confirm(game, WakeRole);
		Select(game, SelectWerewolfVictim, seats[3]);
		var sleep = Confirm(game, PutRoleToSleep);

		AssertRejected(game, RecoveryPayloadTestDriver.Parse(save).WithPendingInstruction(sleep));
	}

	[Fact]
	public void AfterTheAttack_TheInfectedDefenderCannotReopenTheirProtection()
	{
		var (game, seats) = StartAfterFirstCollectiveAttack(AccursedWolfFather, protectedSeat: 1);
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Infect);
		Confirm(game, PutRoleToSleep);
		Confirm(game, FinishNightActions);
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote, seats[0]);
		Confirm(game, AssignDayVoteTargetRole);
		Confirm(game, AnnounceDayElimination);
		var (defender, _) = BeginNightWithProtection(game, seats[3]);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[1]);
		Select(game, SelectWerewolfVictim, seats[3]);
		AssertRejected(game, RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors().WithPendingInstruction(defender));
	}

	[Fact]
	public void PlainWerewolf_CannotReopenProtectionOrARecordedAttack()
	{
		var (game, seats) = StartAfterFirstCollectiveAttack(SimpleWerewolf);
		Confirm(game, FinishNightActions);
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote);
		var (_, protect) = BeginNightWithProtection(game, seats[3]);
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.WithPendingInstruction(protect));
		game = Resume(game, 2);
		var wake = Confirm(game, WakeRole);
		var attack = Select(game, SelectWerewolfVictim, seats[3]);

		AssertRejected(game, RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors().WithPendingInstruction(wake));
		AssertRejected(game, RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors().WithPendingInstruction(attack));
		Confirm(game, PutRoleToSleep);
		Confirm(game, FinishNightActions);
		game.GetCurrentInstruction()!.Semantic.Should().Be(StartDayDebate);
		game.GetGameState()!.GetPlayerState(seats[3]).Health.Should().Be(PlayerHealth.Alive);
	}

	[Fact]
	public void AfterVictimSelection_OnlyTheIndividualWakeCanContinueToInfection()
	{
		var (game, seats) = StartAtSecondCollectiveWake();
		var collective = Confirm(game, WakeRole);
		var attack = InstructionAssert.ExpectType<SelectPlayersInstruction>(game.GetCurrentInstruction());
		attack.SelectablePlayerIds.Should().BeEquivalentTo(seats.Skip(1));
		var choice = attack.CreateResponse([seats[3]]);
		Action staleWake = () => game.Process(collective.CreateResponse());
		staleWake.Should().Throw<InvalidOperationException>();
		game.GetCurrentInstruction().Should().BeEquivalentTo(attack);
		game.Process(choice).IsSuccess.Should().BeTrue();
		Confirm(game, PutRoleToSleep);

		// The individual wake is transient. Exercise its declared wait without
		// treating it as a new checkpoint.
		var candidate = RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors();
		var fresh = new GameService();
		fresh.RehydrateSession(candidate.Serialize()).Should().Be(game.GameId);
		AssertRejected(game, candidate.WithPendingInstruction(collective));
		game = GameTestBuilder.ForExistingGame(fresh, game.GameId);
		var individual = InstructionAssert.ExpectType<ConfirmationInstruction>(game.GetCurrentInstruction());
		Action staleChoice = () => game.Process(choice);
		staleChoice.Should().Throw<InvalidOperationException>();
		game.GetCurrentInstruction().Should().BeEquivalentTo(individual);
		Confirm(game, WakeRole).PublicAnnouncement.Should().Be(
			GameStrings.RoleWakesUp.Format(GameStrings.AccursedWolfFatherRoleName));
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Infect);
		AssertRejected(game, RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.WithRecoveryCursors().WithPendingInstruction(individual));
		game = Resume(game, 2);
		Confirm(game, PutRoleToSleep).PublicAnnouncement.Should().Be(
			GameStrings.RoleGoesToSleepSingle.Format(GameStrings.AccursedWolfFatherRoleName));
		Confirm(game, FinishNightActions);
		game.GetCurrentInstruction()!.Semantic.Should().Be(StartDayDebate);
		game.GetGameState()!.GetPlayerState(seats[3]).HasStatusEffect(StatusEffectTypes.LycanthropyInfection)
			.Should().BeTrue();

		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote, seats[3]);
		var reveal = InstructionAssert.ExpectType<AssignRolesInstruction>(game.GetCurrentInstruction());
		game.Process(reveal.CreateObservedRoleResponse(new() { [seats[3]] = SimpleVillager }))
			.IsSuccess.Should().BeTrue();
		Confirm(game, AnnounceDayElimination);
		BeginNightWithProtection(game, seats[4]);
		Attack(game, seats[0], seats[4]);
		game.GetCurrentInstruction()!.Semantic.Should().Be(FinishNightActions);
		AssertRejected(game, RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameState()!)
			.WithRecoveryCursors().WithPendingInstruction(individual));
	}

	private static (GameTestBuilder Game, Guid[] Seats) StartAfterSpendingActorCard(
		MainRoleType source, bool nativeDefender = false, IRolePowerAvailabilityPolicy? policy = null)
	{
		var cards = new ActorSetupCards([source, Fox, Witch]);
		var game = GameTestBuilder.Create().WithOptionalRolePowerAvailabilityPolicy(policy).WithPlayers(5)
			.WithRoles(AccursedWolfFather, Actor, SimpleVillager, SimpleVillager,
				nativeDefender ? Defender : LittleGirl)
			.WithActorSetupCards(cards);
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		game.ConfirmGameStart();
		game.ConfirmNightStart();
		Select(game, IdentifyRoleHolders, seats[1]);
		Choose(game, ChooseActorSetupCard);
		Confirm(game, PutRoleToSleep);
		Select(game, IdentifyRoleHolders, seats[4]);
		if (nativeDefender)
		{
			Select(game, SelectDefenderTarget, seats[0]);
			Confirm(game, PutRoleToSleep);
		}
		Select(game, ObserveWerewolfFactionAgentGroup, seats[0]);
		Select(game, SelectWerewolfVictim, seats[3]);
		Confirm(game, PutRoleToSleep);
		Select(game, IdentifyRoleHolders, seats[0]);
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Decline);
		Confirm(game, PutRoleToSleep);
		RevealVillagerAtDawn(game, seats[3]);
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote);
		Confirm(game, StartNight);
		Confirm(game, WakeRole);
		var card = cards.Cards.Single(c => c.PrintedRole == source);
		Choose(game, ChooseActorSetupCard, card.Id.ToString("D"));
		Confirm(game, PutRoleToSleep);
		return (game, seats);
	}

	private static (GameTestBuilder Game, Guid[] Seats) StartAtWhiteWerewolfCollectiveWake()
	{
		var (game, seats) = StartAfterFirstCollectiveAttack(WhiteWerewolf, SimpleWerewolf, protectedSeat: 4);
		Confirm(game, FinishNightActions);
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote, seats[2]);
		var reveal = InstructionAssert.ExpectType<AssignRolesInstruction>(game.GetCurrentInstruction());
		game.Process(reveal.CreateObservedRoleResponse(new() { [seats[2]] = SimpleWerewolf }))
			.IsSuccess.Should().BeTrue();
		Confirm(game, AnnounceDayElimination);
		BeginNightWithProtection(game, seats[3]);
		return (game, seats);
	}

	private static string AssertRejected(GameTestBuilder game, RecoveryPayloadTestDriver payload)
	{
		var fresh = new GameService();
		Action rehydrate = () => fresh.RehydrateSession(payload.Serialize());
		var failure = rehydrate.Should().Throw<InvalidOperationException>().Which;
		fresh.GetGameStateView(game.GameId).Should().BeNull();
		return failure.Message;
	}

	private static (GameTestBuilder Game, Guid[] Seats) StartAtSecondCollectiveWake()
	{
		var (game, seats) = StartAfterFirstCollectiveAttack(AccursedWolfFather);
		Choose(game, ChooseAccursedWolfFatherInfection, AccursedWolfFatherInfectionOptionIds.Decline);
		Confirm(game, PutRoleToSleep);
		Confirm(game, FinishNightActions);
		Confirm(game, StartDayDebate);
		Select(game, RecordDayVote);
		BeginNightWithProtection(game, seats[0]);
		return (game, seats);
	}

	private static (GameTestBuilder Game, Guid[] Seats) StartAfterFirstCollectiveAttack(
		MainRoleType wolf, MainRoleType third = SimpleVillager, int protectedSeat = 2)
	{
		var game = GameTestBuilder.Create().WithPlayers(5)
			.WithRoles(wolf, Defender, third, SimpleVillager, SimpleVillager);
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		game.ConfirmGameStart();
		game.ConfirmNightStart();
		Select(game, IdentifyRoleHolders, seats[1]);
		Select(game, SelectDefenderTarget, seats[protectedSeat]);
		Confirm(game, PutRoleToSleep);
		Select(game, ObserveWerewolfFactionAgentGroup,
			third == SimpleWerewolf ? [seats[0], seats[2]] : [seats[0]]);
		Select(game, SelectWerewolfVictim, seats[protectedSeat]);
		Confirm(game, PutRoleToSleep);
		if (wolf != SimpleWerewolf)
		{
			Select(game, IdentifyRoleHolders, seats[0]);
		}
		return (game, seats);
	}

	private static (ConfirmationInstruction Wake, SelectPlayersInstruction Selection)
		BeginNightWithProtection(GameTestBuilder game, Guid target)
	{
		Confirm(game, StartNight);
		var defender = Confirm(game, WakeRole);
		defender.PublicAnnouncement.Should().Be(GameStrings.RoleWakesUp.Format(GameStrings.DefenderRoleName));
		var selection = Select(game, SelectDefenderTarget, target);
		Confirm(game, PutRoleToSleep);
		return (defender, selection);
	}

	private static void Attack(GameTestBuilder game, Guid agent, Guid target)
	{
		var pack = Confirm(game, WakeRole);
		pack.PublicAnnouncement.Should().Be(GameStrings.RoleHoldersWakeUp.Format(GameStrings.WerewolvesGroupName));
		pack.AffectedPlayerIds.Should().Equal(agent);
		Select(game, SelectWerewolfVictim, target);
		Confirm(game, PutRoleToSleep).PublicAnnouncement.Should().Be(
			GameStrings.RoleHoldersGoToSleep.Format(GameStrings.WerewolvesGroupName));
	}

	private static void RevealVillagerAtDawn(GameTestBuilder game, Guid victim)
	{
		Confirm(game, FinishNightActions);
		var reveal = InstructionAssert.ExpectType<AssignRolesInstruction>(game.GetCurrentInstruction());
		reveal.SelectableRolesForPlayers.Keys.Should().Equal(victim);
		game.Process(reveal.CreateObservedRoleResponse(new() { [victim] = SimpleVillager }))
			.IsSuccess.Should().BeTrue();
		game.GetCurrentInstruction()!.Semantic.Should().Be(StartDayDebate);
	}

	private static GameTestBuilder Resume(GameTestBuilder game, int restores)
	{
		var pending = game.GetCurrentInstruction();
		for (var i = 0; i < restores; i++)
		{
			var fresh = new GameService();
			fresh.RehydrateSession(game.SerializeSession()).Should().Be(game.GameId);
			game = GameTestBuilder.ForExistingGame(fresh, game.GameId);
			game.GetCurrentInstruction().Should().BeEquivalentTo(pending);
		}
		return game;
	}

	private static void Choose(GameTestBuilder game, ModeratorInstructionSemantic semantic, params string[] choices)
	{
		var options = InstructionAssert.ExpectType<SelectOptionsInstruction>(game.GetCurrentInstruction());
		options.Semantic.Should().Be(semantic);
		game.Process(options.CreateResponse(choices)).IsSuccess.Should().BeTrue();
	}

	private static ConfirmationInstruction Confirm(GameTestBuilder game, ModeratorInstructionSemantic semantic)
	{
		var instruction = InstructionAssert.ExpectType<ConfirmationInstruction>(game.GetCurrentInstruction());
		instruction.Semantic.Should().Be(semantic);
		game.Process(instruction.CreateResponse()).IsSuccess.Should().BeTrue();
		return instruction;
	}

	private static SelectPlayersInstruction Select(
		GameTestBuilder game, ModeratorInstructionSemantic semantic, params Guid[] players)
	{
		var instruction = InstructionAssert.ExpectType<SelectPlayersInstruction>(game.GetCurrentInstruction());
		instruction.Semantic.Should().Be(semantic);
		game.Process(instruction.CreateResponse([.. players])).IsSuccess.Should().BeTrue();
		return instruction;
	}

	private sealed class LaterDefenderDeniedPolicy : IRolePowerAvailabilityPolicy
	{
		public RolePowerAvailabilityResult Evaluate(RolePowerAttempt attempt) =>
			attempt.SourceRole == Defender && attempt.Session.TurnNumber > 1
				? RolePowerAvailabilityResult.Denied
				: RolePowerAvailabilityResult.Allowed;
	}
}
