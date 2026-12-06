using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StarDustTravelAgency.Api.Persistence;

// Wraps successful controller operations and audit inserts in one transaction.
// Program registers it globally; services share its ApplicationDbContext.
namespace StarDustTravelAgency.Api.Auditing;

/// <summary>
/// Commits a successful business operation only with its completed audit row.
/// AuditActionAttribute names the action; AuditContext supplies safe details.
/// Exceptions propagate to Program's handler before response serialization.
/// </summary>
public sealed class TransactionalAuditFilter(
    ApplicationDbContext context,
    AuditContext auditContext,
    IOptionsSnapshot<AuditOptions> options,
    ILogger<TransactionalAuditFilter> logger) : IAsyncActionFilter
{
    /// <summary>
    /// Encloses controller execution and AuditEvent persistence in PostgreSQL.
    /// Unsuccessful actions roll back; response execution follows commit.
    /// </summary>
    public async Task OnActionExecutionAsync(
        ActionExecutingContext executing,
        ActionExecutionDelegate next)
    {
        var enabled = options.Value.Enabled;
        var http = executing.HttpContext;
        if (!enabled || http.User.Identity?.IsAuthenticated != true)
        {
            await next();
            return;
        }

        var metadata = executing.ActionDescriptor.EndpointMetadata
            .OfType<AuditActionAttribute>()
            .SingleOrDefault()
            ?? throw new InvalidOperationException(
                "Protected action has no audit metadata.");
        var subject = http.User.FindFirstValue("sub");
        var issuer = http.User.FindFirstValue("iss");
        if (string.IsNullOrWhiteSpace(subject)
            || string.IsNullOrWhiteSpace(issuer))
        {
            executing.Result = new ForbidResult();
            return;
        }

        auditContext.Enabled = true;
        var cancellationToken = http.RequestAborted;
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken);

        try
        {
            var executed = await next();
            if (executed.Exception is not null || executed.Canceled)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return;
            }

            if (executed.Result is not IStatusCodeActionResult result)
            {
                throw new InvalidOperationException(
                    "Audited actions must return a status-code result.");
            }

            var statusCode = result.StatusCode ?? http.Response.StatusCode;
            if (statusCode is < 200 or >= 300)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return;
            }

            if (http.Response.HasStarted || auditContext.Details is null)
            {
                throw new InvalidOperationException(
                    "Audited success requires details before response start.");
            }

            context.AuditEvents.Add(new AuditEvent
            {
                OccurredAtUtc = DateTimeOffset.UtcNow,
                UserSubject = subject,
                UserIssuer = issuer,
                Action = metadata.Action,
                Operation = metadata.Operation,
                ResourceId = auditContext.ResourceId,
                TraceId = http.TraceIdentifier,
                Details = auditContext.Details,
            });

            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            // Disposal rolls back any uncommitted service and audit changes.
            logger.LogError(
                exception,
                "Transactional audit boundary failed for {AuditAction}",
                metadata.Action);
            throw;
        }
    }
}
