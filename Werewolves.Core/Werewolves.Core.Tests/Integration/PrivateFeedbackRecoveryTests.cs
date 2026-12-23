using FluentAssertions;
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

public sealed class PrivateFeedbackRecoveryTests
{
	[Theory]
	[InlineData(false, 0)]
	[InlineData(false, 1)]
	[InlineData(false, 2)]
	[InlineData(true, 1)]
	[InlineData(true, 2)]
	public void BigBadWolfThenSeer_SecondNight_ResumesSeerWakeWithoutReopeningAttacks(
		bool withJudge, int restores)
	{
		var (game, id, seats) = StartAtSecondBigBadWolfSleep(withJudge);
		game = ResumePending(game, id, restores);
		var wolfSleep = Confirm(game, id, PutRoleToSleep);
		wolfSleep.AffectedPlayerIds.Should().Equal(seats[1]);
		game = ResumePending(game, id, restores);
		var wake = game.GetCurrentInstruction(id)!;
		wake.PublicAnnouncement.Should().Be(GameStrings.RoleWakesUp.Format(GameStrings.SeerRoleName));
		wake.AffectedPlayerIds.Should().BeNull();
		wake.PrivateInstruction.Should().BeNull();

		Action stale = () => game.ProcessInstruction(id, wolfSleep.CreateResponse());
		stale.Should().Throw<InvalidOperationException>();
		game.GetCurrentInstruction(id)!.InstructionId.Should().Be(wake.InstructionId);
		Confirm(game, id, WakeRole);
		var selection = InstructionAssert.ExpectType<SelectPlayersInstruction>(game.GetCurrentInstruction(id));
		selection.AffectedPlayerIds.Should().Equal(seats[2]);
		selection.CountConstraint.Should().Be(NumberRangeConstraint.Single);
		selection.SelectablePlayerIds.Should().BeEquivalentTo(new[] { seats[0], seats[1], seats[5], seats[6], seats[7] });

		Action incomplete = () => game.ProcessInstruction(id, selection.CreateResponse([]));
		incomplete.Should().Throw<InvalidOperationException>();
		game.GetCurrentInstruction(id)!.InstructionId.Should().Be(selection.InstructionId);

		if (restores > 0)
		{
			// Until the private feedback is acknowledged, both transient steps resume at the wake.
			game = ResumePending(game, id, restores, wake);
			Confirm(game, id, WakeRole);
			Select(game, id, SelectSeerTarget, seats[1]);
			var pending = game.GetCurrentInstruction(id)!;
			pending.Semantic.Should().Be(RevealSeerResult);
			pending.PrivateInstruction.Should().Be(GameStrings.SeerResultWerewolfTeam.Format("Bruno"));
			pending.PublicAnnouncement.Should().BeNull();
			game = ResumePending(game, id, restores, wake);
			Confirm(game, id, WakeRole);
		}

		Select(game, id, SelectSeerTarget, seats[1]);
		var feedback = Confirm(game, id, RevealSeerResult);
		feedback.PrivateInstruction.Should().Be(GameStrings.SeerResultWerewolfTeam.Format("Bruno"));
		game = ResumeSleep(game, id, feedback, restores);
		Confirm(game, id, PutRoleToSleep);
		var state = game.GetGameStateView(id)!;
		state.GetCurrentPhase().Should().Be(GamePhase.Dawn);
		state.GameHistoryLog.OfType<NightActionLogEntry>()
			.Where(action => action.TurnNumber == 2)
			.Select(action => (action.ActionType, action.TargetIds!.Single()))
			.Should().Equal(
				(NightActionType.WerewolfVictimSelection, seats[5]),
				(NightActionType.BigBadWolfVictimSelection, seats[6]),
				(NightActionType.SeerCheck, seats[1]));
		Confirm(game, id, FinishNightActions);
		var reveal = InstructionAssert.ExpectType<AssignRolesInstruction>(game.GetCurrentInstruction(id));
		reveal.Semantic.Should().Be(AssignDawnVictimRoles);
		reveal.AffectedPlayerIds.Should().BeEquivalentTo(new[] { seats[5], seats[6] });
		game.ProcessInstruction(id, reveal.CreateResponse([])).IsSuccess.Should().BeTrue();
		state.GetPlayers().Where(p => p.State.Health == PlayerHealth.Dead)
			.Select(p => p.Id).Should().BeEquivalentTo(new[] { seats[3], seats[4], seats[5], seats[6] });
		state.GetPlayerState(seats[1]).PubliclyRevealedRole.Should().BeNull();
		state.GetPlayerState(seats[2]).PubliclyRevealedRole.Should().BeNull();
	}

