using FluentResults;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Net;
using Zed.Errors;

namespace Zed.Web.Extensions {
    /// <summary>
    /// Provides extension methods for converting <see cref="Result"/> instances into ASP.NET Core problem details responses.
    /// </summary>
    public static class FluentResultExtensions {

        private const string ErrorExtension = "error";

        #region Extension methods

        /// <summary>
        /// Converts a failed <see cref="Result"/> into an <see cref="ObjectResult"/> containing problem details.
        /// </summary>
        /// <param name="result">The result to convert.</param>
        /// <param name="problemDetailsFactory">The factory used to create problem details instances.</param>
        /// <param name="httpContext">The current HTTP context.</param>
        /// <returns>An <see cref="ObjectResult"/> representing the failed result.</returns>
        /// <remarks>
        /// <list type="bullet">
        /// <item>An <see cref="HttpStatusCodeAppError"/> sets the status and the detail. Without one, the first
        /// transport-neutral error does: <see cref="NotFoundError"/> gives 404, <see cref="ConflictError"/> 409 and
        /// <see cref="ForbiddenError"/> 403. The result's other errors go into the <c>error</c> extension as
        /// <see cref="ProblemDetailsError"/>s: message and code only.</item>
        /// <item>Otherwise, <see cref="ValidationError"/>s give a 400 <see cref="ValidationProblemDetails"/>.</item>
        /// <item>Any other error gives a 500 without error details.</item>
        /// </list>
        /// Errors created from an exception, and every error's metadata and causes, never reach the response.
        /// </remarks>
        /// <exception cref="InvalidOperationException">Thrown when <paramref name="result"/> is successful.</exception>
        public static ObjectResult ToProblemDetailsResult(this IResultBase result, ProblemDetailsFactory problemDetailsFactory, HttpContext httpContext) {
            ArgumentNullException.ThrowIfNull(result);
            ArgumentNullException.ThrowIfNull(problemDetailsFactory);
            ArgumentNullException.ThrowIfNull(httpContext);

            if (result.IsSuccess) {
                throw new InvalidOperationException("Can not create ProblemDetails result from a successful fluent result.");
            }

            ProblemDetails problemDetails;

            var statusCodeError = result.Errors.OfType<HttpStatusCodeAppError>().FirstOrDefault<IError>()
                ?? result.Errors.FirstOrDefault(error => GetNeutralErrorStatusCode(error) is not null);
            var validationErrors = result.Errors.OfType<ValidationError>().ToList();

            if (statusCodeError is not null) {
                problemDetails = CreateStatusCodeProblemDetails(problemDetailsFactory, httpContext, result, statusCodeError);
            } else if (validationErrors.Count > 0) {
                problemDetails = CreateValidationProblemDetails(problemDetailsFactory, httpContext, validationErrors);
            } else {
                problemDetails = CreateProblemDetails(problemDetailsFactory, httpContext);
            }

            problemDetails.Instance = $"{httpContext?.Request?.Path}{httpContext?.Request?.QueryString}";

            return (HttpStatusCode?)problemDetails.Status switch {
                HttpStatusCode.BadRequest => new BadRequestObjectResult(problemDetails),
                HttpStatusCode.NotFound => new NotFoundObjectResult(problemDetails),
                HttpStatusCode.Unauthorized => new UnauthorizedObjectResult(problemDetails),
                _ => new ObjectResult(problemDetails) { StatusCode = problemDetails.Status }
            };
        }

        #endregion

        #region Methods

        /// <summary>
        /// Creates a default <see cref="ProblemDetails"/> instance for a failed result.
        /// </summary>
        /// <remarks>
        /// The response carries no error details: an error the application didn't map to a status is
        /// unexpected, and its message can describe server internals.
        /// </remarks>
        /// <param name="problemDetailsFactory">The factory used to create problem details instances.</param>
        /// <param name="httpContext">The current HTTP context.</param>
        /// <returns>A <see cref="ProblemDetails"/> instance without error details.</returns>
        private static ProblemDetails CreateProblemDetails(ProblemDetailsFactory problemDetailsFactory, HttpContext httpContext)
            => problemDetailsFactory.CreateProblemDetails(httpContext);

