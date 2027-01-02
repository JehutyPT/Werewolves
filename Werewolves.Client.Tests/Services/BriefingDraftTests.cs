using System.Globalization;
using FluentAssertions;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Core.StateModels.Enums;
using Xunit;
using PlayerNames = Werewolves.Client.Tests.Helpers.ClientTestReferences.PlayerNames;

namespace Werewolves.Client.Tests.Services;

public sealed class BriefingDraftTests
{
	[Fact]
	public void ThiefOfferingActor_IncludesBothOffersAndAllThreePowersOnceWithoutChangingTheDeal()
	{
		var lobby = Lobby(MainRoleType.Thief, MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager, MainRoleType.Witch, MainRoleType.Actor, MainRoleType.Piper);
		var manager = new GameClientManager();
		manager.TryReplaceStagedRoleLockIn(lobby, 0, MainRoleType.Actor, MainRoleType.Piper).Should().BeTrue();
		manager.TryReplaceStagedActorSetupCards(lobby, 0,
			[MainRoleType.Fox, MainRoleType.Cupid, MainRoleType.Seer]).Should().BeTrue();
		var cards = lobby.AcceptedRoleLockIn;
		var powers = lobby.AcceptedActorSetupCards;

		var draft = new BriefingDraft();
		draft.Sync(lobby, []);

		draft.Slides.Select(entry => entry.Id).Should().OnlyHaveUniqueItems();
		draft.Slides.Take(5).Select(entry => entry.Id).Should().Equal(
			"Basic.Winning", "Basic.Secrecy", "Basic.Night", "Basic.Dawn", "Basic.Voting");
		draft.Slides.Skip(5).Take(4).Select(entry => entry.Faction!.Value).Should().BeEquivalentTo(new[]
		{
			Faction.Villager, Faction.Werewolf, Faction.Piper, Faction.CrossFactionLovers
		});
		draft.Slides.Where(entry => entry.Role.HasValue).Select(entry => entry.Role!.Value).Should().BeEquivalentTo(new[]
		{
			MainRoleType.Thief, MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager, MainRoleType.Witch,
			MainRoleType.Actor, MainRoleType.Piper, MainRoleType.Fox, MainRoleType.Cupid, MainRoleType.Seer
		});
		draft.Slides.Where(entry => entry.Status.HasValue).Should().ContainSingle()
			.Which.Status.Should().Be(StatusEffectTypes.Lovers);
		draft.Source("Role.Actor").Should().Be(BriefingRoleSource.Thief);
		draft.Source("Role.Piper").Should().Be(BriefingRoleSource.Thief);
		draft.Source("Role.Cupid").Should().Be(BriefingRoleSource.Actor);
		draft.Source("Role.Witch").Should().Be(BriefingRoleSource.Deck);
		draft.Source("Role.Defender").Should().Be(BriefingRoleSource.None);
		BriefingDraft.SuggestionCount(lobby, []).Should().Be(draft.Slides.Count);
		draft.SetSelected("Role.Cupid", false);
		draft.SetSelected("Role.Defender", true);
		draft.Source("Role.Cupid").Should().Be(BriefingRoleSource.Actor);
		draft.Source("Role.Defender").Should().Be(BriefingRoleSource.None);
		lobby.AcceptedRoleLockIn.Should().BeSameAs(cards);
		lobby.AcceptedActorSetupCards.Should().BeSameAs(powers);
	}

	[Fact]
	public void MultipleCopies_KeepOneTopicAndAllApplicableSources()
	{
		var lobby = Lobby(MainRoleType.Thief, MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager, MainRoleType.SimpleVillager, MainRoleType.SimpleVillager,
			MainRoleType.Witch);
		var manager = new GameClientManager();
		manager.TryReplaceStagedRoleLockIn(lobby, 0,
			MainRoleType.SimpleVillager, MainRoleType.SimpleVillager).Should().BeTrue();
		var draft = new BriefingDraft();
		draft.Sync(lobby, []);

		draft.Source("Role.SimpleVillager").Should().Be(BriefingRoleSource.Deck | BriefingRoleSource.Thief);
		draft.Slides.Count(entry => entry.Role == MainRoleType.SimpleVillager).Should().Be(1);
		draft.AutomaticFactions("Role.SimpleVillager").Should().BeEmpty();

		manager.TryReplaceStagedRoleLockIn(lobby, 1, MainRoleType.Witch,
			MainRoleType.SimpleVillager).Should().BeTrue();
		draft.Matches(lobby, []).Should().BeFalse();
		draft.Sync(lobby, []);
		draft.Source("Role.Witch").Should().Be(BriefingRoleSource.Thief);
		draft.IsSelected("Role.Witch").Should().BeTrue();
	}

