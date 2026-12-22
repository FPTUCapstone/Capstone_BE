namespace TripMate.Application.Common.Interfaces;

public interface IGenerateRateLimiter
{
    ValueTask<GenerateRateLimitDecision> TryAcquireAsync(
        long userId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gives back a slot taken by <see cref="TryAcquireAsync"/>, so that a request that failed only because its
    /// constraints cannot be met (a 422) uses neither the cooldown nor the quota. Unknown or already released
    /// tokens change nothing. The default does nothing; the real limiters override it.
    /// </summary>
    ValueTask ReleaseAsync(long userId, string permitToken, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;
}

public sealed record GenerateRateLimitDecision(
    bool Allowed,
    string? ErrorCode = null,
    int RetryAfterSeconds = 0,
    string? PermitToken = null);