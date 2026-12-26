using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Backend.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Formatters;
using Pooshit.Json;

namespace Backend.Formatters;

/// <summary>
/// json input formatter which refuses a body naming fields the target type does not have
/// </summary>
/// <param name="logger">access to logging</param>
public class StrictJsonInputFormatter(ILogger<StrictJsonInputFormatter> logger) : JsonInputFormatter {
    const int NamedFields = 10;

    /// <inheritdoc />
    public override async Task<InputFormatterResult> ReadRequestBodyAsync(InputFormatterContext context) {
        HttpRequest request = context.HttpContext.Request;
        MemoryStream body = new();
        await request.Body.CopyToAsync(body, context.HttpContext.RequestAborted);
        body.Position = 0;
        request.Body = body;

        InputFormatterResult result = await base.ReadRequestBodyAsync(context);
        if (result.Model == null)
            return result;

        body.Position = 0;
        List<UnknownRequestField> unknown = RequestFieldCheck.FindUnknown(Json.Read(body), context.ModelType);
        if (unknown.Count == 0)
            return result;

        UnknownRequestField[] named = unknown.Take(NamedFields).ToArray();
        string fields = string.Join(", ", named.Select(f => f.Path));
        logger.LogWarning("event=request.fields.refused route={Route} callerId={CallerId} fields={Fields}",
                          $"{request.Method} {request.Path}",
                          context.HttpContext.User.FindFirstValue(ClaimsExtensions.DivoidUserIdClaimType),
                          fields);

        string rest = unknown.Count > named.Length ? $" and {unknown.Count - named.Length} more" : "";
        string hints = string.Concat(named.Select(UnknownRequestFieldHints.For).Where(h => h != null).Distinct().Select(h => $" {h}"));
        throw new ArgumentException($"Unknown fields in the request body: {fields}{rest}.{hints}");
    }
}
