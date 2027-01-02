using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Werewolves.Core.StateModels.Models;

namespace Werewolves.Client.Services;

[Flags]
public enum BriefingRoleSource { None = 0, Deck = 1, Thief = 2, Actor = 4 }

/// <summary>Private teaching choices for one Lobby. Reading a card never changes this draft.</summary>
public sealed class BriefingDraft
{
	private const string Cupid = "Role.Cupid";
	private const string Lovers = "Status.Lovers";
	private static readonly string[] Basics =
		["Basic.Winning", "Basic.Secrecy", "Basic.Night", "Basic.Dawn", "Basic.Voting"];

	private RoleLockIn? _lockIn;
	private ActorSetupCards? _powers;
	private PublicGroupPartition? _groups;
	private Dictionary<string, BriefingRoleSource> _sources = [];
	private HashSet<string> _covered = [];
	private HashSet<string> _defaults = [];
	private readonly Dictionary<string, bool> _overrides = [];
	private readonly HashSet<string> _selected = [];

	public IReadOnlyList<GuideEntry> Slides => TeachingOrder().Where(entry => IsSelected(entry.Id)).ToArray();

	public bool IsSelected(string id) => _selected.Contains(id);
	public bool IsCovered(string id) => _covered.Contains(id);
	public BriefingRoleSource Source(string roleId) => _sources.GetValueOrDefault(roleId);

	public static int SuggestionCount(LobbySetupState lobby, IReadOnlyList<string> coveredTopicIds) =>
		Defaults(RoleSources(lobby).Keys).Except(coveredTopicIds).Count();

	// Even an intentionally unticked default counts. Only retained extras come from the draft.
	public static IReadOnlyList<string> CoverageForStart(
		LobbySetupState lobby, IReadOnlyList<string> coveredTopicIds, BriefingDraft? briefing)
	{
		var covered = Defaults(RoleSources(lobby).Keys);
		covered.UnionWith(coveredTopicIds);
		if (briefing is not null)
		{
			covered.UnionWith(briefing._selected);
		}
		return BriefingTopics.Normalize(covered.Order(StringComparer.Ordinal).ToArray());
	}

	// Only a draft prepared against the current accepted artifacts may request Lobby Exit.
	public bool Matches(LobbySetupState lobby, IReadOnlyList<string> coveredTopicIds) =>
		_lockIn is not null && !lobby.RequiresRoleLockIn &&
		ReferenceEquals(_lockIn, lobby.AcceptedRoleLockIn) &&
		ReferenceEquals(_powers, lobby.AcceptedActorSetupCards) &&
		ReferenceEquals(_groups, lobby.AcceptedPublicGroupPartition) &&
		_covered.SetEquals(coveredTopicIds);

	public void Sync(LobbySetupState lobby, IReadOnlyList<string> coveredTopicIds)
	{
		var sources = RoleSources(lobby);
		if (!_covered.SetEquals(coveredTopicIds))
		{
			_overrides.Clear();
			_covered = coveredTopicIds.ToHashSet();
		}
		foreach (var removed in _sources.Keys.Except(sources.Keys))
		{
			_overrides.Remove(removed);
		}
		_sources = sources;
		_defaults = Defaults(sources.Keys);
		_lockIn = lobby.RequiresRoleLockIn ? null : lobby.AcceptedRoleLockIn;
		_powers = lobby.AcceptedActorSetupCards;
		_groups = lobby.AcceptedPublicGroupPartition;
		RefreshSelections();
	}

	public void SetBasics(bool selected)
	{
		foreach (var id in Basics)
		{
			_overrides[id] = selected;
		}
		RefreshSelections();
	}

	public void SetSelected(string id, bool selected)
	{
		var entry = GameGuide.Get(id);
		if (id == Cupid)
		{
			// A new parent toggle replaces any independent choice for the child.
			_overrides.Remove(Lovers);
		}
		if (entry.Role.HasValue && !selected && !_sources.ContainsKey(id))
		{
			// Withdrawing a decoy must not veto a later suggestion from the real deck.
			_overrides.Remove(id);
		}
		else
		{
			_overrides[id] = selected;
		}
		RefreshSelections();
	}

