using MyAiAssistant.Services.AgentControl;

namespace MyAiAssistant.Services.FairyCode;

/// <summary>A coding task that was dispatched from the chat and is still owned by that conversation.</summary>
public sealed record ActiveCodingTask(
    string TaskId,
    string Title,
    string Prompt,
    string Workspace,
    string Engine,
    DateTimeOffset StartedAt,
    FairyCodeSession Session);

/// <summary>
/// The bridge between chat-dispatched Fairy Code tasks and the conversation that started them
/// (DESIGN decisions Q15/Q16/Q28).
///
/// It owns three facts the chat needs:
///   * which tasks are still running, so the next user message can ask where it belongs (Q15);
///   * how to send that message into the running session (same engine process, same context);
///   * when a task reaches a terminal state, one structured outcome (changed files, final text,
///     error) for the handoff block in the conversation (Q16) — instead of only a notification.
///
/// Completion is observed on <see cref="AgentControlCenter.Changed"/>, the same event stream the
/// control centre and notification bridge read. Nothing here polls the engine and nothing here
/// touches UI; the view model marshals to its own dispatcher.
/// </summary>
public sealed class FairyCodeChatTasks : IDisposable
{
    private readonly AgentControlCenter _center;
    private readonly Func<FairyCodeSession, string, Task>? _sendPrompt;
    private readonly object _sync = new();
    private readonly Dictionary<string, TrackedTask> _active = new(StringComparer.Ordinal);
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private long _sequence;
    private bool _disposed;

    private sealed record TrackedTask(ActiveCodingTask Task, long Sequence);

    /// <param name="sendPrompt">
    /// Test seam for the follow-up send; the shipped app passes null and calls
    /// <see cref="FairyCodeSession.SendFollowUpAsync"/> (a steered prompt while the task runs).
    /// </param>
    public FairyCodeChatTasks(AgentControlCenter center, Func<FairyCodeSession, string, Task>? sendPrompt = null)
    {
        _center = center ?? throw new ArgumentNullException(nameof(center));
        _sendPrompt = sendPrompt;
        _center.Changed += OnCenterChanged;
    }

    /// <summary>Raised once per tracked task when it reaches Completed, Failed or Cancelled.</summary>
    public event Action<CodingTaskOutcome>? Completed;

    /// <summary>Tasks dispatched from chat that are not terminal yet, newest first.</summary>
    public IReadOnlyList<ActiveCodingTask> Running()
    {
        TrackedTask[] snapshot;
        lock (_sync) snapshot = _active.Values.ToArray();
        return snapshot
            .OrderByDescending(item => item.Sequence)
            .Select(item => item.Task)
            .Where(item => !item.Session.Handle.Snapshot().IsTerminal)
            .ToArray();
    }

    /// <summary>The task a follow-up message would be routed to: the most recently dispatched still-running one.</summary>
    public ActiveCodingTask? LatestRunning() => Running().FirstOrDefault();

