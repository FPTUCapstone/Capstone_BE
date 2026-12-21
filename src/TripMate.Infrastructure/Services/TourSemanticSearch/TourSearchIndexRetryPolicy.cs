namespace TripMate.Infrastructure.Services.TourSemanticSearch;

internal static class TourSearchIndexRetryPolicy
{
    private static readonly TimeSpan[] Delays =
    [
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1),
    ];

    public static TimeSpan GetDelayForAttempt(int attemptCount)
    {
        if (attemptCount <= 1)
        {
            return Delays[0];
        }

        int index = Math.Min(attemptCount - 1, Delays.Length - 1);
        return Delays[index];
    }
}