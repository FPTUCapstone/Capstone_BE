namespace TripMate.Domain.Enums;

/// <summary>There is no Pending: a released trip stays Processing with an expired lease.</summary>
public enum TripStatus
{
    Processing = 1,
    Completed = 2,
    Failed = 3,
}