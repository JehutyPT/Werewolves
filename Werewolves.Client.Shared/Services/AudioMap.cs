using Werewolves.Core.StateModels.Enums;

namespace Werewolves.Client.Services;

public interface IAudioMap
{
	string? Resolve(SoundEffectsEnum soundEffect);
	string? Resolve(BackgroundMusicCue cue);
	AudioMapResult? ResolveFirst(IEnumerable<SoundEffectsEnum> soundEffects);
}

public sealed record AudioMapResult(SoundEffectsEnum SoundEffect, string FileName);

public sealed class AudioMap : IAudioMap
{
	private static readonly IReadOnlyDictionary<SoundEffectsEnum, string> DefaultMappings =
		new Dictionary<SoundEffectsEnum, string>
		{
			[SoundEffectsEnum.BearGrowl] = "bear-growl.mp3",
			[SoundEffectsEnum.WolfHowl] = "wolf-howl.mp3"
		};

	private readonly IReadOnlyDictionary<SoundEffectsEnum, string> _mappings;
	private readonly IReadOnlyDictionary<BackgroundMusicCue, string> _tracks;

	public AudioMap()
		: this(DefaultMappings)
	{
	}

	public AudioMap(
		IReadOnlyDictionary<SoundEffectsEnum, string> mappings,
		IReadOnlyDictionary<BackgroundMusicCue, string>? tracks = null)
	{
		_mappings = mappings;
		_tracks = tracks ?? new Dictionary<BackgroundMusicCue, string>
		{
			[BackgroundMusicCue.Night] = "night.wav"
		};
	}

	public string? Resolve(BackgroundMusicCue cue) =>
		cue != BackgroundMusicCue.Silence &&
		_tracks.TryGetValue(cue, out var fileName) && !string.IsNullOrWhiteSpace(fileName)
			? fileName
			: null;

	public string? Resolve(SoundEffectsEnum soundEffect)
	{
		if (soundEffect == SoundEffectsEnum.None)
		{
			return null;
		}

		return _mappings.TryGetValue(soundEffect, out var fileName) && !string.IsNullOrWhiteSpace(fileName)
			? fileName
			: null;
	}

	public AudioMapResult? ResolveFirst(IEnumerable<SoundEffectsEnum> soundEffects)
	{
		foreach (var soundEffect in soundEffects.Distinct())
		{
			var fileName = Resolve(soundEffect);
			if (fileName is not null)
			{
				return new AudioMapResult(soundEffect, fileName);
			}
		}

		return null;
	}
}
