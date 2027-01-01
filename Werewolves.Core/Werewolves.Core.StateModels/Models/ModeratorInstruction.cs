using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Werewolves.Core.StateModels.Enums;

namespace Werewolves.Core.StateModels.Models;

/// <summary>
/// Abstract base class for all moderator instructions.
/// Provides the foundation for a polymorphic instruction hierarchy with dual text fields.
/// </summary>
public abstract record ModeratorInstruction
{
    /// <summary>
    /// Stable identity used to correlate this instruction with its response.
    /// </summary>
    public Guid InstructionId { get; }

	/// <summary>
	/// Machine-stable gameplay meaning used by headless decision policies.
	/// This execution-only value is omitted from the polymorphic instruction payload;
	/// stable recovery snapshots may restore it from separate recovery metadata.
	/// </summary>
	[JsonIgnore]
	public ModeratorInstructionSemantic Semantic { get; private init; }

    /// <summary>
    /// The text to be read aloud or displayed publicly to all players.
    /// </summary>
    public string? PublicAnnouncement { get; protected set; }

    /// <summary>
    /// The text for the moderator's eyes only, containing reminders, rules, or guidance.
    /// </summary>
    public string? PrivateInstruction { get; protected set; }

    /// <summary>
    /// Optional: A list of player IDs that this instruction primarily relates to.
    /// This provides context, for example, indicating which player needs their role revealed
    /// or who is the target of a specific action being prompted.
    /// </summary>
    public IReadOnlyList<Guid>? AffectedPlayerIds { get; }

	/// <summary>
	/// Optional one-shot effects available to the Moderator on this instruction.
	/// The initial collective call has its own semantic, so it can safely recover
	/// the howl without accepting sound effects from arbitrary saved selections.
	/// </summary>
	public IReadOnlyList<SoundEffectsEnum> SoundEffects => Semantic switch
	{
		ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup => CollectiveCallEffects,
		// Older growl prompts may omit audio. Never offer an unrelated saved effect.
		ModeratorInstructionSemantic.AnnounceBearTamerGrowl
			when _soundEffects is not [SoundEffectsEnum.BearGrowl] => [],
		_ => _soundEffects,
	};

	private static readonly IReadOnlyList<SoundEffectsEnum> CollectiveCallEffects =
		ImmutableArray.Create(SoundEffectsEnum.WolfHowl);
	private readonly IReadOnlyList<SoundEffectsEnum> _soundEffects;

	/// <summary>
	/// A change to looping audio, independent of the manual effects. A null cue
	/// leaves playback untouched. Recovery restores the instruction semantic,
	/// not the playback state of a previous instruction.
	/// </summary>
	[JsonIgnore]
	public BackgroundMusicCue? BackgroundMusic
	{
		get => field ?? Semantic switch
		{
			ModeratorInstructionSemantic.StartNight => BackgroundMusicCue.Night,
			ModeratorInstructionSemantic.StartGame or
			ModeratorInstructionSemantic.FinishNightActions or
			ModeratorInstructionSemantic.FinishedGame => BackgroundMusicCue.Silence,
			_ => null,
		};
		init;
	}

    /// <summary>
    /// Initializes a new instance of ModeratorInstruction.
    /// Validates that at least one text field is provided.
    /// </summary>
    [JsonConstructor]
    protected ModeratorInstruction(
        string? publicAnnouncement = null,
        string? privateInstruction = null,
        IReadOnlyList<Guid>? affectedPlayerIds = null,
        IReadOnlyList<SoundEffectsEnum>? soundEffects = null,
        Guid instructionId = default,
		ModeratorInstructionSemantic semantic = ModeratorInstructionSemantic.Unspecified)
    {
		if (!Enum.IsDefined(semantic))
		{
			throw new ArgumentOutOfRangeException(nameof(semantic));
		}

        InstructionId = instructionId == Guid.Empty ? Guid.NewGuid() : instructionId;
		Semantic = semantic;
        PublicAnnouncement = publicAnnouncement;
        PrivateInstruction = privateInstruction;
        AffectedPlayerIds = affectedPlayerIds?.ToImmutableArray();
        _soundEffects = soundEffects?.ToImmutableArray() ?? ImmutableArray<SoundEffectsEnum>.Empty;

        // Validate that at least one text field is provided
        if (string.IsNullOrWhiteSpace(publicAnnouncement) && string.IsNullOrWhiteSpace(privateInstruction))
        {
            throw new ArgumentException("At least one of PublicAnnouncement or PrivateInstruction must be provided.");
        }
    }

    internal ModeratorInstruction WithSemantic(ModeratorInstructionSemantic semantic)
    {
        if (!Enum.IsDefined(semantic))
        {
            throw new ArgumentOutOfRangeException(nameof(semantic));
        }

        return this with { Semantic = semantic };
    }
}
