namespace RentalManager.Infrastructure.Services;

/// <summary>
/// The most units booked at one moment for one item, from its booked periods. Periods are
/// half-open, so units returned at the same instant another rental starts are free for it:
/// at equal times the ends come before the starts. A period with no end (units still out
/// past their end date, decision Q6) counts until the end of the sweep. With
/// <c>notBefore</c>, only the busiest moment from then on is measured.
/// </summary>
internal static class BookingPeak
{
    public static int Of(
        IEnumerable<(DateTime From, DateTime? To, int Quantity)> periods, DateTime? notBefore = null)
    {
        var events = periods
            .Where(x => notBefore is null || x.To is null || x.To > notBefore)
            .SelectMany(x =>
            {
                var start = notBefore is { } floor && x.From < floor ? floor : x.From;

                return x.To is { } end
                    ? new[] { (At: start, Delta: x.Quantity), (At: end, Delta: -x.Quantity) }
                    : new[] { (At: start, Delta: x.Quantity) };
            })
            .OrderBy(x => x.At)
            .ThenBy(x => x.Delta);

        var booked = 0;
        var peak = 0;

        foreach (var change in events)
        {
            booked += change.Delta;
            peak = Math.Max(peak, booked);
        }

        return peak;
    }
}
