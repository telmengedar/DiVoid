using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Backend.Services.ReplyChannels;

/// <summary>Leaves the request body unread for the authorized action which streams it itself.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class StreamingMultipartAttribute : Attribute, IResourceFilter {
    /// <inheritdoc />
    public void OnResourceExecuting(ResourceExecutingContext context) {
        for (int i = context.ValueProviderFactories.Count - 1; i >= 0; --i)
            if (context.ValueProviderFactories[i] is FormValueProviderFactory or FormFileValueProviderFactory or JQueryFormValueProviderFactory)
                context.ValueProviderFactories.RemoveAt(i);
    }

    /// <inheritdoc />
    public void OnResourceExecuted(ResourceExecutedContext context) { }
}
