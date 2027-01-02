using FluentAssertions;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;
using Werewolves.Client.BrowserQaHost;
using Werewolves.Client.Components.Game.Views;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Testing;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Xunit;

namespace Werewolves.Client.BrowserQa.Tests;

public sealed class SetupNavigationBrowserQaTests : PlaywrightTest, IClassFixture<BrowserQaHostFixture>
{
	private readonly BrowserQaHostFixture _host;

	public SetupNavigationBrowserQaTests(BrowserQaHostFixture host)
	{
		_host = host;
		BrowserQaHostCulture.UsePortuguese();
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Roster_NavigationKeepsSeatingOrderWhenResetScrollsBehindIt(bool goBack)
	{
		await using var browser = await Playwright.Chromium.LaunchAsync();
		var page = await OpenRosterAsync(browser);
		var reset = page.GetByTestId(ModeratorUiTestIds.LobbyRosterReset).GetByRole(AriaRole.Button);
		var navigation = goBack
			? page.GetByTestId(ModeratorUiTestIds.LobbyRosterBack)
			: page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.LobbyRoster_ContinueToRolesButton });
		var target = await BrowserQaPage.ReadLayoutAsync(navigation);
		var clear = await BrowserQaPage.ReadLayoutAsync(reset);
		await BrowserQaPage.SetScrollTopAsync(page.Locator("html"),
			clear.Y + clear.Height / 2 - (target.Y + target.Height / 2));

		// The overlap can miss the center of the button. Press near the inner edge.
		var x = (float)(target.X + target.Width * (goBack ? 0.75 : 0.2));
		var y = (float)(target.Y + target.Height / 2);
		var clearOfReset = await navigation.EvaluateAsync<bool>("""
			button => {
				const b = button.getBoundingClientRect();
				return [0.2, 0.5, 0.75].every(fraction =>
					button.contains(document.elementFromPoint(b.x + b.width * fraction, b.y + b.height / 2)));
			}
			""");
		clearOfReset.Should().BeTrue("the visible navigation button should receive the whole press");
		await page.Mouse.ClickAsync(x, y, new()
		{
			Delay = HoldButtonTimingContract.HoldDurationMs + HoldButtonTimingContract.SuccessFlashMs + 50
		});

