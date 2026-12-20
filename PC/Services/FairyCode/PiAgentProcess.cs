using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace MyAiAssistant.Services.FairyCode;

public enum PiEventKind
{
    Text = 0,
    ToolStart,
    Settled,
    Error,
    Response,
    Other
}

public sealed record PiEvent(
    PiEventKind Kind,
    string? Text = null,
    string? ToolName = null,
    string? Detail = null,
    string? RequestId = null);

/// <summary>
/// Parses the engine's JSONL event stream. Kept separate from the process so the mapping is
/// unit-testable without spawning anything.
/// </summary>
public static class PiRpcParser
{
    public static PiEvent Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return new PiEvent(PiEventKind.Other);

        JsonDocument document;
        try { document = JsonDocument.Parse(line); }
        catch (JsonException) { return new PiEvent(PiEventKind.Other); }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new PiEvent(PiEventKind.Other);
            var type = ReadString(root, "type");

            switch (type)
            {
                case "message_update":
                    return ParseMessageUpdate(root);
                case "message_end":
                    return ParseMessageEnd(root);
                case "tool_execution_start":
                    return new PiEvent(PiEventKind.ToolStart, ToolName: ReadString(root, "toolName"));
                case "agent_settled":
                    return new PiEvent(PiEventKind.Settled);
                case "extension_error":
                    return new PiEvent(PiEventKind.Error, Detail: ReadString(root, "error")
                        ?? ReadString(root, "message") ?? "扩展报错");
                case "response":
                    return new PiEvent(PiEventKind.Response,
                        Detail: ReadString(root, "command"),
                        Text: root.TryGetProperty("success", out var success) &&
                              success.ValueKind == JsonValueKind.False
                            ? ReadString(root, "error") ?? "命令失败"
                            : null,
                        RequestId: ReadString(root, "id"));
                default:
                    return new PiEvent(PiEventKind.Other, Detail: type);
            }
        }
    }

    private static PiEvent ParseMessageUpdate(JsonElement root)
    {
        if (!root.TryGetProperty("assistantMessageEvent", out var update) ||
            update.ValueKind != JsonValueKind.Object)
            return new PiEvent(PiEventKind.Other);

        return ReadString(update, "type") switch
        {
            "text_delta" => new PiEvent(PiEventKind.Text, ReadString(update, "delta")),
            "toolcall_start" => new PiEvent(PiEventKind.ToolStart, ToolName: ReadString(update, "toolName")),
            _ => new PiEvent(PiEventKind.Other)
        };
    }

    /// <summary>
    /// A model call that fails (bad key, unknown model, provider error) ends its assistant message
    /// with stopReason "error" and an errorMessage instead of text. The engine then settles as if
    /// the turn finished; without this mapping the task would look "completed with an empty
    /// answer" and the reason would never reach the user.
    /// </summary>
    private static PiEvent ParseMessageEnd(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
            return new PiEvent(PiEventKind.Other);
        if (ReadString(message, "role") != "assistant") return new PiEvent(PiEventKind.Other);

        var stopReason = ReadString(message, "stopReason");
        if (stopReason is not ("error" or "aborted")) return new PiEvent(PiEventKind.Other);

        var error = ReadString(message, "errorMessage");
        return new PiEvent(PiEventKind.Error,
            Detail: string.IsNullOrWhiteSpace(error) ? "模型调用失败" : error);
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

public sealed record PiLaunchOptions(
    string NodePath,
    string CliPath,
    string ExtensionPath,
    string Workspace,
    string TaskId,
    string BridgeUrl,
    string BridgeToken,
    PiModelBinding Model,
    IReadOnlyList<string>? UserExtensions = null);

/// <summary>
/// One engine process in RPC mode. The process never runs a shell, arguments are passed as a
/// list, and the model key travels through the environment only.
/// </summary>
public sealed class PiAgentProcess : IDisposable
{
    private readonly Process _process;
    private readonly Action<PiEvent> _onEvent;
    private readonly Action<string>? _onStderr;
    private readonly object _writeLock = new();
    private readonly object _pendingLock = new();
    private readonly object _stderrLock = new();
    private readonly Dictionary<string, TaskCompletionSource<string?>> _pending = new(StringComparer.Ordinal);
    private readonly StringBuilder _stderrTail = new();
    private long _requestSequence;
    private bool _disposed;
    private bool _exitReported;

    private PiAgentProcess(Process process, Action<PiEvent> onEvent, Action<string>? onStderr)
    {
        _process = process;
        _onEvent = onEvent;
        _onStderr = onStderr;
    }

    /// <summary>The tail of the engine's stderr. Startup diagnostics (extension load failures,
    /// model errors) live here; the log callback only sees the lines when someone is listening.</summary>
    public string StderrText
    {
        get { lock (_stderrLock) return _stderrTail.ToString(); }
    }

    /// <summary>
    /// The exact argv for the engine process. Kept pure so the approval-extension wiring and the
    /// extension allow-list can be checked without launching node.
    ///
    /// <c>--no-extensions</c> disables Pi's own discovery; the approval extension and the entries
    /// chosen by <see cref="PiExtensionCatalog"/> are passed explicitly with <c>-e</c>. The users'
    /// global extensions are still loaded, but discovery is not left to Pi: a conflicting or
    /// broken extension can then be skipped and retried instead of stopping the engine before it
    /// ever reaches this app's approval gate. The engine always starts with exactly the
    /// extensions in this list.
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(PiLaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var arguments = new List<string>
        {
            options.CliPath,
            "--mode", "rpc",
            // No session transcript: it would store file contents and conversation on disk.
            "--no-session",
            "--no-extensions",
            "-e", options.ExtensionPath
        };
        if (options.UserExtensions is not null)
        {
            foreach (var extension in options.UserExtensions)
            {
                if (string.IsNullOrWhiteSpace(extension)) continue;
                arguments.Add("-e");
                arguments.Add(extension);
            }
        }
        if (!string.IsNullOrWhiteSpace(options.Model.ProviderArgument))
        {
            arguments.Add("--provider");
            arguments.Add(options.Model.ProviderArgument!);
        }
        if (!string.IsNullOrWhiteSpace(options.Model.ModelArgument))
        {
            arguments.Add("--model");
            arguments.Add(options.Model.ModelArgument!);
        }
        return arguments;
    }

    public static PiAgentProcess Start(PiLaunchOptions options, Action<PiEvent> onEvent, Action<string>? onStderr = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onEvent);

        var startInfo = new ProcessStartInfo
        {
            FileName = options.NodePath,
            WorkingDirectory = options.Workspace,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in BuildArguments(options))
            startInfo.ArgumentList.Add(argument);

        foreach (var pair in options.Model.Environment)
            startInfo.Environment[pair.Key] = pair.Value;

        startInfo.Environment["FAIRY_BRIDGE_URL"] = options.BridgeUrl;
        startInfo.Environment["FAIRY_BRIDGE_TOKEN"] = options.BridgeToken;
        startInfo.Environment["FAIRY_TASK_ID"] = options.TaskId;

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
            throw new InvalidOperationException("无法启动 Pi Agent 进程");

        var instance = new PiAgentProcess(process, onEvent, onStderr);
        process.Exited += (_, _) => instance.OnProcessExited();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            try
            {
                var piEvent = PiRpcParser.Parse(e.Data);
                // A response to a prompt carries the id we sent; hand the verdict to the caller
                // that is waiting in SendPromptAsync before anyone else sees the event.
                if (piEvent.Kind == PiEventKind.Response && piEvent.RequestId is not null)
                    instance.CompletePending(piEvent.RequestId, piEvent.Text);
                instance._onEvent(piEvent);
            }
            catch (Exception) { /* a malformed event line must not stop the session */ }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            instance.AppendStderr(e.Data);
            instance._onStderr?.Invoke(e.Data);
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return instance;
    }

    private void AppendStderr(string line)
    {
        lock (_stderrLock)
        {
            if (_stderrTail.Length > 16_384) _stderrTail.Remove(0, _stderrTail.Length - 12_000);
            _stderrTail.Append(line).Append('\n');
        }
    }

    private void OnProcessExited()
    {
        lock (_pendingLock)
        {
            if (_exitReported) return;
            _exitReported = true;
            string? code;
            try { code = _process.HasExited ? _process.ExitCode.ToString() : null; }
            catch (InvalidOperationException) { code = null; }
            foreach (var pending in _pending.Values)
                pending.TrySetResult($"引擎进程已退出（退出码 {code ?? "未知"}）");
        }
    }

    public bool HasExited
    {
        get { try { return _process.HasExited; } catch (InvalidOperationException) { return true; } }
    }

    public int? ExitCode
    {
        get { try { return _process.HasExited ? _process.ExitCode : null; } catch (InvalidOperationException) { return null; } }
    }

    /// <summary>
    /// Proves the engine started at all before the caller reports "session ready". Pi enters RPC
    /// mode only after every extension has loaded, so a <c>get_state</c> response means the
    /// extension set passed startup; an extension conflict or load failure makes the process exit
    /// first and is reported here with its stderr.
    /// </summary>
    public async Task<(bool Ready, string? Error)> WaitForReadyAsync(
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var id = "ready-" + Interlocked.Increment(ref _requestSequence);
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pendingLock)
        {
            _pending[id] = pending;
            // The process may have exited between Start() and this request; the Exited handler
            // only sees requests that were already pending.
            if (HasExited) pending.TrySetResult($"引擎进程已退出（退出码 {ExitCode?.ToString() ?? "未知"}）");
        }
        try
        {
            await WriteAsync(JsonSerializer.Serialize(new { id, type = "get_state" })).ConfigureAwait(false);

            string? error;
            try
            {
                error = await pending.Task
                    .WaitAsync(timeout ?? TimeSpan.FromSeconds(30), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return (false, "引擎未在限定时间内就绪");
            }

            if (error is null) return (true, null);

            // Give the async stderr pump a moment to flush the diagnostics that explain the exit.
            try { _process.WaitForExit(1_500); } catch (Exception) { /* already gone */ }
            var detail = PiExtensionFailureParser.FirstMeaningfulErrorLine(StderrText);
            return (false, detail ?? error);
        }
        catch (InvalidOperationException ex)
        {
            try { _process.WaitForExit(1_500); } catch (Exception) { /* already gone */ }
            var detail = PiExtensionFailureParser.FirstMeaningfulErrorLine(StderrText);
            return (false, detail ?? ex.Message);
        }
        finally
        {
            lock (_pendingLock) _pending.Remove(id);
        }
    }

    /// <summary>
    /// Sends a prompt and waits for Pi's RPC acknowledgement (not for the run to finish).
    /// <paramref name="streamingBehavior"/> must be set when the agent is already running: Pi
    /// rejects a bare prompt mid-run ("Agent is already processing. Specify streamingBehavior
    /// ('steer' or 'followUp')...") and the message would be lost. While the agent is idle the
    /// flag is ignored, so the initial prompt leaves it out and follow-ups pass it.
    ///
    /// The acknowledgement is what makes "engine refused" visible: the old fire-and-forget write
    /// reported success even when Pi answered with an error. A missing ack after ten seconds is
    /// treated as written rather than as a failure, since the engine may simply be busy.
    /// </summary>
    public async Task SendPromptAsync(string message, string? streamingBehavior = null)
    {
        var id = "prompt-" + Interlocked.Increment(ref _requestSequence);
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pendingLock) _pending[id] = pending;
        try
        {
            var line = string.IsNullOrWhiteSpace(streamingBehavior)
                ? JsonSerializer.Serialize(new { id, type = "prompt", message })
                : JsonSerializer.Serialize(new { id, type = "prompt", message, streamingBehavior });
            await WriteAsync(line).ConfigureAwait(false);

            string? error;
            try
            {
                error = await pending.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The write landed and the engine may still be working; do not claim a failure we
                // cannot prove.
                return;
            }

            if (!string.IsNullOrEmpty(error))
                throw new InvalidOperationException(error);
        }
        finally
        {
            lock (_pendingLock) _pending.Remove(id);
        }
    }

    private void CompletePending(string requestId, string? error)
    {
        TaskCompletionSource<string?>? pending;
        lock (_pendingLock) _pending.TryGetValue(requestId, out pending);
        pending?.TrySetResult(error);
    }

    public Task AbortAsync() => WriteAsync("""{"type":"abort"}""");

    /// <summary>
    /// Sends a protocol line verbatim. Used for state probes and for anything the typed
    /// helpers do not cover yet; callers are responsible for valid JSON.
    /// </summary>
    public Task SendCommandAsync(string json) => WriteAsync(json);

    private async Task WriteAsync(string line)
    {
        string? failure = null;
        lock (_writeLock)
        {
            if (_disposed || HasExited) failure = "引擎进程已结束";
            else
            {
                try
                {
                    _process.StandardInput.WriteLine(line);
                    _process.StandardInput.Flush();
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException)
                {
                    failure = $"写入引擎失败：{ex.GetType().Name}";
                }
            }
        }

        if (failure is not null) throw new InvalidOperationException(failure);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_pendingLock)
        {
            foreach (var pending in _pending.Values)
                pending.TrySetResult("引擎进程已结束");
            _pending.Clear();
        }
        try { _process.StandardInput.Close(); } catch (Exception) { }
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5_000);
            }
        }
        catch (Exception) { /* already gone */ }
        _process.Dispose();
    }
}
