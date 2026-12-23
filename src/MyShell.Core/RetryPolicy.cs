namespace MyShell.Core;

/// <summary>
/// 自动重连的节奏：每次失败后等待的时间按指数增长，最长不超过 <see cref="MaxDelay"/>，并带一点随机抖动，
/// 免得很多客户端在服务器恢复的同一瞬间一起冲上去。
/// </summary>
public sealed record RetryPolicy
{
    public RetryPolicy(int maxAttempts = 5, TimeSpan? initialDelay = null, TimeSpan? maxDelay = null)
    {
        MaxAttempts = maxAttempts;
        InitialDelay = initialDelay ?? TimeSpan.FromSeconds(2);
        MaxDelay = maxDelay ?? TimeSpan.FromSeconds(60);
    }

    /// <summary>最多尝试几次（含第一次）。小于 1 表示一直重试。</summary>
    public int MaxAttempts { get; }

    /// <summary>第一次重连前等待的时间。</summary>
    public TimeSpan InitialDelay { get; }

    /// <summary>等待时间的上限。</summary>
    public TimeSpan MaxDelay { get; }

    /// <summary>是否还应该重试：<paramref name="attempt"/> 是已经失败的次数（从 0 起）。</summary>
    public bool ShouldRetry(int attempt) => MaxAttempts < 1 || attempt + 1 < MaxAttempts;

    /// <summary>失败 <paramref name="attempt"/> 次之后（从 0 起）等待多久。</summary>
    public TimeSpan Delay(int attempt, Random? random = null)
    {
        double seconds = InitialDelay.TotalSeconds * Math.Pow(2, Math.Min(attempt, 30));
        seconds = Math.Min(seconds, MaxDelay.TotalSeconds);
        // 抖动：在 80% 到 120% 之间
        double jitter = (random ?? Random.Shared).NextDouble() * 0.4 + 0.8;
        return TimeSpan.FromSeconds(seconds * jitter);
    }
}
