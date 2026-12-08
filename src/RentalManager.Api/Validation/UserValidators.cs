using FluentValidation;
using RentalManager.Application.Contracts;
using RentalManager.Domain.Entities;

namespace RentalManager.Api.Validation;

public class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(320);
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Password).NotEmpty().MinimumLength(12);
        RuleFor(x => x.Role)
            .NotEmpty()
            .Must(BeAKnownRole)
            .WithMessage("The role must be Staff, Manager or Admin.");
    }

    private static bool BeAKnownRole(string role) =>
        Enum.GetNames<UserRole>().Contains(role, StringComparer.OrdinalIgnoreCase);
}
