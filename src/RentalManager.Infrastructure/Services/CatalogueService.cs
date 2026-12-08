using Microsoft.EntityFrameworkCore;
using RentalManager.Application.Common;
using RentalManager.Application.Contracts;
using RentalManager.Application.Interfaces;
using RentalManager.Domain.Common;
using RentalManager.Domain.Entities;
using RentalManager.Infrastructure.Persistence;

namespace RentalManager.Infrastructure.Services;

public sealed class CatalogueService(RentalDbContext db) : ICatalogueService
{
    public async Task<PagedResult<CategoryDto>> GetCategoriesAsync(
        int page, int pageSize, CancellationToken cancellationToken = default)
    {
        page = NormalizePage(page);
        pageSize = NormalizePageSize(pageSize);

        var total = await db.EquipmentCategories.CountAsync(cancellationToken);

        var items = await db.EquipmentCategories
            .OrderBy(x => x.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new CategoryDto(x.Id, x.Name, x.Description))
            .ToListAsync(cancellationToken);

        return new PagedResult<CategoryDto>(items, page, pageSize, total);
    }

    public async Task<CategoryDto?> GetCategoryAsync(
        int id, CancellationToken cancellationToken = default)
    {
        var category = await db.EquipmentCategories.FindAsync([id], cancellationToken);

        return category is null ? null : Map(category);
    }

    public async Task<CategoryDto> CreateCategoryAsync(
        CreateCategoryRequest request, CancellationToken cancellationToken = default)
    {
        var name = request.Name.Trim();

        if (await db.EquipmentCategories.AnyAsync(
                x => x.Name.ToLower() == name.ToLowerInvariant(), cancellationToken))
        {
            throw new ConflictException($"A category named '{name}' already exists.");
        }

        var category = new EquipmentCategory(name, request.Description);
        db.EquipmentCategories.Add(category);
        await db.SaveChangesAsync(cancellationToken);

        return Map(category);
    }

    public async Task<CategoryDto?> UpdateCategoryAsync(
        int id, UpdateCategoryRequest request, CancellationToken cancellationToken = default)
    {
        var category = await db.EquipmentCategories.FindAsync([id], cancellationToken);
        if (category is null)
        {
            return null;
        }

        var name = request.Name.Trim();

        if (await db.EquipmentCategories.AnyAsync(
                x => x.Name.ToLower() == name.ToLowerInvariant() && x.Id != id, cancellationToken))
        {
            throw new ConflictException($"A category named '{name}' already exists.");
        }

        category.Rename(name, request.Description);
        await db.SaveChangesAsync(cancellationToken);

        return Map(category);
    }

