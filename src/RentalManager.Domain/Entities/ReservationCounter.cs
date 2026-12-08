namespace RentalManager.Domain.Entities;

/// <summary>
/// The last reservation number handed out in one year, so references continue from it
/// (R-2026-0001, R-2026-0002, ...) instead of being worked out from existing references.
/// </summary>
public class ReservationCounter
{
    private ReservationCounter()
    {
    }

    public ReservationCounter(int year)
    {
        Year = year;
    }

    public int Year { get; private set; }

    public int LastNumber { get; private set; }

    public int Next() => ++LastNumber;
}
