using Microsoft.AspNetCore.Components;

namespace Werewolves.Client.Components.Pages;

[EventHandler("onrosterdrop", typeof(RosterDropEventArgs))]
public static class EventHandlers { }

public sealed class RosterDropEventArgs : EventArgs
{
	public Guid[] Order { get; set; } = [];
	public int From { get; set; }
	public int To { get; set; }
}
