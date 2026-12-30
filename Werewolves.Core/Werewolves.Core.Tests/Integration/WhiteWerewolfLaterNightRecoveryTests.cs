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
using static Werewolves.Core.StateModels.Enums.MainRoleType;
using static Werewolves.Core.StateModels.Enums.ModeratorInstructionSemantic;

namespace Werewolves.Core.Tests.Integration;

public sealed class WhiteWerewolfLaterNightRecoveryTests
{
	[Theory]
	[InlineData(0, false)]
	[InlineData(1, false)]
	[InlineData(1, true)]
	[InlineData(2, false)]
	[InlineData(2, true)]
	public void CommittedAttack_RestoresBigBadWolfThroughWhiteVictory(
		int restores, bool saveAtTarget)
	{
		var (game, seats, _, _) = StartAtWhiteSleep();
		var sleep = Confirm(game, PutRoleToSleep);
		var wake = InstructionAssert.ExpectType<ConfirmationInstruction>(
			game.GetCurrentInstruction());
		wake.Semantic.Should().Be(WakeRole);
		wake.AffectedPlayerIds.Should().Equal(seats[0]);
		if (saveAtTarget)
		{
			Confirm(game, WakeRole);
			game.GetCurrentInstruction()!.Semantic.Should().Be(SelectBigBadWolfTarget);
		}

		// Acknowledging a wake is transient. Both saves resume the wake.
		game = Resume(game, wake, restores);
		Action stale = () => game.Process(sleep.CreateResponse());
		stale.Should().Throw<InvalidOperationException>();
		game.GetCurrentInstruction().Should().BeEquivalentTo(wake);
		Confirm(game, WakeRole);
		var target = Select(game, SelectBigBadWolfTarget, seats[5]);
		target.SelectablePlayerIds.Should().Equal(seats[5]);
		target.AffectedPlayerIds.Should().Equal(seats[0]);
		Confirm(game, PutRoleToSleep);
		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();

		var log = game.GetGameState()!.GameHistoryLog;
		log.OfType<RecurringRolePowerCommittedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.ActionType == NightActionType.WhiteWerewolfVictimSelection)
			.Which.TargetIds.Should().Equal(seats[0]);
		log.OfType<PlayerEliminatedLogEntry>().Where(entry => entry.TurnNumber == 2)
			.Select(entry => entry.PlayerId)
			.Should().BeEquivalentTo([seats[0], seats[4], seats[5]]);
		game.GetGameState()!.GetPlayers().Where(player => player.State.Health == PlayerHealth.Alive)
			.Select(player => player.Id).Should().Equal(seats[1]);
		game.GetCurrentInstruction().Should()
			.BeOfType<FinishedGameConfirmationInstruction>().Which
			.GameResult.Should().BeOfType<SingleFactionGameResult>().Which
			.Faction.Should().Be(Faction.WhiteWerewolf);
	}

	[Fact]
	public void CommittedAttack_NoOtherNonAgent_BigBadWolfSleepsWithoutSelecting()
	{
		var (game, seats, _, _) = StartAtWhiteSleep(SimpleWerewolf);
		Confirm(game, PutRoleToSleep);
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[0]);
		Confirm(game, PutRoleToSleep).AffectedPlayerIds.Should().Equal(seats[0]);
		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();

		var log = game.GetGameState()!.GameHistoryLog;
		log.OfType<NightActionLogEntry>().Should().NotContain(entry =>
			entry.TurnNumber == 2 && entry.ActionType == NightActionType.BigBadWolfVictimSelection);
		log.OfType<PlayerEliminatedLogEntry>().Where(entry => entry.TurnNumber == 2)
			.Select(entry => entry.PlayerId).Should().BeEquivalentTo([seats[0], seats[4]]);
	}

	[Theory]
	[InlineData(2, 0)]
	[InlineData(2, 1)]
	[InlineData(2, 2)]
	[InlineData(4, 0)]
	[InlineData(4, 2)]
	public void LaterWitch_SavesOnlyTheCollectiveVictimAndDeclinesPoison(int attackNight, int restores)
	{
		var game = GameTestBuilder.Create().WithPlayers(8)
			.WithRoles(SimpleWerewolf, WhiteWerewolf, Witch, SimpleVillager,
				SimpleVillager, SimpleVillager, SimpleVillager, SimpleVillager);
		game.StartGame();
		var players = game.GetGameState()!.GetPlayers().ToArray();
		var wolf = players[0];
		var white = players[1];
		var witch = players[2];
		game.ConfirmGameStart();
		for (var night = 1; night < attackNight; night++)
		{
			game.ConfirmNightStart();
			game.CompleteWerewolfNightAction([wolf.Id, white.Id], players[night + 2].Id);
			if (night == 1)
			{
				Select(game, IdentifyRoleHolders, white.Id);
				Select(game, IdentifyRoleHolders, witch.Id);
			}
			else
			{
				if (night == 2)
				{
					Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(white.Id);
					Select(game, SelectWhiteWerewolfTarget);
					Confirm(game, PutRoleToSleep);
				}
				Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(witch.Id);
			}

			Select(game, SelectWitchHealingTarget);
			Select(game, SelectWitchPoisonTarget);
			Confirm(game, PutRoleToSleep);
			game.CompleteDawnPhase().IsSuccess.Should().BeTrue();
			game.CompleteDayPhaseWithTie().IsSuccess.Should().BeTrue();
		}

		var victim = players[attackNight + 2];
		game.ConfirmNightStart();
		game.CompleteWerewolfNightAction([wolf.Id, white.Id], victim.Id);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(white.Id);
		Select(game, SelectWhiteWerewolfTarget, wolf.Id);
		Confirm(game, PutRoleToSleep);

		var wake = game.GetCurrentInstruction()!;
		game = Resume(game, wake, restores);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(witch.Id);
		if (restores > 0)
		{
			// The healing choice is transient until a potion is spent.
			game.GetCurrentInstruction()!.Semantic.Should().Be(SelectWitchHealingTarget);
			game = Resume(game, wake, restores);
			Confirm(game, WakeRole);
		}
		var healing = Select(game, SelectWitchHealingTarget, victim.Id);
		healing.SelectablePlayerIds.Should().Equal(victim.Id);
		healing.PublicAnnouncement.Should().BeNull();
		healing.PrivateInstruction.Should().Be(GameStrings.WitchHealingSelectionInstruction
			.Format(victim.Name));
		game = Resume(game, game.GetCurrentInstruction()!, restores);
		var poison = Select(game, SelectWitchPoisonTarget);
		poison.SelectablePlayerIds.Should().Contain(wolf.Id)
			.And.NotContain(victim.Id).And.NotContain(witch.Id);
		poison.PrivateInstruction.Should().Be(GameStrings.WitchPoisonSelectionInstruction);
		game = Resume(game, game.GetCurrentInstruction()!, restores);
		Confirm(game, PutRoleToSleep).AffectedPlayerIds.Should().Equal(witch.Id);
		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();

		var log = game.GetGameState()!.GameHistoryLog;
		log.OfType<RecurringRolePowerCommittedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.ActionType == NightActionType.WhiteWerewolfVictimSelection)
			.Which.TurnNumber.Should().Be(attackNight);
		log.OfType<OneUseRolePowerCommittedLogEntry>().Should().ContainSingle()
			.Which.TargetIds.Should().Equal(victim.Id);
		log.OfType<PlayerEliminatedLogEntry>().Where(entry => entry.TurnNumber == attackNight)
			.Should().ContainSingle().Which.PlayerId.Should().Be(wolf.Id);
	}

	[Fact]
	public void SoloAttackOnly_InfectedWitchCanPoisonWithoutLearningTheVictim()
	{
		var game = GameTestBuilder.Create().WithPlayers(5)
			.WithRoles(SimpleWerewolf, WhiteWerewolf, AccursedWolfFather, Witch, SimpleVillager);
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		game.ConfirmGameStart();
		game.ConfirmNightStart();
		game.CompleteWerewolfNightAction([seats[0], seats[1], seats[2]], seats[3]);
		game.CompleteAccursedWolfFatherNightAction(seats[2], true);
		Select(game, IdentifyRoleHolders, seats[1]);
		Select(game, IdentifyRoleHolders, seats[3]);
		Select(game, SelectWitchHealingTarget);
		Select(game, SelectWitchPoisonTarget);
		Confirm(game, PutRoleToSleep);
		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();
		game.CompleteDayPhaseWithLynch(seats[4]).IsSuccess.Should().BeTrue();

		// Everyone left wakes with the pack. Only the White Werewolf can attack.
		game.ConfirmNightStart();
		Confirm(game, WakeRole);
		Confirm(game, PutRoleToSleep);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[1]);
		Select(game, SelectWhiteWerewolfTarget, seats[0]);
		Confirm(game, PutRoleToSleep);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[3]);
		var poison = Select(game, SelectWitchPoisonTarget);
		poison.PrivateInstruction.Should().Be(GameStrings.WitchPoisonSelectionInstruction);
		poison.SelectablePlayerIds.Should().Contain(seats[0]);
		Confirm(game, PutRoleToSleep).PrivateInstruction.Should().BeNull();
	}

	[Fact]
	public void BigBadWolfBeforeWitch_SkippedOrRepeatedCallIsRejected()
	{
		var (game, seats, _, _) = StartAtWhiteSleep(Witch);
		var committed = game.SerializeSession();
		Confirm(game, PutRoleToSleep);
		var bigWake = Confirm(game, WakeRole);
		Select(game, SelectBigBadWolfTarget, seats[5]);
		var bigSleep = Confirm(game, PutRoleToSleep);
		var witchWake = game.GetCurrentInstruction()!;
		witchWake.AffectedPlayerIds.Should().Equal(seats[5]);

		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(committed)
			.RemoveDomainRecoveryCursor().WithPendingInstruction(witchWake));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.WithPendingInstruction(bigWake));

		game = Resume(game, witchWake, restores: 2);
		Confirm(game, WakeRole);
		var heal = Select(game, SelectWitchHealingTarget, seats[5]);
		heal.SelectablePlayerIds.Should().BeEquivalentTo([seats[4], seats[5]]);
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		var poison = Select(game, SelectWitchPoisonTarget);
		var witchSleep = game.SerializeSession();
		foreach (var stale in new ModeratorInstruction[] { bigWake, witchWake, heal, poison })
		{
			AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(witchSleep)
				.WithPendingInstruction(stale));
		}
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(witchSleep)
			.RewritePendingConfirmationLocalizedText(bigSleep.PublicAnnouncement, null));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(witchSleep)
			.RewritePendingConfirmationPresentation(GameStrings.DeclineOption, []));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(witchSleep)
			.RewritePendingConfirmationPresentation(null, [SoundEffectsEnum.BearGrowl]));
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		Confirm(game, PutRoleToSleep);
		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();
		game.GetGameState()!.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
			.Where(entry => entry.TurnNumber == 2).Select(entry => entry.PlayerId)
			.Should().BeEquivalentTo([seats[0], seats[4]]);
	}

	[Theory]
	[InlineData(Seer)]
	[InlineData(Actor)]
	public void SeerBeforeWitch_CannotSkipTheCallOrReopenTheSettledCheck(MainRoleType holder)
	{
		var (game, seats) = StartAtWhiteSleepWithWitch(holder);
		var whiteSleep = game.SerializeSession();
		Confirm(game, PutRoleToSleep);
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		var seerWake = Confirm(game, WakeRole);
		Select(game, SelectSeerTarget, seats[1]);
		if (holder == Actor)
		{
			game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		}
		var feedback = Confirm(game, RevealSeerResult);
		feedback.PublicAnnouncement.Should().BeNull();
		var seerSleep = game.SerializeSession();
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		var sleep = Confirm(game, PutRoleToSleep);
		var witchWake = Confirm(game, WakeRole);
		witchWake.AffectedPlayerIds.Should().Equal(seats[2]);
		var healing = Select(game, SelectWitchHealingTarget);
		healing.SelectablePlayerIds.Should().Equal(seats[6]);
		var log = game.GetGameState()!.GameHistoryLog;
		if (holder == Actor)
		{
			seerWake.AffectedPlayerIds.Should().Equal(seats[3]);
			feedback.AffectedPlayerIds.Should().Equal(seats[3]);
			sleep.AffectedPlayerIds.Should().Equal(seats[3]);
			log.OfType<ActorBorrowedRolePowerCommittedLogEntry>().Should().ContainSingle();
		}
		else
		{
			log.OfType<NightActionLogEntry>().Should().ContainSingle(entry =>
				entry.TurnNumber == 2 && entry.ActionType == NightActionType.SeerCheck);
		}

		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(whiteSleep)
			.RemoveDomainRecoveryCursor().WithPendingInstruction(witchWake));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(seerSleep)
			.ReplacePendingConfirmationWithPlayerSelection());
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(seerSleep)
			.WithPendingInstruction(feedback));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(seerSleep)
			.WithPendingInstruction(seerWake));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(seerSleep)
			.WithPendingInstruction(witchWake));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(seerSleep)
			.RewritePendingConfirmationPresentation(null, [SoundEffectsEnum.BearGrowl]));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void WitchBeforePiper_OnlySpentPotionsAllowSkippingTheWitch(bool spent)
	{
		var (game, seats) = StartAtWhiteSleepWithWitch(Piper, spent);
		var whiteSleep = game.SerializeSession();
		Confirm(game, PutRoleToSleep);
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		var earlier = new List<ModeratorInstruction>();
		if (!spent)
		{
			Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[2]);
			earlier.Add(Select(game, SelectWitchHealingTarget));
			earlier.Add(Select(game, SelectWitchPoisonTarget));
			earlier.Add(Confirm(game, PutRoleToSleep));
			AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(whiteSleep)
				.RemoveDomainRecoveryCursor().WithPendingInstruction(game.GetCurrentInstruction()!));
		}

		var piperWake = Confirm(game, WakeRole);
		piperWake.AffectedPlayerIds.Should().Equal(seats[3]);
		earlier.Add(piperWake);
		earlier.Add(Select(game, SelectPiperTargets, seats[2], seats[7]));
		earlier.Add(Confirm(game, PutRoleToSleep));
		var recognition = game.SerializeSession();
		foreach (var stale in earlier)
		{
			AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(recognition)
				.WithPendingInstruction(stale));
		}
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(recognition)
			.RewritePendingConfirmationLocalizedText(piperWake.PublicAnnouncement, null));
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		Confirm(game, RecognizeCharmedPlayers).AffectedPlayerIds.Should()
			.BeEquivalentTo([seats[0], seats[1], seats[2], seats[7]]);
		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();
	}

	[Theory]
	[InlineData(Witch, true)]
	[InlineData(Actor, false)]
	[InlineData(Actor, true)]
	public void WitchBeforePiper_AfterDecidingOnPotionsMustStartPiperCall(
		MainRoleType holder, bool poison)
	{
		var (game, seats) = StartAtWhiteSleepWithWitch(Piper, witchHolder: holder);
		Confirm(game, PutRoleToSleep);
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.ReplacePendingConfirmationWithPlayerSelection());
		var witchWake = Confirm(game, WakeRole);
		witchWake.AffectedPlayerIds.Should().Equal(seats[2]);
		var heal = Select(game, SelectWitchHealingTarget);
		var choice = Select(game, SelectWitchPoisonTarget, poison ? [seats[7]] : []);
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		var witchSleep = Confirm(game, PutRoleToSleep);
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		var wake = game.SerializeSession();
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[3]);
		var targets = Select(game, SelectPiperTargets, seats[2], seats[7]);
		var sleep = Confirm(game, PutRoleToSleep);
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		Confirm(game, RecognizeCharmedPlayers).AffectedPlayerIds.Should()
			.BeEquivalentTo([seats[0], seats[1], seats[2], seats[7]]);
		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();
		game.GetGameState()!.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
			.Where(entry => entry.TurnNumber == 2).Select(entry => entry.PlayerId)
			.Should().BeEquivalentTo(poison
				? new[] { seats[0], seats[6], seats[7] }
				: [seats[0], seats[6]]);

		ModeratorInstruction[] displaced = [sleep, targets, witchWake, heal, choice, witchSleep];
		foreach (var stale in displaced)
		{
			AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(wake)
				.WithPendingInstruction(stale));
		}
	}

	[Theory]
	[InlineData(Actor, false, false)]
	[InlineData(Actor, true, false)]
	[InlineData(Witch, true, false)]
	[InlineData(Witch, true, true)]
	public void WitchBeforePiper_HealingAloneCannotSkipAnAvailablePoisonChoice(
		MainRoleType holder, bool heal, bool poisonSpent)
	{
		var (game, seats) = StartAtWhiteSleepWithWitch(
			Piper, witchHolder: holder, poisonSpent: poisonSpent);
		Confirm(game, PutRoleToSleep);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[2]);
		var healing = InstructionAssert.ExpectType<SelectPlayersInstruction>(
			game.GetCurrentInstruction());
		healing.SelectablePlayerIds.Should().Equal(seats[6]);
		healing.PrivateInstruction.Should().Be(GameStrings.WitchHealingSelectionInstruction
			.Format(game.GetGameState()!.GetPlayer(seats[6]).Name));
		Action healSoloTarget = () => game.Process(new ModeratorResponse
		{
			InstructionId = healing.InstructionId,
			Type = ExpectedInputType.PlayerSelection,
			SelectedPlayerIds = new HashSet<Guid> { seats[0] }
		});
		healSoloTarget.Should().Throw<InvalidOperationException>();
		game.GetCurrentInstruction().Should().BeEquivalentTo(healing);
		Select(game, SelectWitchHealingTarget, heal ? [seats[6]] : []);
		var afterHealing = game.SerializeSession();
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		if (!poisonSpent)
		{
			Select(game, SelectWitchPoisonTarget);
			game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		}
		var sleep = Confirm(game, PutRoleToSleep);
		var wake = game.GetCurrentInstruction()!;

		// Only a native decline leaves the Witch's sleep replayable.
		if (holder == Witch && !poisonSpent)
		{
			game = Resume(game, sleep, restores: 2);
			Confirm(game, PutRoleToSleep);
		}
		else
		{
			game = Resume(game, wake, restores: 2);
		}
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[3]);
		Select(game, SelectPiperTargets, seats[2], seats[7]);
		Confirm(game, PutRoleToSleep);
		Confirm(game, RecognizeCharmedPlayers).AffectedPlayerIds.Should()
			.BeEquivalentTo([seats[0], seats[1], seats[2], seats[7]]);
		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();
		game.GetGameState()!.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
			.Where(entry => entry.TurnNumber == 2).Select(entry => entry.PlayerId)
			.Should().BeEquivalentTo(heal ? new[] { seats[0] } : [seats[0], seats[6]]);

		if (!poisonSpent)
		{
			AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(afterHealing)
				.RemoveDomainRecoveryCursor().WithPendingInstruction(wake));
		}
		if (holder == Actor || poisonSpent)
		{
			AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(afterHealing)
				.RemoveDomainRecoveryCursor().WithPendingInstruction(sleep));
		}
	}

	private static (GameTestBuilder Game, Guid[] Seats) StartAtWhiteSleepWithWitch(
		MainRoleType other, bool spendPotions = false, MainRoleType witchHolder = Witch,
		bool poisonSpent = false)
	{
		var game = GameTestBuilder.Create().WithPlayers(8).WithRoles(
			SimpleWerewolf, WhiteWerewolf, witchHolder, other,
			SimpleVillager, SimpleVillager, SimpleVillager, SimpleVillager);
		var actorSeat = witchHolder == Actor ? 2 : 3;
		var borrowed = witchHolder == Actor ? Witch : Seer;
		var setup = other == Actor || witchHolder == Actor
			? new ActorSetupCards([borrowed, Fox, Defender])
			: null;
		if (setup != null)
		{
			game.WithActorSetupCards(setup);
		}
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		game.ConfirmGameStart();
		game.ConfirmNightStart();
		if (setup != null)
		{
			game.CompleteActorNightAction(seats[actorSeat], setupCardId: null).IsSuccess.Should().BeTrue();
		}
		game.CompleteWerewolfNightAction([seats[0], seats[1]], seats[4]);
		Select(game, IdentifyRoleHolders, seats[1]);
		if (other == Seer)
		{
			game.CompleteSeerNightAction(seats[3], seats[0]);
		}

		if (witchHolder == Witch)
		{
			Select(game, IdentifyRoleHolders, seats[2]);
			Select(game, SelectWitchHealingTarget, spendPotions ? [seats[4]] : []);
			Select(game, SelectWitchPoisonTarget, spendPotions || poisonSpent ? [seats[5]] : []);
			Confirm(game, PutRoleToSleep);
		}
		if (other == Piper)
		{
			Select(game, IdentifyRoleHolders, seats[3]);
			Confirm(game, WakeRole);
			Select(game, SelectPiperTargets, seats[0], seats[1]);
			Confirm(game, PutRoleToSleep);
			Confirm(game, RecognizeCharmedPlayers);
		}

		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();
		game.CompleteDayPhaseWithTie().IsSuccess.Should().BeTrue();
		game.ConfirmNightStart();
		if (setup != null)
		{
			var card = setup.Cards.Single(c => c.PrintedRole == borrowed);
			game.CompleteActorNightAction(seats[actorSeat], card.Id).IsSuccess.Should().BeTrue();
		}
		game.CompleteWerewolfNightAction([seats[0], seats[1]], seats[6]);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[1]);
		Select(game, SelectWhiteWerewolfTarget, seats[0]);
		return (game, seats);
	}

	[Fact]
	public void SeerSleep_CannotRepeatBigBadWolfAfterTheExtraAttack()
	{
		var (game, seats, _, _) = StartAtWhiteSleep(Seer);
		Confirm(game, PutRoleToSleep);
		var bigWake = Confirm(game, WakeRole);
		Select(game, SelectBigBadWolfTarget, seats[5]);
		Confirm(game, PutRoleToSleep);
		game = Resume(game, game.GetCurrentInstruction()!, restores: 2);
		Confirm(game, WakeRole);
		Select(game, SelectSeerTarget, seats[1]);
		Confirm(game, RevealSeerResult);
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.WithPendingInstruction(bigWake));
		game = Resume(game, game.GetCurrentInstruction()!, restores: 1);
		Confirm(game, PutRoleToSleep);
		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();
	}

	[Theory]
	[InlineData(BigBadWolf)]
	[InlineData(Seer)]
	[InlineData(Actor)]
	[InlineData(Witch)]
	[InlineData(Piper)]
	public void LaterWake_RejectsSubstitutedTypeTextOrSound(MainRoleType role)
	{
		var game = role == BigBadWolf
			? StartAtWhiteSleep().Game
			: StartAtWhiteSleepWithWitch(role == Witch ? Piper : role, spendPotions: role == Piper).Game;
		var sleep = Confirm(game, PutRoleToSleep);
		var save = game.SerializeSession();

		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(save)
			.ReplacePendingConfirmationWithPlayerSelection());
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationLocalizedText(sleep.PublicAnnouncement, null));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationPresentation(GameStrings.DeclineOption, []));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationPresentation(null, [SoundEffectsEnum.BearGrowl]));
	}

	[Fact]
	public void CommittedAttack_RejectsSubstitutedSleepAndEarlierIdentification()
	{
		var (game, seats, earlierSleep, identification) = StartAtWhiteSleep();
		var save = game.SerializeSession();

		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(save)
			.RemoveDomainRecoveryCursor().RewritePendingConfirmationAffectedPlayer(seats[0]));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(save)
			.RemoveDomainRecoveryCursor().WithPendingInstruction(earlierSleep));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(save)
			.RemoveDomainRecoveryCursor().RewritePendingConfirmationAffectedPlayer(seats[0])
			.RewritePendingConfirmationSemantic(WakeRole));

		Confirm(game, PutRoleToSleep);
		identification.RoleIdentification.Should().Be(BigBadWolf);
		identification.SelectablePlayerIds.Should().Equal(seats[0]);
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(game.SerializeSession())
			.WithPendingInstruction(identification));
	}

	[Fact]
	public void LaterWake_StillRequiresTheOwnedEvenNightCommit()
	{
		var (game, seats, _, _) = StartAtWhiteSleep();
		var committed = game.SerializeSession();
		Confirm(game, PutRoleToSleep);
		var wake = game.GetCurrentInstruction()!;
		var save = game.SerializeSession();

		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(committed)
			.RewriteRecurringActorAndCursor(seats[0])
			.RemoveDomainRecoveryCursor().WithPendingInstruction(wake));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(committed)
			.RetargetLatestRecurringNightActionAndCursor(seats[4])
			.RemoveDomainRecoveryCursor().WithPendingInstruction(wake));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(committed)
			.RewriteRecurringActionAndCursor(NightActionType.DefenderProtect)
			.RemoveDomainRecoveryCursor().WithPendingInstruction(wake));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(save)
			.RewriteSessionTurnNumber(3).RewriteRecurringTurnNumber(3));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(save)
			.RewriteRecurringPhase(GamePhase.Dawn));
		AssertRejected(game.GameId, RecoveryPayloadTestDriver.Parse(save)
			.DowngradeLatestRecurringCommitToLegacyNightAction());
	}

	private static (GameTestBuilder Game, Guid[] Seats, ConfirmationInstruction EarlierSleep,
		SelectPlayersInstruction Identification) StartAtWhiteSleep(MainRoleType lastRole = SimpleVillager)
	{
		var game = GameTestBuilder.Create().WithPlayers(6)
			.WithRoles(BigBadWolf, WhiteWerewolf, SimpleVillager, SimpleVillager,
				SimpleVillager, lastRole);
		game.StartGame();
		var seats = game.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		var wolves = new HashSet<Guid> { seats[0], seats[1] };
		if (lastRole == SimpleWerewolf)
		{
			wolves.Add(seats[5]);
		}

		game.ConfirmGameStart();
		game.ConfirmNightStart();
		game.CompleteWerewolfNightAction(wolves, seats[2]);
		Select(game, IdentifyRoleHolders, seats[1]);
		var identification = Select(game, IdentifyRoleHolders, seats[0]);
		Select(game, SelectBigBadWolfTarget, seats[3]);
		var earlierSleep = Confirm(game, PutRoleToSleep);
		if (lastRole == Seer)
		{
			game.CompleteSeerNightAction(seats[5], seats[0]);
		}
		if (lastRole == Witch)
		{
			Select(game, IdentifyRoleHolders, seats[5]);
			Select(game, SelectWitchHealingTarget);
			Select(game, SelectWitchPoisonTarget);
			Confirm(game, PutRoleToSleep);
		}
		game.CompleteDawnPhase().IsSuccess.Should().BeTrue();
		game.CompleteDayPhaseWithTie().IsSuccess.Should().BeTrue();

		game.ConfirmNightStart();
		game.CompleteWerewolfNightAction(wolves, seats[4]);
		Confirm(game, WakeRole).AffectedPlayerIds.Should().Equal(seats[1]);
		Select(game, SelectWhiteWerewolfTarget, seats[0]);
		return (game, seats, earlierSleep, identification);
	}

	private static ConfirmationInstruction Confirm(
		GameTestBuilder game, ModeratorInstructionSemantic semantic)
	{
		var instruction = InstructionAssert.ExpectType<ConfirmationInstruction>(
			game.GetCurrentInstruction());
		instruction.Semantic.Should().Be(semantic);
		game.Process(instruction.CreateResponse()).IsSuccess.Should().BeTrue();
		return instruction;
	}

	private static SelectPlayersInstruction Select(
		GameTestBuilder game, ModeratorInstructionSemantic semantic, params Guid[] players)
	{
		var instruction = InstructionAssert.ExpectType<SelectPlayersInstruction>(
			game.GetCurrentInstruction());
		instruction.Semantic.Should().Be(semantic);
		game.Process(instruction.CreateResponse([.. players])).IsSuccess.Should().BeTrue();
		return instruction;
	}

	private static GameTestBuilder Resume(
		GameTestBuilder game, ModeratorInstruction stable, int restores)
	{
		for (var i = 0; i < restores; i++)
		{
			var service = new GameService();
			var id = service.RehydrateSession(game.SerializeSession());
			game = GameTestBuilder.ForExistingGame(service, id);
			game.GetCurrentInstruction().Should().BeEquivalentTo(stable);
		}
		return game;
	}

	private static void AssertRejected(Guid id, RecoveryPayloadTestDriver payload)
	{
		var service = new GameService();
		Action rehydrate = () => service.RehydrateSession(payload.Serialize());
		rehydrate.Should().Throw<InvalidOperationException>();
		service.GetCurrentInstruction(id).Should().BeNull();
		service.GetGameStateView(id).Should().BeNull();
	}
}
