using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Werewolves.Client.Components;
using Werewolves.Client.Components.Game.Views;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Core.GameLogic.Simulation;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Werewolves.Core.StateModels.Models.Simulation;
using Werewolves.Core.StateModels.Resources;
using Xunit;
using Id = Werewolves.Client.Testing.ModeratorUiTestIds;

namespace Werewolves.Client.Tests.Components;

public sealed class BriefingFlowBunitTests
{
	[Fact]
	public async Task Skip_ReorderedRematchAndFreshTable_KeepTheDeckAndRestoreOnlyTheChosenSnapshot()
	{
		var timing = new ControlledHoldButtonTiming();
		using var context = CreateContext();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var cut = OpenDeck(context);
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		var deck = lobby.GetSelectedRoles().ToArray();

		AssertActions(cut, 9);
		cut.Find(TestId(Id.RoleSelectionStartGame)).Click();
		Abandon(cut);
		Button(cut, string.Format(ClientStrings.LobbyRoster_MoveDownAriaFormat,
			ClientTestReferences.PlayerNames.Ana)).Click();
		var reordered = lobby.PlayerRoster.ToArray();
		reordered[0].Name.Should().Be(ClientTestReferences.PlayerNames.Bruno);
		Button(cut, ClientStrings.LobbyRoster_ContinueToRolesButton).Click();

		AssertActions(cut, 0);
		Prepare(cut);
		Choice(cut, "Role.Witch").Change(true);
		Button(cut, string.Format(ClientStrings.Briefing_BeginOneFormat, 1)).Click();
		Button(cut, ClientStrings.RoleSelection_StartGameButton).Click();
		Abandon(cut);
		var rosterBeforeReset = lobby.PlayerRoster.ToArray();
		rosterBeforeReset.Select(player => player.Name).Should().Equal(reordered.Select(player => player.Name));
		var fresh = cut.Find($"{TestId(Id.LobbyRosterFreshTable)} {TestId(Id.HoldButton)}");
		fresh.TextContent.Should().Contain(ClientStrings.LobbyRoster_FreshTableButton);
		await RenderedHoldButtonDriver.CompleteHoldAsync(cut, fresh, timing);

		cut.FindAll(TestId(Id.LobbyRosterFreshTable)).Should().BeEmpty();
		lobby.PlayerRoster.Should().Equal(rosterBeforeReset);
		lobby.GetSelectedRoles().Should().BeEquivalentTo(deck);
		Button(cut, ClientStrings.LobbyRoster_ContinueToRolesButton).Click();
		AssertActions(cut, 9);

		Button(cut, ClientStrings.Common_Back).Click();
		cut.Find(TestId(Id.LobbyRosterBack)).Click();
		var previous = cut.FindAll(TestId(Id.LandingRecentSetupSelect));
		previous.Should().HaveCount(2);
		previous.Last().Click();
		lobby.PlayerNames.Should().Equal(ClientTestReferences.PlayerNames.DefaultFive);
		Button(cut, ClientStrings.LobbyRoster_ContinueToRolesButton).Click();
		AssertActions(cut, 0);
		Button(cut, string.Format(ClientStrings.RoleSelection_RemoveRoleAriaFormat,
			MainRoleType.SimpleVillager.GetPublicName())).Click();
		Button(cut, MainRoleType.Witch.GetPublicName()).Click();
		cut.Find(TestId(Id.RoleSelectionPrepareBriefing)).TextContent.Should().Contain(ClientStrings.Briefing_OneSuggestion);
	}

	[Fact]
	public void Prepare_RequiresBothThiefOffersThenActorCardsAndPublicGroupsBeforePresenting()
	{
		using var context = CreateContext();
		var cut = OpenDeck(context, 1, MainRoleType.Thief, MainRoleType.Actor, MainRoleType.PrejudicedManipulator);
		cut.FindAll(TestId(Id.RoleSelectionPrepareBriefing)).Should().BeEmpty();
		LockOffers(cut, MainRoleType.Actor, MainRoleType.PrejudicedManipulator);

		Prepare(cut);
		foreach (var power in new[] { MainRoleType.Cupid, MainRoleType.Seer, MainRoleType.Witch })
		{
			Button(cut, string.Format(ClientStrings.ActorSetup_CardChoiceAriaFormat, power.GetPublicName())).Click();
		}
		cut.Find(TestId(Id.ActorSetupCommit)).Click();
		Prepare(cut);
		for (var seat = 0; seat < 5; seat++)
		{
			var choice = seat == 0 ? Id.PublicGroupPartitionFirstChoice : Id.PublicGroupPartitionSecondChoice;
			cut.FindAll(TestId(Id.PublicGroupPartitionPlayer))[seat].QuerySelector(TestId(choice))!.Click();
		}
		cut.Find(TestId(Id.PublicGroupPartitionCommit)).Click();

		AssertActions(cut, 18);
		Prepare(cut);
		foreach (var id in new[] { "Role.Thief", "Role.Actor", "Role.PrejudicedManipulator", "Role.Cupid",
			"Role.Seer", "Role.Witch", "Status.Lovers", "Faction.CrossFactionLovers", "Faction.PrejudicedManipulator" })
		{
			Choice(cut, id).HasAttribute("checked").Should().BeTrue();
		}
		context.Services.GetRequiredService<GameClientManager>().HasActiveSession.Should().BeFalse();
		context.Services.GetRequiredService<IRecentSetupStore>().Load().Should().BeEmpty();
	}

