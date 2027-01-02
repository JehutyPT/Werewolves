using System.Globalization;
using System.Text;
using FluentAssertions;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Core.GameLogic.Roles;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Resources;
using Xunit;

namespace Werewolves.Client.Tests.Services;

public class GameGuideTests
{
	[Fact]
	public void TheGuideCoversEveryRoleFactionAndStatusWithoutExpandingThePlayableCatalog()
	{
		var entries = GameGuide.Entries;
		entries.Select(entry => entry.Id).Should().OnlyHaveUniqueItems();
		entries.Where(entry => entry.Section == GuideSection.Roles)
			.Select(entry => entry.Role!.Value).Should().BeEquivalentTo(Enum.GetValues<MainRoleType>());
		entries.Where(entry => entry.Role.HasValue && !entry.ExpansionOnly)
			.Select(entry => entry.Role!.Value).Should().BeEquivalentTo(SupportedRoleCatalog.Roles);
		entries.Where(entry => entry.Section == GuideSection.Factions)
			.Select(entry => entry.Faction!.Value).Should().BeEquivalentTo(Enum.GetValues<Faction>());
		entries.Where(entry => entry.Section == GuideSection.Statuses)
			.Select(entry => entry.Status!.Value).Should().BeEquivalentTo(
				Enum.GetValues<StatusEffectTypes>().Where(effect => effect != StatusEffectTypes.None));
		entries.Where(entry => entry.Section == GuideSection.Basics)
			.Select(entry => entry.Id).Should().BeEquivalentTo(
				"Basic.Winning", "Basic.Secrecy", "Basic.Night", "Basic.Dawn", "Basic.Voting");
		entries.Where(entry => entry.Section == GuideSection.Events).Should()
			.HaveCount(19).And.OnlyContain(entry => entry.ExpansionOnly);
		entries.Where(entry => entry.Section == GuideSection.Terms)
			.Select(entry => entry.Id).Should().Contain(["Term.Deal", "Term.Vote", "Term.Elimination", "Term.Victory"]);
	}

	[Fact]
	public void EveryArticleHasLocalizedTeachingContentAndReachableRelatedArticles()
	{
		var portuguese = ReadGuide("pt-PT");
		var english = ReadGuide("en-US");
		english.Keys.Should().BeEquivalentTo(portuguese.Keys);
		foreach (var pair in portuguese)
		{
			var translation = english[pair.Key];
			translation.Essentials.Should().NotBe(pair.Value.Essentials, "the article {0} needs both languages", pair.Key);
			translation.Details.Should().NotBe(pair.Value.Details, "the details for {0} need both languages", pair.Key);
			translation.RelatedIds.Should().Equal(pair.Value.RelatedIds);
		}

		static Dictionary<string, GuideEntry> ReadGuide(string language)
		{
			using var culture = new GuideCulture(language);
			var entries = GameGuide.Entries.ToDictionary(entry => entry.Id);
			var roleNames = GameStrings.ResourceManager.GetResourceSet(CultureInfo.CurrentUICulture, true, false);
			entries.Values.Select(entry => (entry.Title, entry.Label)).Should().OnlyHaveUniqueItems();
			entries.Values.SelectMany(entry => entry.RelatedIds).Distinct().Should().BeEquivalentTo(entries.Keys);
			foreach (var article in entries.Values)
			{
				article.Title.Should().NotBeNullOrWhiteSpace();
				article.Label.Should().NotBeNullOrWhiteSpace();
				article.Essentials.Should().NotBeNullOrWhiteSpace();
				article.Details.Should().NotBeNullOrWhiteSpace().And.NotBe(article.Essentials);
				article.RelatedIds.Should().NotBeEmpty().And.OnlyHaveUniqueItems().And.NotContain(article.Id);
				article.RelatedIds.Should().BeSubsetOf(entries.Keys, "all links from {0} must resolve", article.Id);
				if (article.Role.HasValue)
				{
					article.Title.Should().Be(roleNames!.GetString($"{article.Role}RoleName"));
				}
			}
			return entries;
		}
	}

	[Fact]
	public void CupidLinksToBothTheBondAndThePossibleObjective()
	{
		var cupid = GameGuide.ForRole(MainRoleType.Cupid);
		var links = cupid.RelatedIds.Select(GameGuide.Get).ToList();

		links.Should().Contain(entry => entry.Status == StatusEffectTypes.Lovers);
		links.Should().Contain(entry => entry.Faction == Faction.CrossFactionLovers);
	}

	[Theory]
	[InlineData("pt-PT")]
	[InlineData("en-US")]
	public void BrowsingAndSearchUseTheDisplayedLanguageEvenWithADifferentDeviceLocale(string language)
	{
		using var culture = new GuideCulture(language);
		var comparer = StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true);
		var entries = GameGuide.Entries;
		foreach (var group in entries.GroupBy(entry => entry.Section))
		{
			group.Should().Equal(group.OrderBy(entry => entry.Label, comparer).ThenBy(entry => entry.Title, comparer));
		}

		GameGuide.Search("  ").Should().Equal(entries);
		var thief = GameGuide.ForRole(MainRoleType.Thief);
		var query = new string(thief.Title.Normalize(NormalizationForm.FormD)
			.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
		var matches = GameGuide.Search($"  {query.ToUpperInvariant()}  ");
		matches[0].Should().Be(thief, "an exact name should appear before mentions in other articles");
		matches.Should().Contain(entry => entry.Id == "Term.DealPool");
		GameGuide.Search("!99??xzz").Should().BeEmpty();
	}

	private sealed class GuideCulture : IDisposable
	{
		private readonly CultureInfo _previousUi = CultureInfo.CurrentUICulture;
		private readonly CultureInfo _previousFormat = CultureInfo.CurrentCulture;
		private readonly CultureInfo? _previousStrings = ClientStrings.Culture;

		public GuideCulture(string language)
		{
			CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("sv-SE");
			ClientStrings.Culture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
		}

		public void Dispose()
		{
			CultureInfo.CurrentCulture = _previousFormat;
			CultureInfo.CurrentUICulture = _previousUi;
			ClientStrings.Culture = _previousStrings;
		}
	}
}
