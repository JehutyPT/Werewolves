using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using Werewolves.Client.Services;
using Werewolves.Client.Web.Device;
using Werewolves.Core.StateModels.Enums;
using Xunit;

namespace Werewolves.Client.Tests.Services;

public class BrowserDeviceAudioTests
{
	[Fact]
	public async Task OpenAsync_ResolvesCoreRecordingsOnACaseSensitiveStaticOrigin()
	{
		using var client = CreateClient();
		var loader = new BrowserAudioAssetLoader(client);
		var map = new AudioMap();

		using var loop = await loader.OpenAsync(map.Resolve(BackgroundMusicCue.Night)!);
		using var wolf = await loader.OpenAsync(map.Resolve(SoundEffectsEnum.WolfHowl)!);
		using var bear = await loader.OpenAsync(map.Resolve(SoundEffectsEnum.BearGrowl)!);

		loop!.ReadByte().Should().Be(1);
		wolf!.ReadByte().Should().Be(2);
		bear!.ReadByte().Should().Be(3);
	}

	[Theory]
	[InlineData("missing.wav")]
	[InlineData("empty.wav")]
	[InlineData("fallback.mp3")]
	public async Task OpenAsync_UnavailableOrHtmlFallbackOffersNoClip(string name)
	{
		using var client = CreateClient();
		using var clip = await new BrowserAudioAssetLoader(client).OpenAsync(name);

		clip.Should().BeNull();
	}

	[Fact]
	public async Task OpenAsync_PropagatesCallerCancellation()
	{
		using var client = CreateClient();
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();

		var load = () => new BrowserAudioAssetLoader(client).OpenAsync("night.wav", cancellation.Token);

		await load.Should().ThrowAsync<OperationCanceledException>();
	}

	private static HttpClient CreateClient() =>
		new(new StaticOrigin()) { BaseAddress = new Uri("https://preview.invalid/") };

	private sealed class StaticOrigin : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return Task.FromResult(request.RequestUri!.AbsolutePath switch
			{
				"/Audio/night.wav" => File("audio/wav", [1]),
				"/Audio/wolf-howl.mp3" => File("audio/mpeg", [2]),
				"/Audio/bear-growl.mp3" => File("audio/mpeg", [3]),
				"/Audio/empty.wav" => File("audio/wav", []),
				"/Audio/fallback.mp3" => File("text/html", [4]),
				_ => new HttpResponseMessage(HttpStatusCode.NotFound)
			});
		}

		private static HttpResponseMessage File(string type, byte[] bytes) =>
			new(HttpStatusCode.OK)
			{
				Content = new ByteArrayContent(bytes)
				{
					Headers = { ContentType = new MediaTypeHeaderValue(type) }
				}
			};
	}
}