	[Fact]
	public void EditDeck_UpdatesOnlyChangedRolesRestartsSlidesAndLetsTheModeratorDiscardExtras()
	{
		using var context = CreateContext();
		var cut = OpenDeck(context, 1, MainRoleType.Seer);
		Prepare(cut);
		Choice(cut, "Role.Fox").Change(true);
		Choice(cut, "Role.SimpleWerewolf").Change(false);
		var begin = string.Format(ClientStrings.Briefing_BeginFormat, 10);
		Button(cut, begin).Click();
		Button(cut, string.Format(ClientStrings.Briefing_NextFormat, GameGuide.Get("Basic.Secrecy").Title)).Click();
		Button(cut, ClientStrings.Briefing_EditDeck).Click();
		Button(cut, MainRoleType.Seer.GetPublicName()).Click();
		cut.Find(TestId(Id.RoleSelectionStartGame)).HasAttribute("disabled").Should().BeTrue();
		cut.Find(TestId(Id.RoleSelectionPrepareBriefing)).HasAttribute("disabled").Should().BeTrue();
		Button(cut, MainRoleType.Witch.GetPublicName()).Click();

		AssertActions(cut, 10);
		Prepare(cut);
		Choice(cut, "Role.Seer").HasAttribute("checked").Should().BeFalse();
		Choice(cut, "Role.Witch").HasAttribute("checked").Should().BeTrue();
		Choice(cut, "Role.Fox").HasAttribute("checked").Should().BeTrue();
		Choice(cut, "Role.SimpleWerewolf").HasAttribute("checked").Should().BeFalse();
		Button(cut, begin).Click();
		cut.Find("article h2").TextContent.Should().Be(GameGuide.Get("Basic.Winning").Title);
		Button(cut, ClientStrings.Briefing_EditDeck).Click();
		cut.Find(TestId(Id.RoleSelectionStartGame)).Click();

		cut.Find(TestId(Id.DashboardShell)).TextContent.Should().Contain(GameStrings.GameStartPrompt);
		var snapshot = context.Services.GetRequiredService<IRecentSetupStore>().Load().Should().ContainSingle().Which;
		snapshot.CoveredTopicIds.Should().HaveCount(10).And.Contain("Role.SimpleWerewolf")
			.And.Contain("Role.Witch").And.NotContain("Role.Seer").And.NotContain("Role.Fox");
	}

	[Fact]
	public void Prepare_WhenSetupCannotBeSaved_OffersRetryWithoutStartingOrMarkingTopics()
	{
		using var context = CreateContext();
		var save = new RecoveryStore { FailStaged = true };
		context.Services.AddSingleton<IGameSessionSaveStore>(save);
		var cut = OpenDeck(context);

		Prepare(cut);
		cut.Find($"{TestId(Id.RoleSelectionActionBar)} [role=status]").TextContent
			.Should().Be(ClientStrings.RoleSelection_SetupFailed);
		AssertActions(cut, 9);
		save.FailStaged = false;
		Prepare(cut);

		Choice(cut, "Role.SimpleWerewolf").HasAttribute("checked").Should().BeTrue();
		cut.Find("main").TextContent.Should().NotContain(ClientStrings.RoleSelection_SetupFailed);
		save.ActiveAttempts.Should().Be(0);
		context.Services.GetRequiredService<GameClientManager>().CoveredTopicIds.Should().BeEmpty();
		context.Services.GetRequiredService<IRecentSetupStore>().Load().Should().BeEmpty();
	}

