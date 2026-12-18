namespace TripMate.Api.Common;

public static class SchedulingPreviewRateLimiter
{
    public const string PolicyName = "scheduling-preview";
    public const int PermitLimit = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
}