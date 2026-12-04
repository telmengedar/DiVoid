using Pooshit.Json;
using System.Text;

namespace Backend.Services.Teams;

/// <summary>Observes bounded error-code metadata on the existing native Connector pipeline.</summary>
sealed class TeamsSendObservationHandler : DelegatingHandler {
    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        TeamsSendObservation observation = TeamsSendObservation.Current.Value;
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
        if (observation == null || response.IsSuccessStatusCode)
            return response;
        observation.Status = (int)response.StatusCode;
        observation.Code = null;
        HttpContent original = response.Content;
        if (original == null)
            return response;
        Stream stream = await original.ReadAsStreamAsync(cancellationToken);
        byte[] prefix = new byte[16385];
        int length = 0;
        while (length < prefix.Length) {
            int read = await stream.ReadAsync(prefix.AsMemory(length), cancellationToken);
            if (read == 0)
                break;
            length += read;
        }
        response.Content = new StreamContent(new TeamsResponseStream(prefix[..length], stream, original));
        foreach (KeyValuePair<string, IEnumerable<string>> header in original.Headers)
            response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        if (length > 16384)
            return response;
        try {
            Dictionary<string, object> fields = Json.Read<Dictionary<string, object>>(new UTF8Encoding(false, true).GetString(prefix, 0, length));
            if (fields?.GetValueOrDefault("error") is Dictionary<string, object> error)
                fields = error;
            object code = fields?.GetValueOrDefault("code") ?? fields?.GetValueOrDefault("errorCode") ?? fields?.GetValueOrDefault("subCode");
            string value = code is string text ? text : code is long or int or double or decimal ? Convert.ToString(code, System.Globalization.CultureInfo.InvariantCulture) : null;
            if (value is { Length: > 0 and <= 128 } && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.'))
                observation.Code = value;
        } catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidOperationException) {
            observation.Code = null;
        }
        return response;
    }
}
