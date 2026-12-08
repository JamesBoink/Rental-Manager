using Microsoft.EntityFrameworkCore;
using RentalManager.Application.Common;
using RentalManager.Application.Contracts;
using RentalManager.Application.Interfaces;
using RentalManager.Domain.Common;
using RentalManager.Domain.Entities;
using RentalManager.Infrastructure.Persistence;

namespace RentalManager.Infrastructure.Services;

public sealed class UserService(RentalDbContext db, IPasswordHasher hasher) : IUserService
{
    private const string LastAdminMessage = "At least one active admin is required.";

    public async Task<PagedResult<UserDto>> GetUsersAsync(
        int page, int pageSize, CancellationToken cancellationToken = default)
    {
        page = page < 1 ? 1 : page;
        pageSize = pageSize switch
        {
            < 1 => 20,
            > 100 => 100,
            _ => pageSize
        };

        var total = await db.Users.CountAsync(cancellationToken);

        var items = await db.Users
            .OrderBy(x => x.Email)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new UserDto(
                x.Id,
                x.Email,
                x.DisplayName,
                x.Role.ToString(),
                x.IsActive,
                x.CreatedAt))
            .ToListAsync(cancellationToken);

        return new PagedResult<UserDto>(items, page, pageSize, total);
    }

    public async Task<UserDto> CreateUserAsync(
        CreateUserRequest request, CancellationToken cancellationToken = default)
    {
        var email = request.Email.Trim().ToLowerInvariant();

        if (await db.Users.AnyAsync(x => x.Email == email, cancellationToken))
        {
            throw new ConflictException($"A user with email '{email}' already exists.");
        }

        var role = ParseRole(request.Role);

        var user = new User(email, hasher.Hash(request.Password), request.DisplayName, role);

        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);

        return Map(user);
    }

    public async Task<UserDto?> ChangeRoleAsync(
        int userId, ChangeRoleRequest request, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == userId, cancellationToken);

        if (user is null)
        {
            return null;
        }

        var role = ParseRole(request.Role);

        // On a real database the user read above may be out of date (another request may have
        // just made it an admin), so every role change decides under the admin lock.
        if (db.Database.IsRelational())
        {
            return await ChangeUnderAdminLockAsync(user, anotherActiveAdmin =>
            {
                if (user.IsActive && user.Role == UserRole.Admin && role != UserRole.Admin &&
                    !anotherActiveAdmin)
                {
                    throw new ConflictException(LastAdminMessage);
                }

                user.ChangeRole(role);

                return Map(user);
            }, cancellationToken);
        }

        if (user.IsActive && user.Role == UserRole.Admin && role != UserRole.Admin)
        {
            await EnsureAnotherActiveAdminAsync(user.Id, cancellationToken);
        }

        user.ChangeRole(role);
        await db.SaveChangesAsync(cancellationToken);

        return Map(user);
    }

    public async Task<bool?> DeactivateUserAsync(
        int userId, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == userId, cancellationToken);

        if (user is null)
        {
            return null;
        }

        // As for role changes, a real database decides every deactivation under the admin lock.
        if (db.Database.IsRelational())
        {
            return await ChangeUnderAdminLockAsync(user, anotherActiveAdmin =>
            {
                if (!user.IsActive)
                {
                    return false;
                }

                if (user.Role == UserRole.Admin && !anotherActiveAdmin)
                {
                    throw new ConflictException(LastAdminMessage);
                }

                user.Deactivate();

                return true;
            }, cancellationToken);
        }

        if (!user.IsActive)
        {
            return false;
        }

        if (user.Role == UserRole.Admin)
        {
            await EnsureAnotherActiveAdminAsync(user.Id, cancellationToken);
        }

        user.Deactivate();
        await db.SaveChangesAsync(cancellationToken);

        return true;
    }

    private async Task EnsureAnotherActiveAdminAsync(int userId, CancellationToken cancellationToken)
    {
        var others = await db.Users.CountAsync(
            x => x.Id != userId && x.IsActive && x.Role == UserRole.Admin,
            cancellationToken);

        if (others == 0)
        {
            throw new ConflictException(LastAdminMessage);
        }
    }

    /// <summary>
    /// Two simultaneous changes that each leave one other active admin would both pass a
    /// plain count, so on a real database the active admin rows are locked first, in
    /// ascending id order, before any plain read in the transaction (under REPEATABLE READ
    /// the first plain read fixes the snapshot). The target, loaded before the lock, is read
    /// again, and <paramref name="apply"/> decides from the locked list whether another
    /// active admin exists, then changes the target; the change is saved and committed
    /// before the locks are released. A lock wait timeout or deadlock becomes a 409, with no
    /// automatic retry (Q7).
    /// </summary>
    private async Task<T> ChangeUnderAdminLockAsync<T>(
        User user, Func<bool, T> apply, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var activeAdminIds = await db.Database
                .SqlQuery<int>($"SELECT Id AS Value FROM users WHERE Role = 'Admin' AND IsActive = 1 ORDER BY Id FOR UPDATE")
                .ToListAsync(cancellationToken);

            await db.Entry(user).ReloadAsync(cancellationToken);

            var result = apply(activeAdminIds.Any(id => id != user.Id));

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return result;
        }
        catch (Exception exception) when (MySqlLockErrors.IsLockConflict(exception))
        {
            throw new ConflictException("Another change to admin users is in progress; try again.");
        }
    }

    private static UserRole ParseRole(string role)
    {
        if (!Enum.TryParse<UserRole>(role, true, out var parsed) || !Enum.IsDefined(parsed))
        {
            throw new DomainException($"Unknown user role '{role}'.");
        }

        return parsed;
    }

    private static UserDto Map(User user) =>
        new(
            user.Id,
            user.Email,
            user.DisplayName,
            user.Role.ToString(),
            user.IsActive,
            user.CreatedAt);
}
