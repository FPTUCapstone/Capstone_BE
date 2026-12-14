namespace TripMate.Application.Features.Trips.Common;

/// <summary>Multi-day trips (UC-10). Off by default: creating one answers 404 until the flag is turned on.</summary>
public sealed class TripOptions
{
    public const string SectionName = "Trips";

    public bool Enabled { get; set; }
}