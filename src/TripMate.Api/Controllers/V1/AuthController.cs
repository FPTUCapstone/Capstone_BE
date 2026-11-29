using FluentValidation;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using TripMate.Api.Common;
using TripMate.Api.Controllers.V1.Requests;
using TripMate.Application.Features.Authentication.Common;
using TripMate.Application.Features.Authentication.EmailVerificationResend;
using TripMate.Application.Features.Authentication.GoogleAuth;
using TripMate.Application.Features.Authentication.Login;
using TripMate.Application.Features.Authentication.Register;
using TripMate.Application.Features.Authentication.RegisterOperator;
using TripMate.Application.Features.Authentication.SignOut;
using TripMate.Application.Features.Authentication.VerifyEmail;
using TripMate.Application.Features.Authentication.WebRefresh;
using TripMate.Application.Features.Authentication.WebSignIn;
using TripMate.Application.Features.Authentication.WebSignOut;
using TripMate.Application.Features.Authentication.WebVerifyEmail;

namespace TripMate.Api.Controllers.V1;

public record RegisterTravelerRequestDto(
    string Email,
    string Password,
    string FullName,
    string? PhoneNumber,
    bool AcceptedTerms);

[AllowAnonymous]
[Route("api/v1/auth")]
public class AuthController(
    ISender sender,
    IWebHostEnvironment environment,
    IValidator<RegisterOperatorCommand> operatorRegistrationValidator) : ApiControllerBase(sender)
{
    // Used only by the UC-01 flows (register / verify-email), whose contract requires the
    // Firebase ID token as `Authorization: Bearer`. The Google flow (UC-04) is body-only.
    private string? ExtractBearerToken()
    {
        var authHeader = Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(authHeader))
        {
            return null;
        }

        const string prefix = "Bearer ";
        return authHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? authHeader[prefix.Length..].Trim()
            : authHeader.Trim();
    }

    [HttpPost("register")]
    public async Task<IActionResult> Register(
        [FromBody] RegisterTravelerRequestDto request,
        CancellationToken cancellationToken)
    {
        var token = ExtractBearerToken();
        if (string.IsNullOrWhiteSpace(token))
        {
            return Error(
                StatusCodes.Status401Unauthorized,
                "Bearer Firebase ID token is required in the Authorization header.",
                new { code = "AUTH_HEADER_MISSING" });
        }

        var command = new RegisterTravelerCommand(
            request.Email,
            request.Password,
            request.FullName,
            request.PhoneNumber,
            request.AcceptedTerms,
            token);

        var result = await Sender.Send(command, cancellationToken);
        return result.IsSuccess
            ? Success(
                result.Value,
                StatusCodes.Status201Created,
                "Account registered successfully! Please check your email for the verification code.")
            : HandleFailure(result);
    }

    [HttpPost("register/operator")]
    [EnableRateLimiting(OperatorRegistrationRateLimiter.PolicyName)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(32 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 32 * 1024 * 1024)]
    [ProducesResponseType(typeof(ApiResponse<RegisterOperatorResponse>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> RegisterOperator(
        [FromForm] RegisterOperatorRequest request,
        CancellationToken cancellationToken)
    {
        if (request.SupportingDocuments?.Count > RegisterOperatorCommandValidator.MaxSupportingDocuments)
        {
            return OperatorRegistrationFieldProblem(
                nameof(RegisterOperatorCommand.SupportingDocuments),
                AuthErrorCodes.RequestInvalid);
        }

        var command = new RegisterOperatorCommand(
            request.FirebaseIdToken ?? string.Empty,
            request.Email ?? string.Empty,
            request.Password ?? string.Empty,
            request.ConfirmPassword ?? string.Empty,
            request.CompanyName ?? string.Empty,
            request.BusinessLicenseNo ?? string.Empty,
            request.TaxCode ?? string.Empty,
            request.ContactPerson ?? string.Empty,
            request.BusinessAddress,
            request.ContactPhone,
            await ReadOperatorDocumentAsync(request.BusinessLicenseDocument, cancellationToken),
            request.SupportingDocuments is null
                ? null
                : await Task.WhenAll(request.SupportingDocuments.Select(file =>
                    ReadRequiredOperatorDocumentAsync(file, cancellationToken))),
            request.AcceptTerms);

        var validation = await operatorRegistrationValidator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            var errors = ValidationErrorKeyNormalizer.Normalize(
                validation.Errors
                    .GroupBy(error => error.PropertyName)
                    .Select(group => new KeyValuePair<string, string[]>(
                        group.Key,
                        group.Select(error => string.IsNullOrWhiteSpace(error.ErrorCode)
                            ? AuthErrorCodes.RequestInvalid
                            : error.ErrorCode).ToArray())),
                System.Text.Json.JsonNamingPolicy.CamelCase);
            var topLevelCode = errors.Count == 1 &&
                errors.TryGetValue("firebaseIdToken", out var tokenErrors) &&
                tokenErrors.Length == 1
                    ? AuthErrorCodes.AuthTokenMissing
                    : AuthErrorCodes.RequestInvalid;
            return Problem(
                title: "One or more registration fields are invalid.",
                statusCode: StatusCodes.Status400BadRequest,
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = topLevelCode,
                    ["errors"] = errors,
                });
        }

        var result = await Sender.Send(command, cancellationToken);
        return result.IsSuccess
            ? Success(result.Value, StatusCodes.Status201Created, "Tour Operator application submitted.")
            : HandleFailure(result);
    }

    private IActionResult OperatorRegistrationFieldProblem(string field, string code) =>
        Problem(
            title: "One or more registration fields are invalid.",
            statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = AuthErrorCodes.RequestInvalid,
                ["errors"] = new Dictionary<string, string[]>
                {
                    [char.ToLowerInvariant(field[0]) + field[1..]] = [code],
                },
            });

    private static async Task<OperatorRegistrationDocument?> ReadOperatorDocumentAsync(
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        if (file is null) return null;
        // The validator maps an oversized/empty file to MSG158; avoid copying its bytes.
        if (file.Length is <= 0 or > RegisterOperatorCommandValidator.MaxFileSizeBytes)
            return new OperatorRegistrationDocument(file.FileName, file.ContentType, []);

        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream((int)file.Length);
        await stream.CopyToAsync(buffer, cancellationToken);
        return new OperatorRegistrationDocument(file.FileName, file.ContentType, buffer.ToArray());
    }

    private static async Task<OperatorRegistrationDocument> ReadRequiredOperatorDocumentAsync(
        IFormFile file, CancellationToken cancellationToken) =>
        (await ReadOperatorDocumentAsync(file, cancellationToken))!;

    [HttpPost("verify-email")]
    public async Task<IActionResult> VerifyEmail(CancellationToken cancellationToken)
    {
        var token = ExtractBearerToken();
        if (string.IsNullOrWhiteSpace(token))
        {
            return Error(
                StatusCodes.Status401Unauthorized,
                "Bearer Firebase ID token is required in the Authorization header.",
                new { code = "AUTH_HEADER_MISSING" });
        }

        var command = new VerifyEmailCommand(token);
        var result = await Sender.Send(command, cancellationToken);

        return result.IsSuccess
            ? Success(
                result.Value,
                StatusCodes.Status200OK,
                "Email verified successfully.")
            : HandleFailure(result);
    }

    [HttpPost("web/login")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ApiResponse<WebAuthResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> WebLogin(
        WebPasswordRequest request,
        CancellationToken cancellationToken) =>
        WebPasswordLogin(request, false, cancellationToken);

    [HttpPost("web/resend-verification")]
    [EnableRateLimiting(EmailVerificationResendRateLimiter.PolicyName)]
    public async Task<IActionResult> ResendVerification(
        WebPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(
            new ResendEmailVerificationCommand(request.Email, request.Password),
            cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPost("web/admin/login")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ApiResponse<WebAuthResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> WebAdminLogin(
        WebPasswordRequest request,
        CancellationToken cancellationToken) =>
        WebPasswordLogin(request, true, cancellationToken);

    private async Task<IActionResult> WebPasswordLogin(
        WebPasswordRequest request,
        bool administratorOnly,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(
            new WebPasswordSignInCommand(
                request.Email,
                request.Password,
                administratorOnly),
            cancellationToken);

        if (result.IsFailure)
        {
            return HandleFailure(result);
        }

        WebRefreshCookie.Append(
            HttpContext,
            environment,
            result.Value.RefreshToken,
            result.Value.RefreshTokenExpiresAtUtc,
            request.KeepMeSignedIn);

        return Success(
            WebAuthResponseDto.From(result.Value),
            message: "Sign in successful.");
    }

    [HttpPost("web/google")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ApiResponse<WebGoogleAuthResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> WebGoogle(
        WebGoogleRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.IdToken))
        {
            return Problem(
                title: "Google ID token is required.",
                statusCode: StatusCodes.Status400BadRequest,
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = AuthErrorCodes.AuthTokenMissing
                });
        }

        var result = await Sender.Send(
            new GoogleAuthCommand(request.IdToken),
            cancellationToken);

        if (result.IsFailure)
        {
            return HandleFailure(result);
        }

        WebRefreshCookie.Append(
            HttpContext,
            environment,
            result.Value.RefreshToken,
            result.Value.RefreshTokenExpiresAtUtc,
            request.KeepMeSignedIn);

        return Success(
            WebGoogleAuthResponseDto.From(result.Value),
            message: "Google authentication successful.");
    }

    [HttpPost("web/refresh")]
    [ProducesResponseType(typeof(ApiResponse<WebAuthResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> WebRefresh(CancellationToken cancellationToken)
    {
        // S01 restoration: the HttpOnly cookie is the only credential; no body is read.
        // The refresh row itself is never rotated (fixed expiry), and no Set-Cookie is emitted.
        var token = Request.Cookies[WebRefreshCookie.Name];

        var result = await Sender.Send(
            new WebRefreshCommand(token),
            cancellationToken);

        if (result.IsFailure)
        {
            return HandleFailure(result);
        }

        return Success(
            WebAuthResponseDto.From(result.Value),
            message: "Session restored.");
    }

    [HttpPost("web/verify-email")]
    [ProducesResponseType(typeof(ApiResponse<WebVerifyEmailResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> WebVerifyEmail(
        CancellationToken cancellationToken)
    {
        // Strict Web Bearer contract; do not alter the legacy Mobile header parser.
        var header = Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";

        var token = header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? header[prefix.Length..].Trim()
            : null;

        if (string.IsNullOrWhiteSpace(token))
        {
            return Problem(
                title: "Bearer Firebase ID token is required in the Authorization header.",
                statusCode: StatusCodes.Status401Unauthorized,
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = AuthErrorCodes.AuthHeaderMissing
                });
        }

        var result = await Sender.Send(
            new WebVerifyEmailCommand(token),
            cancellationToken);

        return result.IsSuccess
            ? Success(
                result.Value,
                StatusCodes.Status200OK,
                "Email verified successfully.")
            : HandleFailure(result);
    }

    [HttpPost("google")]
    [ProducesResponseType(typeof(ApiResponse<GoogleAuthResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GoogleAuth(
        [FromBody] GoogleAuthCommand? command,
        CancellationToken cancellationToken)
    {
        // Body-only (UC-04 spec §6.3): the Bearer header is not an input channel for the
        // Google flow — a missing token is a ProblemDetails 400 with a stable errorCode.
        var token = command?.IdToken;

        if (string.IsNullOrWhiteSpace(token))
        {
            return Problem(
                title: "Google ID token is required.",
                statusCode: StatusCodes.Status400BadRequest,
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = AuthErrorCodes.AuthTokenMissing,
                });
        }

        var cmd = new GoogleAuthCommand(token);
        var result = await Sender.Send(cmd, cancellationToken);

        return result.IsSuccess
            ? Success(
                result.Value,
                StatusCodes.Status200OK,
                "Google authentication successful.")
            : HandleFailure(result);
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login(
        LoginCommand command,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(
            LoginCommand.ForMobile(
                command.Email,
                command.Password),
            cancellationToken);

        return result.IsSuccess
            ? Success(
                result.Value,
                StatusCodes.Status200OK,
                "Sign in successful.")
            : HandleFailure(result);
    }

    /// <summary>
    /// Mobile session refresh: the body-carried counterpart of <c>web/refresh</c>. Same
    /// non-rotating redemption (hash, revocation, expiry and account eligibility checks); only a
    /// new short-lived access token is issued and the refresh token is echoed back unchanged.
    /// </summary>
    [HttpPost("refresh")]
    [ProducesResponseType(typeof(ApiResponse<AuthResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Refresh(
        [FromBody] RefreshSessionRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(
            new WebRefreshCommand(request?.RefreshToken),
            cancellationToken);

        return result.IsSuccess
            ? Success(result.Value, StatusCodes.Status200OK, "Session restored.")
            : HandleFailure(result);
    }

    // ========== UC-05 Sign Out ==========

    /// <summary>
    /// UC-05: Mobile sign out - revokes current refresh session.
    /// </summary>
    [HttpPost("logout")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Logout(
        [FromBody] LogoutRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(
            new SignOutCommand(
                request?.RefreshToken,
                "Mobile",
                HttpContext.TraceIdentifier,
                HttpContext.Connection.RemoteIpAddress?.ToString()),
            cancellationToken);
        return result.IsSuccess
            ? Success(result.Value, StatusCodes.Status200OK, "Signed out successfully.")
            : HandleFailure(result);
    }

    /// <summary>
    /// UC-05: Web sign out - revokes current refresh session and deletes cookie.
    /// BR-13: Cookie is always deleted, including when the DB revoke fails (500).
    /// </summary>
    [HttpPost("web/logout")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> WebLogout(CancellationToken cancellationToken)
    {
        var rawToken = Request.Cookies[WebRefreshCookie.Name];

        // BR-13: delete before revoking so the browser loses its refresh credential even when the
        // revoke fails or throws (500); otherwise a reload silently restores the signed-out session.
        WebRefreshCookie.Delete(HttpContext, environment);

        var result = await Sender.Send(
            new WebSignOutCommand(
                rawToken,
                HttpContext.TraceIdentifier,
                HttpContext.Connection.RemoteIpAddress?.ToString()),
            cancellationToken);

        return result.IsSuccess
            ? Success(true, StatusCodes.Status200OK, "Signed out successfully.")
            : HandleFailure(result);
    }

}

public sealed record WebPasswordRequest(
    string? Email,
    string? Password,
    bool KeepMeSignedIn = false);

public sealed record WebGoogleRequest(
    string? IdToken,
    bool KeepMeSignedIn = false);

public sealed record LogoutRequest(string? RefreshToken);

public sealed record RefreshSessionRequest(string? RefreshToken);