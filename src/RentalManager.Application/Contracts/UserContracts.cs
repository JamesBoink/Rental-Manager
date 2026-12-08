namespace RentalManager.Application.Contracts;

public sealed record UserDto(
    int Id,
    string Email,
    string DisplayName,
    string Role,
    bool IsActive,
    DateTime CreatedAt);

public sealed record CreateUserRequest(
    string Email,
    string DisplayName,
    string Password,
    string Role);

public sealed record ChangeRoleRequest(string Role);
