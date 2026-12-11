using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Backend.Services.Teams;

/// <summary>Leaves file bytes unread for the authorized bounded multipart action.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class TeamsStreamingMultipartAttribute : Attribute, IResourceFilter {
    /// <inheritdoc />
    public void OnResourceExecuting(ResourceExecutingContext context) {
        for (int i = context.ValueProviderFactories.Count - 1; i >= 0; --i)
            if (context.ValueProviderFactories[i] is FormValueProviderFactory or FormFileValueProviderFactory or JQueryFormValueProviderFactory)
                context.ValueProviderFactories.RemoveAt(i);
    }

    /// <inheritdoc />
    public void OnResourceExecuted(ResourceExecutedContext context) { }
}
