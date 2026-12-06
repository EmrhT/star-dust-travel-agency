using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using StarDustTravelAgency.Api.Auditing;
using StarDustTravelAgency.Api.Security;
using StarDustTravelAgency.Api.Services.Journeys;

// Exposes manual one-week journey generation through the REST API.
// Journey services share the transaction; AuditContext holds safe details.
namespace StarDustTravelAgency.Api.Controllers;

/// <summary>
/// Handles journey read and generation requests for a Monday-based week.
/// Authentication protects both actions; JourneyOperator protects generation.
/// Journey services provide generation and read-only query operations.
/// </summary>
[Authorize]
[ApiController]
[Route("api/journeys")]
public sealed class JourneysController(
    JourneyGenerationService generationService,
    JourneyQueryService queryService,
    AuditContext auditContext) : ControllerBase
{
    /// <summary>
    /// Returns JourneyQueryService results for one Monday-based week.
    /// </summary>
    [HttpGet]
    [AuditAction("journey.read.week", AuditOperation.Read)]
    [ProducesResponseType<IReadOnlyList<JourneyListItem>>(
        StatusCodes.Status200OK,
        "application/json")]
    [ProducesResponseType<ValidationProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json")]
    [ProducesResponseType(
        typeof(void),
        StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status500InternalServerError,
        "application/problem+json")]
    public async Task<ActionResult<IReadOnlyList<JourneyListItem>>> GetWeek(
        [FromQuery, BindRequired] DateOnly weekStarting,
        CancellationToken cancellationToken)
    {
        if (!ValidateWeekStarting(weekStarting))
        {
            return ValidationProblem(ModelState);
        }

        var journeys = await queryService.GetWeekAsync(
            weekStarting,
            cancellationToken);

        auditContext.Capture(new
        {
            WeekStarting = weekStarting,
            ReturnedRecordCount = journeys.Count,
        });

        return Ok(journeys);
    }

    /// <summary>
    /// Validates the requested Monday and delegates one week of generation.
    /// </summary>
    [Authorize(
        Policy = ApplicationAuthorization.JourneyOperatorPolicy)]
    [HttpPost("generate-week")]
    [AuditAction("journey.generate.week", AuditOperation.Create)]
    [Consumes("application/json")]
    [ProducesResponseType<GenerateJourneyWeekResponse>(
        StatusCodes.Status200OK,
        "application/json")]
    [ProducesResponseType<ValidationProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json")]
    [ProducesResponseType(
        typeof(void),
        StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(
        typeof(void),
        StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status500InternalServerError,
        "application/problem+json")]
    public async Task<ActionResult<GenerateJourneyWeekResponse>> GenerateWeek(
        [FromBody, BindRequired] GenerateJourneyWeekRequest request,
        CancellationToken cancellationToken)
    {
        if (!ValidateWeekStarting(request.WeekStarting))
        {
            return ValidationProblem(ModelState);
        }

        var result = await generationService.GenerateWeekAsync(
            request.WeekStarting,
            cancellationToken);

        auditContext.Capture(new
        {
            request.WeekStarting,
            result.Created,
            result.AlreadyExisted,
        });

        return Ok(new GenerateJourneyWeekResponse(
            request.WeekStarting,
            result.Created,
            result.AlreadyExisted));
    }

    /// <summary>
    /// Adds a shared Monday error for both controller actions.
    /// </summary>
    private bool ValidateWeekStarting(DateOnly weekStarting)
    {
        if (weekStarting.DayOfWeek != DayOfWeek.Monday)
        {
            ModelState.AddModelError(
                "weekStarting",
                "weekStarting must be a Monday.");
        }

        return ModelState.IsValid;
    }
}

/// <summary>
/// Describes the Monday for JourneysController to generate.
/// React serializes this required date as the API request body.
/// </summary>
public sealed record GenerateJourneyWeekRequest
{
    /// <summary>
    /// Supplies the Monday passed to JourneyGenerationService.
    /// </summary>
    public required DateOnly WeekStarting { get; init; }
}

/// <summary>
/// Reports JourneyGenerationService results to the requesting client.
/// ASP.NET Core serializes this record into the endpoint's JSON response.
/// </summary>
public sealed record GenerateJourneyWeekResponse(
    DateOnly WeekStarting,
    int Created,
    int AlreadyExisted);
