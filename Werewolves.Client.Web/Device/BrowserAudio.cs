using Microsoft.JSInterop;
using Werewolves.Client.Services;

namespace Werewolves.Client.Web.Device;

internal sealed class BrowserAudioAssetLoader(HttpClient client) : IAudioAssetLoader
{
	public async Task<Stream?> OpenAsync(string fileName, CancellationToken cancellationToken = default)
	{
		using var response = await client.GetAsync($"Audio/{Uri.EscapeDataString(fileName)}", cancellationToken);
		if (!response.IsSuccessStatusCode ||
			string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
		return bytes.Length == 0 ? null : new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true);
	}
}

internal sealed class BrowserAudioPlayerFactory(IJSInProcessRuntime js) : IAudioPlayerFactory
{
	public IAudioPlaybackHandle Create(Stream audioStream)
	{
		// Avoid copying the whole night loop again before JS takes ownership of its Blob.
		var bytes = audioStream is MemoryStream memory && memory.TryGetBuffer(out var segment)
			&& segment.Array is { } buffer && buffer.Length == segment.Count
				? buffer
				: ReadAll(audioStream);
		return new Player(js.Invoke<IJSInProcessObjectReference>("werewolvesDevice.createPlayer", bytes));
	}

	private static byte[] ReadAll(Stream input)
	{
		using var copy = new MemoryStream();
		input.CopyTo(copy);
		return copy.ToArray();
	}

	private sealed class Player(IJSInProcessObjectReference player) : IAudioPlaybackHandle
	{
		public bool IsPlaying => !player.GetValue<bool>("audio.paused");
		public bool Loop
		{
			get => player.GetValue<bool>("audio.loop");
			set => player.SetValue("audio.loop", value);
		}

		public double Volume
		{
			get => player.GetValue<double>("audio.volume");
			set => player.SetValue("audio.volume", value);
		}

		public void Play() => player.InvokeVoid("play");
		public void Stop() => player.InvokeVoid("stop");

		public void Dispose()
		{
			try
			{
				player.InvokeVoid("dispose");
			}
			finally
			{
				player.Dispose();
			}
		}
	}
}
