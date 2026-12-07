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
        /// <item>An <see cref="HttpStatusCodeAppError"/> sets the status and the detail. The result's other errors go
        /// into the <c>error</c> extension as <see cref="ProblemDetailsError"/>s: message and code only.</item>
        /// <item><see cref="ValidationError"/>s give a 400 <see cref="ValidationProblemDetails"/>.</item>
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

            var httpStatusCodeErrors = result.Errors.OfType<HttpStatusCodeAppError>().ToList();
            var validationErrors = result.Errors.OfType<ValidationError>().ToList();

            if (httpStatusCodeErrors.Count > 0) {
                problemDetails = CreateHttpStatusCodeProblemDetails(problemDetailsFactory, httpContext, result, httpStatusCodeErrors);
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
        /// Creates a <see cref="ProblemDetails"/> instance using the first HTTP status code error found in the result.
        /// </summary>
        /// <param name="problemDetailsFactory">The factory used to create problem details instances.</param>
        /// <param name="httpContext">The current HTTP context.</param>
        /// <param name="result">The failed result.</param>
        /// <param name="httpStatusCodeErrors">The HTTP status code errors associated with the result.</param>
        /// <returns>A <see cref="ProblemDetails"/> instance populated from the HTTP status code error.</returns>
        private static ProblemDetails CreateHttpStatusCodeProblemDetails(
            ProblemDetailsFactory problemDetailsFactory,
            HttpContext httpContext,
            IResultBase result,
            IEnumerable<HttpStatusCodeAppError> httpStatusCodeErrors) {

            var httpStatusCodeError = httpStatusCodeErrors.First();

            var problemDetails = problemDetailsFactory.CreateProblemDetails(
                httpContext,
                statusCode: httpStatusCodeError.Code,
                detail: httpStatusCodeError.Message);

            var errors = ToProblemDetailsErrors(result.Errors.Where(x => x.GetType() != typeof(HttpStatusCodeAppError)));
            if (errors.Count > 0) {
                problemDetails.Extensions.Add(ErrorExtension, errors);
            }

            return problemDetails;

        }

        #endregion

    }
}
