using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Werewolves.Client.Components.Pages;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Core.StateModels.Enums;
using Xunit;
using Page = Bunit.IRenderedComponent<Werewolves.Client.Components.Pages.BriefingPage>;

namespace Werewolves.Client.Tests.Components;

public sealed class BriefingPageBunitTests
{
	[Fact]
	public void Basics_ExpandIndependentlyAndReflectPartialSelection()
	{
		using var context = BriefingContext();
		var page = Render(context);
		IElement Parent() => NamedButton(page, ClientStrings.Briefing_AllBasics);
		IElement Expand() => NamedButton(page, GameGuide.SectionTitle(GuideSection.Basics));
		Parent().GetAttribute("aria-checked").Should().Be("true");
		Expand().GetAttribute("aria-expanded").Should().Be("false");
		Expand().Click();
		var basics = GameGuide.Entries.Where(entry => entry.Section == GuideSection.Basics).ToList();
		basics.Should().HaveCount(5);
		basics.Should().OnlyContain(entry => IsChecked(page, entry.Id));

		Choice(page, "Basic.Night").Change(false);
		Parent().GetAttribute("aria-checked").Should().Be("mixed");
		Expand().Click();
		Expand().GetAttribute("aria-expanded").Should().Be("false");
		Parent().GetAttribute("aria-checked").Should().Be("mixed");
		Expand().Click();
		IsChecked(page, "Basic.Night").Should().BeFalse();
		IsChecked(page, "Basic.Dawn").Should().BeTrue();
		Parent().Click();
		basics.Should().OnlyContain(entry => IsChecked(page, entry.Id));
		Parent().Click();
		basics.Should().OnlyContain(entry => !IsChecked(page, entry.Id));
		Parent().GetAttribute("aria-checked").Should().Be("false");
		IsChecked(page, "Role.SimpleWerewolf").Should().BeTrue();
	}

	[Fact]
	public void Checklist_OffersEveryEncyclopediaTopicOnceInBrowseOrderWithLoversUnderCupid()
	{
		using var context = BriefingContext();
		var page = Render(context);
		foreach (var section in Enum.GetValues<GuideSection>())
		{
			var toggle = NamedButton(page, GameGuide.SectionTitle(section));
			if (toggle.GetAttribute("aria-expanded") == "false")
			{
				toggle.Click();
			}
		}

		var options = page.FindAll("input[type=checkbox]").Select(item => item.GetAttribute("aria-label")).ToList();
		options.Should().OnlyHaveUniqueItems().And.HaveCount(GameGuide.Entries.Count);
		options.Should().ContainInConsecutiveOrder(Label("Role.Cupid"), Label("Status.Lovers"));
		options.Where(label => label != Label("Status.Lovers")).Should()
			.Equal(GameGuide.Entries.Where(entry => entry.Id != "Status.Lovers").Select(entry => Label(entry.Id)));
	}

	[Fact]
	public void DecoyCupid_AddsBothLoversTopicsAndUndoLeavesTheStatusIndependent()
	{
		using var context = BriefingContext();
		var page = Render(context);
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		var deck = lobby.GetSelectedRoles().ToArray();
		var faction = GameGuide.Get("Faction.CrossFactionLovers");
		Choice(page, "Role.Cupid").Change(true);
		IsChecked(page, "Status.Lovers").Should().BeTrue();
		IsChecked(page, faction.Id).Should().BeTrue();
		Row(page, "Role.Cupid").Should().Contain(GameGuide.Get("Role.Cupid").Label)
			.And.Contain(ClientStrings.Briefing_Extra);
		Row(page, "Status.Lovers").Should().Contain(ClientStrings.Guide_Status);
		Row(page, faction.Id).Should().Contain(ClientStrings.Guide_Faction);
		NamedButton(page, string.Format(ClientStrings.Briefing_UndoFormat, faction.Title)).Click();
		IsChecked(page, faction.Id).Should().BeFalse();
		IsChecked(page, "Role.Cupid").Should().BeTrue();
		IsChecked(page, "Status.Lovers").Should().BeTrue();

		Choice(page, "Status.Lovers").Change(false);
		IsChecked(page, "Role.Cupid").Should().BeTrue();
		Choice(page, "Status.Lovers").Change(true);
		Choice(page, "Role.Cupid").Change(false);
		IsChecked(page, "Status.Lovers").Should().BeFalse();
		Choice(page, "Status.Lovers").Change(true);
		IsChecked(page, "Role.Cupid").Should().BeFalse();
		lobby.GetSelectedRoles().Should().Equal(deck);
	}