        /// <summary>
        /// Converts errors to what the client may see: the message and the application error code of each one.
        /// </summary>
        /// <remarks>
        /// Errors created from an exception (<see cref="ExceptionalError"/>) are left out, and so are every
        /// error's metadata and causes.
        /// </remarks>
        /// <param name="errors">The errors to convert.</param>
        /// <returns>The errors as the client sees them.</returns>
        private static List<ProblemDetailsError> ToProblemDetailsErrors(IEnumerable<IError> errors)
            => [.. errors
                .Where(error => error is not ExceptionalError)
                .Select(error => new ProblemDetailsError(error.Message ?? string.Empty, (error as AppError)?.Code))];

        /// <summary>
        /// Creates a <see cref="ValidationProblemDetails"/> instance from validation errors.
        /// </summary>
        /// <param name="problemDetailsFactory">The factory used to create problem details instances.</param>
        /// <param name="httpContext">The current HTTP context.</param>
        /// <param name="validationErrors">The validation errors to include.</param>
        /// <returns>A <see cref="ValidationProblemDetails"/> instance populated with validation errors.</returns>
        private static ValidationProblemDetails CreateValidationProblemDetails(
            ProblemDetailsFactory problemDetailsFactory,
            HttpContext httpContext,
            IEnumerable<ValidationError> validationErrors) {

            var validationErrorsDict = validationErrors
                .Select(validationError => (
                    PropertyName: validationError.PropertyName ?? string.Empty,
                    Message: validationError.Message))
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Message).ToArray());

            var problemDetails = problemDetailsFactory.CreateValidationProblemDetails(httpContext, new ModelStateDictionary());

            problemDetails.Errors = validationErrorsDict;

            return problemDetails;

        }

        /// <summary>
        /// Gets the HTTP status code of a transport-neutral error, or <see langword="null"/> for any other error.
        /// </summary>
        /// <param name="error">The error to map.</param>
        /// <returns>The HTTP status code, or <see langword="null"/>.</returns>
        private static int? GetNeutralErrorStatusCode(IError error) => error switch {
            NotFoundError => StatusCodes.Status404NotFound,
            ConflictError => StatusCodes.Status409Conflict,
            ForbiddenError => StatusCodes.Status403Forbidden,
            _ => null
        };

        /// <summary>
        /// Creates a <see cref="ProblemDetails"/> instance whose status and detail come from an error that maps to a status code.
        /// </summary>
        /// <param name="problemDetailsFactory">The factory used to create problem details instances.</param>
        /// <param name="httpContext">The current HTTP context.</param>
        /// <param name="result">The failed result.</param>
        /// <param name="statusCodeError">An <see cref="HttpStatusCodeAppError"/> or a transport-neutral error.</param>
        /// <returns>A <see cref="ProblemDetails"/> instance populated from <paramref name="statusCodeError"/>.</returns>
        private static ProblemDetails CreateStatusCodeProblemDetails(
            ProblemDetailsFactory problemDetailsFactory,
            HttpContext httpContext,
            IResultBase result,
            IError statusCodeError) {

            var statusCode = statusCodeError is HttpStatusCodeAppError httpStatusCodeError
                ? httpStatusCodeError.Code
                : GetNeutralErrorStatusCode(statusCodeError);

            var problemDetails = problemDetailsFactory.CreateProblemDetails(
                httpContext,
                statusCode: statusCode,
                detail: statusCodeError.Message);

            var errors = ToProblemDetailsErrors(result.Errors.Where(x =>
                !ReferenceEquals(x, statusCodeError) && x.GetType() != typeof(HttpStatusCodeAppError)));
            if (errors.Count > 0) {
                problemDetails.Extensions.Add(ErrorExtension, errors);
            }

            return problemDetails;

        }

        #endregion

    }
}
