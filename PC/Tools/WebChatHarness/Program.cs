using MyAiAssistant.Services;
using MyAiAssistant.Services.AgentControl;
using MyAiAssistant.Services.Dashboard;
using MyAiAssistant.Services.FairyCode;
using MyAiAssistant.Services.Messaging;
using MyAiAssistant.Services.Permissions;

namespace WebChatHarness;

/// <summary>
/// Starts a WebChat WebSocket server so a custom client can exercise the protocol against a real
/// model, plus the control-centre dashboard for inspecting the rest of the app while it runs.
/// There is no bundled chat page any more: the dashboard serves the control centre only, and the
/// two servers are independent (no /api/webchat* endpoint connects them).
///
/// This is a manual harness, not a test: the tests cover the protocol and the dashboard headlessly,
/// but "does a real client work against a real model" can only be answered by running one. Keeping
/// it in the repo means that verification does not depend on ad-hoc scaffolding living on someone's
/// desktop.
///
/// Usage:
///   WebChatHarness [webChatPort] [dashboardPort] [ollamaModel]
///   WebChatHarness --check          print what the machine really has, then exit
///
/// Passing an ollama model name points this harness's own config.json (beside its exe, never the
/// app's) at the local daemon, so a session has something that actually answers.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--check") return await CheckAsync();

        var webChatPort = args.Length > 0 ? int.Parse(args[0]) : WebChatEndpoint.DefaultPort;
        var dashboardPort = args.Length > 1 ? int.Parse(args[1]) : 8899;

        if (args.Length > 2 && !string.IsNullOrWhiteSpace(args[2]))
        {
            OllamaService.ConfigureLocalModel(args[2]);
            Console.WriteLine($"pointed this harness's config at ollama:{args[2]}");
        }

        Console.WriteLine($"model: {DescribeModel()}");

        using var webChat = new WebChatEndpoint(new LlmChatResponder(new LlmService()));
        webChat.Start(webChatPort);
        Console.WriteLine($"webchat listening: {webChat.Url}");

        // The dashboard no longer owns or displays WebChat: it is a separate manual surface.
        var dashboard = new WebDashboardService(
            new AgentControlCenter(),
            new OperationAudit(),
            new EmptySettingsStore(),
            port: dashboardPort,
            // Without this the control centre reports "引擎注册表未启用", which is accurate
            // but useless for checking the engine list by hand.
            engines: new CodingEngineRegistry());

        if (!await dashboard.StartAsync())
        {
            Console.WriteLine($"dashboard failed to bind port {dashboardPort}: {dashboard.LastError}");
            return 1;
        }

        Console.WriteLine($"dashboard: {dashboard.Url}");
        Console.WriteLine($"control token: {dashboard.ControlToken}");
        Console.WriteLine("READY — press Ctrl+C to stop");

        var done = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.TrySetResult(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => done.TrySetResult();
        await done.Task;

        dashboard.Stop();
        return 0;
    }

    /// <summary>
    /// Reports what this machine actually has. Written after a round of verification where the
    /// answers kept mattering: is the daemon up, what models exist, can the list be read, and which
    /// model is the app configured to use.
    /// </summary>
    private static async Task<int> CheckAsync()
    {
        var running = await OllamaService.IsOllamaRunningAsync();
        Console.WriteLine($"ollama running: {running}");

        var (models, error) = await OllamaService.TryListLocalModelsAsync();
        Console.WriteLine(error is null
            ? $"ollama models ({models.Count}): {string.Join(", ", models)}"
            : $"ollama list failed: {error}");

        Console.WriteLine($"configured: {DescribeModel()}");
        return error is null ? 0 : 1;
    }

    private static string DescribeModel()
    {
        var config = ConfigManager.Load();
        return $"{config.LLM.Provider} / {config.LLM.Model}";
    }

    private sealed class EmptySettingsStore : ISettingsStore
    {
        private static readonly EndpointSettings Blank = new("", "", "", null, false);

        public SettingsSnapshot Read() => new(Blank, Blank, Blank, Blank, Blank, "", "", "");

        public void Update(SettingsUpdate update)
        {
        }
    }
}
