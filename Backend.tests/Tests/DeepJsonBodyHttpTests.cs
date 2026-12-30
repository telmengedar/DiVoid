#nullable enable
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks how request bodies with extreme nesting are answered.</summary>
[TestFixture, Parallelizable]
public class DeepJsonBodyHttpTests {

    [TestCase("["), Parallelizable]
    [TestCase("{\"a\":")]
    [Description("A body nested deep enough to overflow an unbounded reader is refused and the host keeps serving.")]
    public async Task ReadRequestBodyAsync_DeeplyNestedBody_ReturnsBadRequest(string opening) {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        string body = "{\"type\":\"task\",\"name\":\"deep\",\"x\":" + string.Concat(Enumerable.Repeat(opening, 200000));

        using HttpResponseMessage response = await http.Post<HttpContent, HttpResponseMessage>(
            Rest.Path(TestSetup.BaseUrl, "api/nodes"), new StringContent(body, Encoding.UTF8, "application/json"));
        string wire = await response.Content.ReadAsStringAsync();
        using HttpResponseMessage health = await http.Get<HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api/health"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), wire);
        Assert.That(Json.Read<ErrorResponse>(wire).Code, Is.EqualTo("badparameter"));
        Assert.That(health.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }
}
