using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DemoApi.Controllers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace OpenApiExampleApp.Tests;

public sealed class DemoApiTests : IAsyncLifetime
{
    private readonly WebApplication _app;
    private readonly HttpClient _client = new();

    public DemoApiTests()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(BasicController).Assembly);
        builder.Services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                var media = document.Paths["/Basic"].Operations?[HttpMethod.Post]
                    .RequestBody?.Content?["application/json"];
                Assert.NotNull(media);
                media.Example = new JsonObject { ["summary"] = "Existing forecast" };
                var update = document.Paths["/api/advanced"].Operations?[HttpMethod.Put]
                    .RequestBody?.Content?["application/json"];
                Assert.NotNull(update);
                update.Example = new JsonObject { ["summary"] = "Prior forecast" };
                update.Examples = new Dictionary<string, IOpenApiExample>
                {
                    ["Existing"] = new OpenApiExample { Value = new JsonObject { ["summary"] = "Reserved" } }
                };
                foreach (var path in new[] { "/examples/keep", "/examples/overwrite" })
                {
                    var target = document.Paths[path].Operations?[HttpMethod.Post]
                        .RequestBody?.Content?["application/json"];
                    Assert.NotNull(target);
                    target.Example = new JsonObject { ["summary"] = "Original" };
                }
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
        });
        _app = builder.Build();
        _app.MapControllers();
        _app.MapOpenApi();
    }

    public async Task InitializeAsync()
    {
        await _app.StartAsync();
        _client.BaseAddress = new Uri(_app.Urls.Single());
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private async Task<JsonElement> GetPostMediaAsync(string path)
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        return document.GetProperty("paths").GetProperty(path).GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json");
    }

    [Theory]
    [InlineData("/examples/null-keep")]
    [InlineData("/examples/null-overwrite")]
    public async Task OpenApi_NullName_UsesDefaultKey(string path)
    {
        var media = await GetPostMediaAsync(path);
        var example = media.GetProperty("examples").GetProperty("Default").GetProperty("value");
        Assert.Equal("Cloudy", example.GetProperty("Summary").GetString());
    }

    [Theory]
    [InlineData("/examples/keep")]
    [InlineData("/examples/overwrite")]
    public async Task OpenApi_MultipleProviders_PreservesOriginalAfterMerging(string path)
    {
        var media = await GetPostMediaAsync(path);
        Assert.False(media.TryGetProperty("example", out _));
        var examples = media.GetProperty("examples");
        Assert.Equal("Stormy", examples.GetProperty("Existing").GetProperty("value").GetProperty("Summary").GetString());
        Assert.Equal("Original", examples.GetProperty("Existing2").GetProperty("value").GetProperty("summary").GetString());
        Assert.Equal("Cloudy", examples.GetProperty("Default").GetProperty("value").GetProperty("Summary").GetString());
    }

    [Fact]
    public async Task OpenApi_ControllerProviderUsedElsewhere_DoesNotApplyToUnannotatedAction()
    {
        var media = await GetPostMediaAsync("/examples/plain");
        Assert.False(media.TryGetProperty("examples", out _));
    }

    [Fact]
    public async Task OpenApi_ControllerAndActionProviders_UsesOnlyActionProvider()
    {
        var media = await GetPostMediaAsync("/examples/action");
        var example = media.GetProperty("examples").GetProperty("Default").GetProperty("value");
        Assert.Equal("Cloudy", example.GetProperty("Summary").GetString());
    }

    [Theory]
    [InlineData("post", "/Orders/Create")]
    [InlineData("post", "/absolute")]
    [InlineData("post", "/other")]
    [InlineData("post", "/products")]
    [InlineData("post", "/products/{id}")]
    [InlineData("put", "/products/replace")]
    [InlineData("post", "/products/multi")]
    [InlineData("put", "/products/multi")]
    public async Task OpenApi_ResolvedMvcRoute_HasActionExample(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path.Replace("{id}", "42"))
        {
            Content = JsonContent.Create(new { summary = "Cloudy" })
        };
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var media = document.GetProperty("paths").GetProperty(path).GetProperty(method)
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json");
        var example = media.GetProperty("examples").GetProperty("Default").GetProperty("value");
        Assert.Equal("Cloudy", example.GetProperty("Summary").GetString());
    }

    [Fact]
    public async Task OpenApi_SamePathDifferentAction_DoesNotInheritExample()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var media = document.GetProperty("paths").GetProperty("/products/replace").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json");
        Assert.False(media.TryGetProperty("examples", out _));
    }

    [Fact]
    public async Task OpenApi_ExistingExample_PreservesValueAlongsideNamedExamples()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var media = document.GetProperty("paths").GetProperty("/Basic").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json");

        Assert.False(media.TryGetProperty("example", out _));
        var examples = media.GetProperty("examples");
        Assert.Equal("Existing forecast", examples.GetProperty("Existing").GetProperty("value")
            .GetProperty("summary").GetString());
        Assert.True(examples.TryGetProperty("SunnyExample", out _));
        Assert.True(examples.TryGetProperty("RainyExample", out _));
    }

    [Fact]
    public async Task OpenApi_ExistingKeyTaken_PreservesBothValues()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var media = document.GetProperty("paths").GetProperty("/api/advanced").GetProperty("put")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json");

        Assert.False(media.TryGetProperty("example", out _));
        var examples = media.GetProperty("examples");
        Assert.Equal("Reserved", examples.GetProperty("Existing").GetProperty("value").GetProperty("summary").GetString());
        Assert.Equal("Prior forecast", examples.GetProperty("Existing2").GetProperty("value").GetProperty("summary").GetString());
        Assert.True(examples.TryGetProperty("Default", out _));
    }

    [Theory]
    [InlineData("POST", "/Basic")]
    [InlineData("PUT", "/api/advanced")]
    [InlineData("PATCH", "/api/advanced/1")]
    public async Task Request_MissingSummary_ReturnsBadRequest(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = JsonContent.Create(new { date = "2026-07-01" })
        };
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("summary", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }
}
