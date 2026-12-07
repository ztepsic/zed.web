using System.Text.Json.Serialization;

namespace Zed.Web.Extensions {
    /// <summary>
    /// An error as it is shown to the client in the problem details <c>error</c> extension.
    /// </summary>
    /// <remarks>
    /// Only the message and the application error code are exposed. The error's metadata and the
    /// errors that caused it stay on the server, because they can carry exception details.
    /// </remarks>
    /// <param name="Message">The error message.</param>
    /// <param name="Code">The application error code, when the error is a <see cref="Zed.Errors.AppError"/> with a code.</param>
    public sealed record ProblemDetailsError(
        string Message,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Code = null);
}
