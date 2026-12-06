using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using StarDustTravelAgency.Api.Auditing;
using StarDustTravelAgency.Api.Domain.Entities;
using StarDustTravelAgency.Api.Services.Bookings;

// Exposes identity-owned Booking creation and queries to authenticated users.
// BookingService and AuditContext share TransactionalAuditFilter's request.
namespace StarDustTravelAgency.Api.Controllers;

/// <summary>
/// Creates and lists Bookings owned by the authenticated Keycloak subject.
/// BookingService applies Journey validation and database ownership filters.
/// </summary>
[Authorize]
[ApiController]
[Route("api/bookings")]
public sealed class BookingsController(
    BookingService bookingService,
    AuditContext auditContext) : ControllerBase
{
    /// <summary>
    /// Returns BookingService rows owned by the validated JWT subject.
    /// </summary>
    [HttpGet("mine")]
    [AuditAction("booking.read.mine", AuditOperation.Read)]
    [ProducesResponseType<IReadOnlyList<BookingListItem>>(
        StatusCodes.Status200OK,
        "application/json")]
    [ProducesResponseType(
        typeof(void),
        StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(
        typeof(void),
        StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status500InternalServerError,
        "application/problem+json")]
    public async Task<ActionResult<IReadOnlyList<BookingListItem>>> GetMine(
        CancellationToken cancellationToken)
    {
        var userSubject = User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(userSubject))
        {
            return Forbid();
        }

        var bookings = await bookingService.GetMineAsync(
            userSubject,
            cancellationToken);

        auditContext.Capture(new
        {
            OwnershipScope = "current-user",
            ReturnedRecordCount = bookings.Count,
        });

        return Ok(bookings);
    }

    /// <summary>
    /// Derives the owner from JWT sub and asks BookingService to create a row.
    /// </summary>
    [HttpPost]
    [AuditAction("booking.create", AuditOperation.Create)]
    [Consumes("application/json")]
    [ProducesResponseType<CreateBookingResponse>(
        StatusCodes.Status201Created,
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
        StatusCodes.Status404NotFound,
        "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status409Conflict,
        "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status500InternalServerError,
        "application/problem+json")]
    public async Task<ActionResult<CreateBookingResponse>> Create(
        [FromBody, BindRequired] CreateBookingRequest request,
        CancellationToken cancellationToken)
    {
        var userSubject = User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(userSubject))
        {
            return Forbid();
        }

        if (request.JourneyId == Guid.Empty)
        {
            ModelState.AddModelError(
                "journeyId",
                "journeyId must be a non-empty UUID.");

            return ValidationProblem(ModelState);
        }

        var specialRequests = string.IsNullOrWhiteSpace(
            request.SpecialRequests)
            ? null
            : request.SpecialRequests.Trim();
        var result = await bookingService.CreateAsync(
            userSubject,
            request.JourneyId,
            request.NumberOfTravelers,
            request.ContactEmail.Trim(),
            specialRequests,
            cancellationToken);

        return ToActionResult(result);
    }

    /// <summary>
    /// Maps BookingService outcomes to the public HTTP booking contract.
    /// </summary>
    private ActionResult<CreateBookingResponse> ToActionResult(
        BookingCreationResult result)
    {
        return result.Outcome switch
        {
            BookingCreationOutcome.Created => StatusCode(
                StatusCodes.Status201Created,
                ToResponse(result.Booking!)),
            BookingCreationOutcome.JourneyNotFound => Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Journey not found.",
                detail: "The requested journey does not exist."),
            BookingCreationOutcome.JourneyUnavailable => Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Journey is unavailable.",
                detail: "Only scheduled journeys can be booked."),
            BookingCreationOutcome.AlreadyExists => Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Booking already exists.",
                detail: "You have already booked this journey."),
            _ => throw new InvalidOperationException(
                $"Unsupported booking outcome: {result.Outcome}"),
        };
    }

    /// <summary>
    /// Projects the persisted Booking without exposing its owner subject.
    /// </summary>
    private static CreateBookingResponse ToResponse(
        Booking booking) =>
        new(
            booking.Id,
            booking.JourneyId,
            booking.NumberOfTravelers,
            booking.ContactEmail,
            booking.SpecialRequests,
            booking.BookedAtUtc);
}

/// <summary>
/// Carries untrusted browser form values into BookingsController validation.
/// The authenticated ClaimsPrincipal supplies ownership separately.
/// </summary>
public sealed record CreateBookingRequest
{
    /// <summary>
    /// Identifies the Journey passed to BookingService for validation.
    /// </summary>
    public required Guid JourneyId { get; init; }

    /// <summary>
    /// Limits one Booking to the supported small travel-party size.
    /// </summary>
    [Range(1, 6)]
    public int NumberOfTravelers { get; init; }

    /// <summary>
    /// Supplies the validated contact address persisted by BookingService.
    /// </summary>
    [Required]
    [EmailAddress]
    [StringLength(254)]
    public required string ContactEmail { get; init; }

    /// <summary>
    /// Carries optional passenger notes normalized by BookingsController.
    /// </summary>
    [StringLength(500)]
    public string? SpecialRequests { get; init; }
}

/// <summary>
/// Reports the created Booking without exposing its Keycloak subject.
/// ASP.NET Core serializes it for the generated frontend client.
/// </summary>
public sealed record CreateBookingResponse(
    Guid Id,
    Guid JourneyId,
    int NumberOfTravelers,
    string ContactEmail,
    string? SpecialRequests,
    DateTimeOffset BookedAtUtc);
