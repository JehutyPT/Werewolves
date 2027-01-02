import { dotnet } from "./_framework/dotnet.js";

// Use the app's published runtime and assemblies, without running Blazor Main.
self.onmessage = async ({ data }) => {
    try {
        const runtime = await dotnet.create();
        const api = await runtime.getAssemblyExports(runtime.getConfig().mainAssemblyName);
        self.postMessage(api.Werewolves.Client.Web.Screening.ScreeningWorker.Evaluate(data));
    } catch {
        self.postMessage(null);
    }
};
