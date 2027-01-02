using System.Text.Json;
using Microsoft.JSInterop;
using Werewolves.Client.Services;
using Werewolves.Core.GameLogic.Roles;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Models;

namespace Werewolves.Client.Web.Storage;

internal sealed class BrowserRecentSetupStore(IJSInProcessRuntime js, TimeProvider clock) : IRecentSetupStore
{
	private readonly BrowserStorageSlot _slot = new(js, "werewolves.recent-setups");
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		RespectNullableAnnotations = true,
		RespectRequiredConstructorParameters = true
	};

	public IReadOnlyList<RecentSetup> Load()
	{
		try
		{
			return ReadOrEmpty(_slot.Read());
		}
		catch (IOException)
		{
			return [];
		}
	}

	public void Capture(
		IReadOnlyList<string> playerNames,
		IReadOnlyDictionary<MainRoleType, int> roleCounts,
		IReadOnlyList<string>? coveredTopicIds = null)
	{
		// Malformed history can be rebuilt. A failed storage read must never become an empty overwrite.
		var before = _slot.Read();
		var updated = RecentSetupCollectionPolicy.Capture(
			ReadOrEmpty(before), playerNames, roleCounts, clock.GetUtcNow(), coveredTopicIds);
		_slot.Replace(before, JsonSerializer.Serialize(updated, JsonOptions));
	}

	public void Delete(RecentSetup setup)
	{
		var before = _slot.Read();
		var setups = ReadStrict(before);
		var updated = RecentSetupCollectionPolicy.Delete(setups, setup);
		if (updated.Count != setups.Count)
		{
			_slot.Replace(before, JsonSerializer.Serialize(updated, JsonOptions));
		}
	}

	private static IReadOnlyList<RecentSetup> ReadOrEmpty(string? payload)
	{
		try
		{
			return ReadStrict(payload);
		}
		catch (InvalidDataException)
		{
			return [];
		}
	}

	private static IReadOnlyList<RecentSetup> ReadStrict(string? payload)
	{
		if (payload is null) return [];
		RecentSetup[]? setups;
		try
		{
			setups = JsonSerializer.Deserialize<RecentSetup[]>(payload, JsonOptions);
		}
		catch (JsonException exception)
		{
			throw new InvalidDataException("Malformed recent setups.", exception);
		}
		if (setups is null || setups.Length > RecentSetupCollectionPolicy.MaximumSetupCount ||
			setups.Any(setup =>
				setup is null || setup.PlayerNames.Count is 0 or > GameSessionConfig.MaximumPlayerCount ||
				setup.PlayerNames.Any(name => string.IsNullOrWhiteSpace(name) || name != name.Trim()) ||
				setup.PlayerNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != setup.PlayerNames.Count ||
				setup.RoleCounts.Count == 0 ||
				setup.RoleCounts.Any(role => role.Value <= 0 || !SupportedRoleCatalog.IsSupported(role.Key)) ||
				setup.RoleCounts.Values.Sum(count => (long)count) >
					GameSessionConfig.GetExpectedRoleCount(GameSessionConfig.MaximumPlayerCount, setup.RoleCounts.Keys.ToList())))
		{
			throw new InvalidDataException("Invalid recent setups.");
		}
		return setups;
	}
}
