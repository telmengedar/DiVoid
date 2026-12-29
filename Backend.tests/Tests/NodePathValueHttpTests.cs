using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Backend.Models.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

[TestFixture, Parallelizable]
public class NodePathValueHttpTests {

    static Task<HttpResponseMessage> PathQuery(IHttpService http, string path)
        => http.Get<HttpResponseMessage>(Rest.PathQuery(new QueryParameters("path", path), TestSetup.BaseUrl, "api", "nodes"));

    [Test, Parallelizable]
    [TestCase("[id:abc]", "abc", "id")]
    [TestCase("[id:1.0]", "1.0", "id")]
    [TestCase("[id:9223372036854775808]", "9223372036854775808", "id")]
    [TestCase("[id:1|abc|2]", "abc", "id")]
    [TestCase("[type:task]/[id:abc]", "abc", "id")]
    [TestCase("[type:task]/[id:1|-9223372036854775809]", "-9223372036854775809", "id")]
    [TestCase("[severity:high]", "high", "severity")]
    [TestCase("[severity:1.0]", "1.0", "severity")]
    [TestCase("[severity:2147483648]", "2147483648", "severity")]
    [TestCase("[severity:1|2|x]", "x", "severity")]
    [TestCase("[type:task]/[severity:high]", "high", "severity")]
    [TestCase("[type:task]/[severity:-2147483649|1]", "-2147483649", "severity")]
    public async Task ListPagedByPath_UnconvertibleValue_AnswersBadParameterNamingValueAndKey(string path, string value, string key) {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);

        HttpResponseMessage response = await PathQuery(http, path);
        string body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), body);
        ErrorResponse error = Json.Read<ErrorResponse>(body);
        Assert.Multiple(() => {
            Assert.That(error.Code, Is.EqualTo("badparameter"));
            Assert.That(error.Text, Is.EqualTo($"'{value}' is not a valid value for {key}"));
        });
    }

    [Test, Parallelizable]
    [TestCase("[id:+{0}]")]
    [TestCase("[id:\" {0} \"]")]
    [TestCase("[severity:\" +3 \"]")]
    [TestCase("[severity:03]")]
    public async Task ListPagedByPath_SignedOrPaddedNumber_ReturnsMatchingNode(string pathTemplate) {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        NodeDetails node = await http.Post<NodeDetails, NodeDetails>(
            Rest.Path(TestSetup.BaseUrl, "api", "nodes"),
            new NodeDetails { Type = "bug", Name = "target", Severity = 3 });

        HttpResponseMessage response = await PathQuery(http, string.Format(pathTemplate, node.Id));
        string body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        List<long> ids = Json.Read<Page<NodeDetails>>(body).Result.Select(n => n.Id!.Value).ToList();
        Assert.That(ids, Is.EqualTo(new[] { node.Id }));
    }
}
