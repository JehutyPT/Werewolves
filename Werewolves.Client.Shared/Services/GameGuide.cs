using System.Collections.Concurrent;
using System.Globalization;
using Werewolves.Client.Resources;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;

namespace Werewolves.Client.Services;

public enum GuideSection { Basics, Factions, Roles, Statuses, Terms, Events }

public sealed record GuideEntry(
	string Id,
	GuideSection Section,
	string Title,
	string Label,
	string Essentials,
	string Details,
	IReadOnlyList<string> RelatedIds,
	MainRoleType? Role = null,
	Faction? Faction = null,
	StatusEffectTypes? Status = null,
	bool ExpansionOnly = false);

/// <summary>Localized reference material. No article depends on a deck, Player or live instruction.</summary>
public static partial class GameGuide
{
	private sealed class Edition
	{
		public IReadOnlyList<GuideEntry> Entries { get; }
		public IReadOnlyDictionary<string, GuideEntry> ById { get; }

		public Edition()
		{
			var comparer = StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true);
			Entries = ReadArticles()
				.OrderBy(entry => entry.Section)
				.ThenBy(entry => entry.Label, comparer)
				.ThenBy(entry => entry.Title, comparer)
				.ToList().AsReadOnly();
			ById = Entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
		}
	}

	private static readonly ConcurrentDictionary<string, Edition> Editions = new();
	private static Edition Current => Editions.GetOrAdd(CultureInfo.CurrentUICulture.Name, static _ => new Edition());

	public static IReadOnlyList<GuideEntry> Entries => Current.Entries;
	public static GuideEntry Get(string id) => Current.ById[id];
	public static GuideEntry ForRole(MainRoleType role) => Get($"Role.{role}");

	public static string SectionTitle(GuideSection section) => section switch
	{
		GuideSection.Basics => ClientStrings.Guide_Basics,
		GuideSection.Factions => ClientStrings.Guide_Factions,
		GuideSection.Roles => ClientStrings.Guide_Roles,
		GuideSection.Statuses => ClientStrings.Guide_Statuses,
		GuideSection.Terms => ClientStrings.Guide_Terms,
		GuideSection.Events => ClientStrings.Guide_Events,
		_ => throw new ArgumentOutOfRangeException(nameof(section))
	};

	public static IReadOnlyList<GuideEntry> Search(string query)
	{
		if (string.IsNullOrWhiteSpace(query))
		{
			return Entries;
		}

		var text = query.Trim();
		var comparison = CultureInfo.CurrentUICulture.CompareInfo;
		const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
		bool Matches(string value) => comparison.IndexOf(value, text, options) >= 0;

		return Entries.Where(entry => Matches(entry.Title) || Matches(entry.Label)
				|| Matches(entry.Essentials) || Matches(entry.Details))
			.OrderByDescending(entry => comparison.Compare(entry.Title, text, options) == 0)
			.ToArray();
	}

	private static GuideEntry Role(MainRoleType role, params string[] links)
	{
		var label = role.GetRoleGroup() switch
		{
			RoleGroup.Villagers => ClientStrings.Guide_Villagers,
			RoleGroup.Werewolves => ClientStrings.Guide_Werewolves,
			RoleGroup.Ambiguous => ClientStrings.Guide_Ambiguous,
			RoleGroup.Loners => ClientStrings.Guide_Loners,
			RoleGroup.NewMoon => ClientStrings.Guide_NewMoon,
			_ => throw new ArgumentOutOfRangeException(nameof(role))
		};

		return Article($"Role.{role}", GuideSection.Roles, label, links, role: role,
			expansionOnly: role == MainRoleType.Gypsy);
	}

	private static GuideEntry Objective(Faction faction, params string[] links) =>
		Article($"Faction.{faction}", GuideSection.Factions, ClientStrings.Guide_Faction, links, faction: faction);

	private static GuideEntry Status(StatusEffectTypes status, params string[] links) =>
		Article($"Status.{status}", GuideSection.Statuses, ClientStrings.Guide_Status, links, status: status,
			expansionOnly: status is StatusEffectTypes.TownCrier or StatusEffectTypes.Executioner);

	private static GuideEntry Basic(string name, params string[] links) =>
		Article($"Basic.{name}", GuideSection.Basics, ClientStrings.Guide_Basic, links);

	private static GuideEntry Term(string name, params string[] links) =>
		Article($"Term.{name}", GuideSection.Terms, ClientStrings.Guide_Term, links);

	private static GuideEntry ExpansionTerm(string name, params string[] links) =>
		Article($"Term.{name}", GuideSection.Terms, ClientStrings.Guide_Term, links, expansionOnly: true);

	private static GuideEntry Event(string name, params string[] links) =>
		Article($"Event.{name}", GuideSection.Events, ClientStrings.Guide_Event, links, expansionOnly: true);

	private static GuideEntry Article(string id, GuideSection section, string label, string[] links,
		MainRoleType? role = null, Faction? faction = null, StatusEffectTypes? status = null, bool expansionOnly = false)
	{
		string Text(string field) => GuideArticles.ResourceManager.GetString($"{id}.{field}", CultureInfo.CurrentUICulture)
			?? throw new InvalidOperationException($"Missing guide text for {id}.{field}.");

		return new GuideEntry(id, section, role?.GetPublicName() ?? Text("Title"), label,
			Text("Essentials"), Text("Details"), Array.AsReadOnly(links), role, faction, status, expansionOnly);
	}
}
