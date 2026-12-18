namespace TripMate.Domain.Enums;

public enum EmergencyTourReason
{
    WeatherEmergency,
    AuthorityDirective,
    DestinationUnavailable,
    TransportFailure,
    SafetyIncident,
    Other,

    /// <summary>
    /// The departure did not reach its minimum number of participants. Only valid for a
    /// cancellation before departure; Travelers are refunded 100% (BR-136).
    /// </summary>
    NotEnoughParticipants,
}