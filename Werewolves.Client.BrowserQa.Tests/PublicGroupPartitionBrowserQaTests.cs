using FluentAssertions;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;
using Werewolves.Client.BrowserQaHost;
using Werewolves.Client.Resources;
using Werewolves.Client.Testing;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Xunit;

namespace Werewolves.Client.BrowserQa.Tests;

public sealed class PublicGroupPartitionBrowserQaTests : PlaywrightTest, IClassFixture<BrowserQaHostFixture>
{
	private readonly BrowserQaHostFixture _host;

	public PublicGroupPartitionBrowserQaTests(BrowserQaHostFixture host)
	{
		_host = host;
		BrowserQaHostCulture.UsePortuguese();
	}

	[Theory]
	[InlineData(320, 568)]
	[InlineData(BrowserQaPage.PhoneFrameWidth, BrowserQaPage.PhoneFrameHeight)]
	public async Task PublicGroups_WholeNamesRemainVisibleAtTheirChoicesThroughCorrection(int width, int height)
	{
		await using var browser = await Playwright.Chromium.LaunchAsync();
		var page = await browser.NewPageAsync(new() { HasTouch = true });
		await page.SetViewportSizeAsync(width, height);
		await page.GotoAsync(_host.BaseAddress, new() { WaitUntil = BrowserQaPage.ScenarioWaitUntil });

		// Use the shared app styles without the QA frame's fixed height and hidden overflow.
		await page.Locator("link[href='css/browser-qa-host.css']").EvaluateAsync("sheet => sheet.disabled = true");
		await page.Locator(BrowserQaCss.PhoneFrameSelector).EvaluateAsync("frame => frame.id = 'app'");
		await page.GetByTestId(ModeratorUiTestIds.LandingNewGameButton).TapAsync();
		string[] additionalNames = ["Ana Rita", "André de Sá", "AntonietaFernandesGonçalvesPereiraDaSilva"];
		var input = page.GetByLabel(ClientStrings.LobbyRoster_PlayerNameLabel);
		foreach (var name in additionalNames)
		{
			await input.FillAsync(name);
			await page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.LobbyRoster_AddButton }).TapAsync();
			await Expect(input).ToHaveValueAsync(string.Empty);
		}
		await page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.LobbyRoster_ContinueToRolesButton })
			.TapAsync();
		await page.GetByRole(AriaRole.Button, new() { Name = MainRoleType.PrejudicedManipulator.GetPublicName(), Exact = true })
			.TapAsync();
		var addVillager = page.GetByRole(AriaRole.Button, new()
		{
			Name = string.Format(ClientStrings.RoleSelection_AddRoleAriaFormat, MainRoleType.SimpleVillager.GetPublicName()),
			Exact = true
		});
		await addVillager.TapAsync();
		await addVillager.TapAsync();
		await page.GetByTestId(ModeratorUiTestIds.RoleSelectionStartGame).TapAsync();

		var commit = page.GetByTestId(ModeratorUiTestIds.PublicGroupPartitionCommit);
		await commit.TapAsync();
		await Expect(page.GetByRole(AriaRole.Alert))
			.ToHaveTextAsync(ClientStrings.PublicGroupPartition_IncompleteValidation);
		var names = BrowserQaFixtures.DefaultPlayerNames.Concat(additionalNames).ToArray();
		var rows = page.GetByTestId(ModeratorUiTestIds.PublicGroupPartitionPlayer);
		await Expect(rows).ToHaveCountAsync(names.Length);
		await page.EvaluateAsync("document.fonts.ready");
		for (var i = 0; i < names.Length; i++)
		{
			var row = rows.Nth(i);
			await ScrollToPlayerAsync(row);
			var label = row.GetByText(names[i], new() { Exact = true });
			var allLinesVisible = await label.EvaluateAsync<bool>("""
				label => {
					const range = document.createRange();
					range.selectNodeContents(label);
					const lines = [...range.getClientRects()];
					return lines.length > 0 && lines.every(line =>
						[line.left + 1, line.left + line.width / 2, line.right - 1].every(x =>
							label.contains(document.elementFromPoint(x, line.top + line.height / 2))));
				}
				""");
			allLinesVisible.Should().BeTrue("the full name {0} must be readable beside its choices", names[i]);
			await Choice(row, names[i], firstGroup: i % 2 == 0).TapAsync();
		}
		(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();

		await Expect(page.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
		await Expect(Choice(rows.First, names[0], firstGroup: true))
			.ToHaveAttributeAsync("aria-pressed", BrowserQaAttributes.AriaTrue);
		await ScrollToPlayerAsync(rows.First);
		await Choice(rows.First, names[0], firstGroup: false).TapAsync();
		await commit.TapAsync();
		await page.GetByTestId(ModeratorUiTestIds.PublicGroupPartitionReview).TapAsync();
		for (var i = 0; i < names.Length; i++)
		{
			var firstGroup = i > 0 && i % 2 == 0;
			await Expect(Choice(rows.Nth(i), names[i], firstGroup))
				.ToHaveAttributeAsync("aria-pressed", BrowserQaAttributes.AriaTrue);
			await Expect(Choice(rows.Nth(i), names[i], !firstGroup))
				.ToHaveAttributeAsync("aria-pressed", BrowserQaAttributes.AriaFalse);
		}
	}

	// Leave room for the sticky instructions above the row as well as the buttons below it.
	private static Task ScrollToPlayerAsync(ILocator row) =>
		row.EvaluateAsync("""
			row => {
				const box = row.getBoundingClientRect();
				window.scrollBy(0, box.top + box.height / 2 - innerHeight * 0.6);
			}
			""");

	private static ILocator Choice(ILocator row, string name, bool firstGroup) =>
		row.GetByRole(AriaRole.Button, new()
		{
			Name = string.Format(ClientStrings.PublicGroupPartition_PlayerChoiceAriaFormat, name,
				firstGroup
					? ClientStrings.PublicGroupPartition_FirstGroupLabel
					: ClientStrings.PublicGroupPartition_SecondGroupLabel),
			Exact = true
		});
}