	[Theory]
	[InlineData(MainRoleType.Angel, Faction.Villager, Faction.Angel)]
	[InlineData(MainRoleType.WildChild, Faction.Villager, Faction.Werewolf)]
	[InlineData(MainRoleType.WolfHound, Faction.Villager, Faction.Werewolf)]
	[InlineData(MainRoleType.Cupid, Faction.Villager, Faction.CrossFactionLovers)]
	[InlineData(MainRoleType.WhiteWerewolf, Faction.WhiteWerewolf)]
	[InlineData(MainRoleType.PrejudicedManipulator, Faction.PrejudicedManipulator)]
	[InlineData(MainRoleType.Piper, Faction.Piper)]
	[InlineData(MainRoleType.AccursedWolfFather, Faction.Werewolf)]
	[InlineData(MainRoleType.DevotedServant, Faction.Villager)]
	public void SelectingARole_SuggestsItsPossibleVictoryObjectives(
		MainRoleType role, params Faction[] expected)
	{
		var draft = new BriefingDraft();
		draft.Sync(Lobby(), []);
		var id = GameGuide.ForRole(role).Id;
		draft.SetSelected(id, true);
		draft.Slides.Where(entry => entry.Faction.HasValue).Select(entry => entry.Faction!.Value)
			.Should().BeEquivalentTo(expected);
		draft.Slides.Where(entry => entry.Role.HasValue).Should().ContainSingle()
			.Which.Role.Should().Be(role);
		draft.SetSelected(id, false);
		draft.Slides.Should().OnlyContain(entry => entry.Section == GuideSection.Basics);
	}

	[Fact]
	public void UndoAndManualFactionChoices_SurviveOtherSelectionsAndSharedSources()
	{
		var draft = new BriefingDraft();
		draft.Sync(Lobby(MainRoleType.SimpleVillager), []);
		draft.SetSelected("Role.WildChild", true);
		draft.SetSelected("Role.WolfHound", true);
		draft.SetSelected("Role.WildChild", false);
		draft.AutomaticFactions("Role.WolfHound").Should().ContainSingle()
			.Which.Faction.Should().Be(Faction.Werewolf);
		draft.SetSelected("Role.WolfHound", false);
		draft.IsSelected("Faction.Werewolf").Should().BeFalse();

		draft.SetSelected("Role.Cupid", true);
		draft.AutomaticFactions("Role.Cupid").Should().ContainSingle()
			.Which.Faction.Should().Be(Faction.CrossFactionLovers);
		draft.SetSelected("Faction.CrossFactionLovers", false);
		draft.AutomaticFactions("Role.Cupid").Should().BeEmpty();
		draft.IsSelected("Role.Cupid").Should().BeTrue();
		draft.IsSelected("Status.Lovers").Should().BeTrue();
		draft.SetSelected("Role.Seer", true);
		draft.IsSelected("Faction.CrossFactionLovers").Should().BeFalse();

		draft.SetSelected("Faction.CrossFactionLovers", true);
		draft.AutomaticFactions("Role.Cupid").Should().BeEmpty();
		draft.SetSelected("Role.Cupid", false);
		draft.IsSelected("Faction.CrossFactionLovers").Should().BeTrue();
		draft.IsSelected("Status.Lovers").Should().BeFalse();
	}

	[Theory]
	[InlineData("pt-PT")]
	[InlineData("en-US")]
	public void AllTopicsCanBeQueued_UsingLocalizedOrderAndTheCupidSlotForLovers(string language)
	{
		var previousUi = CultureInfo.CurrentUICulture;
		var previousStrings = ClientStrings.Culture;
		try
		{
			var culture = CultureInfo.GetCultureInfo(language);
			ClientStrings.Culture = CultureInfo.CurrentUICulture = culture;
			var draft = new BriefingDraft();
			draft.Sync(Lobby(), []);
			foreach (var entry in GameGuide.Entries)
			{
				draft.SetSelected(entry.Id, true);
			}

			var slides = draft.Slides;
			slides.Should().BeEquivalentTo(GameGuide.Entries);
			var comparer = StringComparer.Create(culture, ignoreCase: true);
			var roles = slides.Where(entry => entry.Role.HasValue).ToArray();
			roles.Should().Equal(roles.OrderBy(entry => entry.Label, comparer)
				.ThenBy(entry => entry.Title, comparer));
			var ids = slides.Select(entry => entry.Id).ToList();
			var slot = ids.IndexOf("Role.Cupid");
			ids[slot + 1].Should().Be("Status.Lovers");
			draft.SetSelected("Role.Cupid", false);
			draft.SetSelected("Status.Lovers", true);
			draft.Slides.Select(entry => entry.Id).Should().Equal(ids.Where(id => id != "Role.Cupid"));
		}
		finally
		{
			CultureInfo.CurrentUICulture = previousUi;
			ClientStrings.Culture = previousStrings;
		}
	}

