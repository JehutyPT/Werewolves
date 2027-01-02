using System.Text;
using Werewolves.Client.Services;
using Werewolves.Core.GameLogic.Simulation;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Simulation;

namespace Werewolves.Client.Web.Screening;

internal static class ScreeningProtocol
{
	private static readonly SimulatorCapability Safety = SimulatorCapability.SafetyScreening;

	// The canonical identity contains all simulation facts and no roster names,
	// Player identifiers, live cards or Moderator knowledge.
	internal static SimulationScenario ReadScenario(string request)
	{
		var identity = SimulationCompatibilityIdentity.Parse(request);
		var facts = identity.Scenario;
		if (identity.Profile != Safety.Identity ||
			facts.PlayerCount is < GameSessionConfig.MinimumPlayerCount or > GameSessionConfig.MaximumPlayerCount ||
			facts.RoleComposition.CardCount != facts.PlayerCount)
		{
			throw new FormatException("Invalid screening request.");
		}

		var pool = facts.RoleComposition.Entries
			.SelectMany(entry => Enumerable.Repeat(entry.Role, entry.Count))
			.ToArray();
		var composition = pool.AsEnumerable();
		if (facts.Offer1Role is { } first && facts.Offer2Role is { } second)
		{
			composition = composition.Append(first).Append(second);
		}
		var scenario = new SimulationScenario(
			facts.PlayerCount, composition, pool, facts.Offer1Role, facts.Offer2Role,
			new ActorSetupCards(facts.ActorSetupCards), facts.RuleState, facts.PublicGroupPartition);
		if (Safety.CreateCompatibilityIdentity(scenario) != identity)
		{
			throw new FormatException("Inconsistent screening request.");
		}
		return scenario;
	}

	internal static string Evaluate(string request)
	{
		var scenario = ReadScenario(request);
		var result = new TerminalLobbyEvaluator().Evaluate(
			scenario, Safety, LobbyEvaluationDepth.DegenerateScreeningOnly);
		return result switch
		{
			ScreeningPassedLobbyEvaluation => Passed(request),
			TerminalLobbyEvaluation terminal => Encoding.UTF8.GetString(
				TerminalLobbyCache.Write(TerminalLobbyCache.Capture(scenario, Safety, terminal))),
			_ => string.Empty
		};
	}

	internal static string Passed(string request) => "passed:" + request;

	internal static LobbyEvaluationResult ReadResponse(SimulationScenario scenario, string? reply)
	{
		if (string.IsNullOrEmpty(reply))
		{
			return new CouldNotEvaluateLobbyEvaluation();
		}
		if (reply == Passed(Safety.CreateCompatibilityIdentity(scenario).ToString()))
		{
			// A pass is session-only. An already-decided or unsupported scenario
			// may never pass, even if a worker returns the matching identity.
			return SimulationScenarioClassifier.Classify(scenario, Safety).Cacheability is not null
				? new ScreeningPassedLobbyEvaluation()
				: new CouldNotEvaluateLobbyEvaluation();
		}
		return CapturedSafetyEvaluation.Read(Encoding.UTF8.GetBytes(reply), scenario);
	}
}