	[Fact]
	public void AcceptedOffersAndPowers_ShowTheirOriginsEvenWhenCoveredOrUnticked()
	{
		using var context = BriefingContext();
		var lobby = SeedLobby(context, MainRoleType.Thief);
		lobby.IncrementRole(MainRoleType.Actor);
		lobby.IncrementRole(MainRoleType.Seer);
		var manager = context.Services.GetRequiredService<GameClientManager>();
		manager.TryReplaceStagedRoleLockIn(lobby, 0, MainRoleType.Actor, MainRoleType.Seer)
			.Should().BeTrue();
		manager.TryReplaceStagedActorSetupCards(lobby, 0,
			[MainRoleType.Cupid, MainRoleType.Hunter, MainRoleType.Witch]).Should().BeTrue();
		var draft = new BriefingDraft();
		draft.Sync(lobby, ["Role.Seer"]);
		var page = context.RenderModeratorComponent<BriefingPage>(p => p.Add(x => x.Draft, draft));

		Row(page, "Role.Thief").Should().Contain(ClientStrings.Briefing_Deck);
		Row(page, "Role.Actor").Should().Contain(ClientStrings.Briefing_Thief);
		Row(page, "Role.Seer").Should().Contain(ClientStrings.Briefing_Thief)
			.And.Contain(ClientStrings.Briefing_Covered);
		IsChecked(page, "Role.Seer").Should().BeFalse();
		foreach (var id in new[] { "Role.Cupid", "Role.Hunter", "Role.Witch" })
		{
			IsChecked(page, id).Should().BeTrue();
			Row(page, id).Should().Contain(ClientStrings.Briefing_Actor);
		}
		Choice(page, "Role.Witch").Change(false);
		Row(page, "Role.Witch").Should().Contain(ClientStrings.Briefing_Actor);
		IsChecked(page, "Faction.CrossFactionLovers").Should().BeTrue();
	}

	[Fact]
	public void Slides_ShowOnlySelectedTopicsInTeachingOrderAndStartOnceAtTheEnd()
	{
		using var context = BriefingContext();
		var starts = 0;
		var page = Render(context, start: () => starts++);
		Choice(page, "Role.Cupid").Change(true);
		Choice(page, "Faction.CrossFactionLovers").Change(false);
		var term = GameGuide.Get("Term.Tie");
		page.Find("input[type=search]").Input(term.Title);
		Choice(page, term.Id).Change(true);
		page.Find("input[type=search]").Input("");
		string[] expected = [
			"Basic.Winning", "Basic.Secrecy", "Basic.Night", "Basic.Dawn", "Basic.Voting",
			"Faction.Villager", "Faction.Werewolf", "Role.SimpleWerewolf", "Role.SimpleVillager",
			"Role.Cupid", "Status.Lovers", term.Id
		];
		Button(page, string.Format(ClientStrings.Briefing_BeginFormat, expected.Length)).Click();
		for (var index = 0; index < expected.Length; index++)
		{
			AssertCard(page, expected[index]);
			page.Find("main").TextContent.Should()
				.Contain(string.Format(ClientStrings.Briefing_ProgressFormat, index + 1, expected.Length));
			Button(page, ClientStrings.Briefing_EditDeck).HasAttribute("disabled").Should().BeFalse();
			if (index + 1 < expected.Length)
			{
				Next(page, expected[index + 1]).Click();
			}
		}
		starts.Should().Be(0);
		Button(page, ClientStrings.RoleSelection_StartGameButton).Click();
		starts.Should().Be(1);
	}

