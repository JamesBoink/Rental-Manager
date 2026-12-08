using Microsoft.EntityFrameworkCore;
using RentalManager.Application.Common;
using RentalManager.Application.Contracts;
using RentalManager.Application.Interfaces;
using RentalManager.Domain.Common;
using RentalManager.Domain.Entities;
using RentalManager.Infrastructure.Persistence;

namespace RentalManager.Infrastructure.Services;

public sealed class ReservationService(RentalDbContext db) : IReservationService
{
    private const string ReservationBusyMessage =
        "The reservation is being changed by another request; try again.";

    // Confirm and start also lock the reservation's equipment, so either lock can time out.
    private const string ReservationOrEquipmentBusyMessage =
        "The reservation or its equipment is being changed by another request; try again.";

    public async Task<PagedResult<ReservationDto>> GetReservationsAsync(
        int page,
        int pageSize,
        string? status = null,
        int? customerId = null,
        DateTime? from = null,
        DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        page = page < 1 ? 1 : page;
        pageSize = pageSize switch
        {
            < 1 => 20,
            > 100 => 100,
            _ => pageSize
        };

        var query = db.Reservations
            .Include(x => x.Customer)
            .Include(x => x.Lines).ThenInclude(x => x.Equipment)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ReservationStatus>(status, true, out var parsed))
            {
                throw new DomainException($"Unknown reservation status '{status}'.");
            }

