using Microsoft.AspNetCore.Diagnostics;
using Npgsql;

internal sealed class ApiFailures(ILogger<ApiFailures> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not NpgsqlException { IsTransient: true }
            && exception.InnerException is not NpgsqlException { IsTransient: true })
            return false;

        log.LogWarning("Transient PostgreSQL failure ({ErrorType}).", exception.GetType().Name);
        context.Response.Headers.RetryAfter = "3";
        context.Response.Headers.CacheControl = "no-store";
        await Results.Problem("The database is temporarily unavailable. Retry with the same operation ID.",
            statusCode: 503).ExecuteAsync(context);
        return true;
    }
}