		var returnToRoster = goBack
			? page.GetByTestId(ModeratorUiTestIds.LandingNewGameButton)
			: page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.Common_Back, Exact = true });
		await returnToRoster.ClickAsync();
		await Expect(page.Locator(".ww-player-name")).ToHaveTextAsync(BrowserQaFixtures.DefaultPlayerNames);
		await Expect(reset).ToBeVisibleAsync();
		await page.EvaluateAsync("window.scrollTo(0, document.documentElement.scrollHeight)");
		(await BrowserQaPage.ReadLayoutAsync(reset)).Bottom.Should().BeLessThanOrEqualTo(
			(await BrowserQaPage.ReadLayoutAsync(page.Locator("footer"))).Y);
	}

	[Fact]
	public async Task Roster_DragReordersSeatsWithoutRemovingPlayersOrLosingTheDraft()
	{
		await using var browser = await Playwright.Chromium.LaunchAsync();
		var page = await OpenRosterAsync(browser);
		await BrowserQaPage.SetWideViewportAsync(page);
		var draft = page.GetByRole(AriaRole.Textbox);
		await draft.FillAsync("Filipe");
		await draft.PressAsync("Enter");
		var rows = page.GetByRole(AriaRole.Listitem);
		await Expect(rows).ToHaveCountAsync(6);
		await draft.FillAsync("Gabriela");

		var names = rows.Locator(".ww-player-name");
		var grips = rows.Locator(".ww-roster-grip");
		await Expect(grips.First).ToBeVisibleAsync();
		await grips.First.DragToAsync(rows.Last.GetByTitle(ClientStrings.LobbyRoster_RemoveTitle));
		await Expect(names).ToHaveTextAsync(["Bruno", "Catarina", "Diana", "Eduardo", "Filipe", "Ana"]);
		await Expect(rows.Locator(".ww-seat-number")).ToHaveTextAsync(["11", "12", "13", "14", "15", "21"]);
		await Expect(draft).ToHaveValueAsync("Gabriela");

		await grips.Last.DragToAsync(rows.Nth(1));
		await Expect(names).ToHaveTextAsync(["Bruno", "Ana", "Catarina", "Diana", "Eduardo", "Filipe"]);
		await Expect(draft).ToHaveValueAsync("Gabriela");
	}

	[Fact]
	public async Task Roster_EscapeCancelsDragAndLeavesMoveButtonsUsable()
	{
		await using var browser = await Playwright.Chromium.LaunchAsync();
		var page = await OpenRosterAsync(browser);
		await BrowserQaPage.SetWideViewportAsync(page);
		var rows = page.GetByRole(AriaRole.Listitem);
		var grip = rows.First.Locator(".ww-roster-grip");
		await Expect(grip).ToBeVisibleAsync();
		await grip.HoverAsync();
		await page.Mouse.DownAsync();
		await rows.Last.HoverAsync();
		await page.Keyboard.PressAsync("Escape");
		await page.Mouse.UpAsync();

		await rows.First.GetByTitle(ClientStrings.LobbyRoster_MoveDownTitle).ClickAsync();
		await Expect(rows.Locator(".ww-player-name")).ToHaveTextAsync(["Bruno", "Ana", "Catarina", "Diana", "Eduardo"]);
	}

	[Fact]
	public async Task ActorSetup_IncompleteSelectionLeavesLastCardVisibleAndSelectable()
	{
		await using var browser = await Playwright.Chromium.LaunchAsync();
		var page = await OpenRosterAsync(browser);
		var name = page.GetByRole(AriaRole.Textbox);
		await name.FillAsync("Filipe");
		await name.PressAsync("Enter");
		await Expect(page.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(BrowserQaFixtures.DefaultPlayerNames.Count + 1);
		await page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.LobbyRoster_ContinueToRolesButton }).TapAsync();
		var actor = page.GetByRole(AriaRole.Button, new() { Name = MainRoleType.Actor.GetPublicName(), Exact = true });
		await actor.EvaluateAsync("button => button.scrollIntoView({ block: 'center' })");
		await actor.TapAsync();
		await page.GetByTestId(ModeratorUiTestIds.RoleSelectionStartGame).TapAsync();

		await page.GetByTestId(ModeratorUiTestIds.ActorSetupCommit).TapAsync();
		await Expect(page.GetByRole(AriaRole.Alert)).ToHaveTextAsync(ClientStrings.ActorSetup_IncompleteValidation);
		await page.EvaluateAsync("window.scrollTo(0, document.documentElement.scrollHeight)");
		var card = page.GetByTestId(ModeratorUiTestIds.ActorSetupCard).Last;
		var bounds = await BrowserQaPage.ReadLayoutAsync(card);
		bounds.Bottom.Should().BeLessThanOrEqualTo((await BrowserQaPage.ReadLayoutAsync(page.Locator("footer"))).Y);
		await page.Touchscreen.TapAsync((float)(bounds.X + bounds.Width / 2), (float)(bounds.Y + bounds.Height / 2));
		await Expect(card).ToHaveAttributeAsync("aria-pressed", BrowserQaAttributes.AriaTrue);
	}

	[Fact]
	public async Task FirstSlide_AfterNestedLookup_ReturnsToTheSameChecklistPositionAndChoices()
	{
		await using var browser = await Playwright.Chromium.LaunchAsync();
		var page = await OpenRosterAsync(browser);
		ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
		static string Label(GuideEntry entry) => $"{entry.Title} · {entry.Label}";
		await Button(ClientStrings.LobbyRoster_ContinueToRolesButton).TapAsync();
		await page.GetByTestId(ModeratorUiTestIds.RoleSelectionPrepareBriefing).TapAsync();
		var checklist = page.GetByRole(AriaRole.Region, new() { Name = ClientStrings.Briefing_Prepare, Exact = true });
		var basics = Button(ClientStrings.Guide_Basics);
		await basics.TapAsync();
		var voting = checklist.GetByRole(AriaRole.Checkbox, new() { Name = Label(GameGuide.Get("Basic.Voting")) });
		await voting.UncheckAsync();
		var witch = checklist.GetByRole(AriaRole.Checkbox, new() { Name = Label(GameGuide.ForRole(MainRoleType.Witch)) });
		await witch.CheckAsync();
		var begin = Button(string.Format(ClientStrings.Briefing_BeginFormat, 9));
		await Expect(begin).ToBeVisibleAsync();
		await BrowserQaPage.SetScrollTopAsync(checklist, 233);
		var top = await BrowserQaPage.ReadScrollTopAsync(checklist);
		top.Should().BePositive();

		await begin.TapAsync();
		var first = GameGuide.Get("Basic.Winning");
		await Expect(page.GetByRole(AriaRole.Heading, new() { Name = first.Title })).ToBeVisibleAsync();
		await page.GetByText(ClientStrings.Guide_SpecialCases, new() { Exact = true }).TapAsync();
		await Button(Label(GameGuide.Get("Faction.Villager"))).TapAsync();
		var dialog = page.GetByRole(AriaRole.Dialog);
		await dialog.GetByRole(AriaRole.Button, new() { Name = Label(GameGuide.Get("Status.Charmed")) }).TapAsync();
		await Expect(dialog.GetByRole(AriaRole.Heading, new() { Name = GameGuide.Get("Status.Charmed").Title })).ToBeVisibleAsync();
		await Button(ClientStrings.Briefing_Resume).TapAsync();
		await Expect(dialog).ToHaveCountAsync(0);
		await Expect(page.GetByText(first.Details, new() { Exact = true })).ToBeVisibleAsync();
		await Button(ClientStrings.Briefing_BackToTopics).TapAsync();

		await Expect(begin).ToBeFocusedAsync();
		(await BrowserQaPage.ReadScrollTopAsync(checklist)).Should().BeApproximately(top, 1);
		await Expect(basics).ToHaveAttributeAsync(BrowserQaAttributes.AriaExpanded, BrowserQaAttributes.AriaTrue);
		await Expect(voting).Not.ToBeCheckedAsync();
		await Expect(witch).ToBeCheckedAsync();
	}

	private async Task<IPage> OpenRosterAsync(IBrowser browser)
	{
		var page = await browser.NewPageAsync(new() { HasTouch = true });
		await page.SetViewportSizeAsync(320, 568);
		await page.GotoAsync(_host.BaseAddress, new() { WaitUntil = BrowserQaPage.ScenarioWaitUntil });

		// The QA frame overrides footer hit testing and stacking. Keep only the shared app styles.
		await page.Locator("link[href='css/browser-qa-host.css']").EvaluateAsync("sheet => sheet.disabled = true");
		await page.Locator(BrowserQaCss.PhoneFrameSelector).EvaluateAsync("frame => frame.id = 'app'");
		await page.GetByTestId(ModeratorUiTestIds.LandingNewGameButton).TapAsync();
		await Expect(page.GetByTestId(ModeratorUiTestIds.LobbyRosterBack)).ToBeVisibleAsync();
		return page;
	}
}
