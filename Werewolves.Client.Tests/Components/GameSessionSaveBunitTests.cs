using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Werewolves.Client.Components;
using Werewolves.Client.Components.Game.Views;
using Werewolves.Client.Components.Pages;
using Werewolves.Client.Fixtures;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Testing;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models.Instructions;
using Xunit;
using PlayerNames = Werewolves.Client.Tests.Helpers.ClientTestReferences.PlayerNames;

namespace Werewolves.Client.Tests.Components;

public sealed class GameSessionSaveBunitTests
{
	[Fact]
	public async Task AcceptedHold_PausesOnceAndOffersSilentRecoveryAcrossResume()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		var store = new SaveStore();
		var haptics = new HoldButtonInteractionTests.RecordingHapticFeedbackService();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		context.Services.AddSingleton<IGameSessionSaveStore>(store);
		context.Services.AddSingleton<IHapticFeedbackService>(haptics);
		var game = context.Services.GetRequiredService<GameClientManager>();
		StartGame(game);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		store.FailWrites = true;
		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, dashboard.Find(HoldButton), timing);
		var night = game.CurrentInstruction!;
		night.Semantic.Should().Be(ModeratorInstructionSemantic.StartNight);
		var afterHold = (haptics.LongPresses, haptics.Clicks);
		var warning = dashboard.Find("[role=alertdialog]");
		warning.TextContent.Should().Contain(ClientStrings.SessionSave_Warning);
		dashboard.Find("main").HasAttribute("inert").Should().BeTrue();
		Click(ClientStrings.SessionSave_Retry);
		game.CurrentInstruction.Should().BeSameAs(night);
		dashboard.Find("[role=alertdialog]").TextContent.Should().Contain(ClientStrings.SessionSave_Retry);
		Click(ClientStrings.SessionSave_Continue);
		dashboard.Find("main").HasAttribute("inert").Should().BeFalse();
		(haptics.LongPresses, haptics.Clicks).Should().Be(afterHold);
		await game.ReconcileAudioAfterResumeAsync();
		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, dashboard.Find(HoldButton), timing);
		var pending = game.CurrentInstruction!;
		pending.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
		dashboard.FindAll("[role=alertdialog]").Should().BeEmpty();
		var afterSecondHold = (haptics.LongPresses, haptics.Clicks);
		Click(ClientStrings.SessionSave_Unsaved);
		dashboard.Find("[role=alertdialog]").TextContent.Should().Contain(ClientStrings.SessionSave_Warning);
		store.FailWrites = false;
		Click(ClientStrings.SessionSave_Retry);
		dashboard.FindAll("[role=alertdialog]").Should().BeEmpty();
		dashboard.Markup.Should().NotContain(ClientStrings.SessionSave_Unsaved);
		game.CurrentInstruction.Should().BeSameAs(pending);
		(haptics.LongPresses, haptics.Clicks).Should().Be(afterSecondHold);

		void Click(string label) => dashboard.FindAll("button").Single(button => button.TextContent.Trim() == label).Click();
	}

	[Fact]
	public async Task ReopeningAndDismissingTheSaveWarningCancelsAPendingHold()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		var store = new SaveStore();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		context.Services.AddSingleton<IGameSessionSaveStore>(store);
		var game = context.Services.GetRequiredService<GameClientManager>();
		var start = StartGame(game);
		store.FailWrites = true;
		game.ProcessInput(start.CreateResponse()).IsSuccess.Should().BeTrue();
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		Click(ClientStrings.SessionSave_Continue);

		await DashboardHoldBunitTests.InterruptHoldBeforeCompletion(dashboard, timing, game, () =>
		{
			Click(ClientStrings.SessionSave_Unsaved);
			Click(ClientStrings.SessionSave_Continue);
		});

		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, dashboard.Find(HoldButton), timing);
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);

		void Click(string label) => dashboard.FindAll("button").Single(button => button.TextContent.Trim() == label).Click();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RemountedRoutes_KeepTheUnsavedInstructionAndExistingDecision(bool acknowledged)
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		var store = new SaveStore();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		context.Services.AddSingleton<IGameSessionSaveStore>(store);
		var game = context.Services.GetRequiredService<GameClientManager>();
		var start = StartGame(game);
		var continueButton = $"[data-testid='{ModeratorUiTestIds.LandingContinueButton}']";
		var original = context.RenderModeratorComponent<Routes>();
		original.Find(continueButton).Click();
		store.FailWrites = true;
		await RenderedHoldButtonDriver.CompleteHoldAsync(original, original.Find(HoldButton), timing);
		var pending = game.CurrentInstruction!;
		pending.Semantic.Should().Be(ModeratorInstructionSemantic.StartNight);
		if (acknowledged)
		{
			original.FindAll("button").Single(button => button.TextContent.Trim() == ClientStrings.SessionSave_Continue).Click();
		}

		await context.DisposeComponentsAsync();
		var remounted = context.RenderModeratorComponent<Routes>();
		var button = remounted.Find(continueButton);
		var night = string.Format(ClientStrings.Dashboard_PhaseTurnFormat, ClientStrings.Dashboard_PhaseNight, 1);
		button.ParentElement!.TextContent.Should().Contain(ClientStrings.SessionSave_Unsaved)
			.And.NotContain(night).And.NotContain(ClientStrings.Landing_RecoveryWarning);
		button.Click();
		game.CurrentInstruction.Should().BeSameAs(pending);
		remounted.FindAll("[role=alertdialog]").Should().HaveCount(acknowledged ? 0 : 1);
		if (acknowledged)
		{
			remounted.FindAll("button").Should().ContainSingle(button => button.TextContent.Trim() == ClientStrings.SessionSave_Unsaved);
		}
		new GameClientManager(new GameService(), saveStore: store).CurrentInstruction!.InstructionId.Should().Be(start.InstructionId);
	}

	[Fact]
	public async Task Victory_WhenLastSaveFails_OffersRetryUntilLocalDismissal()
	{
		using var context = new ModeratorComponentTestContext();
		var store = new SaveStore();
		context.Services.AddSingleton<IGameSessionSaveStore>(store);
		var game = context.Services.GetRequiredService<GameClientManager>();
		var start = game.StartPreparedGame(PlayerNames.DefaultFive,
			[
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager
			]);
		store.FailWhen = () => game.CurrentInstruction is FinishedGameConfirmationInstruction;
		var cut = context.RenderModeratorComponent<Routes>();
		cut.Find($"[data-testid='{ModeratorUiTestIds.LandingContinueButton}']").Click();
		await cut.InvokeAsync(() => PostGameLobbyPrefillBunitTests.PlayToWerewolfVictoryAtDawn(game, start));
		var victory = game.CurrentInstruction.Should().BeOfType<FinishedGameConfirmationInstruction>().Subject;
		cut.Find("[role=alertdialog]").TextContent.Should().Contain(ClientStrings.SessionSave_Warning);
		cut.Find("main").HasAttribute("inert").Should().BeTrue();
		Click(ClientStrings.SessionSave_Continue);
		cut.Find("h1").TextContent.Should().Be(ClientStrings.Victory_Title);
		Click(ClientStrings.SessionSave_Unsaved);
		store.FailWhen = null;
		Click(ClientStrings.SessionSave_Retry);
		cut.FindAll("[role=alertdialog]").Should().BeEmpty();
		cut.Markup.Should().NotContain(ClientStrings.SessionSave_Unsaved);
		var restored = new GameClientManager(new GameService(), saveStore: store);
		restored.CurrentInstruction!.InstructionId.Should().Be(victory.InstructionId);
		Click(ClientStrings.Victory_ReturnToLobbyButton);
		game.HasActiveSession.Should().BeFalse();

		void Click(string label) => cut.FindAll("button").Single(button => button.TextContent.Trim() == label).Click();
	}

	[Fact]
	public async Task RecoveredVote_DescribesDebateThenAllowsTheKnownResultThroughOrdinaryHolds()
	{
		var store = new SaveStore();
		var live = new GameClientManager(new GameService(), saveStore: store);
		DashboardHoldBunitTests.AdvanceToVote(live);
		var target = live.CurrentSession!.GetPlayers().Single(player => player.Name == PlayerNames.Bruno);
		var vote = live.CurrentInstruction.Should().BeOfType<SelectPlayersInstruction>().Subject;
		store.FailWrites = true;
		live.ProcessInput(vote.CreateResponse([target.Id])).IsSuccess.Should().BeTrue();
		var pending = live.CurrentInstruction!;
		pending.Semantic.Should().Be(ModeratorInstructionSemantic.AssignDayVoteTargetRole);
		store.FailWrites = false;
		live.RetrySave(live.SaveFailure!);
		live.CurrentInstruction.Should().BeSameAs(pending);
		live.SaveFailure.Should().BeNull();

		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		context.Services.AddSingleton<IGameSessionSaveStore>(store);
		var cut = context.RenderModeratorComponent<Routes>();
		var recovered = context.Services.GetRequiredService<GameClientManager>();
		recovered.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.StartDayDebate);
		recovered.CurrentSession!.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>().Should().BeEmpty();
		var before = store.Load();
		var card = cut.Find($"[data-testid='{ModeratorUiTestIds.LandingContinueButton}']").ParentElement!;
		var day = string.Format(ClientStrings.Dashboard_PhaseTurnFormat, ClientStrings.Dashboard_PhaseDay, live.TurnNumber);
		card.TextContent.Should().Contain(string.Format(ClientStrings.Landing_SavedDebateFormat, day));
		card.TextContent.Should().Contain(ClientStrings.Landing_RecoveryWarning);
		card.OuterHtml.Should().NotContain(target.Name);
		cut.FindAll(HoldButton).Should().BeEmpty();
		cut.Find($"[data-testid='{ModeratorUiTestIds.LandingContinueButton}']").Click();
		store.Load().Should().Be(before);
		await RenderedHoldButtonDriver.CompleteHoldAsync(cut, cut.Find(HoldButton), timing);
		recovered.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.RecordDayVote);
		cut.FindAll("li[role=option]").Single(option => option.TextContent.Contains(target.Name)).Click();
		await RenderedHoldButtonDriver.CompleteHoldAsync(cut, cut.Find(HoldButton), timing);
		recovered.CurrentSession.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>()
			.Should().ContainSingle().Which.ReportedOutcomePlayerId.Should().Be(target.Id);
		recovered.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.AssignDayVoteTargetRole);
	}

	[Fact]
	public void RecoveredNight_LandingShowsOnlyPhaseAndTurnBeforeContinuingPrivateAction()
	{
		var store = new SaveStore();
		var live = new GameClientManager(new GameService(), saveStore: store);
		var start = StartGame(live);
		var night = live.ProcessInput(start.CreateResponse()).ModeratorInstruction
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var observation = live.ProcessInput(night.CreateResponse()).ModeratorInstruction
			.Should().BeOfType<SelectPlayersInstruction>().Subject;
		var holder = live.CurrentSession!.GetPlayers().First();
		var pending = live.ProcessInput(observation.CreateResponse([holder.Id])).ModeratorInstruction!;
		pending.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);

		using var context = new ModeratorComponentTestContext();
		context.Services.AddSingleton<IGameSessionSaveStore>(store);
		var cut = context.RenderModeratorComponent<Routes>();
		var button = cut.Find($"[data-testid='{ModeratorUiTestIds.LandingContinueButton}']");
		var card = button.ParentElement!;
		var label = string.Format(ClientStrings.Dashboard_PhaseTurnFormat, ClientStrings.Dashboard_PhaseNight, 1);
		card.TextContent.Should().Contain(label).And.Contain(ClientStrings.Landing_RecoveryWarning);
		card.OuterHtml.Should().NotContain(holder.Name);
		foreach (var text in new[] { pending.PublicAnnouncement, pending.PrivateInstruction })
		{
			if (!string.IsNullOrWhiteSpace(text))
			{
				card.TextContent.Should().NotContain(text);
			}
		}
		button.Click();
		var resumed = context.Services.GetRequiredService<GameClientManager>();
		resumed.CurrentInstruction!.InstructionId.Should().Be(pending.InstructionId);
		cut.FindAll("[role=alertdialog]").Should().BeEmpty();
	}

	private static string HoldButton => $"[data-testid='{ModeratorUiTestIds.HoldButton}']";

	private static StartGameConfirmationInstruction StartGame(GameClientManager game) =>
		game.StartPreparedGame(PlayerNames.DefaultFive,
			[
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager
			]);

	private sealed class SaveStore : IGameSessionSaveStore
	{
		private string? _payload;
		public bool FailWrites { get; set; }
		public Func<bool>? FailWhen { get; set; }
		public string? Load() => _payload;
		public void Save(string serializedSession)
		{
			if (FailWrites || FailWhen?.Invoke() == true)
			{
				throw new IOException(ClientTestReferences.ExceptionMessages.SaveFailed);
			}
			_payload = serializedSession;
		}
		public void Clear() => _payload = null;
	}
}
