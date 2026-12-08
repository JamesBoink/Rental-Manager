using RentalManager.Application.Contracts;

namespace RentalManager.Application.Interfaces;

public interface IUserService
{
    Task<PagedResult<UserDto>> GetUsersAsync(
        int page, int pageSize, CancellationToken cancellationToken = default);

    Task<UserDto> CreateUserAsync(
        CreateUserRequest request, CancellationToken cancellationToken = default);

    Task<UserDto?> ChangeRoleAsync(
        int userId, ChangeRoleRequest request, CancellationToken cancellationToken = default);

    Task<bool?> DeactivateUserAsync(int userId, CancellationToken cancellationToken = default);
}
