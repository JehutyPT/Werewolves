using System.Globalization;
using System.Text;
using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Werewolves.Client.Components.Game.Views;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Core.StateModels.Enums;
using Xunit;

namespace Werewolves.Client.Tests.Components;

public sealed class EncyclopediaSheetBunitTests
{
	[Fact]
	public void Index_BrowsesBySectionWithLabelsAndRestoresOpenGroupsAfterSearch()
	{
		using var context = GuideContext();
		var sheet = context.RenderModeratorComponent<EncyclopediaSheet>(p =>
			p.Add(x => x.ReturnLabel, ClientStrings.Guide_ReturnGame));
		sheet.Find("dialog").GetAttribute("aria-label").Should().Be(ClientStrings.Guide_Open);
		var sections = GameGuide.Entries.GroupBy(entry => entry.Section).ToArray();
		var toggles = sheet.FindAll("button[aria-expanded]");
		toggles.Should().HaveCount(sections.Length);
		foreach (var section in sections)
		{
			var toggle = Section(sheet, section.Key);
			toggle.GetAttribute("aria-expanded").Should().Be("false");
			toggle.TextContent.Should().Contain(section.Count().ToString(CultureInfo.CurrentUICulture));
		}

		Section(sheet, GuideSection.Roles).Click();
		sheet.FindAll("dialog li button").Select(button => button.GetAttribute("aria-label"))
			.Should().Equal(GameGuide.Entries.Where(entry => entry.Section == GuideSection.Roles).Select(Label));

		var faction = GameGuide.Get("Faction.Villager");
		sheet.Find("input[type=search]").Input(faction.Title);
		Section(sheet, GuideSection.Factions).GetAttribute("aria-expanded").Should().Be("true");
		Link(sheet, faction).TextContent.Should().Contain(faction.Title).And.Contain(faction.Label);
		sheet.Find("input[type=search]").Input(Guid.NewGuid().ToString());
		sheet.Find("[role=status]").TextContent.Should().Contain(ClientStrings.Guide_Empty);

		sheet.FindAll("button").Single(button => button.GetAttribute("aria-label") == ClientStrings.Guide_Clear).Click();
		Section(sheet, GuideSection.Factions).GetAttribute("aria-expanded").Should().Be("false");
		Section(sheet, GuideSection.Roles).GetAttribute("aria-expanded").Should().Be("true");
	}

	[Fact]
	public void Search_OpensFullCardFromClosedSectionThenReturnsOneLinkAtATime()
	{
		using var context = GuideContext();
		var sheet = context.RenderModeratorComponent<EncyclopediaSheet>(p =>
			p.Add(x => x.ReturnLabel, ClientStrings.Guide_ReturnGame));
		var entry = GameGuide.ForRole(MainRoleType.Thief);
		var query = new string(entry.Title.Normalize(NormalizationForm.FormD)
			.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToUpperInvariant();
		sheet.Find("input[type=search]").Input(query);
		Link(sheet, entry).Click();
		AssertCard(sheet, entry);

		var next = GameGuide.Get(entry.RelatedIds.First());
		Link(sheet, next).Click();
		AssertCard(sheet, next);
		Back(sheet, entry.Title).Click();
		AssertCard(sheet, entry);
		Back(sheet, ClientStrings.Guide_Contents).Click();
		sheet.Find("input[type=search]").GetAttribute("value").Should().Be(query);
		Link(sheet, entry).TextContent.Should().Contain(entry.Title);
	}

	[Fact]
	public void DirectCard_CanBrowseIndexAndReturnStraightToDeckFromRelatedExpansionEntry()
	{
		using var context = GuideContext();
		var entry = GameGuide.ForRole(MainRoleType.Cupid);
		var closed = 0;
		var sheet = context.RenderModeratorComponent<EncyclopediaSheet>(p => p
			.Add(x => x.InitialId, entry.Id)
			.Add(x => x.ReturnLabel, ClientStrings.Guide_ReturnDeck)
			.Add(x => x.OnClose, () => { closed++; }));
		AssertCard(sheet, entry);
		sheet.FindAll("header button").Single(button =>
			button.GetAttribute("aria-label") == ClientStrings.Guide_Search).Click();
		Section(sheet, GuideSection.Roles).Click();
		var expansion = GameGuide.ForRole(MainRoleType.Gypsy);
		Link(sheet, expansion).Click();
		AssertCard(sheet, expansion);
		sheet.Find("article").TextContent.Should().Contain(ClientStrings.Guide_Expansion);
		Link(sheet, GameGuide.Get(expansion.RelatedIds.First())).Click();
		closed.Should().Be(0);
		var resume = sheet.Find("dialog footer button");
		resume.TextContent.Trim().Should().Be(ClientStrings.Guide_ReturnDeck);
		resume.Click();
		closed.Should().Be(1);
	}

	private static void AssertCard(IRenderedComponent<EncyclopediaSheet> sheet, GuideEntry entry)
	{
		sheet.Find("article h2").TextContent.Should().Be(entry.Title);
		sheet.Find("article").TextContent.Should().Contain(entry.Label).And.Contain(entry.Essentials);
		sheet.Find("article summary").TextContent.Trim().Should().Be(ClientStrings.Guide_SpecialCases);
		sheet.Find("article details").TextContent.Should().Contain(entry.Details);
		foreach (var id in entry.RelatedIds)
		{
			var related = GameGuide.Get(id);
			Link(sheet, related).TextContent.Should().Contain(related.Title).And.Contain(related.Label);
		}
	}

	private static IElement Back(IRenderedComponent<EncyclopediaSheet> sheet, string title) =>
		sheet.FindAll("header button").Single(button =>
			button.TextContent.Trim() == string.Format(ClientStrings.Guide_Back, title));

	private static IElement Section(IRenderedComponent<EncyclopediaSheet> sheet, GuideSection section) =>
		sheet.FindAll("button[aria-expanded]").Single(button =>
			button.TextContent.Contains(GameGuide.SectionTitle(section), StringComparison.Ordinal));

	private static string Label(GuideEntry entry) => $"{entry.Title} · {entry.Label}";

	private static IElement Link(IRenderedComponent<EncyclopediaSheet> sheet, GuideEntry entry) =>
		sheet.FindAll("button").Single(button => button.GetAttribute("aria-label") == Label(entry));

	private static ModeratorComponentTestContext GuideContext()
	{
		var context = new ModeratorComponentTestContext();
		context.JSInterop.SetupModule("./_content/Werewolves.Client.Shared/js/encyclopedia.js").Mode = JSRuntimeMode.Loose;
		return context;
	}
}
