using MySqlConnector;

namespace RentalManager.Infrastructure.Persistence;

/// <summary>
/// Recognises the MySQL errors a locked path can end with when another request holds the
/// same rows: a lock wait timeout (1205) or being picked as a deadlock victim (1213). The
/// transaction is rolled back and nothing was saved, so callers turn either into a 409
/// that asks the client to try again (no automatic retry, decision Q7). The API's exception
/// handler uses it too, for the paths that take no lock on purpose.
/// </summary>
public static class MySqlLockErrors
{
    public static bool IsLockConflict(Exception? exception)
    {
        // The error arrives bare from a query, inside DbUpdateException from SaveChanges, or
        // inside the provider's InvalidOperationException for transient errors, so the whole
        // chain is searched.
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is MySqlException
                {
                    ErrorCode: MySqlErrorCode.LockWaitTimeout or MySqlErrorCode.LockDeadlock
                })
            {
                return true;
            }
        }

        return false;
    }
}
