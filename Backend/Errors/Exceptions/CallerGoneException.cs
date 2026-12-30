namespace Backend.Errors.Exceptions;

/// <summary>
/// the caller ended the request while it was waiting to be served
/// </summary>
public class CallerGoneException : OperationCanceledException {

    /// <summary>
    /// creates a new <see cref="CallerGoneException"/>
    /// </summary>
    /// <param name="cancellationToken">token which ended the wait</param>
    public CallerGoneException(CancellationToken cancellationToken)
        : base("The caller ended the request while it was waiting", cancellationToken) {
    }
}