    public async Task<PagedResult<EquipmentDto>> GetEquipmentAsync(
        int page,
        int pageSize,
        int? categoryId = null,
        string? status = null,
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        page = NormalizePage(page);
        pageSize = NormalizePageSize(pageSize);

        var query = db.EquipmentItems.Include(x => x.Category).AsQueryable();

        if (categoryId.HasValue)
        {
            query = query.Where(x => x.CategoryId == categoryId.Value);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<EquipmentStatus>(status, true, out var parsed))
            {
                throw new DomainException($"Unknown equipment status '{status}'.");
            }

            query = query.Where(x => x.Status == parsed);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Name.Contains(term));
        }

        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderBy(x => x.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new EquipmentDto(
                x.Id,
                x.Name,
                x.Description,
                x.CategoryId,
                x.Category.Name,
                x.DailyRate,
                x.Stock,
                x.Status.ToString()))
            .ToListAsync(cancellationToken);

        return new PagedResult<EquipmentDto>(items, page, pageSize, total);
    }

    public async Task<EquipmentDto?> GetEquipmentAsync(
        int id, CancellationToken cancellationToken = default)
    {
        var item = await db.EquipmentItems
            .Include(x => x.Category)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        return item is null ? null : Map(item);
    }

    public async Task<EquipmentDto> CreateEquipmentAsync(
        CreateEquipmentRequest request, CancellationToken cancellationToken = default)
    {
        var category = await db.EquipmentCategories.FindAsync([request.CategoryId], cancellationToken)
            ?? throw new NotFoundException($"Category {request.CategoryId} does not exist.");

        var item = new EquipmentItem(
            category, request.Name, request.DailyRate, request.Description, request.Stock);
        db.EquipmentItems.Add(item);
        await db.SaveChangesAsync(cancellationToken);

        return Map(item);
    }

    public async Task<EquipmentDto?> UpdateEquipmentAsync(
        int id, UpdateEquipmentRequest request, CancellationToken cancellationToken = default)
    {
        var item = await db.EquipmentItems
            .Include(x => x.Category)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (item is null)
        {
            return null;
        }

        // Whether the new stock is lower is only known under the lock: the stock read above
        // may already be out of date, so any request that sets stock takes the lock.
        if (request.Stock.HasValue && db.Database.IsRelational())
        {
            var found = await ChangeUnderEquipmentLockAsync(
                item, () => ApplyUpdateAsync(item, request, cancellationToken), cancellationToken);

            return found ? Map(item) : null;
        }

        await ApplyUpdateAsync(item, request, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return Map(item);
    }

    public async Task<EquipmentDto?> ChangeEquipmentStatusAsync(
        int id, string status, CancellationToken cancellationToken = default)
    {
        if (!Enum.TryParse<EquipmentStatus>(status, true, out var parsed))
        {
            throw new DomainException($"Unknown equipment status '{status}'.");
        }

        var item = await db.EquipmentItems
            .Include(x => x.Category)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (item is null)
        {
            return null;
        }

        if (parsed == EquipmentStatus.Retired && db.Database.IsRelational())
        {
            var found = await ChangeUnderEquipmentLockAsync(
                item, () => ApplyStatusAsync(item, parsed, cancellationToken), cancellationToken);

            return found ? Map(item) : null;
        }

        await ApplyStatusAsync(item, parsed, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return Map(item);
    }

    private async Task ApplyUpdateAsync(
        EquipmentItem item, UpdateEquipmentRequest request, CancellationToken cancellationToken)
    {
        item.Rename(request.Name, request.Description);
        item.ChangeDailyRate(request.DailyRate);

        if (request.Stock.HasValue)
        {
            if (request.Stock.Value < item.Stock)
            {
                await EnsureStockCoversFutureBookingsAsync(
                    item, request.Stock.Value, cancellationToken);
            }

            item.ChangeStock(request.Stock.Value);
        }
    }

    private async Task ApplyStatusAsync(
        EquipmentItem item, EquipmentStatus status, CancellationToken cancellationToken)
    {
        if (status == EquipmentStatus.Retired)
        {
            await EnsureNoFutureBookingsAsync(item, cancellationToken);
        }

        item.ChangeStatus(status);
    }

    /// <summary>
    /// Lowering stock and retiring judge the item's bookings, which a confirm changes while it
    /// holds this item's row lock. So on a real database they take the same lock first, then
    /// read the item and its bookings, change and save, all before the lock is released: a
    /// confirm either committed before the check reads or waits until the change is saved.
    /// Returns false when the item no longer exists.
    /// </summary>
    private async Task<bool> ChangeUnderEquipmentLockAsync(
        EquipmentItem item, Func<Task> change, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            // The lock comes before any plain read in the transaction: under REPEATABLE READ
            // the first plain read fixes the snapshot, so reading first would miss a booking
            // committed by a confirm that held the lock. Only this one row is locked, so the
            // path cannot form a cycle with confirm's ascending-id locks.
            var id = item.Id;
            var locked = await db.Database
                .SqlQuery<int>($"SELECT Id AS Value FROM equipment_items WHERE Id = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);

            if (locked.Count == 0)
            {
                return false;
            }

            // The item was loaded before the lock: read it again, and only then apply the
            // change, so the stock comparison and the check use what is stored now.
            await db.Entry(item).ReloadAsync(cancellationToken);

            // The category was loaded with the item before the lock; read it again too, so
            // the response does not show a name that changed meanwhile.
            await db.Entry(item.Category).ReloadAsync(cancellationToken);

            await change();
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return true;
        }
        catch (Exception exception) when (MySqlLockErrors.IsLockConflict(exception))
        {
            // Rolled back with nothing saved; the caller can try again (no retry here, Q7).
            throw new ConflictException("The equipment is being booked by another request; try again.");
        }
    }

    private async Task EnsureNoFutureBookingsAsync(
        EquipmentItem item, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        // Units on an Active or Overdue reservation are out until it is completed, whatever
        // the line's end date (decision Q6).
        var hasFutureBooking = await db.ReservationLines
            .AnyAsync(
                x => x.EquipmentId == item.Id &&
                     (x.Reservation.Status == ReservationStatus.Active ||
                      x.Reservation.Status == ReservationStatus.Overdue ||
                      (x.Reservation.Status == ReservationStatus.Confirmed && x.To > now)),
                cancellationToken);

        if (hasFutureBooking)
        {
            throw new ConflictException("Equipment with future bookings cannot be retired.");
        }
    }

    private async Task EnsureStockCoversFutureBookingsAsync(
        EquipmentItem item, int newStock, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        // A line still out (Active or Overdue past its end) stays booked until the
        // reservation is completed (decision Q6), so it is loaded too and gets no end event.
        var lines = await db.ReservationLines
            .Where(x => x.EquipmentId == item.Id &&
                        (x.Reservation.Status == ReservationStatus.Confirmed ||
                         x.Reservation.Status == ReservationStatus.Active ||
                         x.Reservation.Status == ReservationStatus.Overdue) &&
                        (x.To > now ||
                         ((x.Reservation.Status == ReservationStatus.Active ||
                           x.Reservation.Status == ReservationStatus.Overdue) &&
                          x.To <= now)))
            .Select(x => new { x.From, x.To, x.Quantity, StillOut = x.To <= now })
            .ToListAsync(cancellationToken);

        var peak = BookingPeak.Of(
            lines.Select(x => (x.From, x.StillOut ? (DateTime?)null : x.To, x.Quantity)));

        if (newStock < peak)
        {
            throw new ConflictException($"{peak} unit(s) are already booked in a future period.");
        }
    }

    private static CategoryDto Map(EquipmentCategory category) =>
        new(category.Id, category.Name, category.Description);

    private static EquipmentDto Map(EquipmentItem item) =>
        new(
            item.Id,
            item.Name,
            item.Description,
            item.CategoryId,
            item.Category.Name,
            item.DailyRate,
            item.Stock,
            item.Status.ToString());

    private static int NormalizePage(int page) => page < 1 ? 1 : page;

    private static int NormalizePageSize(int pageSize) => pageSize switch
    {
        < 1 => 20,
        > 100 => 100,
        _ => pageSize
    };
}
