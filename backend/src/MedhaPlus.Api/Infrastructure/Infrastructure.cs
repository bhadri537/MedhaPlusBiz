using System.Security.Claims;
using MedhaPlus.Api.Auth;
using MedhaPlus.Core;
using MedhaPlus.Core.Background;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace MedhaPlus.Api.Infrastructure;

/// <summary>Maps domain exceptions to RFC 7807 problem responses and logs unexpected errors.</summary>
public class ApiExceptionHandler(IProblemDetailsService problems, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var (status, title) = exception switch
        {
            ValidationException => (StatusCodes.Status400BadRequest, "Validation failed"),
            NotFoundException => (StatusCodes.Status404NotFound, "Not found"),
            ConflictException => (StatusCodes.Status409Conflict, "Conflict"),
            BadHttpRequestException b => (b.StatusCode, "Bad request"),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected error")
        };
        if (status == StatusCodes.Status500InternalServerError)
            logger.LogError(exception, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);

        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = status == 500 ? "An unexpected error occurred. See server logs with the trace id." : exception.Message,
            }
        });
    }
}

/// <summary>Records per-caller, per-endpoint API usage for the dashboard.</summary>
public class ApiUsageMiddleware(RequestDelegate next, ApiUsageTracker tracker)
{
    public async Task InvokeAsync(HttpContext context)
    {
        await next(context);
        if (!context.Request.Path.StartsWithSegments("/api") || context.User.Identity?.IsAuthenticated != true) return;
        var endpoint = context.GetEndpoint() as RouteEndpoint;
        var route = $"{context.Request.Method} /{endpoint?.RoutePattern.RawText ?? context.Request.Path.Value}";
        var keyId = context.User.FindFirstValue("api_key_id");
        var caller = keyId is not null ? $"key:{keyId}" : $"user:{context.User.Actor()}";
        tracker.Record(caller, route, keyId is null ? null : Guid.Parse(keyId));
    }
}