	[Fact]
	public void LookupsAndBack_RestoreTheCurrentSlideThenTheEditedChecklist()
	{
		using var context = BriefingContext();
		var edits = 0;
		var starts = 0;
		var page = Render(context, start: () => starts++, edit: () => edits++);
		NamedButton(page, ClientStrings.Guide_Basics).Click();
		Choice(page, "Basic.Winning").Change(false);
		Choice(page, "Role.SimpleWerewolf").Change(false);
		page.Find("main").TextContent.Should().Contain(ClientStrings.Briefing_RoleWarning);
		var present = string.Format(ClientStrings.Briefing_BeginFormat, 7);
		Button(page, present).Click();
		AssertCard(page, "Basic.Secrecy");
		Next(page, "Basic.Night").Click();
		AssertCard(page, "Basic.Night");
		NamedButton(page, ClientStrings.Guide_Search).Click();
		var witch = GameGuide.Get("Role.Witch");
		page.Find("dialog input[type=search]").Input(witch.Title);
		NamedButton(page, Label(witch.Id)).Click();
		AssertCard(page, witch.Id, "dialog");
		NamedButton(page, Label("Role.Defender")).Click();
		AssertCard(page, "Role.Defender", "dialog");
		Button(page, string.Format(ClientStrings.Guide_Back, witch.Title)).Click();
		AssertCard(page, witch.Id, "dialog");
		Button(page, ClientStrings.Briefing_Resume).Click();
		page.FindAll("dialog").Should().BeEmpty();
		AssertCard(page, "Basic.Night");
		NamedButton(page, Label("Role.SimpleWerewolf")).Click();
		AssertCard(page, "Role.SimpleWerewolf", "dialog");
		Button(page, ClientStrings.Briefing_Resume).Click();
		Button(page, ClientStrings.Briefing_Previous).Click();
		AssertCard(page, "Basic.Secrecy");
		Button(page, ClientStrings.Briefing_BackToTopics).Click();
		NamedButton(page, ClientStrings.Guide_Basics).GetAttribute("aria-expanded").Should().Be("true");
		IsChecked(page, "Basic.Winning").Should().BeFalse();
		IsChecked(page, "Role.SimpleWerewolf").Should().BeFalse();
		IsChecked(page, "Role.Witch").Should().BeFalse();
		Button(page, present).Click();
		AssertCard(page, "Basic.Secrecy");
		edits.Should().Be(0);
		Button(page, ClientStrings.Briefing_EditDeck).Click();
		edits.Should().Be(1);
		starts.Should().Be(0);
	}

	[Fact]
	public async Task Begin_DelayedPositionReadKeepsPresentedTopicsAndDraftInSync()
	{
		using var context = BriefingContext(out var module);
		var position = module.Setup<double>("scrollTop", _ => true);
		var page = Render(context);
		var presenting = Button(page, string.Format(ClientStrings.Briefing_BeginFormat, 9)).ClickAsync(new());
		Choice(page, "Role.Witch").Change(true);
		NamedButton(page, ClientStrings.Briefing_AllBasics).Click();
		position.SetResult(0);
		await presenting;

		AssertCard(page, "Basic.Winning");
		Button(page, ClientStrings.Briefing_BackToTopics).Click();
		IsChecked(page, "Role.Witch").Should().BeFalse();
		NamedButton(page, ClientStrings.Briefing_AllBasics).GetAttribute("aria-checked").Should().Be("true");
	}

	[Fact]
	public void Begin_PositionReadFails_StillShowsTheSelectedSlideAndAllowsStart()
	{
		using var context = BriefingContext(out var module);
		module.Setup<double>("scrollTop", _ => true).SetException(new JSException("scrollTop"));
		var starts = 0;
		var page = Render(context, start: () => starts++, covered: GameGuide.Entries.Select(e => e.Id).ToArray());
		Choice(page, "Status.Lovers").Change(true);
		Button(page, string.Format(ClientStrings.Briefing_BeginOneFormat, 1)).Click();
		AssertCard(page, "Status.Lovers");
		Button(page, ClientStrings.RoleSelection_StartGameButton).Click();
		starts.Should().Be(1);
	}