	private void RefreshSelections()
	{
		// Derive automatic additions from all actual Roles plus checked decoys. This
		// keeps a shared objective until the last source disappears, even after edits.
		_selected.Clear();
		_selected.UnionWith(_defaults);
		foreach (var (id, selected) in _overrides)
		{
			if (selected && GameGuide.Get(id).Role is { } role)
			{
				_selected.UnionWith(Objectives(role));
			}
		}
		_selected.ExceptWith(_covered);
		// Inherited choices disappear with Cupid. Direct choices below survive deck edits.
		if (_overrides.TryGetValue(Cupid, out var cupidSelected))
		{
			ApplyChoice(Lovers, cupidSelected);
		}
		foreach (var (id, selected) in _overrides)
		{
			ApplyChoice(id, selected);
		}
	}

	private void ApplyChoice(string id, bool selected)
	{
		if (selected) _selected.Add(id);
		else _selected.Remove(id);
	}

	public IReadOnlyList<GuideEntry> AutomaticFactions(string roleId)
	{
		if (!IsSelected(roleId) || GameGuide.Get(roleId).Role is not { } role)
		{
			return [];
		}
		// Avoid repeating the ordinary Village and pack notices throughout the deck.
		return Objectives(role)
			.Where(id => IsSelected(id) && !_overrides.ContainsKey(id))
			.Where(id => !_defaults.Contains(id) || id is not ("Faction.Villager" or "Faction.Werewolf"))
			.Select(GameGuide.Get)
			.ToArray();
	}

	private static HashSet<string> Defaults(IEnumerable<string> roles)
	{
		var ids = Basics.ToHashSet();
		foreach (var id in roles)
		{
			ids.Add(id);
			ids.UnionWith(Objectives(GameGuide.Get(id).Role!.Value));
			if (id == Cupid)
			{
				ids.Add(Lovers);
			}
		}
		return ids;
	}

	// The possible win conditions differ from the display group and from who
	// wakes together. Angel also has independent Role-Card Victory Eligibility.
	private static string[] Objectives(MainRoleType role) => role switch
	{
		MainRoleType.Angel => ["Faction.Villager", "Faction.Angel"],
		MainRoleType.Cupid => ["Faction.Villager", "Faction.CrossFactionLovers"],
		MainRoleType.WolfHound or MainRoleType.WildChild => ["Faction.Villager", "Faction.Werewolf"],
		MainRoleType.WhiteWerewolf => ["Faction.WhiteWerewolf"],
		MainRoleType.Piper => ["Faction.Piper"],
		MainRoleType.PrejudicedManipulator => ["Faction.PrejudicedManipulator"],
		_ when role.IsHardAlignedWerewolf() => ["Faction.Werewolf"],
		_ => ["Faction.Villager"]
	};

	private static Dictionary<string, BriefingRoleSource> RoleSources(LobbySetupState lobby)
	{
		var sources = new Dictionary<string, BriefingRoleSource>();
		void Include(MainRoleType role, BriefingRoleSource source)
		{
			var id = GameGuide.ForRole(role).Id;
			sources[id] = sources.GetValueOrDefault(id) | source;
		}

		if (!lobby.RequiresRoleLockIn && lobby.AcceptedRoleLockIn is { } accepted)
		{
			foreach (var card in accepted.DealPool)
			{
				Include(card.PrintedRole, BriefingRoleSource.Deck);
			}
			if (accepted.Offer1 is { } first && accepted.Offer2 is { } second)
			{
				Include(first.PrintedRole, BriefingRoleSource.Thief);
				Include(second.PrintedRole, BriefingRoleSource.Thief);
			}
		}
		else
		{
			// The editor may still hold the previous accepted partition during a count edit.
			foreach (var role in lobby.GetSelectedRoles())
			{
				Include(role, BriefingRoleSource.Deck);
			}
		}

		var powers = lobby.AcceptedActorSetupCards.PrintedRoles;
		if (sources.ContainsKey("Role.Actor") && !powers.Any(role => sources.ContainsKey(GameGuide.ForRole(role).Id)))
		{
			foreach (var power in powers)
			{
				Include(power, BriefingRoleSource.Actor);
			}
		}
		return sources;
	}

	private static IEnumerable<GuideEntry> TeachingOrder()
	{
		foreach (var id in Basics)
		{
			yield return GameGuide.Get(id);
		}
		foreach (var entry in GameGuide.Entries)
		{
			if (entry.Section == GuideSection.Basics || entry.Id == Lovers)
			{
				continue;
			}
			yield return entry;
			if (entry.Id == Cupid)
			{
				yield return GameGuide.Get(Lovers);
			}
		}
	}
}