	[Fact]
	public void DeckEdits_PreserveOverridesButDropOrphanedRolesPowersAndObjectives()
	{
		var lobby = Lobby(MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager, MainRoleType.SimpleVillager,
			MainRoleType.Witch, MainRoleType.Actor);
		var manager = new GameClientManager();
		manager.TryEnsureStagedRoleLockIn(lobby).Should().BeTrue();
		manager.TryReplaceStagedActorSetupCards(lobby, 0,
			[MainRoleType.Cupid, MainRoleType.Fox, MainRoleType.Seer]).Should().BeTrue();
		var draft = new BriefingDraft();
		draft.Sync(lobby, []);
		draft.SetSelected("Basic.Voting", false);
		draft.SetSelected("Role.Witch", false);
		draft.SetSelected("Role.BearTamer", true);
		draft.SetSelected("Role.Fox", false);
		draft.Matches(lobby, []).Should().BeTrue();

		lobby.DecrementRole(MainRoleType.Actor);
		lobby.IncrementRole(MainRoleType.Piper);
		draft.Matches(lobby, []).Should().BeFalse();
		var count = BriefingDraft.SuggestionCount(lobby, []);
		manager.TryEnsureStagedRoleLockIn(lobby).Should().BeTrue();
		BriefingDraft.SuggestionCount(lobby, []).Should().Be(count);
		draft.Sync(lobby, []);
		draft.Matches(lobby, []).Should().BeTrue();
		draft.Slides.Select(entry => entry.Id).Should().Contain(["Role.BearTamer", "Role.Piper", "Faction.Piper"])
			.And.NotContain(["Basic.Voting", "Role.Witch", "Role.Actor", "Role.Seer", "Role.Cupid",
				"Faction.CrossFactionLovers"]);
		draft.Slides.Should().NotContain(entry => entry.Status.HasValue);
		draft.SetSelected("Role.Seer", true);
		draft.Source("Role.Seer").Should().Be(BriefingRoleSource.None);
		BriefingDraft.CoverageForStart(lobby, [], draft).Should().Contain("Role.Seer").And.NotContain("Role.Fox");

		lobby.DecrementRole(MainRoleType.Piper);
		lobby.IncrementRole(MainRoleType.Fox);
		manager.TryEnsureStagedRoleLockIn(lobby).Should().BeTrue();
		draft.Sync(lobby, []);
		draft.IsSelected("Role.Fox").Should().BeTrue();
		draft.IsSelected("Faction.Piper").Should().BeFalse();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void RemovingCupid_KeepsOnlyAnIndependentlyChosenLoversTopic(bool chooseLoversAlone)
	{
		var lobby = Lobby(MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager, MainRoleType.Fox, MainRoleType.Cupid);
		var manager = new GameClientManager();
		manager.TryEnsureStagedRoleLockIn(lobby).Should().BeTrue();
		var draft = new BriefingDraft();
		draft.Sync(lobby, []);
		draft.SetSelected("Role.Cupid", false);
		draft.SetSelected(chooseLoversAlone ? "Status.Lovers" : "Role.Cupid", true);
		draft.IsSelected("Status.Lovers").Should().BeTrue();

		lobby.DecrementRole(MainRoleType.Cupid);
		lobby.IncrementRole(MainRoleType.Witch);
		manager.TryEnsureStagedRoleLockIn(lobby).Should().BeTrue();
		draft.Sync(lobby, []);

		draft.Slides.Should().NotContain(entry => entry.Role == MainRoleType.Cupid);
		draft.IsSelected("Status.Lovers").Should().Be(chooseLoversAlone);
		var coverage = BriefingDraft.CoverageForStart(lobby, [], draft);
		coverage.Should().NotContain(["Role.Cupid", "Faction.CrossFactionLovers"]);
		coverage.Contains("Status.Lovers").Should().Be(chooseLoversAlone);
	}

	[Fact]
	public void ReplacingActorPowers_InvalidatesDraftAndPreservesUnchangedPowerChoices()
	{
		var lobby = Lobby(MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager, MainRoleType.SimpleVillager,
			MainRoleType.Witch, MainRoleType.Actor);
		var manager = new GameClientManager();
		manager.TryEnsureStagedRoleLockIn(lobby).Should().BeTrue();
		manager.TryReplaceStagedActorSetupCards(lobby, 0,
			[MainRoleType.Cupid, MainRoleType.Fox, MainRoleType.Seer]).Should().BeTrue();
		var draft = new BriefingDraft();
		draft.Sync(lobby, []);
		draft.SetSelected("Role.Fox", false);

		manager.TryReplaceStagedActorSetupCards(lobby, 1,
			[MainRoleType.Hunter, MainRoleType.Fox, MainRoleType.Seer]).Should().BeTrue();
		draft.Matches(lobby, []).Should().BeFalse();
		draft.Sync(lobby, []);

		draft.Matches(lobby, []).Should().BeTrue();
		draft.Source("Role.Hunter").Should().Be(BriefingRoleSource.Actor);
		draft.Source("Role.Fox").Should().Be(BriefingRoleSource.Actor);
		draft.Source("Role.Cupid").Should().Be(BriefingRoleSource.None);
		draft.Slides.Select(entry => entry.Id).Should().Contain(["Role.Hunter", "Role.Seer"])
			.And.NotContain(["Role.Fox", "Role.Cupid", "Status.Lovers", "Faction.CrossFactionLovers"]);
	}

	[Fact]
	public void Coverage_IncludesSkippedDefaultsAndOnlyRetainedExtrasOnPresentationPath()
	{
		var lobby = Lobby(MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager, MainRoleType.SimpleVillager,
			MainRoleType.Witch, MainRoleType.Cupid);
		var manager = new GameClientManager();
		manager.TryEnsureStagedRoleLockIn(lobby).Should().BeTrue();
		string[] inherited = ["Role.Hunter", "Basic.Night"];
		var draft = new BriefingDraft();
		draft.Sync(lobby, inherited);
		var defaults = draft.Slides.Select(entry => entry.Id).ToList();
		defaults.Should().NotContain("Basic.Night");
		draft.SetBasics(false);
		draft.SetSelected("Role.Cupid", false);
		draft.SetSelected("Role.Fox", true);
		draft.SetSelected("Role.Fox", false);
		draft.SetSelected("Role.Piper", true);
		draft.SetSelected("Term.Tie", true);

		var skipped = BriefingDraft.CoverageForStart(lobby, inherited, null);
		skipped.Should().BeEquivalentTo(inherited.Concat(defaults));
		var presented = BriefingDraft.CoverageForStart(lobby, inherited, draft);
		presented.Should().BeEquivalentTo(skipped.Concat(["Role.Piper", "Faction.Piper", "Term.Tie"]));
		BriefingDraft.SuggestionCount(lobby, presented).Should().Be(0);
		draft.Matches(lobby, presented).Should().BeFalse();
		draft.Sync(lobby, presented);
		draft.Slides.Should().BeEmpty();
		draft.SetSelected("Role.Cupid", true);
		draft.Slides.Select(entry => entry.Id).Should().Equal("Role.Cupid", "Status.Lovers");
		draft.AutomaticFactions("Role.Cupid").Should().BeEmpty();

		lobby.DecrementRole(MainRoleType.Witch);
		lobby.IncrementRole(MainRoleType.Fox);
		manager.TryEnsureStagedRoleLockIn(lobby).Should().BeTrue();
		BriefingDraft.SuggestionCount(lobby, presented).Should().Be(1);
		draft.Sync(lobby, []);
		draft.Slides.Should().Contain(entry => entry.Role == MainRoleType.Fox);
		draft.IsCovered("Role.Cupid").Should().BeFalse();
		draft.IsSelected("Basic.Night").Should().BeTrue();
	}

	private static LobbySetupState Lobby(params MainRoleType[] roles)
	{
		var lobby = LobbySetupMetadataFixture.DefaultState();
		foreach (var name in PlayerNames.DefaultFive)
		{
			lobby.AddPlayer(name).Should().Be(AddPlayerResult.Success);
		}
		foreach (var role in roles)
		{
			lobby.IncrementRole(role);
		}
		return lobby;
	}
}