	[Fact]
	public void OneSlide_CanGoBackAndRemoveTheLastTopicBeforeSkipping()
	{
		using var context = BriefingContext();
		var starts = 0;
		var page = Render(context, start: () => starts++, covered: GameGuide.Entries.Select(e => e.Id).ToArray());
		Choice(page, "Status.Lovers").Change(true);
		var choices = GameGuide.Entries.Count(entry => entry.Section == GuideSection.Roles) + 1;
		NamedButton(page, GameGuide.SectionTitle(GuideSection.Roles)).TextContent.Should().Contain($"1 / {choices}");
		Button(page, string.Format(ClientStrings.Briefing_BeginOneFormat, 1)).Click();
		AssertCard(page, "Status.Lovers");
		Button(page, ClientStrings.RoleSelection_StartGameButton).HasAttribute("disabled").Should().BeFalse();
		Button(page, ClientStrings.Briefing_BackToTopics).Click();
		Choice(page, "Status.Lovers").Change(false);
		NamedButton(page, GameGuide.SectionTitle(GuideSection.Roles)).TextContent.Should().Contain($"0 / {choices}");
		starts.Should().Be(0);
		Button(page, ClientStrings.Briefing_Skip).Click();
		starts.Should().Be(1);
	}

	private static ModeratorComponentTestContext BriefingContext() => BriefingContext(out _);

	private static ModeratorComponentTestContext BriefingContext(out BunitJSModuleInterop module)
	{
		var context = new ModeratorComponentTestContext();
		module = context.JSInterop.SetupModule("./_content/Werewolves.Client.Shared/js/briefing.js");
		module.Mode = JSRuntimeMode.Loose;
		context.JSInterop.SetupModule("./_content/Werewolves.Client.Shared/js/encyclopedia.js").Mode = JSRuntimeMode.Loose;
		return context;
	}

	private static Page Render(ModeratorComponentTestContext context, Action? start = null,
		Action? edit = null, IReadOnlyList<string>? covered = null)
	{
		var draft = new BriefingDraft();
		draft.Sync(SeedLobby(context, MainRoleType.SimpleVillager), covered ?? []);
		return context.RenderModeratorComponent<BriefingPage>(p => p
			.Add(x => x.Draft, draft)
			.Add(x => x.OnStart, () => start?.Invoke())
			.Add(x => x.OnEditDeck, () => edit?.Invoke()));
	}

	private static LobbySetupState SeedLobby(ModeratorComponentTestContext context, MainRoleType role)
	{
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		foreach (var name in ClientTestReferences.PlayerNames.DefaultFive)
		{
			lobby.AddPlayer(name).Should().Be(AddPlayerResult.Success);
		}
		lobby.IncrementRole(role);
		lobby.IncrementRole(MainRoleType.SimpleWerewolf);
		for (var index = 0; index < 3; index++)
		{
			lobby.IncrementRole(MainRoleType.SimpleVillager);
		}
		return lobby;
	}

	private static void AssertCard(Page page, string id, string scope = "main")
	{
		var entry = GameGuide.Get(id);
		var article = page.Find($"{scope} article");
		article.QuerySelector("h2")!.TextContent.Should().Be(entry.Title);
		article.TextContent.Should().Contain(entry.Label).And.Contain(entry.Essentials).And.Contain(entry.Details);
		article.QuerySelector("summary")!.TextContent.Trim().Should().Be(ClientStrings.Guide_SpecialCases);
		page.Find(scope).TextContent.Should().NotContain(ClientStrings.Briefing_Deck)
			.And.NotContain(ClientStrings.Briefing_Extra)
			.And.NotContain(ClientStrings.Briefing_Covered)
			.And.NotContain(ClientStrings.Briefing_Thief)
			.And.NotContain(ClientStrings.Briefing_Actor)
			.And.NotContain(ClientStrings.Briefing_RoleWarning);
	}

	private static string Label(string id) => $"{GameGuide.Get(id).Title} · {GameGuide.Get(id).Label}";

	private static IElement Choice(Page page, string id) => page.FindAll("input[type=checkbox]")
		.Single(input => input.GetAttribute("aria-label") == Label(id));

	private static string Row(Page page, string id) => Choice(page, id).Closest("label")!.TextContent;

	private static bool IsChecked(Page page, string id) => Choice(page, id).HasAttribute("checked");

	private static IElement Next(Page page, string id) =>
		Button(page, string.Format(ClientStrings.Briefing_NextFormat, GameGuide.Get(id).Title));

	private static IElement Button(Page page, string text) => page.FindAll("button")
		.Single(button => button.TextContent.Trim() == text);

	private static IElement NamedButton(Page page, string name) => page.FindAll("button")
		.Single(button => button.GetAttribute("aria-label") == name);
}
