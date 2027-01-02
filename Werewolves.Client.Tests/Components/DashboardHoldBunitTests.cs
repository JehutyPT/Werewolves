using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Werewolves.Client.Components.Game.Views;
using Werewolves.Client.Components.Pages;
using Werewolves.Client.Fixtures;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Testing;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.StateModels.Core;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Resources;
using Xunit;
using Html = Werewolves.Client.Tests.Helpers.ClientTestReferences.Html;
using PlayerNames = Werewolves.Client.Tests.Helpers.ClientTestReferences.PlayerNames;

namespace Werewolves.Client.Tests.Components;

public sealed class DashboardHoldBunitTests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Continue_LeavingActionAndReturningBeforeTheThresholdRequiresANewHold(bool visitRoster)
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		game.StartPreparedGame(PlayerNames.DefaultFive,
			[
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager
			]);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();

		await InterruptHoldBeforeCompletion(dashboard, timing, game, () =>
		{
			ClickTab(visitRoster ? ClientStrings.Dashboard_TabRoster : ClientStrings.Dashboard_TabStats);
			ClickTab(ClientStrings.Dashboard_TabAction);
		});

		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, dashboard.Find(HoldButtonSelector), timing);
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.StartNight);

		void ClickTab(string label) => dashboard.FindAll(Html.Selectors.Button)
			.Single(button => button.TextContent.Trim() == label).Click();
	}

	[Fact]
	public async Task VoteTarget_ReleaseAndStatsDuringFeedback_RecordTheSelectedPlayerOnce()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToVote(game);
		var target = game.CurrentSession!.GetPlayers().Single(player => player.Name == PlayerNames.Bruno);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		SelectPlayerOption(dashboard, target.Name);

		await CompleteHoldDuringFeedback(dashboard, timing, () =>
		{
			game.CurrentSession.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>()
				.Should().ContainSingle().Which.ReportedOutcomePlayerId.Should().Be(target.Id);
			ShowStats(dashboard);
		});

		game.CurrentSession.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>()
			.Should().ContainSingle().Which.ReportedOutcomePlayerId.Should().Be(target.Id);
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.AssignDayVoteTargetRole);
	}

	[Fact]
	public async Task Thief_ChangingOfferRequiresANewHoldAndCannotChangeTheExchangeDuringFeedback()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		var lockIn = RoleLockIn.CreateFromPrintedRoles(1, PlayerNames.DefaultFive.Length,
			[
				MainRoleType.Thief,
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.Seer,
				MainRoleType.Cupid
			], MainRoleType.Seer, MainRoleType.Cupid);
		var start = game.StartPreparedGame(new GameSessionConfig(PlayerNames.DefaultFive.ToList(), lockIn));
		var night = game.ProcessInput(start.CreateResponse()).ModeratorInstruction
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var identification = game.ProcessInput(night.CreateResponse()).ModeratorInstruction
			.Should().BeOfType<SelectPlayersInstruction>().Subject;
		var holder = game.CurrentSession!.GetPlayers().First();
		var choice = game.ProcessInput(identification.CreateResponse([holder.Id])).ModeratorInstruction
			.Should().BeOfType<SelectOptionsInstruction>().Subject;
		choice.Semantic.Should().Be(ModeratorInstructionSemantic.ChooseThiefOffer);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		var optionSelector = $"[data-testid='{ModeratorUiTestIds.SelectOptionsOption}']";
		dashboard.FindAll(optionSelector)[1].Click();
		await InterruptHoldBeforeCompletion(dashboard, timing, game, () => dashboard.FindAll(optionSelector)[0].Click());
		dashboard.FindAll(optionSelector)[0].GetAttribute(Html.Attributes.AriaPressed).Should().Be(Html.AriaValues.True);
		game.CurrentSession.GameHistoryLog.OfType<PermanentRoleSwapCommittedLogEntry>().Should().BeEmpty();

		await CompleteHoldDuringFeedback(dashboard, timing, () =>
		{
			holder.State.CurrentRole.Should().Be(MainRoleType.Seer);
			dashboard.FindAll(optionSelector)[1].Click();
		});

		holder.State.CurrentRole.Should().Be(MainRoleType.Seer);
		var recovered = new GameClientManager(new GameService(),
			saveStore: context.Services.GetRequiredService<IGameSessionSaveStore>());
		var recoveredHolder = recovered.CurrentSession!.GetPlayers().Single(player => player.Id == holder.Id);
		recoveredHolder.State.CurrentRole.Should().Be(MainRoleType.Seer);
		recoveredHolder.State.PhysicalCharacterCardId.Should().Be(lockIn.Offer1!.Id);
		recovered.CurrentSession.GameHistoryLog.OfType<PermanentRoleSwapCommittedLogEntry>()
			.Should().ContainSingle();
		var sleep = recovered.CurrentInstruction.Should().BeOfType<ConfirmationInstruction>().Subject;
		sleep.InstructionId.Should().Be(game.CurrentInstruction!.InstructionId);
		sleep.Semantic.Should().Be(ModeratorInstructionSemantic.PutRoleToSleep);
		recovered.ProcessInput(sleep.CreateResponse()).IsSuccess.Should().BeTrue();
		recovered.CurrentInstruction!.Semantic.Should().NotBe(ModeratorInstructionSemantic.ChooseThiefOffer);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public async Task VoteTarget_ChangingTheOutcomeRequiresANewHold(bool tie, bool restoreOriginal)
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToVote(game);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		SelectPlayerOption(dashboard, PlayerNames.Ana);

		await InterruptHoldBeforeCompletion(dashboard, timing, game, () =>
		{
			SelectPlayerOption(dashboard, tie ? GameStrings.DayVoteNoEliminationOption : PlayerNames.Bruno);
			if (restoreOriginal)
			{
				SelectPlayerOption(dashboard, PlayerNames.Ana);
			}
		});

		game.CurrentSession!.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>().Should().BeEmpty();
		var target = restoreOriginal ? PlayerNames.Ana : PlayerNames.Bruno;
		dashboard.Find("[role=option][aria-selected=true]").TextContent.Should()
			.Contain(tie ? GameStrings.DayVoteNoEliminationOption : target);
		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, dashboard.Find(HoldButtonSelector), timing);

		var outcome = game.CurrentSession.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>()
			.Should().ContainSingle().Which;
		outcome.ReportedOutcomePlayerId.Should().Be(tie
			? Guid.Empty
			: game.CurrentSession.GetPlayers().Single(player => player.Name == target).Id);
		game.CurrentInstruction!.Semantic.Should().Be(tie
			? ModeratorInstructionSemantic.StartNight
			: ModeratorInstructionSemantic.AssignDayVoteTargetRole);
	}

	[Fact]
	public async Task VoteTarget_RemovedDuringHold_DoesNotSubmitAnImplicitTie()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToVote(game);
		var voteId = game.CurrentInstruction!.InstructionId;
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		var button = dashboard.Find(HoldButtonSelector);
		button.HasAttribute(Html.Attributes.Disabled).Should().BeTrue();
		SelectPlayerOption(dashboard, PlayerNames.Bruno);

		var hold = RenderedHoldButtonDriver.StartHoldAsync(button);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		SelectPlayerOption(dashboard, PlayerNames.Bruno);
		button.HasAttribute(Html.Attributes.Disabled).Should().BeTrue();
		timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);

		dashboard.FindAll(CompletedSelector).Should().BeEmpty();
		game.CurrentInstruction!.InstructionId.Should().Be(voteId);
		game.CurrentSession!.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>().Should().BeEmpty();
		timing.AdvanceBy(RenderedHoldButtonDriver.SuccessFlashDuration);
		await hold;

		SelectPlayerOption(dashboard, GameStrings.DayVoteNoEliminationOption);
		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, button, timing);
		game.CurrentSession.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>()
			.Should().ContainSingle().Which.ReportedOutcomePlayerId.Should().BeEmpty();
		game.CurrentPhase.Should().Be(GamePhase.Night);
		game.TurnNumber.Should().Be(2);
	}

	private static void SelectPlayerOption(IRenderedComponent<DashboardPage> dashboard, string label) =>
		dashboard.FindAll(Html.Selectors.ElementWithRole(Html.Elements.ListItem, Html.Roles.Option))
			.Single(option => option.TextContent.Contains(label, StringComparison.CurrentCulture)).Click();

	[Fact]
	public async Task EncyclopediaDuringObservation_CancelsHoldAndRestoresPrivateDraftForOneFreshSubmission()
	{
		using var context = new ModeratorComponentTestContext();
		context.JSInterop.SetupModule("./_content/Werewolves.Client.Shared/js/encyclopedia.js").Mode = JSRuntimeMode.Loose;
		var timing = new ControlledHoldButtonTiming();
		var haptic = new HoldButtonInteractionTests.RecordingHapticFeedbackService();
		var store = new CountingSaveStore();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		context.Services.AddSingleton<IHapticFeedbackService>(haptic);
		context.Services.AddSingleton<IGameSessionSaveStore>(store);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToObservation(game);
		var writes = store.Writes;
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		dashboard.FindButtonByAccessibleName(ClientStrings.Dashboard_ModeratorLabel).Click();
		SelectPlayerOption(dashboard, PlayerNames.Ana);

		var hold = RenderedHoldButtonDriver.StartHoldAsync(dashboard.Find(HoldButtonSelector));
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		var pending = game.CurrentInstruction;
		var feedback = (haptic.Clicks, haptic.LongPresses);
		dashboard.FindButtonByAccessibleName(ClientStrings.Guide_Open).Click();
		dashboard.Find("main").HasAttribute("inert").Should().BeTrue();
		dashboard.Find(HoldButtonSelector).HasAttribute(Html.Attributes.Disabled).Should().BeTrue();
		var role = GameGuide.ForRole(MainRoleType.Witch);
		dashboard.Find("dialog input[type=search]").Input(role.Title);
		dashboard.FindButtonByAccessibleName($"{role.Title} · {role.Label}").Click();
		dashboard.Find("dialog").TextContent.Should().Contain(role.Essentials);
		dashboard.FindAll("dialog button").Single(button => button.TextContent.Trim() == ClientStrings.Guide_ReturnGame).Click();

		// Even a quick lookup that finishes before the hold would expire must cancel it.
		timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		await RenderedHoldButtonDriver.ReleaseHoldAsync(dashboard.Find(HoldButtonSelector));
		timing.AdvanceBy(RenderedHoldButtonDriver.SuccessFlashDuration);
		await hold;
		game.CurrentInstruction.Should().BeSameAs(pending);
		ObservedWerewolfGroups(game).Should().BeEmpty();
		store.Writes.Should().Be(writes);
		(haptic.Clicks, haptic.LongPresses).Should().Be(feedback);
		dashboard.Find("main").HasAttribute("inert").Should().BeFalse();
		dashboard.FindButtonByAccessibleName(ClientStrings.Dashboard_ModeratorLabel)
			.GetAttribute(Html.Attributes.AriaExpanded).Should().Be(Html.AriaValues.True);
		dashboard.Find(SelectedOptionSelector).TextContent.Should().Contain(PlayerNames.Ana);

		await CompleteHoldDuringFeedback(dashboard, timing, () =>
			dashboard.FindButtonByAccessibleName(ClientStrings.Guide_Open).HasAttribute(Html.Attributes.Disabled).Should().BeTrue());
		store.Writes.Should().Be(writes + 1);
		ObservedWerewolfGroups(game).Should().ContainSingle();
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
		dashboard.FindButtonByAccessibleName(ClientStrings.Guide_Open).HasAttribute(Html.Attributes.Disabled).Should().BeFalse();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task WerewolfObservation_StatsBeforeThreshold_DoesNotSubmitBehindTheAbandonDialog(bool openDialog)
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToObservation(game);
		var pending = game.CurrentInstruction!;
		var store = context.Services.GetRequiredService<IGameSessionSaveStore>();
		var recovery = store.Load();
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		SelectPlayerOption(dashboard, PlayerNames.Ana);

		var hold = RenderedHoldButtonDriver.StartHoldAsync(dashboard.Find(HoldButtonSelector));
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		ShowStats(dashboard);
		if (openDialog)
		{
			dashboard.Find($"[data-testid='{ModeratorUiTestIds.AbandonGameButton}']").Click();
		}

		// The browser never delivered pointerleave or pointercancel.
		timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		dashboard.FindAll(CompletedSelector).Should().BeEmpty();
		timing.AdvanceBy(RenderedHoldButtonDriver.SuccessFlashDuration);
		await hold;
		if (openDialog)
		{
			dashboard.FindAll("[role='dialog'] button")
				.Single(button => button.TextContent.Trim() == ClientStrings.Landing_NewGameCancelButton).Click();
		}

		game.CurrentInstruction!.InstructionId.Should().Be(pending.InstructionId);
		game.CurrentSession!.GameHistoryLog.OfType<FactionFactsCommittedLogEntry>().Should().BeEmpty();
		store.Load().Should().Be(recovery);

		dashboard.FindAll(Html.Selectors.Button)
			.Single(tab => tab.TextContent.Trim() == ClientStrings.Dashboard_TabAction).Click();
		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, dashboard.Find(HoldButtonSelector), timing);
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
	}

	[Fact]
	public async Task WerewolfObservation_EditedGroupNeedsAFreshHoldAndDoesNotCarryIntoVictimSelection()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		var start = game.StartPreparedGame(PlayerNames.DefaultFive,
			[
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager
			]);
		var night = game.ProcessInput(start.CreateResponse()).ModeratorInstruction
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		game.ProcessInput(night.CreateResponse()).IsSuccess.Should().BeTrue();
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		SelectPlayerOption(dashboard, PlayerNames.Ana);
		SelectPlayerOption(dashboard, PlayerNames.Bruno);

		await InterruptHoldBeforeCompletion(dashboard, timing, game, () =>
		{
			SelectPlayerOption(dashboard, PlayerNames.Bruno);
			dashboard.Find(HoldButtonSelector).HasAttribute(Html.Attributes.Disabled).Should().BeTrue();
			SelectPlayerOption(dashboard, PlayerNames.Catarina);
		});

		var session = game.CurrentSession!;
		session.GameHistoryLog.OfType<FactionFactsCommittedLogEntry>().Should().BeEmpty();
		dashboard.FindButtonByAccessibleName(ClientStrings.Dashboard_ModeratorLabel).Click();
		dashboard.FindButtonByAccessibleName(ClientStrings.Dashboard_ModeratorLabel)
			.GetAttribute(Html.Attributes.AriaExpanded).Should().Be(Html.AriaValues.True);
		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, dashboard.Find(HoldButtonSelector), timing);

		session.GetPlayers().Where(player =>
				session.GetFactionAgentKnowledge(player.Id, Faction.Werewolf) == FactionAgentKnowledge.KnownAgent)
			.Select(player => player.Name).Should().BeEquivalentTo([PlayerNames.Ana, PlayerNames.Catarina]);
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
		dashboard.FindAll("[role=option][aria-selected=true]").Should().BeEmpty();
		dashboard.Find(HoldButtonSelector).HasAttribute(Html.Attributes.Disabled).Should().BeTrue();
	}

	[Fact]
	public async Task WerewolfObservation_StatsDuringFeedback_PreservesTheExactGroupAndNextInstruction()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToObservation(game);
		var werewolf = game.CurrentSession!.GetPlayers().First();
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		SelectPlayerOption(dashboard, werewolf.Name);

		await CompleteHoldDuringFeedback(dashboard, timing, () =>
		{
			game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
			ShowStats(dashboard);
		});

		var recovered = new GameClientManager(new GameService(),
			saveStore: context.Services.GetRequiredService<IGameSessionSaveStore>());
		recovered.CurrentSession!.GameHistoryLog.OfType<FactionFactsCommittedLogEntry>()
			.Should().ContainSingle(entry => entry.Source.Kind == FactionFactSourceKind.ScheduledObservation);
		recovered.CurrentSession.GetFactionAgentKnowledge(werewolf.Id, Faction.Werewolf)
			.Should().Be(FactionAgentKnowledge.KnownAgent);
		recovered.CurrentInstruction!.InstructionId.Should().Be(game.CurrentInstruction!.InstructionId);
		recovered.CurrentInstruction.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
	}

	[Fact]
	public async Task WerewolfObservation_WhenCoreRejectsTheResponse_DoesNotShowSuccessOrAdvance()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToObservation(game);
		var pending = game.CurrentInstruction!;
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		SelectPlayerOption(dashboard, PlayerNames.Ana);
		var hold = RenderedHoldButtonDriver.StartHoldAsync(dashboard.Find(HoldButtonSelector));
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		context.Services.GetRequiredService<GameService>().DiscardSession(game.ActiveGameId!.Value)
			.Should().BeTrue();

		timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		dashboard.FindAll(CompletedSelector).Should().BeEmpty();
		timing.AdvanceBy(RenderedHoldButtonDriver.SuccessFlashDuration);
		await hold;

		game.CurrentInstruction!.InstructionId.Should().Be(pending.InstructionId);
		dashboard.FindAll("[role=alertdialog]").Should().BeEmpty();
		game.SaveFailure.Should().BeNull();
		game.CurrentSession!.GameHistoryLog.OfType<FactionFactsCommittedLogEntry>().Should().BeEmpty();
	}

	[Fact]
	public async Task WerewolfObservation_SlidingOffBeforeTheThresholdKeepsTheGroupUntilAFreshHold()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToEightSeatObservation(game);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		SelectPlayerOption(dashboard, PlayerNames.Filipe);
		SelectPlayerOption(dashboard, PlayerNames.Eva);

		await SlideOffBeforeThreshold(dashboard, timing, game, releaseOnButton: false);

		dashboard.FindAll(SelectedOptionSelector).Select(option => option.TextContent)
			.Should().SatisfyRespectively(
				filipe => filipe.Should().Contain(PlayerNames.Filipe),
				eva => eva.Should().Contain(PlayerNames.Eva));
		game.CurrentSession!.GameHistoryLog.OfType<FactionFactsCommittedLogEntry>().Should().BeEmpty();

		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, dashboard.Find(HoldButtonSelector), timing);

		ObservedWerewolfGroups(game).Should().ContainSingle();
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
		dashboard.FindAll(OptionSelector).Should().HaveCount(6);
	}

	[Fact]
	public async Task WerewolfVictim_SlidingOffBeforeTheThresholdNeverChoosesThatVictim()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToEightSeatObservation(game);
		var players = game.CurrentSession!.GetPlayers().ToArray();
		var werewolves = players.Where(player => player.Name is PlayerNames.Filipe or PlayerNames.Eva)
			.Select(player => player.Id).ToHashSet();
		var observation = game.CurrentInstruction.Should().BeOfType<SelectPlayersInstruction>().Subject;
		game.ProcessInput(observation.CreateResponse(werewolves)).IsSuccess.Should().BeTrue();
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		SelectPlayerOption(dashboard, PlayerNames.Ana);

		await SlideOffBeforeThreshold(dashboard, timing, game, releaseOnButton: false);
		await SlideOffBeforeThreshold(dashboard, timing, game, releaseOnButton: true);

		dashboard.Find(SelectedOptionSelector).TextContent.Should().Contain(PlayerNames.Ana);
		SelectPlayerOption(dashboard, PlayerNames.Bruno);
		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, dashboard.Find(HoldButtonSelector), timing);
		game.CurrentInstruction!.Semantic.Should().NotBe(ModeratorInstructionSemantic.SelectWerewolfVictim);
		AdvanceToDawnReveal(game);

		var bruno = players.Single(player => player.Name == PlayerNames.Bruno);
		game.CurrentSession.GameHistoryLog.OfType<DawnVictimDeterminedLogEntry>()
			.Should().ContainSingle().Which.PlayerId.Should().Be(bruno.Id);
	}

	[Fact]
	public async Task VoteTarget_SlidingOffBeforeTheThresholdKeepsTheTargetUntilAFreshHold()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToVote(game);
		var target = game.CurrentSession!.GetPlayers().Single(player => player.Name == PlayerNames.Bruno);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		SelectPlayerOption(dashboard, target.Name);

		await SlideOffBeforeThreshold(dashboard, timing, game, releaseOnButton: true);

		game.CurrentSession.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>().Should().BeEmpty();
		dashboard.Find(SelectedOptionSelector).TextContent.Should().Contain(target.Name);
		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, dashboard.Find(HoldButtonSelector), timing);

		game.CurrentSession.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>()
			.Should().ContainSingle().Which.ReportedOutcomePlayerId.Should().Be(target.Id);
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.AssignDayVoteTargetRole);
	}

	[Fact]
	public async Task WerewolfObservation_SlidingOffAfterAcceptanceKeepsTheSingleCommittedGroup()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToEightSeatObservation(game);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		SelectPlayerOption(dashboard, PlayerNames.Filipe);
		SelectPlayerOption(dashboard, PlayerNames.Eva);
		var button = dashboard.Find(HoldButtonSelector);

		var hold = RenderedHoldButtonDriver.StartHoldAsync(button);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		dashboard.FindAll(CompletedSelector).Should().ContainSingle();
		var accepted = game.CurrentInstruction!;
		accepted.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
		await RenderedHoldButtonDriver.LeaveHoldAsync(button);
		timing.AdvanceBy(RenderedHoldButtonDriver.SuccessFlashDuration);
		await hold;
		await RenderedHoldButtonDriver.FlushAsync(dashboard);

		ObservedWerewolfGroups(game).Should().ContainSingle();
		game.CurrentInstruction!.InstructionId.Should().Be(accepted.InstructionId);
		dashboard.FindAll(CompletedSelector).Should().BeEmpty();
		dashboard.FindAll(OptionSelector).Should().HaveCount(6);
	}

	private static string HoldButtonSelector => $"[data-testid='{ModeratorUiTestIds.HoldButton}']";
	private static string CompletedSelector => $".{ClientTestReferences.Css.Classes.HoldComplete}";
	private static string OptionSelector => Html.Selectors.ElementWithRole(Html.Elements.ListItem, Html.Roles.Option);
	private static string SelectedOptionSelector => "[role=option][aria-selected=true]";

	private sealed class CountingSaveStore : IGameSessionSaveStore
	{
		public int Writes { get; private set; }
		public string? Load() => null;
		public void Save(string serializedSession) => Writes++;
		public void Clear() => Writes++;
	}

	// A finger leaves the button about 100 ms in and stays down past the threshold. It lifts outside,
	// or slides back first and lifts on the button.
	private static async Task SlideOffBeforeThreshold(
		IRenderedComponent<DashboardPage> dashboard,
		ControlledHoldButtonTiming timing,
		GameClientManager game,
		bool releaseOnButton)
	{
		var pending = game.CurrentInstruction!;
		var button = dashboard.Find(HoldButtonSelector);
		var hold = RenderedHoldButtonDriver.StartHoldAsync(button);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		timing.AdvanceBy(TimeSpan.FromMilliseconds(100));
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		await RenderedHoldButtonDriver.LeaveHoldAsync(button);
		timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		if (releaseOnButton)
		{
			await RenderedHoldButtonDriver.ReleaseHoldAsync(button);
		}
		timing.AdvanceBy(RenderedHoldButtonDriver.SuccessFlashDuration);
		await hold;
		await RenderedHoldButtonDriver.FlushAsync(dashboard);

		dashboard.FindAll(CompletedSelector).Should().BeEmpty();
		game.CurrentInstruction!.InstructionId.Should().Be(pending.InstructionId);
	}

	internal static async Task InterruptHoldBeforeCompletion(
		IRenderedComponent<DashboardPage> dashboard,
		ControlledHoldButtonTiming timing,
		GameClientManager game,
		Action interrupt)
	{
		var pending = game.CurrentInstruction!;
		var hold = RenderedHoldButtonDriver.StartHoldAsync(dashboard.Find(HoldButtonSelector));
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		var lastMillisecond = TimeSpan.FromMilliseconds(1);
		timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration - lastMillisecond);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		game.CurrentInstruction!.InstructionId.Should().Be(pending.InstructionId);
		await dashboard.InvokeAsync(interrupt);
		timing.AdvanceBy(lastMillisecond);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		await RenderedHoldButtonDriver.ReleaseHoldAsync(dashboard.Find(HoldButtonSelector));
		dashboard.FindAll(CompletedSelector).Count.Should().Be(0);
		timing.AdvanceBy(RenderedHoldButtonDriver.SuccessFlashDuration);
		await hold;
		game.CurrentInstruction!.InstructionId.Should().Be(pending.InstructionId);
	}

	private static async Task CompleteHoldDuringFeedback(
		IRenderedComponent<DashboardPage> rendered,
		ControlledHoldButtonTiming timing,
		Action duringFeedback)
	{
		var button = rendered.Find(HoldButtonSelector);
		var hold = RenderedHoldButtonDriver.StartHoldAsync(button);
		await RenderedHoldButtonDriver.FlushAsync(rendered);
		timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration);
		await RenderedHoldButtonDriver.FlushAsync(rendered);
		rendered.FindAll(CompletedSelector).Should().ContainSingle();
		var release = RenderedHoldButtonDriver.ReleaseHoldAsync(button);
		await RenderedHoldButtonDriver.FlushAsync(rendered);
		duringFeedback();
		await RenderedHoldButtonDriver.ReleaseHoldAsync(button);
		timing.AdvanceBy(RenderedHoldButtonDriver.SuccessFlashDuration);
		await Task.WhenAll(hold, release);
	}

	private static void ShowStats(IRenderedComponent<DashboardPage> dashboard) =>
		dashboard.FindAll(Html.Selectors.Button)
			.Single(tab => tab.TextContent.Trim() == ClientStrings.Dashboard_TabStats).Click();

	private static void AdvanceToObservation(GameClientManager game)
	{
		var start = game.StartPreparedGame(PlayerNames.DefaultFive,
			[
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager
			]);
		game.ProcessInput(start.CreateResponse()).IsSuccess.Should().BeTrue();
		var night = game.CurrentInstruction.Should().BeOfType<ConfirmationInstruction>().Subject;
		game.ProcessInput(night.CreateResponse()).IsSuccess.Should().BeTrue();
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
	}

	private static void AdvanceToEightSeatObservation(GameClientManager game)
	{
		var start = game.StartPreparedGame(
			[.. PlayerNames.DefaultFive, PlayerNames.Carla, PlayerNames.Filipe, PlayerNames.Eva],
			[
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleWerewolf,
				MainRoleType.Seer,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager
			]);
		game.ProcessInput(start.CreateResponse()).IsSuccess.Should().BeTrue();
		var night = game.CurrentInstruction.Should().BeOfType<ConfirmationInstruction>().Subject;
		game.ProcessInput(night.CreateResponse()).IsSuccess.Should().BeTrue();
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
	}

	private static IEnumerable<FactionFactsCommittedLogEntry> ObservedWerewolfGroups(GameClientManager game) =>
		game.CurrentSession!.GameHistoryLog.OfType<FactionFactsCommittedLogEntry>()
			.Where(entry => entry.Source.Kind == FactionFactSourceKind.ScheduledObservation);

	private static void AdvanceToDawnReveal(GameClientManager game)
	{
		var players = game.CurrentSession!.GetPlayers().ToArray();
		for (var step = 0; step < 20 && game.CurrentInstruction!.Semantic != ModeratorInstructionSemantic.AssignDawnVictimRoles; step++)
		{
			var response = game.CurrentInstruction switch
			{
				ConfirmationInstruction confirmation => confirmation.CreateResponse(),
				SelectPlayersInstruction { Semantic: ModeratorInstructionSemantic.IdentifyRoleHolders or ModeratorInstructionSemantic.SelectSeerTarget } selection =>
					selection.CreateResponse([players.First(player => selection.SelectablePlayerIds.Contains(player.Id)).Id]),
				_ => throw new InvalidOperationException($"Unexpected instruction {game.CurrentInstruction.Semantic}.")
			};
			game.ProcessInput(response).IsSuccess.Should().BeTrue();
		}
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.AssignDawnVictimRoles);
	}

	internal static void AdvanceToVote(GameClientManager game)
	{
		AdvanceToObservation(game);
		var players = game.CurrentSession!.GetPlayers().ToArray();
		for (var step = 0; step < 20 && game.CurrentInstruction!.Semantic != ModeratorInstructionSemantic.RecordDayVote; step++)
		{
			var response = game.CurrentInstruction switch
			{
				ConfirmationInstruction confirmation => confirmation.CreateResponse(),
				SelectPlayersInstruction { Semantic: ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup } observation =>
					observation.CreateResponse([players[0].Id]),
				SelectPlayersInstruction { Semantic: ModeratorInstructionSemantic.SelectWerewolfVictim } attack =>
					attack.CreateResponse([players[4].Id]),
				AssignRolesInstruction reveal => reveal.CreateResponse(reveal.PlayersForAssignment.ToDictionary(
					playerId => playerId, _ => MainRoleType.SimpleVillager)),
				_ => throw new InvalidOperationException($"Unexpected instruction {game.CurrentInstruction.Semantic}.")
			};
			game.ProcessInput(response).IsSuccess.Should().BeTrue();
		}
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.RecordDayVote);
	}
}