	[Fact]
	public async Task ReplacedDeck_RejectsTheStaleFinalSlideAndAllowsTheModeratorToPrepareAgain()
	{
		using var context = CreateContext();
		var cut = OpenDeck(context);
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		Prepare(cut);
		var start = SelectOnlyExtraOrNone(cut, addExtra: true);

		await cut.InvokeAsync(() =>
		{
			lobby.DecrementRole(MainRoleType.SimpleVillager);
			lobby.IncrementRole(MainRoleType.Seer);
		});
		await Button(cut, start).ClickAsync();
		cut.Find("main").TextContent.Should().Contain(ClientStrings.RoleSelection_SetupFailed);
		context.Services.GetRequiredService<GameClientManager>().CoveredTopicIds.Should().BeEmpty();
		context.Services.GetRequiredService<IRecentSetupStore>().Load().Should().BeEmpty();

		Button(cut, ClientStrings.Briefing_EditDeck).Click();
		AssertActions(cut, 10);
		Prepare(cut);
		Choice(cut, "Role.Seer").HasAttribute("checked").Should().BeTrue();
		Choice(cut, "Role.Witch").HasAttribute("checked").Should().BeTrue();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task EmptyOrFinalSlide_OnlyCommitsAfterScreeningAndSuccessfulRetry(bool addExtra)
	{
		var screening = new PendingScreening();
		var save = new RecoveryStore { FailActive = true };
		var timing = new ControlledHoldButtonTiming();
		using var context = CreateContext(screening);
		context.Services.AddSingleton<IGameSessionSaveStore>(save);
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var cut = OpenDeck(context);
		var recent = context.Services.GetRequiredService<IRecentSetupStore>();
		var game = context.Services.GetRequiredService<GameClientManager>();
		Prepare(cut);
		var start = SelectOnlyExtraOrNone(cut, addExtra);
		await Button(cut, start).ClickAsync();

		cut.Find(TestId(Id.LobbyEvaluationStatus)).TextContent.Should().Contain(ClientStrings.LobbyEvaluation_PendingBlock);
		await screening.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
		screening.Result.SetResult(new ScreeningPassedLobbyEvaluation());
		cut.WaitForAssertion(() => cut.Find(TestId(Id.LobbyEvaluationStatus)).TextContent
			.Should().Contain(ClientStrings.LobbyEvaluation_CheckComplete));
		save.ActiveAttempts.Should().Be(0);
		await Button(cut, start).ClickAsync();
		cut.WaitForElement("[role=alert]").TextContent.Should().Contain(ClientStrings.RoleSelection_ActiveRecoveryWriteFailed);
		cut.FindAll(TestId(Id.DashboardShell)).Should().BeEmpty();
		save.ActiveAttempts.Should().Be(1);
		recent.Load().Should().BeEmpty();
		game.CoveredTopicIds.Should().BeEmpty();

		save.FailActive = false;
		await Button(cut, start).ClickAsync();
		cut.WaitForElement(TestId(Id.DashboardShell)).TextContent.Should().Contain(GameStrings.GameStartPrompt);
		save.ActiveAttempts.Should().Be(2);
		var snapshot = recent.Load().Should().ContainSingle().Which;
		snapshot.CoveredTopicIds.Should().HaveCount(addExtra ? 10 : 9);
		snapshot.CoveredTopicIds.Contains("Role.Witch").Should().Be(addExtra);
		snapshot.RoleCounts.Should().NotContainKey(MainRoleType.Witch);
		await RenderedHoldButtonDriver.CompleteHoldAsync(cut, cut.Find(TestId(Id.HoldButton)), timing);
		cut.Find(TestId(Id.DashboardShell)).TextContent.Should().Contain(GameStrings.NightStartsPrompt);
	}

	[Fact]
	public async Task BlockingScreening_KeepsTheFinalSlideAndDeckEditorAvailableWithoutStarting()
	{
		var screening = new PendingScreening();
		using var context = CreateContext(screening);
		var cut = OpenDeck(context, wolves: 3);
		Prepare(cut);
		var start = SelectOnlyExtraOrNone(cut, addExtra: true);
		await Button(cut, start).ClickAsync();
		await screening.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
		screening.Result.SetResult(new AlreadyDecidedTerminalEvaluation(
			new SingleFactionGameResult(Faction.Werewolf), AlreadyDecidedReason.WerewolfControlShortcut));
		cut.WaitForAssertion(() => cut.Find(TestId(Id.LobbyEvaluationStatus)).TextContent
			.Should().Contain(ClientStrings.LobbyEvaluation_AlreadyDecidedBlock));

		await Button(cut, start).ClickAsync();
		cut.Find(TestId(Id.LobbyEvaluationStatus)).TextContent.Should().Contain(ClientStrings.LobbyEvaluation_AlreadyDecidedBlock);
		context.Services.GetRequiredService<IRecentSetupStore>().Load().Should().BeEmpty();
		Button(cut, ClientStrings.Briefing_EditDeck).Click();
		AssertActions(cut, 9);
	}

	[Fact]
	public async Task BlockedThiefBranch_NamesTheThiefOnlyAfterReturningToThePrivateDeck()
	{
		var screening = new PendingScreening();
		using var context = CreateContext(screening);
		var cut = OpenDeck(context, 1, MainRoleType.Thief);
		LockOffers(cut, MainRoleType.SimpleVillager, MainRoleType.SimpleVillager);
		Prepare(cut);
		Choice(cut, "Role.Thief").Change(false);
		var start = SelectOnlyExtraOrNone(cut, addExtra: true);
		await Button(cut, start).ClickAsync();

		var scenario = await screening.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
		var capability = SimulatorCapability.SafetyScreening;
		var village = new SingleFactionGameResult(Faction.Villager);
		var wolves = new SingleFactionGameResult(Faction.Werewolf);
		const int runs = TerminalLobbyEvaluator.ScreeningAttemptCount;
		var result = new DegenerateTerminalCacheRecord(capability.CreateCompatibilityIdentity(scenario),
			[new(village, 0, runs), new(wolves, runs, runs), new(new NoWinnerGameResult(), 0, runs)],
			[new(wolves, 1, VictoryCheckWindow.PreNight, runs, runs)], capability);
		screening.Result.SetResult(CapturedSafetyEvaluation.Read(TerminalLobbyCache.Write(result), scenario));

		cut.WaitForAssertion(() => cut.Find(TestId(Id.LobbyEvaluationStatus)).TextContent
			.Should().Be(ClientStrings.LobbyEvaluation_DegenerateBlock));
		cut.Find("main").TextContent.Should().NotContain(ClientStrings.LobbyEvaluation_ThiefDegenerate);
		context.Services.GetRequiredService<GameClientManager>().CoveredTopicIds.Should().BeEmpty();
		Button(cut, ClientStrings.Briefing_EditDeck).Click();
		cut.Find(TestId(Id.LobbyEvaluationSummary)).TextContent.Should().Contain(ClientStrings.LobbyEvaluation_ThiefDegenerate);
	}

	private static void LockOffers(IRenderedComponent<Routes> cut, MainRoleType first, MainRoleType second)
	{
		cut.Find(TestId(Id.RoleSelectionConfigureRoleLockIn)).Click();
		cut.Find(TestId(Id.ThiefOffer1Options)).QuerySelectorAll("button")
			.Single(b => b.GetAttribute("aria-label") == first.GetPublicName()).Click();
		cut.Find(TestId(Id.ThiefOffer2Options)).QuerySelectorAll("button")
			.Single(b => b.GetAttribute("aria-label") == second.GetPublicName()).Click();
		cut.Find(TestId(Id.ThiefRoleLockInCommit)).Click();
	}

	private static string SelectOnlyExtraOrNone(IRenderedComponent<Routes> cut, bool addExtra)
	{
		Button(cut, ClientStrings.Briefing_AllBasics).Click();
		foreach (var id in new[] { "Role.SimpleWerewolf", "Role.SimpleVillager", "Faction.Villager", "Faction.Werewolf" })
		{
			Choice(cut, id).Change(false);
		}
		if (!addExtra)
		{
			return ClientStrings.Briefing_Skip;
		}
		Choice(cut, "Role.Witch").Change(true);
		Button(cut, string.Format(ClientStrings.Briefing_BeginOneFormat, 1)).Click();
		cut.Find("article h2").TextContent.Should().Be(MainRoleType.Witch.GetPublicName());
		return ClientStrings.RoleSelection_StartGameButton;
	}

	private static IElement Choice(IRenderedComponent<Routes> cut, string id)
	{
		var entry = GameGuide.Get(id);
		return cut.FindAll("input[type=checkbox]")
			.Single(input => input.GetAttribute("aria-label") == $"{entry.Title} · {entry.Label}");
	}

	private static ModeratorComponentTestContext CreateContext(ILobbyTerminalEvaluator? evaluator = null)
	{
		var context = new ModeratorComponentTestContext();
		context.JSInterop.SetupModule("./_content/Werewolves.Client.Shared/js/briefing.js").Mode = JSRuntimeMode.Loose;
		context.Services.AddSingleton(sp => new LobbyEvaluationCoordinator(
			sp.GetRequiredService<LobbySetupState>(),
			sp.GetRequiredService<ILocalTerminalLobbyCacheStore>(),
			evaluator ?? DisabledLobbyTerminalEvaluator.Instance,
			new LobbyEvaluationSettings(SimulatorCapability.SafetyScreening, LobbyEvaluationDepth.DegenerateScreeningOnly),
			new ManualTimeProvider(),
			(_, _) => new LobbyScenarioSupport(true, true, evaluator is not null)));
		return context;
	}

	private static IRenderedComponent<Routes> OpenDeck(ModeratorComponentTestContext context,
		int wolves = 1, params MainRoleType[] additionalRoles)
	{
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		foreach (var name in ClientTestReferences.PlayerNames.DefaultFive)
		{
			lobby.AddPlayer(name).Should().Be(AddPlayerResult.Success);
		}
		foreach (var role in additionalRoles)
		{
			lobby.IncrementRole(role);
		}
		for (var i = 0; i < wolves; i++)
		{
			lobby.IncrementRole(MainRoleType.SimpleWerewolf);
		}
		var remaining = lobby.ExpectedRoleCount - lobby.TotalSelectedRoleCount;
		for (var i = 0; i < remaining; i++)
		{
			lobby.IncrementRole(MainRoleType.SimpleVillager);
		}
		var cut = context.RenderModeratorComponent<Routes>();
		cut.Find(TestId(Id.LandingNewGameButton)).Click();
		cut.WaitForElement(TestId(Id.LobbyRosterBack));
		Button(cut, ClientStrings.LobbyRoster_ContinueToRolesButton).Click();
		cut.WaitForElement(TestId(Id.RoleSelectionActionBar));
		return cut;
	}

	private static void AssertActions(IRenderedComponent<Routes> cut, int count)
	{
		var prepare = cut.Find(TestId(Id.RoleSelectionPrepareBriefing));
		prepare.TextContent.Should().Contain(ClientStrings.Briefing_Prepare)
			.And.Contain(string.Format(ClientStrings.Briefing_SuggestionCountFormat, count));
		prepare.HasAttribute("disabled").Should().BeFalse();
		var skip = cut.Find(TestId(Id.RoleSelectionStartGame));
		skip.TextContent.Should().Contain(ClientStrings.Briefing_Skip);
		skip.HasAttribute("disabled").Should().BeFalse();
	}

	private static void Prepare(IRenderedComponent<Routes> cut) =>
		cut.Find(TestId(Id.RoleSelectionPrepareBriefing)).Click();

	private static void Abandon(IRenderedComponent<Routes> cut)
	{
		cut.Find(TestId(Id.DashboardShell)).TextContent.Should().Contain(GameStrings.GameStartPrompt);
		Button(cut, ClientStrings.Dashboard_TabStats).Click();
		cut.Find(TestId(Id.AbandonGameButton)).Click();
		cut.FindAll("[role='dialog'] button").Single(button =>
			button.TextContent.Trim() == ClientStrings.Dashboard_AbandonGameButton).Click();
	}

	private static IElement Button(IRenderedComponent<Routes> cut, string name) =>
		cut.FindAll("button").Single(button =>
			(button.GetAttribute("aria-label") ?? button.TextContent.Trim()) == name);

	private static string TestId(string value) => $"[data-testid='{value}']";

	private sealed class PendingScreening : ILobbyTerminalEvaluator
	{
		public TaskCompletionSource<SimulationScenario> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public TaskCompletionSource<LobbyEvaluationResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public Task<LobbyEvaluationResult> EvaluateAsync(SimulationScenario scenario, SimulatorCapability capability,
			LobbyEvaluationDepth depth, CancellationToken cancellationToken = default)
		{
			Started.TrySetResult(scenario);
			return Result.Task.WaitAsync(cancellationToken);
		}
	}

	private sealed class RecoveryStore : IGameSessionSaveStore
	{
		private string? _payload;
		public bool FailStaged { get; set; }
		public bool FailActive { get; set; }
		public int ActiveAttempts { get; private set; }

		public string? Load() => _payload;
		public void Clear() => _payload = null;

		public void Save(string serializedSession)
		{
			var payload = LocalRecoveryPayloadCodec.Deserialize(serializedSession);
			if (FailStaged && payload is StagedLobbyRecoveryPayload)
			{
				throw new IOException("Staged recovery unavailable");
			}
			if (payload is ActiveGameRecoveryPayload)
			{
				ActiveAttempts++;
				if (FailActive)
				{
					throw new IOException("Active recovery unavailable");
				}
			}
			_payload = serializedSession;
		}
	}
}
