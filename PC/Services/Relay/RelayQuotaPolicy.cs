namespace MyAiAssistant.Services.Relay;

/// <summary>Why a limit applies, so the UI can say where the number came from.</summary>
public enum QuotaSource
{
    /// <summary>Built-in defaults. Nothing was measured, so they are not presented as a measured limit.</summary>
    BuiltInDefault = 0,

    /// <summary>The user entered their own limits after checking their link or their disk.</summary>
    UserConfigured
}

/// <summary>
/// Size limits for one send/receive (LocalSend over the LAN, or a paired-device transfer).
///
/// This type does not describe a hosted relay. The project has no large-file relay: files move
/// between the user's own devices over the local network or over an encrypted direct transfer, so
/// the only limits that exist are the ones this machine enforces on itself before a byte is sent.
/// </summary>
public sealed record RelayQuota(long SingleFileLimitBytes, long ShareTotalLimitBytes, QuotaSource Source)
{
    /// <summary>
    /// Defaults chosen so a single send cannot fill a typical disk share and so a phone's storage
    /// is never drained by one tap. They are ours, not a provider's tier: the description says so.
    /// </summary>
    public static RelayQuota FreeTier { get; } =
        new(2L * 1024 * 1024 * 1024, 5L * 1024 * 1024 * 1024, QuotaSource.BuiltInDefault);

    public string Describe() => Source == QuotaSource.BuiltInDefault
        ? "仙灵内置上限（本地直传，未经服务器中转）"
        : "按你填写的上限";
}

public sealed record RelayQuotaDecision(bool Allowed, string Reason, RelayQuota Quota)
{
    public static RelayQuotaDecision Refuse(string reason, RelayQuota quota) => new(false, reason, quota);
    public static RelayQuotaDecision Permit(string reason, RelayQuota quota) => new(true, reason, quota);
}

/// <summary>
/// Decides whether a send may start under the configured limits.
///
/// It answers before the transfer begins, not halfway through: reaching a limit must be a clear
/// refusal up front, never a transfer that dies at 80% with half the files already on the other
/// device.
/// </summary>
public sealed class RelayQuotaPolicy
{
    private readonly RelayQuota _quota;

    public RelayQuotaPolicy(RelayQuota? quota = null)
    {
        _quota = quota ?? RelayQuota.FreeTier;
    }

    public RelayQuota Quota => _quota;

    /// <summary>
    /// Checks one planned send. <paramref name="usedBytes"/> is what this session already moved,
    /// so a user who has filled the allowance is told so before sending again.
    /// </summary>
    public RelayQuotaDecision Evaluate(IReadOnlyList<long> fileSizes, long usedBytes = 0, long storageLimitBytes = 0)
    {
        ArgumentNullException.ThrowIfNull(fileSizes);

        if (fileSizes.Count == 0)
            return RelayQuotaDecision.Refuse("没有要发送的文件", _quota);

        if (fileSizes.Any(size => size < 0))
            return RelayQuotaDecision.Refuse("文件大小无效", _quota);

        var oversize = fileSizes.Where(size => size > _quota.SingleFileLimitBytes).ToArray();
        if (oversize.Length > 0)
        {
            return RelayQuotaDecision.Refuse(
                $"有 {oversize.Length} 个文件超过单文件上限 {Human(_quota.SingleFileLimitBytes)}" +
                $"（最大的一个 {Human(oversize.Max())}）", _quota);
        }

        var total = fileSizes.Sum();
        if (total > _quota.ShareTotalLimitBytes)
        {
            return RelayQuotaDecision.Refuse(
                $"本次合计 {Human(total)} 超过单次上限 {Human(_quota.ShareTotalLimitBytes)}", _quota);
        }

        if (storageLimitBytes > 0 && usedBytes + total > storageLimitBytes)
        {
            return RelayQuotaDecision.Refuse(
                $"本次已传 {Human(usedBytes)}，再传 {Human(total)} 会超过剩余的 " +
                $"{Human(Math.Max(0, storageLimitBytes - usedBytes))}", _quota);
        }

        return RelayQuotaDecision.Permit(
            $"在上限内：单文件与合计都未超过 {Human(_quota.ShareTotalLimitBytes)}", _quota);
    }

    public static string Human(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.#} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
    }
}
