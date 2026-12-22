using System.Diagnostics;
using System.Text;
using Microsoft.Teams.Core.Http;

namespace Backend.Services.Teams;

/// <summary>Describes failures without repeating input-bearing messages.</summary>
static class TeamsFailureDiagnostics {
    /// <summary>Identifies exception types and SDK throw sites known to quote private input.</summary>
    /// <param name="exception">The observed exception cause.</param>
    /// <returns>Whether message-free diagnostics are required.</returns>
    internal static bool QuotesInput(Exception exception) {
        if (exception is FormatException)
            return true;
        for (Type type = exception.GetType(); type != null; type = type.BaseType)
            if (type.Name == "ScriptRuntimeException" && type.Namespace?.StartsWith("Pooshit.Scripting", StringComparison.Ordinal) == true)
                return true;
        Type origin = exception.TargetSite?.DeclaringType;
        return exception is HttpRequestException && origin?.DeclaringType == typeof(BotHttpClient) &&
            origin.Name.StartsWith("<HandleResponseAsync>", StringComparison.Ordinal);
    }

    /// <summary>Enumerates an exception and its complete nested cause chain.</summary>
    /// <param name="exception">The observed exception.</param>
    /// <returns>The outer and nested causes.</returns>
    internal static IEnumerable<Exception> FailureCauses(Exception exception) {
        yield return exception;
        IEnumerable<Exception> inner = exception is AggregateException aggregate ? aggregate.InnerExceptions :
            exception.InnerException == null ? [] : [exception.InnerException];
        foreach (Exception cause in inner)
            foreach (Exception descendant in FailureCauses(cause))
                yield return descendant;
    }

    /// <summary>Formats exception type and source frames without input-bearing messages.</summary>
    /// <param name="exception">The known input-quoting cause.</param>
    /// <returns>The type and locatable source frames.</returns>
    internal static string MessageFreeStack(Exception exception) {
        StringBuilder details = new(exception.GetType().FullName);
        foreach (StackFrame frame in new StackTrace(exception, true).GetFrames() ?? []) {
            System.Reflection.MethodBase method = frame.GetMethod();
            if (method == null)
                continue;
            details.Append("\n at ").Append(method.DeclaringType?.FullName).Append('.').Append(method.Name);
            string file = frame.GetFileName();
            if (!string.IsNullOrEmpty(file)) {
                string basename = Path.GetFileName(file.Replace('\\', '/').Split('?', '#')[0]);
                details.Append(" in ").Append(basename).Append(':').Append(frame.GetFileLineNumber());
            }
        }
        return details.ToString();
    }
}