    /// <summary>True for any task ever dispatched from chat, including finished ones (used to suppress duplicate notices).</summary>
    public bool IsChatTask(string? taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId)) return false;
        lock (_sync) return _known.Contains(taskId);
    }

    /// <summary>Starts tracking a task that was just dispatched by <c>fairy_code</c>.</summary>
    public void Track(string taskId, FairyCodeSession session, string prompt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        ArgumentNullException.ThrowIfNull(session);

        var tracked = new TrackedTask(
            new ActiveCodingTask(
                taskId,
                session.Title,
                prompt ?? string.Empty,
                session.Workspace,
                session.Engine,
                session.StartedAt,
                session),
            ++_sequence);

        bool terminal;
        lock (_sync)
        {
            if (_disposed) return;
            _known.Add(taskId);
            _active[taskId] = tracked;
            terminal = session.Handle.Snapshot().IsTerminal;
        }

        // The engine may finish between "session opened" and "tool returns"; in that case the
        // outcome still has to reach the chat, so settle it now instead of waiting for an event
        // that already happened.
        if (terminal) CompleteTask(taskId, session.Handle.Snapshot().State);
    }

    /// <summary>
    /// Sends a follow-up instruction into the running session. Returns a human-readable reason
    /// when the task has already ended or the engine refuses the write, so the view model can put
    /// the message back in the input instead of dropping it.
    /// </summary>
    public async Task<(bool Ok, string Message)> SendFollowUpAsync(string? taskId, string text)
    {
        text = (text ?? string.Empty).Trim();
        if (text.Length == 0) return (false, "没有要发送的内容");

        ActiveCodingTask? task;
        lock (_sync)
        {
            task = !string.IsNullOrWhiteSpace(taskId) && _active.TryGetValue(taskId, out var tracked)
                ? tracked.Task
                : null;
        }

        if (task is null) return (false, "Fairy Code 任务已经结束");
        if (task.Session.Handle.Snapshot().IsTerminal) return (false, "Fairy Code 任务已经结束");

        try
        {
            // While the task is running the agent is mid-run, so this must be a steer rather
            // than a bare prompt: Pi rejects the latter with "Agent is already processing".
            var send = _sendPrompt ?? ((session, prompt) => session.SendFollowUpAsync(prompt));
            await send(task.Session, text).ConfigureAwait(false);
            return (true, "已送到 Fairy Code");
        }
        catch (Exception ex)
        {
            return (false, $"Fairy Code 没有接收：{ex.Message}");
        }
    }

    private void OnCenterChanged(AgentControlEvent controlEvent)
    {
        if (_disposed) return;
        switch (controlEvent.Type)
        {
            case AgentControlEventType.TaskCompleted:
                if (controlEvent.TaskId is not null) CompleteTask(controlEvent.TaskId, AgentTaskState.Completed);
                break;
            case AgentControlEventType.TaskFailed:
                if (controlEvent.TaskId is not null) CompleteTask(controlEvent.TaskId, AgentTaskState.Failed);
                break;
            case AgentControlEventType.TaskCancelled:
                if (controlEvent.TaskId is not null) CompleteTask(controlEvent.TaskId, AgentTaskState.Cancelled);
                break;
        }
    }

    private void CompleteTask(string taskId, AgentTaskState fallbackState)
    {
        TrackedTask? tracked;
        lock (_sync)
        {
            if (!_active.Remove(taskId, out tracked)) return;
        }

        var session = tracked.Task.Session;
        var snapshot = session.Handle.Snapshot();
        var state = snapshot.State is AgentTaskState.Completed or AgentTaskState.Failed or AgentTaskState.Cancelled
            ? snapshot.State
            : fallbackState;

        var files = session.ChangedFiles
            .Select(path => CodingTaskOutcome.DisplayPath(path, session.Workspace))
            .Where(path => path.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var summary = session.FinalText;
        if (string.IsNullOrWhiteSpace(summary)) summary = session.Transcript;
        summary = TrimSummary(summary, 2000);
        var error = snapshot.Error ?? session.LastError;

        var outcome = new CodingTaskOutcome(
            taskId,
            tracked.Task.Title,
            tracked.Task.Prompt,
            tracked.Task.Workspace,
            tracked.Task.Engine,
            state,
            files,
            summary,
            string.IsNullOrWhiteSpace(error) ? null : error.Trim(),
            tracked.Task.StartedAt,
            DateTimeOffset.UtcNow);

        try
        {
            Completed?.Invoke(outcome);
        }
        catch (Exception ex)
        {
            // A bad handoff listener must never take down the control-centre event stream.
            System.Diagnostics.Debug.WriteLine($"Fairy Code handoff listener failed: {ex.Message}");
        }
    }

    private static string TrimSummary(string value, int max)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length <= max) return trimmed;
        return trimmed[..max].TrimEnd() + "…";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _center.Changed -= OnCenterChanged;
        lock (_sync)
        {
            _active.Clear();
            _known.Clear();
        }
    }
}
