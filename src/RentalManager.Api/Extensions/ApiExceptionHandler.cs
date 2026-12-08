using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RentalManager.Application.Common;
using RentalManager.Domain.Common;
using RentalManager.Infrastructure.Persistence;

namespace RentalManager.Api.Extensions;

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext context,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var status = exception switch
        {
            DomainException => StatusCodes.Status400BadRequest,
            ConflictException => StatusCodes.Status409Conflict,
            NotFoundException => StatusCodes.Status404NotFound,
            DbUpdateException
            {
                InnerException: MySqlConnector.MySqlException
                {
                    ErrorCode: MySqlConnector.MySqlErrorCode.DuplicateKeyEntry
                }
            } => StatusCodes.Status409Conflict,
            // A lock wait timeout or deadlock on a path that does not map it itself (for
            // example a rename while a confirm holds the row): rolled back, safe to retry.
            _ when MySqlLockErrors.IsLockConflict(exception) => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };

        var title = exception switch
        {
            DbUpdateException
            {
                InnerException: MySqlConnector.MySqlException
                {
                    ErrorCode: MySqlConnector.MySqlErrorCode.DuplicateKeyEntry
                }
            } => "A record with the same unique value already exists.",
            _ when MySqlLockErrors.IsLockConflict(exception) =>
                "The data is being changed by another request; try again.",
            _ => status == StatusCodes.Status500InternalServerError
                ? "An unexpected error occurred."
                : exception.Message
        };

        if (status == StatusCodes.Status500InternalServerError)
        {
            logger.LogError(exception, "Unhandled API exception");
        }

        context.Response.StatusCode = status;

        await context.Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Status = status,
                Title = title,
                Type = $"https://httpstatuses.com/{status}"
            },
            cancellationToken: cancellationToken);

        return true;
    }
}
