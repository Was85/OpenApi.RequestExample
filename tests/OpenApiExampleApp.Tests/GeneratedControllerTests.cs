using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using OpenApiExampleApp.SourceGenerators;

namespace OpenApiExampleApp.Tests;

public sealed class GeneratedControllerTests
{
    [Theory]
    [InlineData(true, "ref struct")]
    [InlineData(false, "ref struct")]
    [InlineData(true, "class")]
    [InlineData(false, "class")]
    public async Task OpenApi_GeneratedController_ResolvesExamplesIndependentlyOfLocalActions(bool includeLocalAction, string kind)
    {
        var providers = $$"""
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.OpenApi;
            using OpenApiExampleApp.Attributes;
            public {{kind}} Providers
            {
                public static IOpenApiExample Shared => new OpenApiExample { Summary = "Shared" };
                public static IOpenApiExample Exclusive => new OpenApiExample { Summary = "Exclusive" };
                private static IOpenApiExample _example = new OpenApiExample { Summary = "By reference" };
                public static ref readonly IOpenApiExample ReadOnly => ref _example;
                public static ref IOpenApiExample Writable => ref _example;
                public static UnsupportedValue Unsupported => throw new System.InvalidOperationException();
            }
            public ref struct UnsupportedValue { }
            """;
        const string local = """
            [ApiController] public class LocalController : ControllerBase
            {
                [HttpPost("/local"), RequestExample(typeof(Providers), "Shared")]
                [RequestExample(typeof(Providers), "ReadOnly", "readonly")]
                [RequestExample(typeof(Providers), "Writable", "writable")]
                public IActionResult Save([FromBody] string value) => Ok();
            }
            """;
        var source = providers + Environment.NewLine + (includeLocalAction ? local : "");
        var compilation = OpenApiExampleSourceGeneratorTests.CreateCompilation(source);
        var driver = CSharpGeneratorDriver.Create(new OpenApiExampleSourceGenerator(), new ControllerGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        using var buffer = new MemoryStream();
        var emit = output.Emit(buffer);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        var assembly = Assembly.Load(buffer.ToArray());
        var transformerType = assembly.GetType("GeneratedOpenApiDocumentTransformer", throwOnError: true);
        Assert.NotNull(transformerType);
        var transformer = Assert.IsAssignableFrom<IOpenApiDocumentTransformer>(Activator.CreateInstance(transformerType));

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().ConfigureApplicationPartManager(parts => parts.ApplicationParts.Clear())
            .AddApplicationPart(assembly);
        builder.Services.AddOpenApi(options => options.AddDocumentTransformer(transformer));
        await using var app = builder.Build();
        app.MapControllers();
        app.MapOpenApi();
        await app.StartAsync();
        var actions = app.Services.GetRequiredService<Microsoft.AspNetCore.Mvc.Infrastructure.IActionDescriptorCollectionProvider>().ActionDescriptors.Items;
        Assert.Contains(actions, action => action.DisplayName?.Contains("GeneratedController") == true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var document = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        Assert.True(document.GetProperty("paths").TryGetProperty("/generated", out var path), document.ToString());
        var media = path.GetProperty("post").GetProperty("requestBody").GetProperty("content").GetProperty("application/json");
        Assert.True(media.TryGetProperty("examples", out var examples), document.ToString());
        Assert.Equal("Shared", examples.GetProperty("first").GetProperty("summary").GetString());
        Assert.Equal("Exclusive", examples.GetProperty("second").GetProperty("summary").GetString());
        Assert.Equal("By reference", examples.GetProperty("readonly").GetProperty("summary").GetString());
        Assert.Equal("By reference", examples.GetProperty("writable").GetProperty("summary").GetString());
        Assert.False(examples.TryGetProperty("unsupported", out _));
    }

    private sealed class ControllerGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            context.RegisterSourceOutput(context.CompilationProvider, static (output, _) =>
                output.AddSource("GeneratedController.g.cs", """
                    using Microsoft.AspNetCore.Mvc;
                    using OpenApiExampleApp.Attributes;
                    [ApiController] public class GeneratedController : ControllerBase
                    {
                        [HttpPost("/generated")]
                        [RequestExample(typeof(Providers), "Shared", "first")]
                        [RequestExample(typeof(Providers), "Exclusive", "second")]
                        [RequestExample(typeof(Providers), "ReadOnly", "readonly")]
                        [RequestExample(typeof(Providers), "Writable", "writable")]
                        [RequestExample(typeof(Providers), "Unsupported", "unsupported")]
                        public IActionResult Post([FromBody] string value) => Ok();
                    }
                    """));
        }
    }
}