	[Fact]
	public void BigBadWolfThenSeer_RejectsWrongPublicCueAndChangedAudience()
	{
		var (game, id, seats) = StartAtSecondBigBadWolfSleep(withJudge: true);
		Confirm(game, id, PutRoleToSleep);
		var wake = game.GetCurrentInstruction(id)!;
		var save = game.SerializeSession(id);
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationLocalizedText(
				GameStrings.RoleWakesUp.Format(GameStrings.StutteringJudgeRoleName), null));
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationAffectedPlayer(seats[2]));
		Confirm(game, id, WakeRole);
		Select(game, id, SelectSeerTarget, seats[1]);
		Confirm(game, id, RevealSeerResult);
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(game.SerializeSession(id))
			.WithPendingInstruction(wake));
	}

	[Theory]
	[InlineData(StutteringJudge)]
	[InlineData(WildChild)]
	public void ThiefAcquiresFirstNightRole_AfterActorSleep_ResumesCallAndKeepsWitch(MainRoleType acquired)
	{
		var config = new GameSessionConfig(
			["Ana", "Bruno", "Clara", "Diogo", "Eva"],
			RoleLockIn.CreateFromPrintedRoles(1, 5,
				[BigBadWolf, Actor, Thief, SimpleVillager, SimpleVillager, acquired, SimpleVillager],
				acquired, SimpleVillager),
			new ActorSetupCards([Witch, Defender, Fox]));
		var seats = config.PlayerRoster.Select(player => player.Id).ToArray();
		var game = new GameService();
		var id = game.StartNewGame(config).GameGuid;
		Confirm(game, id, StartGame);
		Confirm(game, id, StartNight);
		Identify(game, id, Thief, seats[2]);
		var offer = InstructionAssert.ExpectType<SelectOptionsInstruction>(game.GetCurrentInstruction(id));
		game.ProcessInstruction(id, offer.CreateResponse(ThiefOfferOptionIds.Offer1)).IsSuccess.Should().BeTrue();
		Confirm(game, id, PutRoleToSleep);
		var card = config.ActorSetupCards.Cards.Single(c => c.PrintedRole == Witch);
		GameTestBuilder.ForExistingGame(game, id).CompleteActorNightAction(seats[1], card.Id);

		var active = game.GetGameStateView(id)!.GetModeratorActiveActorBorrowedRolePowerActivation();
		active!.SelectedCardId.Should().Be(card.Id);
		var save = game.SerializeSession(id);
		game = ResumePending(game, id, 2);
		var wake = Confirm(game, id, WakeRole);
		var role = acquired == WildChild ? GameStrings.WildChildRoleName : GameStrings.StutteringJudgeRoleName;
		wake.PublicAnnouncement.Should().Be(GameStrings.RoleWakesUp.Format(role));
		wake.PrivateInstruction.Should().BeNull();
		wake.AffectedPlayerIds.Should().BeNull();
		game.GetGameStateView(id)!.GetModeratorActiveActorBorrowedRolePowerActivation().Should().Be(active);
		if (acquired == WildChild)
		{
			game.GetCurrentInstruction(id)!.AffectedPlayerIds.Should().Equal(seats[2]);
			Select(game, id, SelectWildChildModel, seats[0]);
			Confirm(game, id, PutRoleToSleep);
		}
		else
		{
			Confirm(game, id, EstablishStutteringJudgeSignal).AffectedPlayerIds.Should().Equal(seats[2]);
		}

		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationAffectedPlayer(seats[2]));
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationPresentation(null, [SoundEffectsEnum.BearGrowl]));
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationLocalizedText(GameStrings.RoleWakesUp.Format(GameStrings.FoxRoleName), null));
		var builder = GameTestBuilder.ForExistingGame(game, id);
		builder.CompleteWerewolfNightAction([seats[0]], seats[3]);
		builder.CompleteBigBadWolfNightAction(seats[0], seats[4]);

		var witchSave = game.SerializeSession(id);
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(witchSave).WithPendingInstruction(wake));
		var (other, otherId, _) = StartAtSecondBigBadWolfSleep(withJudge: false);
		Confirm(other, otherId, PutRoleToSleep);
		var unsupportedWake = other.GetCurrentInstruction(otherId)!;
		unsupportedWake.PublicAnnouncement.Should().Be(GameStrings.RoleWakesUp.Format(GameStrings.SeerRoleName));
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(witchSave).WithPendingInstruction(unsupportedWake));
		game = ResumePending(game, id, 2);
		var witchWake = Confirm(game, id, WakeRole);
		witchWake.PublicAnnouncement.Should().Be(GameStrings.RoleWakesUp.Format(GameStrings.ActorRoleName));
		witchWake.AffectedPlayerIds.Should().Equal(seats[1]);
		game.GetGameStateView(id)!.GetModeratorActiveActorBorrowedRolePowerActivation().Should().Be(active);
		Select(game, id, SelectWitchHealingTarget, seats[3]);
		Select(game, id, SelectWitchPoisonTarget);
		var sleep = Confirm(game, id, PutRoleToSleep);
		sleep.PublicAnnouncement.Should().Be(GameStrings.RoleGoesToSleepSingle.Format(GameStrings.ActorRoleName));
		Confirm(game, id, FinishNightActions);
		var reveal = InstructionAssert.ExpectType<AssignRolesInstruction>(game.GetCurrentInstruction(id));
		reveal.AffectedPlayerIds.Should().Equal(seats[4]);
		game.ProcessInstruction(id, reveal.CreateResponse([])).IsSuccess.Should().BeTrue();
		var state = game.GetGameStateView(id)!;
		state.GetPlayerState(seats[3]).Health.Should().Be(PlayerHealth.Alive);
		state.GetPlayerState(seats[4]).Health.Should().Be(PlayerHealth.Dead);
		state.GetPlayerState(seats[1]).PubliclyRevealedRole.Should().BeNull();
		if (acquired == WildChild)
		{
			state.GameHistoryLog.OfType<NightActionLogEntry>()
				.Should().ContainSingle(entry => entry.ActionType == NightActionType.WildChildModel)
				.Which.TargetIds.Should().Equal(seats[0]);
		}
	}

	[Fact]
	public void ThiefAcquiresWildChild_TransientWake_ResumesAtThiefSleepBeforeModel()
	{
		var config = new GameSessionConfig(
			["Ana", "Bruno", "Clara", "Diogo", "Eva"],
			RoleLockIn.CreateFromPrintedRoles(1, 5,
				[BigBadWolf, SimpleVillager, Thief, SimpleVillager, SimpleVillager, WildChild, SimpleVillager],
				WildChild, SimpleVillager));
		var seats = config.PlayerRoster.Select(player => player.Id).ToArray();
		var game = new GameService();
		var id = game.StartNewGame(config).GameGuid;
		Confirm(game, id, StartGame);
		Confirm(game, id, StartNight);
		Identify(game, id, Thief, seats[2]);
		var offer = InstructionAssert.ExpectType<SelectOptionsInstruction>(game.GetCurrentInstruction(id));
		game.ProcessInstruction(id, offer.CreateResponse(ThiefOfferOptionIds.Offer1)).IsSuccess.Should().BeTrue();
		var sleep = Confirm(game, id, PutRoleToSleep);
		game.GetCurrentInstruction(id)!.Semantic.Should().Be(WakeRole);

		game = ResumePending(game, id, 2, sleep);
		Confirm(game, id, PutRoleToSleep);
		Confirm(game, id, WakeRole);
		Select(game, id, SelectWildChildModel, seats[0]);
		Confirm(game, id, PutRoleToSleep);
		game.GetCurrentInstruction(id)!.Semantic.Should().Be(ObserveWerewolfFactionAgentGroup);
	}

	[Theory]
	[InlineData(SimpleVillager)]
	[InlineData(StutteringJudge)]
	[InlineData(WildChild)]
	public void BigBadWolfThenSeer_FirstNight_ThiefAcquiresSeerBeforeTheCall(MainRoleType earlierRole)
	{
		var config = new GameSessionConfig(
			["Ana", "Bruno", "Clara", "Diogo", "Eva"],
			RoleLockIn.CreateFromPrintedRoles(1, 5,
				[BigBadWolf, earlierRole, Thief,
					SimpleVillager, SimpleVillager, Seer, SimpleVillager],
				Seer, SimpleVillager));
		var seats = config.PlayerRoster.Select(player => player.Id).ToArray();
		var game = new GameService();
		var id = game.StartNewGame(config).GameGuid;
		Confirm(game, id, StartGame);
		Confirm(game, id, StartNight);
		Identify(game, id, Thief, seats[2]);
		var offer = InstructionAssert.ExpectType<SelectOptionsInstruction>(game.GetCurrentInstruction(id));
		game.ProcessInstruction(id, offer.CreateResponse(ThiefOfferOptionIds.Offer1)).IsSuccess.Should().BeTrue();
		Confirm(game, id, PutRoleToSleep);
		if (earlierRole == StutteringJudge)
		{
			Identify(game, id, StutteringJudge, seats[1]);
			Confirm(game, id, EstablishStutteringJudgeSignal);
		}
		else if (earlierRole == WildChild)
		{
			Identify(game, id, WildChild, seats[1]);
			Select(game, id, SelectWildChildModel, seats[0]);
			Confirm(game, id, PutRoleToSleep);
		}
		var builder = GameTestBuilder.ForExistingGame(game, id);
		builder.CompleteWerewolfNightAction([seats[0]], seats[3]);
		builder.CompleteBigBadWolfNightAction(seats[0], seats[4]);

		game = ResumePending(game, id, 2);
		Confirm(game, id, WakeRole).PublicAnnouncement.Should()
			.Be(GameStrings.RoleWakesUp.Format(GameStrings.SeerRoleName));
		Select(game, id, SelectSeerTarget, seats[0]);
		Confirm(game, id, RevealSeerResult).PrivateInstruction.Should()
			.Be(GameStrings.SeerResultWerewolfTeam.Format("Ana"));
		Confirm(game, id, PutRoleToSleep);
	}

	[Theory]
	[InlineData(StutteringJudge)]
	[InlineData(Seer)]
	[InlineData(Witch)]
	public void BorrowedWake_RequiresTheActorAudienceAndSilentCue(MainRoleType source)
	{
		var config = new GameSessionConfig(
			["Ana", "Bruno", "Clara", "Diogo", "Eva"],
			[BigBadWolf, Actor, SimpleVillager, SimpleVillager, SimpleVillager],
			new ActorSetupCards([source, Fox, Defender]));
		var seats = config.PlayerRoster.Select(player => player.Id).ToArray();
		var game = new GameService();
		var id = game.StartNewGame(config).GameGuid;
		Confirm(game, id, StartGame);
		Confirm(game, id, StartNight);
		var builder = GameTestBuilder.ForExistingGame(game, id);
		var card = config.ActorSetupCards.Cards.Single(c => c.PrintedRole == source);
		builder.CompleteActorNightAction(seats[1], card.Id);
		if (source != StutteringJudge)
		{
			builder.CompleteWerewolfNightAction([seats[0]], seats[3]);
			builder.CompleteBigBadWolfNightAction(seats[0], seats[4]);
		}

		var pending = game.GetCurrentInstruction(id)!;
		var sourceName = source switch
		{
			StutteringJudge => GameStrings.StutteringJudgeRoleName,
			Seer => GameStrings.SeerRoleName,
			_ => GameStrings.WitchRoleName
		};
		var save = game.SerializeSession(id);
		var noAudience = new ConfirmationInstruction(WakeRole, pending.PublicAnnouncement,
			instructionId: pending.InstructionId);
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save).WithPendingInstruction(noAudience));
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save).WithPendingInstruction(noAudience)
			.RewritePendingConfirmationLocalizedText(GameStrings.RoleWakesUp.Format(sourceName), null));
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save).WithPendingInstruction(
			new ConfirmationInstruction(WakeRole, pending.PublicAnnouncement, affectedPlayerIds: [],
				instructionId: pending.InstructionId)));
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationLocalizedText(GameStrings.RoleWakesUp.Format(GameStrings.FoxRoleName), null));
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationAffectedPlayer(seats[2]));
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationPresentation(null, [SoundEffectsEnum.BearGrowl]));

		// A Player selector in place of Continue must not name the spent card.
		var restored = new GameService();
		var failure = AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.ReplacePendingConfirmationWithPlayerSelection(), restored);
		failure.Should().Be(GameStrings.ActorBorrowedRolePowerInvalidResponse);
		failure.Should().NotContain(source.ToString()).And.NotContain(sourceName);
		restored.RehydrateSession(save).Should().Be(id);
		restored.GetCurrentInstruction(id).Should().BeEquivalentTo(pending);
		game = ResumePending(restored, id, 2);
		var wake = Confirm(game, id, WakeRole);
		wake.PublicAnnouncement.Should().Be(GameStrings.RoleWakesUp.Format(GameStrings.ActorRoleName));
		wake.AffectedPlayerIds.Should().Equal(seats[1]);
		wake.SoundEffects.Should().BeEmpty();
		if (source == Witch)
		{
			Select(game, id, SelectWitchHealingTarget);
			Select(game, id, SelectWitchPoisonTarget);
		}
		else
		{
			if (source == Seer)
			{
				Select(game, id, SelectSeerTarget, seats[0]);
			}
			var feedback = Confirm(game, id, source == Seer ? RevealSeerResult : EstablishStutteringJudgeSignal);
			feedback.PublicAnnouncement.Should().BeNull();
			feedback.AffectedPlayerIds.Should().Equal(seats[1]);
			feedback.PrivateInstruction.Should().Be(source == Seer
				? GameStrings.SeerResultWerewolfTeam.Format("Ana")
				: GameStrings.StutteringJudgeSignalSetupInstruction);
		}
		Confirm(game, id, PutRoleToSleep).AffectedPlayerIds.Should().Equal(seats[1]);
		game.GetCurrentInstruction(id)!.Semantic.Should().Be(
			source == StutteringJudge ? ObserveWerewolfFactionAgentGroup : FinishNightActions);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	public void Seer_AfterFeedback_OnlyTheOriginalWolfVictimDies(int restores)
	{
		var (game, id, seats) = StartFirstNight(Seer);
		Attack(game, id, seats[4]);
		Identify(game, id, Seer, seats[2]);
		Select(game, id, SelectSeerTarget, seats[0]);
		var feedback = Confirm(game, id, RevealSeerResult);
		feedback.PrivateInstruction.Should().Be(GameStrings.SeerResultWerewolfTeam.Format("Ana"));
		game = ResumeSleep(game, id, feedback, restores);

		Confirm(game, id, PutRoleToSleep);
		ResolveDawn(game, id, seats[4]);
		game.GetGameStateView(id)!.GameHistoryLog.OfType<NightActionLogEntry>()
			.Should().ContainSingle(entry => entry.ActionType == NightActionType.SeerCheck)
			.Which.TargetIds.Should().Equal(seats[0]);
	}

	[Theory]
	[InlineData(true, 0)]
	[InlineData(true, 1)]
	[InlineData(true, 2)]
	[InlineData(false, 0)]
	[InlineData(false, 1)]
	[InlineData(false, 2)]
	public void Fox_AfterFeedback_PreservesPowerOnlyOnHit(bool hit, int restores)
	{
		var (game, id, seats) = StartFirstNight(Fox);
		Attack(game, id, seats[4]);
		Identify(game, id, Fox, seats[2]);
		Confirm(game, id, WakeRole);
		Select(game, id, SelectFoxCenter, seats[hit ? 0 : 5]);
		game = ResumePending(game, id, restores);
		var feedback = Confirm(game, id, RevealFoxResult);
		feedback.PrivateInstruction.Should().Be(hit
			? GameStrings.FoxAffirmativeFeedbackInstruction
			: GameStrings.FoxNegativeFeedbackInstruction);
		game = ResumeSleep(game, id, feedback, restores);
		Confirm(game, id, PutRoleToSleep);
		ResolveDawn(game, id, seats[4]);
		var check = game.GetGameStateView(id)!.GameHistoryLog
			.OfType<TargetPrivateRolePowerCommittedLogEntry>().Should().ContainSingle().Which;
		check.ActionType.Should().Be(NightActionType.FoxCheck);
		check.ActingPlayerId.Should().Be(seats[2]);
		check.TargetIds.Should().BeEmpty();
		check.SpentResourceIdentity.HasValue.Should().Be(!hit);

		BeginSecondNight(game, id, seats[5]);
		if (hit)
		{
			Confirm(game, id, WakeRole);
			Select(game, id, SelectFoxCenter);
			Confirm(game, id, PutRoleToSleep);
		}
		game.GetCurrentInstruction(id)!.Semantic.Should().Be(FinishNightActions);
	}

	[Fact]
	public void Fox_DeclineReplaysTheWakeWithoutCommittingACheck()
	{
		var (game, id, seats) = StartFirstNight(Fox);
		Attack(game, id, seats[4]);
		Identify(game, id, Fox, seats[2]);
		var wake = Confirm(game, id, WakeRole);
		Select(game, id, SelectFoxCenter);
		game.GetCurrentInstruction(id)!.Semantic.Should().Be(PutRoleToSleep);
		var restored = new GameService();
		restored.RehydrateSession(game.SerializeSession(id)).Should().Be(id);
		restored.GetCurrentInstruction(id)!.InstructionId.Should().Be(wake.InstructionId);
		Confirm(restored, id, WakeRole);
		Select(restored, id, SelectFoxCenter);
		Confirm(restored, id, PutRoleToSleep);
		ResolveDawn(restored, id, seats[4]);
		restored.GetGameStateView(id)!.GameHistoryLog.OfType<TargetPrivateRolePowerCommittedLogEntry>()
			.Should().BeEmpty();
		BeginSecondNight(restored, id, seats[5]);
		Confirm(restored, id, WakeRole);
		restored.GetCurrentInstruction(id)!.Semantic.Should().Be(SelectFoxCenter);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(2)]
	public void FoxThenSeer_ResumesTheRightCheckOnBothNights(int restores)
	{
		var (game, id, seats) = StartFirstNight(Fox, Seer);
		Attack(game, id, seats[4]);
		for (var night = 1; night <= 2; night++)
		{
			if (night == 1)
			{
				Identify(game, id, Fox, seats[2]);
			}
			else
			{
				BeginSecondNight(game, id, seats[5]);
			}
			Confirm(game, id, WakeRole);
			Select(game, id, SelectFoxCenter, seats[0]);
			var foxFeedback = Confirm(game, id, RevealFoxResult);
			game = ResumeSleep(game, id, foxFeedback, restores);
			Confirm(game, id, PutRoleToSleep);
			if (night == 1)
			{
				Identify(game, id, Seer, seats[3]);
			}
			else
			{
				Confirm(game, id, WakeRole);
			}
			Select(game, id, SelectSeerTarget, seats[0]);
			var seerFeedback = Confirm(game, id, RevealSeerResult);
			game = ResumeSleep(game, id, seerFeedback, restores);
			Confirm(game, id, PutRoleToSleep);
			ResolveDawn(game, id, seats[3 + night]);
			game.GetGameStateView(id)!.GameHistoryLog.OfType<NightActionLogEntry>()
				.Where(action => action.TurnNumber == night).Select(action => action.ActionType)
				.Should().Equal(NightActionType.WerewolfVictimSelection,
					NightActionType.FoxCheck, NightActionType.SeerCheck);
		}
	}

	[Theory]
	[InlineData(Seer, 0)]
	[InlineData(Seer, 1)]
	[InlineData(Seer, 2)]
	[InlineData(Fox, 0)]
	[InlineData(Fox, 1)]
	[InlineData(Fox, 2)]
	public void Actor_AfterBorrowedFeedback_ResumesOnceWithTheSameSpend(
		MainRoleType source, int restores)
	{
		var (game, id, seats) = StartFirstNight(Actor, borrowed: source);
		Attack(game, id, seats[4]);
		Confirm(game, id, WakeRole);
		Select(game, id, source == Fox ? SelectFoxCenter : SelectSeerTarget, seats[0]);
		var activation = game.GetGameStateView(id)!.GetModeratorActiveActorBorrowedRolePowerActivation()!;
		activation.ActingPlayerId.Should().Be(seats[2]);
		activation.SourceRole.Should().Be(source);
		game = ResumePending(game, id, restores);
		var feedback = Confirm(game, id, source == Fox ? RevealFoxResult : RevealSeerResult);
		feedback.AffectedPlayerIds.Should().Equal(seats[2]);
		feedback.PrivateInstruction.Should().Be(source == Fox
			? GameStrings.FoxAffirmativeFeedbackInstruction
			: GameStrings.SeerResultWerewolfTeam.Format("Ana"));
		game = ResumeSleep(game, id, feedback, restores);
		var sleep = Confirm(game, id, PutRoleToSleep);
		sleep.AffectedPlayerIds.Should().Equal(seats[2]);
		sleep.PublicAnnouncement.Should().Be(
			GameStrings.RoleGoesToSleepSingle.Format(GameStrings.ActorRoleName));
		ResolveDawn(game, id, seats[4]);
		var session = game.GetGameStateView(id)!;
		session.GetModeratorActiveActorBorrowedRolePowerActivation().Should().Be(activation);
		session.GetModeratorSpentActorSetupCards().Select(card => card.Id)
			.Should().Equal(activation.SelectedCardId);
		session.GetPlayerState(seats[2]).CurrentRole.Should().Be(Actor);
		session.GameHistoryLog.OfType<ActorBorrowedRolePowerCommittedLogEntry>().Should().ContainSingle();
		session.GameHistoryLog.OfType<NightActionLogEntry>().Should().NotContain(
			entry => entry.ActionType == NightActionType.SeerCheck || entry.ActionType == NightActionType.FoxCheck);
	}

	[Theory]
	[InlineData(Fox, Seer)]
	[InlineData(Seer, Fox)]
	public void MixedChecks_OnlyTheLatestCheckOwnsSleep(MainRoleType borrowed, MainRoleType native)
	{
		var (game, id, seats) = StartFirstNight(Actor, native, borrowed);
		Attack(game, id, seats[4]);
		if (native == Fox)
		{
			Identify(game, id, Fox, seats[3]);
		}
		Confirm(game, id, WakeRole);
		Select(game, id, SelectFoxCenter, seats[0]);
		var foxFeedback = Confirm(game, id, RevealFoxResult);
		game = ResumeSleep(game, id, foxFeedback, restores: 2);
		var foxSleep = Confirm(game, id, PutRoleToSleep);

		if (native == Seer)
		{
			Identify(game, id, Seer, seats[3]);
		}
		else
		{
			Confirm(game, id, WakeRole);
		}
		Select(game, id, SelectSeerTarget, seats[0]);
		var seerFeedback = Confirm(game, id, RevealSeerResult);
		game = ResumeSleep(game, id, seerFeedback, restores: 2);
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(game.SerializeSession(id))
			.WithPendingInstruction(foxSleep));
		Confirm(game, id, PutRoleToSleep);
		ResolveDawn(game, id, seats[4]);
		var history = game.GetGameStateView(id)!.GameHistoryLog;
		history.OfType<ActorBorrowedRolePowerCommittedLogEntry>().Should().ContainSingle();
		history.OfType<NightActionLogEntry>().Should().ContainSingle(entry =>
			entry.ActionType == (native == Fox ? NightActionType.FoxCheck : NightActionType.SeerCheck));
	}

	[Fact]
	public void Seer_BeforeAcknowledgement_ReplaysTheTargetSelectionWithoutDuplicatingTheCheck()
	{
		var (game, id, seats) = StartFirstNight(Seer);
		Attack(game, id, seats[4]);
		Identify(game, id, Seer, seats[2]);
		var target = game.GetCurrentInstruction(id)!;
		Select(game, id, SelectSeerTarget, seats[0]);
		game.GetCurrentInstruction(id)!.Semantic.Should().Be(RevealSeerResult);
		var restored = new GameService();
		restored.RehydrateSession(game.SerializeSession(id)).Should().Be(id);
		restored.GetCurrentInstruction(id)!.InstructionId.Should().Be(target.InstructionId);
		Select(restored, id, SelectSeerTarget, seats[0]);
		Confirm(restored, id, RevealSeerResult);
		Confirm(restored, id, PutRoleToSleep);
		ResolveDawn(restored, id, seats[4]);
		restored.GetGameStateView(id)!.GameHistoryLog.OfType<NightActionLogEntry>()
			.Should().ContainSingle(entry => entry.ActionType == NightActionType.SeerCheck);
	}

	[Theory]
	[InlineData(Seer, false)]
	[InlineData(Seer, true)]
	[InlineData(Fox, false)]
	[InlineData(Fox, true)]
	public void Rehydration_RejectsSleepWithWrongAudienceOrAnotherRoleAnnouncement(
		MainRoleType source, bool borrowed)
	{
		var (game, id, seats) = borrowed
			? StartFirstNight(Actor, borrowed: source)
			: StartFirstNight(source);
		Attack(game, id, seats[4]);
		if (!borrowed)
		{
			Identify(game, id, source, seats[2]);
		}
		if (borrowed || source == Fox)
		{
			Confirm(game, id, WakeRole);
		}
		Select(game, id, source == Fox ? SelectFoxCenter : SelectSeerTarget, seats[0]);
		Confirm(game, id, source == Fox ? RevealFoxResult : RevealSeerResult);
		var save = game.SerializeSession(id);
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationAffectedPlayer(seats[3]));
		var otherRole = source == Fox ? GameStrings.SeerRoleName : GameStrings.FoxRoleName;
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(save)
			.RewritePendingConfirmationLocalizedText(
				GameStrings.RoleGoesToSleepSingle.Format(otherRole), null));
	}

	[Theory]
	[InlineData(Fox, false, 0)]
	[InlineData(Seer, false, 0)]
	[InlineData(Fox, true, 0)]
	[InlineData(Fox, true, 1)]
	[InlineData(Fox, true, 2)]
	[InlineData(Seer, true, 0)]
	[InlineData(Seer, true, 1)]
	[InlineData(Seer, true, 2)]
	public void InfectedSoleWerewolf_AfterFeedback_ResumesThePrivateRoleSleep(
		MainRoleType source, bool borrowed, int restores)
	{
		var (game, id, seats) = StartAtInfectedPlayerWolfSleep(source, borrowed, restores: restores);
		var wolves = Confirm(game, id, PutRoleToSleep);
		wolves.AffectedPlayerIds.Should().Equal(seats[1]);
		var wake = Confirm(game, id, WakeRole);
		Select(game, id, source == Fox ? SelectFoxCenter : SelectSeerTarget,
			source == Fox ? seats[1] : seats[3]);
		var feedback = Confirm(game, id, source == Fox ? RevealFoxResult : RevealSeerResult);
		if (borrowed)
		{
			AssertRejected(id, RecoveryPayloadTestDriver.Parse(game.SerializeSession(id))
				.WithPendingInstruction(wake))
				.Should().Be(GameStrings.ActorBorrowedRolePowerInvalidResponse);
		}
		game = ResumeSleep(game, id, feedback, restores: 2);
		Confirm(game, id, PutRoleToSleep);
		ResolveDawn(game, id, seats[2]);
	}

	[Theory]
	[InlineData(false, 0)]
	[InlineData(false, 1)]
	[InlineData(false, 2)]
	[InlineData(true, 2)]
	public void InfectedActor_AfterBorrowedHealingDecision_CannotWakeAgain(bool heal, int restores)
	{
		var (game, id, seats) = StartAtInfectedPlayerWolfSleep(
			Witch, borrowed: true, withPiper: true, restores: restores);
		Confirm(game, id, PutRoleToSleep);
		var wake = Confirm(game, id, WakeRole);
		wake.PublicAnnouncement.Should().Be(GameStrings.RoleWakesUp.Format(GameStrings.ActorRoleName));
		wake.AffectedPlayerIds.Should().Equal(seats[1]);
		Select(game, id, SelectWitchHealingTarget, heal ? [seats[2]] : []);

		// Even removing the potion cursor cannot make this earlier wake valid.
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(game.SerializeSession(id))
			.WithRecoveryCursors().WithPendingInstruction(wake));
		game = ResumePending(game, id, 2);
		Select(game, id, SelectWitchPoisonTarget);
		game = ResumePending(game, id, 2);
		Confirm(game, id, PutRoleToSleep);

		// The next saved wake belongs to the Piper. Leave the save's cursors intact.
		AssertRejected(id, RecoveryPayloadTestDriver.Parse(game.SerializeSession(id))
			.WithPendingInstruction(wake));
		game = ResumePending(game, id, 2);
		Action stale = () => game.ProcessInstruction(id, wake.CreateResponse());
		stale.Should().Throw<InvalidOperationException>();
		Confirm(game, id, WakeRole).AffectedPlayerIds.Should().Equal(seats[6]);
		Select(game, id, SelectPiperTargets, seats[4], seats[5]);
		Confirm(game, id, PutRoleToSleep);
		Confirm(game, id, RecognizeCharmedPlayers);
		if (heal)
		{
			Confirm(game, id, FinishNightActions);
			game.GetCurrentInstruction(id)!.Semantic.Should().Be(StartDayDebate);
			game.GetGameStateView(id)!.GetPlayerState(seats[2]).Health.Should().Be(PlayerHealth.Alive);
		}
		else
		{
			ResolveDawn(game, id, seats[2]);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void InfectedFox_RejectsAnUnrelatedIndividualWakeAfterTheCollectiveAttack(bool borrowed)
	{
		var (game, id, _) = StartAtInfectedPlayerWolfSleep(Fox, borrowed);
		Confirm(game, id, PutRoleToSleep);

		var wake = RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameStateView(id)!)
			.WithRecoveryCursors();
		AssertRejected(id, wake.RewritePendingConfirmationLocalizedText(
			GameStrings.RoleWakesUp.Format(GameStrings.DefenderRoleName), null));
	}

	[Fact]
	public void InfectedFox_CollectiveSleepStillAdvancesToFoxBeforeTheCheck()
	{
		var (game, id, seats) = StartAtInfectedPlayerWolfSleep(Fox, borrowed: false);
		// Collective sleep is transient. Capture its current recovery candidate
		// to exercise the declared wolf wait without moving the stable checkpoint.
		var payload = RecoveryPayloadTestDriver.Capture((GameSession)game.GetGameStateView(id)!)
			.WithRecoveryCursors();
		var restored = new GameService();
		restored.RehydrateSession(payload.Serialize()).Should().Be(id);
		var sleep = Confirm(restored, id, PutRoleToSleep);
		sleep.AffectedPlayerIds.Should().Equal(seats[1]);
		Confirm(restored, id, WakeRole);
		Select(restored, id, SelectFoxCenter, seats[1]);
		Confirm(restored, id, RevealFoxResult);
		Confirm(restored, id, PutRoleToSleep);
		ResolveDawn(restored, id, seats[2]);
	}

	private static (GameService Game, Guid Id, Guid[] Seats) StartAtInfectedPlayerWolfSleep(
		MainRoleType source, bool borrowed, bool withPiper = false, int restores = 0)
	{
		var config = new GameSessionConfig(
			["Ana", "Bruno", "Clara", "Diogo", "Eva", "Filipe", "Gisela"],
			[AccursedWolfFather, borrowed ? Actor : source, SimpleVillager,
				SimpleVillager, SimpleVillager, SimpleVillager, withPiper ? Piper : SimpleVillager],
			borrowed ? new ActorSetupCards([Seer, Fox, source == Witch ? Witch : Defender]) : null);
		var seats = config.PlayerRoster.Select(player => player.Id).ToArray();
		var game = new GameService();
		var id = game.StartNewGame(config).GameGuid;
		Confirm(game, id, StartGame);
		Confirm(game, id, StartNight);
		if (borrowed)
		{
			Identify(game, id, Actor, seats[1]);
			var decline = InstructionAssert.ExpectType<SelectOptionsInstruction>(
				game.GetCurrentInstruction(id));
			game.ProcessInstruction(id, decline.CreateResponse()).IsSuccess.Should().BeTrue();
			Confirm(game, id, PutRoleToSleep);
		}
		Select(game, id, ObserveWerewolfFactionAgentGroup, seats[0]);
		Attack(game, id, seats[1]);
		if (!borrowed && source == Fox)
		{
			Identify(game, id, Fox, seats[1]);
			Confirm(game, id, WakeRole);
			Select(game, id, SelectFoxCenter);
			Confirm(game, id, PutRoleToSleep);
		}
		Identify(game, id, AccursedWolfFather, seats[0]);
		var infection = InstructionAssert.ExpectType<SelectOptionsInstruction>(
			game.GetCurrentInstruction(id));
		infection.Semantic.Should().Be(ChooseAccursedWolfFatherInfection);
		game.ProcessInstruction(id, infection.CreateResponse(AccursedWolfFatherInfectionOptionIds.Infect))
			.IsSuccess.Should().BeTrue();
		Confirm(game, id, PutRoleToSleep);
		if (!borrowed && source == Seer)
		{
			Identify(game, id, Seer, seats[1]);
			Select(game, id, SelectSeerTarget, seats[0]);
			Confirm(game, id, RevealSeerResult);
			Confirm(game, id, PutRoleToSleep);
		}
		if (withPiper)
		{
			Identify(game, id, Piper, seats[6]);
			Confirm(game, id, WakeRole);
			Select(game, id, SelectPiperTargets, seats[0], seats[3]);
			Confirm(game, id, PutRoleToSleep);
			Confirm(game, id, RecognizeCharmedPlayers);
		}
		Confirm(game, id, FinishNightActions);
		game.GetGameStateView(id)!.GetPlayerState(seats[1]).HasStatusEffect(
			StatusEffectTypes.LycanthropyInfection).Should().BeTrue();
		Confirm(game, id, StartDayDebate);
		Select(game, id, RecordDayVote, seats[0]);
		Confirm(game, id, AssignDayVoteTargetRole);
		Confirm(game, id, AnnounceDayElimination);
		Confirm(game, id, StartNight);
		if (borrowed)
		{
			Confirm(game, id, WakeRole);
			var choice = InstructionAssert.ExpectType<SelectOptionsInstruction>(
				game.GetCurrentInstruction(id));
			var card = config.ActorSetupCards.Cards.Single(c => c.PrintedRole == source);
			game.ProcessInstruction(id, choice.CreateResponse(card.Id.ToString("D"))).IsSuccess.Should().BeTrue();
			var actorSleep = Confirm(game, id, PutRoleToSleep);

			var activation = game.GetGameStateView(id)!.GetModeratorActiveActorBorrowedRolePowerActivation()!;
			activation.SelectedCardId.Should().Be(card.Id);
			game = ResumePending(game, id, restores);
			game.GetGameStateView(id)!.GetModeratorActiveActorBorrowedRolePowerActivation().Should().Be(activation);
			AssertRejected(id, RecoveryPayloadTestDriver.Parse(game.SerializeSession(id))
				.RewritePendingConfirmationLocalizedText(
					GameStrings.RoleWakesUp.Format(GameStrings.ActorRoleName), null))
				.Should().Be(GameStrings.ActorBorrowedRolePowerInvalidResponse);

			// The acknowledged Actor sleep cannot stand in for the group wake.
			AssertRejected(id, RecoveryPayloadTestDriver.Parse(game.SerializeSession(id))
				.WithPendingInstruction(actorSleep))
				.Should().NotContain(source.ToString());
		}
		var wolfWake = Confirm(game, id, WakeRole);
		wolfWake.PublicAnnouncement.Should().Be(GameStrings.RoleHoldersWakeUp.Format(GameStrings.WerewolvesGroupName));
		wolfWake.PrivateInstruction.Should().BeNull();
		wolfWake.AffectedPlayerIds.Should().Equal(seats[1]);
		Select(game, id, SelectWerewolfVictim, seats[2]);
		return (game, id, seats);
	}

	private static string AssertRejected(
		Guid id, RecoveryPayloadTestDriver payload, GameService? restored = null)
	{
		restored ??= new GameService();
		Action rehydrate = () => restored.RehydrateSession(payload.Serialize());
		var failure = rehydrate.Should().Throw<InvalidOperationException>().Which;
		restored.GetGameStateView(id).Should().BeNull();
		return failure.Message;
	}

	private static void BeginSecondNight(GameService game, Guid id, Guid victim)
	{
		Confirm(game, id, StartDayDebate);
		Select(game, id, RecordDayVote);
		Confirm(game, id, StartNight);
		Confirm(game, id, WakeRole);
		Attack(game, id, victim);
	}

	private static (GameService Game, Guid Id, Guid[] Seats) StartAtSecondBigBadWolfSleep(bool withJudge)
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers("Ana", "Bruno", "Clara", "Diogo", "Eva", "Filipe", "Gisela", "Hugo")
			.WithRoles(SimpleWerewolf, BigBadWolf, Seer, SimpleVillager,
				SimpleVillager, SimpleVillager, SimpleVillager, withJudge ? StutteringJudge : SimpleVillager);
		builder.StartGame();
		var seats = builder.GetGameState()!.GetPlayers().Select(player => player.Id).ToArray();
		var game = builder.GameService;
		var id = builder.GameId;
		builder.ConfirmGameStart();
		builder.ConfirmNightStart();
		if (withJudge)
		{
			Identify(game, id, StutteringJudge, seats[7]);
			Confirm(game, id, EstablishStutteringJudgeSignal);
		}
		builder.CompleteWerewolfNightAction([seats[0], seats[1]], seats[3]);
		builder.CompleteBigBadWolfNightAction(seats[1], seats[4]);
		builder.CompleteSeerNightAction(seats[2], seats[0]);
		builder.CompleteDawnPhase().IsSuccess.Should().BeTrue();
		Confirm(game, id, StartDayDebate);
		if (withJudge)
		{
			Confirm(game, id, ConductDayVote);
			var signal = InstructionAssert.ExpectType<SelectOptionsInstruction>(game.GetCurrentInstruction(id));
			signal.Semantic.Should().Be(ObserveStutteringJudgeSignal);
			game.ProcessInstruction(id, signal.CreateResponse(StutteringJudgeSignalOptionIds.DidNotOccur))
				.IsSuccess.Should().BeTrue();
		}
		Select(game, id, RecordDayVote);
		Confirm(game, id, StartNight);
		builder.CompleteWerewolfNightAction([seats[0], seats[1]], seats[5]);
		Confirm(game, id, WakeRole);
		Select(game, id, SelectBigBadWolfTarget, seats[6]);
		return (game, id, seats);
	}

	private static GameService ResumePending(
		GameService game, Guid id, int restores, ModeratorInstruction? pending = null)
	{
		pending ??= game.GetCurrentInstruction(id);
		for (var i = 0; i < restores; i++)
		{
			var restored = new GameService();
			restored.RehydrateSession(game.SerializeSession(id)).Should().Be(id);
			restored.GetCurrentInstruction(id).Should().BeEquivalentTo(pending);
			game = restored;
		}
		return game;
	}

	private static (GameService Game, Guid Id, Guid[] Seats) StartFirstNight(
		MainRoleType role, MainRoleType other = SimpleVillager, MainRoleType? borrowed = null)
	{
		var config = new GameSessionConfig(
			["Ana", "Bruno", "Clara", "Diogo", "Eva", "Filipe", "Gisela", "Hugo"],
			[SimpleWerewolf, SimpleWerewolf, role, other,
				SimpleVillager, SimpleVillager, SimpleVillager, SimpleVillager],
			borrowed is { } power ? new ActorSetupCards([power, Defender, Witch]) : null);
		var seats = config.PlayerRoster.Select(player => player.Id).ToArray();
		var game = new GameService();
		var id = game.StartNewGame(config).GameGuid;
		Confirm(game, id, StartGame);
		Confirm(game, id, StartNight);
		if (borrowed is { } source)
		{
			Identify(game, id, Actor, seats[2]);
			var choice = InstructionAssert.ExpectType<SelectOptionsInstruction>(
				game.GetCurrentInstruction(id));
			choice.Semantic.Should().Be(ChooseActorSetupCard);
			var card = config.ActorSetupCards.Cards.Single(c => c.PrintedRole == source);
			game.ProcessInstruction(id, choice.CreateResponse(card.Id.ToString("D"))).IsSuccess.Should().BeTrue();
			Confirm(game, id, PutRoleToSleep);
		}
		Select(game, id, ObserveWerewolfFactionAgentGroup, seats[0], seats[1]);
		return (game, id, seats);
	}

	private static void Attack(GameService game, Guid id, Guid victim)
	{
		Select(game, id, SelectWerewolfVictim, victim);
		Confirm(game, id, PutRoleToSleep);
	}

	private static void Identify(GameService game, Guid id, MainRoleType role, Guid holder)
	{
		InstructionAssert.ExpectType<SelectPlayersInstruction>(game.GetCurrentInstruction(id))
			.RoleIdentification.Should().Be(role);
		Select(game, id, IdentifyRoleHolders, holder);
	}

	private static void Select(GameService game, Guid id,
		ModeratorInstructionSemantic semantic, params Guid[] players)
	{
		var instruction = InstructionAssert.ExpectType<SelectPlayersInstruction>(
			game.GetCurrentInstruction(id));
		instruction.Semantic.Should().Be(semantic);
		game.ProcessInstruction(id, instruction.CreateResponse([.. players])).IsSuccess.Should().BeTrue();
	}

	private static ConfirmationInstruction Confirm(
		GameService game, Guid id, ModeratorInstructionSemantic semantic)
	{
		var instruction = InstructionAssert.ExpectType<ConfirmationInstruction>(
			game.GetCurrentInstruction(id));
		instruction.Semantic.Should().Be(semantic);
		game.ProcessInstruction(id, instruction.CreateResponse()).IsSuccess.Should().BeTrue();
		return instruction;
	}

	private static GameService ResumeSleep(
		GameService game, Guid id, ConfirmationInstruction feedback, int restores)
	{
		feedback.PublicAnnouncement.Should().BeNull();
		feedback.PrivateInstruction.Should().NotBeNullOrWhiteSpace();
		var sleep = InstructionAssert.ExpectType<ConfirmationInstruction>(
			game.GetCurrentInstruction(id));
		sleep.Semantic.Should().Be(PutRoleToSleep);
		sleep.PrivateInstruction.Should().BeNull();
		game = ResumePending(game, id, restores);

		var state = game.GetGameStateView(id)!;
		var history = state.GameHistoryLog.ToArray();
		Action stale = () => game.ProcessInstruction(id, feedback.CreateResponse());
		stale.Should().Throw<InvalidOperationException>();
		Action unrelated = () => game.ProcessInstruction(id, new ModeratorResponse
		{
			InstructionId = sleep.InstructionId,
			Type = ExpectedInputType.PlayerSelection
		});
		unrelated.Should().Throw<InvalidOperationException>();
		game.GetCurrentInstruction(id)!.InstructionId.Should().Be(sleep.InstructionId);
		state.GameHistoryLog.Should().Equal(history);
		return game;
	}

	private static void ResolveDawn(GameService game, Guid id, Guid victim)
	{
		var state = game.GetGameStateView(id)!;
		state.GetCurrentPhase().Should().Be(GamePhase.Dawn);
		Confirm(game, id, FinishNightActions);
		var reveal = InstructionAssert.ExpectType<AssignRolesInstruction>(
			game.GetCurrentInstruction(id));
		reveal.Semantic.Should().Be(AssignDawnVictimRoles);
		reveal.SelectableRolesForPlayers.Keys.Should().Equal(victim);
		game.ProcessInstruction(id, reveal.CreateObservedRoleResponse(new()
		{
			[victim] = SimpleVillager
		})).IsSuccess.Should().BeTrue();
		game.GetCurrentInstruction(id)!.Semantic.Should().Be(StartDayDebate);
		state.GetPlayerState(victim).Health.Should().Be(PlayerHealth.Dead);
		state.GetPlayers().Count(player => player.State.Health == PlayerHealth.Dead)
			.Should().Be(state.TurnNumber);
		state.GameHistoryLog.OfType<NightActionLogEntry>()
			.Should().ContainSingle(entry => entry.ActionType == NightActionType.WerewolfVictimSelection &&
				entry.TurnNumber == state.TurnNumber)
			.Which.TargetIds.Should().Equal(victim);
	}
}
