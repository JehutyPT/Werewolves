using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace Werewolves.Client.Web.Screening;

[SupportedOSPlatform("browser")]
public static partial class ScreeningWorker
{
	[JSExport]
	public static string Evaluate(string request) => ScreeningProtocol.Evaluate(request);
}