            query = query.Where(x => x.Status == parsed);
        }

        if (customerId.HasValue)
        {
            query = query.Where(x => x.CustomerId == customerId.Value);
        }

        if (from.HasValue)
        {
            query = query.Where(x => x.To > from.Value);
        }

        if (to.HasValue)
        {
            query = query.Where(x => x.From < to.Value);
        }

        var total = await query.CountAsync(cancellationToken);

        var reservations = await query
            .OrderByDescending(x => x.From)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<ReservationDto>(
            reservations.Select(Map).ToList(), page, pageSize, total);
    }

    public async Task<ReservationDto?> GetReservationAsync(
        int id, CancellationToken cancellationToken = default)
    {
        var reservation = await LoadReservationAsync(id, cancellationToken);

        return reservation is null ? null : Map(reservation);
    }

    public async Task<ReservationDto> CreateReservationAsync(
        CreateReservationRequest request, CancellationToken cancellationToken = default)
    {
        if (request.To <= request.From)
        {
            throw new DomainException("Reservation end date must be after the start date.");
        }

        var customer = await db.Customers.FindAsync([request.CustomerId], cancellationToken)
            ?? throw new NotFoundException($"Customer {request.CustomerId} does not exist.");

        if (!customer.IsActive)
        {
            throw new ConflictException($"Customer {customer.Id} is inactive.");
        }

        // On a real database the reference comes from this year's counter row, which stays
        // locked until the commit below, so simultaneous creates take numbers one at a time.
        // Anything that fails before the commit rolls the number back with the reservation.
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        var reservation = new Reservation(
            customer,
            await NextReferenceAsync(request.From, cancellationToken),
            request.From,
            request.To);

        reservation.SetNotes(request.Notes);

        foreach (var line in request.Lines)
        {
            var equipment = await db.EquipmentItems.FindAsync([line.EquipmentId], cancellationToken)
                ?? throw new NotFoundException($"Equipment {line.EquipmentId} does not exist.");

            // ReservationLine.EquipmentId is only filled in by EF, so a line that has
            // not been saved yet matches through its Equipment navigation instead.
            var alreadyRequested = reservation.Lines
                .Where(x => x.Equipment.Id == line.EquipmentId &&
                            x.From < line.To && line.From < x.To)
                .Sum(x => x.Quantity);

            await EnsureAvailableAsync(
                line.EquipmentId, line.From, line.To, line.Quantity, alreadyRequested,
                cancellationToken);

            reservation.AddLine(equipment, line.From, line.To, line.Quantity);
        }

        db.Reservations.Add(reservation);
        await db.SaveChangesAsync(cancellationToken);

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return Map(reservation);
    }

    public Task<ReservationDto?> AddLineAsync(
        int id, CreateReservationLineRequest request, CancellationToken cancellationToken = default) =>
        // Add-line locks only the reservation, not the equipment: a confirm of this draft
        // waits for the line to be saved and then re-checks every line under its own locks.
        ChangeUnderReservationLockAsync(id, ReservationBusyMessage, async () =>
        {
            var reservation = await LoadReservationAsync(id, cancellationToken);
            if (reservation is null)
            {
                return null;
            }

            var equipment = await db.EquipmentItems.FindAsync([request.EquipmentId], cancellationToken)
                ?? throw new NotFoundException($"Equipment {request.EquipmentId} does not exist.");

            var alreadyRequested = reservation.Lines
                .Where(x => x.Equipment.Id == request.EquipmentId &&
                            x.From < request.To && request.From < x.To)
                .Sum(x => x.Quantity);

            await EnsureAvailableAsync(
                request.EquipmentId, request.From, request.To, request.Quantity, alreadyRequested,
                cancellationToken);

            reservation.AddLine(equipment, request.From, request.To, request.Quantity);
            await db.SaveChangesAsync(cancellationToken);

            return Map(reservation);
        }, cancellationToken);

    public Task<ReservationDto?> ConfirmAsync(int id, CancellationToken cancellationToken = default) =>
        // Two confirms for the last unit both pass the stock check unless they run one after
        // the other, so on a real database this reservation's lines and their equipment rows
        // are locked too, and only then is anything read. The in-memory provider used by the
        // fast tests has no transactions, so it skips the locks.
        ChangeUnderReservationLockAsync(
            id,
            ReservationOrEquipmentBusyMessage,
            async () =>
            {
                if (db.Database.IsRelational())
                {
                    await LockLinesAndEquipmentAsync(id, cancellationToken);
                }

                var reservation = await LoadReservationAsync(id, cancellationToken);
                if (reservation is null)
                {
                    return null;
                }

                // A draft is the only status the stock check can judge: once the reservation
                // is confirmed its own lines count as booked, and confirming again must stay
                // the domain's 400 rather than turn into a 409 from the stock check. The same
                // reason keeps the inactive-customer check here: a booking already under way
                // must still be able to move through its later statuses.
                if (reservation.Status == ReservationStatus.Draft)
                {
                    if (!reservation.Customer.IsActive)
                    {
                        throw new ConflictException($"Customer {reservation.CustomerId} is inactive.");
                    }

                    await EnsureReservationAvailableAsync(reservation, cancellationToken);
                }

                reservation.Confirm();
                await db.SaveChangesAsync(cancellationToken);

                return Map(reservation);
            },
            cancellationToken);

    public Task<ReservationDto?> StartAsync(int id, CancellationToken cancellationToken = default) =>
        // Starting can book more (Q11), so on a real database it locks this reservation's
        // lines and equipment like confirm does, before reading anything.
        ChangeUnderReservationLockAsync(id, ReservationOrEquipmentBusyMessage, async () =>
        {
            if (db.Database.IsRelational())
            {
                await LockLinesAndEquipmentAsync(id, cancellationToken);
            }

            var reservation = await LoadReservationAsync(id, cancellationToken);
            if (reservation is null)
            {
                return null;
            }

            if (reservation.Status == ReservationStatus.Confirmed)
            {
                await EnsureLateLinesFitAsync(reservation, cancellationToken);
            }

            reservation.Start();
            await db.SaveChangesAsync(cancellationToken);

            return Map(reservation);
        }, cancellationToken);

    public Task<ReservationDto?> CompleteAsync(int id, CancellationToken cancellationToken = default) =>
        ChangeStatusAsync(id, x => x.Complete(), cancellationToken);

    public Task<ReservationDto?> CancelAsync(int id, CancellationToken cancellationToken = default) =>
        ChangeStatusAsync(id, x => x.Cancel(), cancellationToken);

    public async Task<AvailabilityResultDto> CheckAvailabilityAsync(
        DateTime from, DateTime to, CancellationToken cancellationToken = default)
    {
        if (to <= from)
        {
            throw new DomainException("Reservation end date must be after the start date.");
        }

        // A line still out (Active or Overdue past its end) is booked from its start with no
        // end until the reservation is completed (decision Q6).
        var now = DateTime.UtcNow;

        var booked = await db.ReservationLines
            .Where(x => (x.Reservation.Status == ReservationStatus.Confirmed ||
                         x.Reservation.Status == ReservationStatus.Active ||
                         x.Reservation.Status == ReservationStatus.Overdue) &&
                        x.From < to &&
                        (from < x.To ||
                         ((x.Reservation.Status == ReservationStatus.Active ||
                           x.Reservation.Status == ReservationStatus.Overdue) &&
                          x.To <= now)))
            .GroupBy(x => x.EquipmentId)
            .Select(x => new { EquipmentId = x.Key, Quantity = x.Sum(y => y.Quantity) })
            .ToListAsync(cancellationToken);

        var bookedByEquipment = booked.ToDictionary(x => x.EquipmentId, x => x.Quantity);

        var equipment = await db.EquipmentItems
            .OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name, x.Stock })
            .ToListAsync(cancellationToken);

        var items = equipment
            .Select(x =>
            {
                var booked = bookedByEquipment.GetValueOrDefault(x.Id);
                return new EquipmentAvailabilityDto(x.Id, x.Name, x.Stock, booked, x.Stock - booked);
            })
            .ToList();

        return new AvailabilityResultDto(from, to, items);
    }

    public async Task<int> MarkOverdueAsync(
        DateTime now, CancellationToken cancellationToken = default)
    {
        if (!db.Database.IsRelational())
        {
            var expired = await db.Reservations
                .Where(x => x.Status == ReservationStatus.Active && x.To < now)
                .ToListAsync(cancellationToken);

            return await MarkOverdueAsync(expired, cancellationToken);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            // A locking read that filters on Status would lock the status index entries before
            // the rows, the opposite order to a complete or cancel (row first, then its index
            // entry when the status changes), and the two could deadlock. So the candidates
            // come from a plain read, and each row is then locked by Id, in ascending order,
            // and checked again under its lock: one completed meanwhile is skipped. The plain
            // read only picks candidates; what is marked is decided by the locking reads.
            var candidates = await db.Reservations
                .Where(x => x.Status == ReservationStatus.Active && x.To < now)
                .OrderBy(x => x.Id)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);

            var ids = new List<int>();

            foreach (var candidate in candidates)
            {
                var locked = await db.Database
                    .SqlQuery<int>($"SELECT Id AS Value FROM reservations WHERE Id = {candidate} AND Status = 'Active' AND `To` < {now} FOR UPDATE")
                    .ToListAsync(cancellationToken);

                ids.AddRange(locked);
            }

            var expired = ids.Count == 0
                ? []
                : await db.Reservations
                    .Where(x => ids.Contains(x.Id))
                    .ToListAsync(cancellationToken);

            var marked = await MarkOverdueAsync(expired, cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return marked;
        }
        catch (Exception exception) when (MySqlLockErrors.IsLockConflict(exception))
        {
            throw new ConflictException("Reservations are being changed by another request; try again.");
        }
    }

    private async Task<int> MarkOverdueAsync(
        List<Reservation> expired, CancellationToken cancellationToken)
    {
        foreach (var reservation in expired)
        {
            reservation.MarkOverdue();
        }

        if (expired.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return expired.Count;
    }

    private Task<ReservationDto?> ChangeStatusAsync(
        int id, Action<Reservation> transition, CancellationToken cancellationToken) =>
        ChangeUnderReservationLockAsync(id, ReservationBusyMessage, async () =>
        {
            var reservation = await LoadReservationAsync(id, cancellationToken);
            if (reservation is null)
            {
                return null;
            }

            transition(reservation);
            await db.SaveChangesAsync(cancellationToken);

            return Map(reservation);
        }, cancellationToken);

    // Lock order, the same on every path that changes a reservation, so that those paths do not
    // wait for each other in a cycle: the reservation row first (by Id, never through the status index: a status change
    // locks the row and then its status index entry), then that reservation's lines, then
    // equipment rows in ascending id. Every path takes its locking reads before its first plain
    // read in the transaction: under REPEATABLE READ the first plain read fixes the snapshot, so
    // reading first could miss a change committed by the request that held the lock. The overdue
    // sweep is the one exception: a plain read picks its candidates, and each one is checked
    // again by its locking read. Creating a reservation is outside this order: its line insert
    // takes a shared lock on the equipment row (foreign key check) and can then wait on the gap
    // lock that a confirm or start of the newest reservation holds on its lines, while that
    // confirm or start waits for the equipment row. MySQL breaks such a cycle by rolling one
    // side back, which answers 409 "try again"; nothing is saved half way.

    /// <summary>
    /// Runs one change to one reservation. On a real database it opens a transaction and
    /// locks the reservation row before <paramref name="change"/> reads anything, so changes
    /// to the same reservation run one after the other; a missing row returns null. A lock
    /// wait timeout or deadlock rolls everything back and becomes a 409 with
    /// <paramref name="busyMessage"/>, with no automatic retry (Q7). The in-memory provider
    /// has no transactions or locks, so there the change simply runs.
    /// </summary>
    private async Task<ReservationDto?> ChangeUnderReservationLockAsync(
        int id,
        string busyMessage,
        Func<Task<ReservationDto?>> change,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            return await change();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var locked = await db.Database
                .SqlQuery<int>($"SELECT Id AS Value FROM reservations WHERE Id = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);

            if (locked.Count == 0)
            {
                return null;
            }

            var result = await change();
            await transaction.CommitAsync(cancellationToken);

            return result;
        }
        catch (Exception exception) when (MySqlLockErrors.IsLockConflict(exception))
        {
            throw new ConflictException(busyMessage);
        }
    }

    private async Task<Reservation?> LoadReservationAsync(
        int id, CancellationToken cancellationToken) =>
        await db.Reservations
            .Include(x => x.Customer)
            .Include(x => x.Lines).ThenInclude(x => x.Equipment)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    private async Task LockLinesAndEquipmentAsync(
        int reservationId, CancellationToken cancellationToken)
    {
        // Called with the reservation row already locked, so no line can be added meanwhile;
        // these are locking reads, so they see lines committed before that lock was granted.
        var equipmentIds = await db.Database
            .SqlQuery<int>($"SELECT EquipmentId AS Value FROM reservation_lines WHERE ReservationId = {reservationId} FOR UPDATE")
            .ToListAsync(cancellationToken);

        // Ascending id order: confirms that share equipment take their locks in the same
        // order, so they queue behind each other instead of deadlocking.
        foreach (var id in equipmentIds.Distinct().Order())
        {
            await db.Database
                .SqlQuery<int>($"SELECT Id AS Value FROM equipment_items WHERE Id = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);
        }
    }

    private async Task EnsureReservationAvailableAsync(
        Reservation reservation, CancellationToken cancellationToken)
    {
        // Drafts do not count as booked, so each line is checked on its own and against
        // the other lines of the same draft that overlap it.
        foreach (var line in reservation.Lines)
        {
            var alreadyRequested = reservation.Lines
                .Where(x => x != line &&
                            x.Equipment.Id == line.Equipment.Id &&
                            x.From < line.To && line.From < x.To)
                .Sum(x => x.Quantity);

            await EnsureAvailableAsync(
                line.Equipment.Id, line.From, line.To, line.Quantity, alreadyRequested,
                cancellationToken);
        }
    }

    private async Task EnsureLateLinesFitAsync(
        Reservation reservation, CancellationToken cancellationToken)
    {
        // Confirmed and past its end, a line books nothing; once started it is still out and
        // booked from its start until the reservation is completed (Q6). So a start after the
        // end checks, per item, that the unit is free from now on (Q11): the busiest moment
        // from now on of the other bookings plus this reservation's lines must fit the stock.
        // Only now onward matters: a booking whose period is over clashes with nothing any
        // more, and a confirmed one that was never started books nothing at all (Q6).
        var now = DateTime.UtcNow;

        foreach (var late in reservation.Lines.Where(x => x.To <= now).GroupBy(x => x.Equipment.Id))
        {
            var equipment = late.First().Equipment;

            var others = await db.ReservationLines
                .Where(x => x.EquipmentId == equipment.Id &&
                            x.ReservationId != reservation.Id &&
                            (x.Reservation.Status == ReservationStatus.Confirmed ||
                             x.Reservation.Status == ReservationStatus.Active ||
                             x.Reservation.Status == ReservationStatus.Overdue) &&
                            (x.To > now ||
                             ((x.Reservation.Status == ReservationStatus.Active ||
                               x.Reservation.Status == ReservationStatus.Overdue) &&
                              x.To <= now)))
                .Select(x => new
                {
                    x.From,
                    x.To,
                    x.Quantity,
                    StillOut = (x.Reservation.Status == ReservationStatus.Active ||
                                x.Reservation.Status == ReservationStatus.Overdue) &&
                               x.To <= now
                })
                .ToListAsync(cancellationToken);

            var periods = others
                .Select(x => (x.From, x.StillOut ? (DateTime?)null : x.To, x.Quantity))
                .Concat(reservation.Lines
                    .Where(x => x.Equipment.Id == equipment.Id)
                    .Select(x => (x.From, x.To <= now ? (DateTime?)null : x.To, x.Quantity)));

            if (BookingPeak.Of(periods, now) > equipment.Stock)
            {
                throw new ConflictException(
                    $"{equipment.Name} has no unit free from now until this reservation would be completed, so it can no longer be started; its period has ended.");
            }
        }
    }

    private async Task EnsureAvailableAsync(
        int equipmentId,
        DateTime from,
        DateTime to,
        int quantity,
        int alreadyRequested,
        CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            throw new DomainException("Rental end date must be after the start date.");
        }

        if (quantity < 1)
        {
            throw new DomainException("Quantity must be at least one.");
        }

        var equipment = await db.EquipmentItems.FindAsync([equipmentId], cancellationToken)
            ?? throw new NotFoundException($"Equipment {equipmentId} does not exist.");

        if (equipment.Status == EquipmentStatus.Retired)
        {
            throw new ConflictException($"Equipment {equipmentId} is retired.");
        }

        if (equipment.Status == EquipmentStatus.Maintenance)
        {
            throw new ConflictException($"Equipment {equipmentId} is under maintenance.");
        }

        // A line still out (Active or Overdue past its end) is booked from its start with no
        // end until the reservation is completed (decision Q6).
        var now = DateTime.UtcNow;

        var booked = await db.ReservationLines
            .Where(x => x.EquipmentId == equipmentId &&
                        (x.Reservation.Status == ReservationStatus.Confirmed ||
                         x.Reservation.Status == ReservationStatus.Active ||
                         x.Reservation.Status == ReservationStatus.Overdue) &&
                        x.From < to &&
                        (from < x.To ||
                         ((x.Reservation.Status == ReservationStatus.Active ||
                           x.Reservation.Status == ReservationStatus.Overdue) &&
                          x.To <= now)))
            .SumAsync(x => (int?)x.Quantity, cancellationToken) ?? 0;

        booked += alreadyRequested;

        if (booked + quantity > equipment.Stock)
        {
            throw new ConflictException(
                $"Only {equipment.Stock - booked} unit(s) of {equipment.Name} are available for that period.");
        }
    }

    private async Task<string> NextReferenceAsync(
        DateTime from, CancellationToken cancellationToken)
    {
        var year = from.Year;
        int number;

        if (db.Database.IsRelational())
        {
            // Runs inside the create's transaction: the upsert takes this year's row lock,
            // so a second create waits here until the first commits and then gets the next number.
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO reservation_counters (`Year`, LastNumber) VALUES ({year}, 1) ON DUPLICATE KEY UPDATE LastNumber = LastNumber + 1",
                cancellationToken);

            number = (await db.Database
                .SqlQuery<int>($"SELECT LastNumber AS Value FROM reservation_counters WHERE `Year` = {year} FOR UPDATE")
                .ToListAsync(cancellationToken))
                .Single();
        }
        else
        {
            // The in-memory provider has no SQL; the counter is saved with the reservation.
            var counter = await db.ReservationCounters.FindAsync([year], cancellationToken);
            if (counter is null)
            {
                counter = new ReservationCounter(year);
                db.ReservationCounters.Add(counter);
            }

            number = counter.Next();
        }

        // D4 pads to at least four digits and keeps growing after 9999.
        return $"R-{year}-{number:D4}";
    }

    private static ReservationDto Map(Reservation reservation) =>
        new(
            reservation.Id,
            reservation.Reference,
            reservation.CustomerId,
            reservation.Customer.Name,
            reservation.From,
            reservation.To,
            reservation.Status.ToString(),
            reservation.Notes,
            reservation.TotalAmount,
            reservation.Lines
                .OrderBy(x => x.From)
                .Select(x => new ReservationLineDto(
                    x.Id,
                    x.EquipmentId,
                    x.Equipment.Name,
                    x.From,
                    x.To,
                    x.Quantity,
                    x.Days,
                    x.UnitPrice,
                    x.TotalAmount))
                .ToList());
}
