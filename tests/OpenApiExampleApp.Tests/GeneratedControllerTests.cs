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
            using System.Collections.Generic;
            using Entry = System.Collections.Generic.KeyValuePair<string, Microsoft.OpenApi.IOpenApiExample>;
            public readonly struct ExampleMap(IDictionary<string, IOpenApiExample> entries) : IDictionary<string, IOpenApiExample>
            {
                public IOpenApiExample this[string key] { get => entries[key]; set => entries[key] = value; }
                public ICollection<string> Keys => entries.Keys;
                public ICollection<IOpenApiExample> Values => entries.Values;
                public int Count => entries.Count;
                public bool IsReadOnly => entries.IsReadOnly;
                public void Add(string key, IOpenApiExample value) => entries.Add(key, value);
                public void Add(Entry item) => entries.Add(item);
                public void Clear() => entries.Clear();
                public bool Contains(Entry item) => entries.Contains(item);
                public bool ContainsKey(string key) => entries.ContainsKey(key);
                public void CopyTo(Entry[] array, int index) => entries.CopyTo(array, index);
                public bool Remove(string key) => entries.Remove(key);
                public bool Remove(Entry item) => entries.Remove(item);
                public bool TryGetValue(string key, out IOpenApiExample value) => entries.TryGetValue(key, out value);
                public IEnumerator<Entry> GetEnumerator() => entries.GetEnumerator();
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }
            public static class Counter { public static int Reads { get; set; } }
            public {{kind}} Providers
            {
                public static ExampleMap? Named => new ExampleMap(new Dictionary<string, IOpenApiExample>
                {
                    ["nullable"] = new OpenApiExample { Summary = "Boxed" }
                });
                public static IOpenApiExample Shared => new OpenApiExample { Summary = "Shared" };
                public static IOpenApiExample Exclusive
                {
                    get
                    {
                        Counter.Reads++;
                        return new OpenApiExample { Summary = "Exclusive" };
                    }
                }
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
                private sealed class Nested
                {
                    public static IOpenApiExample Example => new OpenApiExample { Summary = "Nested" };
                }
                [HttpPost("/local"), RequestExample(typeof(Providers), "Shared")]
                [RequestExample(typeof(Nested), name: "private")]
                [RequestExample(typeof(Providers), "ReadOnly", "readonly")]
                [RequestExample(typeof(Providers), "Writable", "writable")]
                [RequestExample(typeof(Providers), "Named")]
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
        builder.Services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Paths["/alias"] = document.Paths["/generated"];
                var media = document.Paths["/generated"].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                Assert.NotNull(media);
                media.Examples = new Dictionary<string, Microsoft.OpenApi.IOpenApiExample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Default"] = new Microsoft.OpenApi.OpenApiExample { Summary = "Original" }
                }.AsReadOnly();
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer(transformer);
            options.AddDocumentTransformer((_, _, _) =>
            {
                Assert.Equal(1, assembly.GetType("Counter")?.GetProperty("Reads")?.GetValue(null));
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer(transformer);
        });
        await using var app = builder.Build();
        app.MapControllers();
        app.MapOpenApi();
        await app.StartAsync();
        var actions = app.Services.GetRequiredService<Microsoft.AspNetCore.Mvc.Infrastructure.IActionDescriptorCollectionProvider>().ActionDescriptors.Items;
        Assert.Contains(actions, action => action.DisplayName?.Contains("GeneratedController") == true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var document = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        Assert.True(document.GetProperty("paths").TryGetProperty("/alias", out _));
        Assert.Equal(2, assembly.GetType("Counter")?.GetProperty("Reads")?.GetValue(null));
        if (includeLocalAction)
        {
            var localExamples = document.GetProperty("paths").GetProperty("/local").GetProperty("post")
                .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
            Assert.Equal("Shared", localExamples.GetProperty("Default").GetProperty("summary").GetString());
            Assert.Equal("Nested", localExamples.GetProperty("private").GetProperty("summary").GetString());
        }
        Assert.True(document.GetProperty("paths").TryGetProperty("/generated", out var path), document.ToString());
        var media = path.GetProperty("post").GetProperty("requestBody").GetProperty("content").GetProperty("application/json");
        Assert.True(media.TryGetProperty("examples", out var examples), document.ToString());
        Assert.Equal("Shared", examples.GetProperty("first").GetProperty("summary").GetString());
        Assert.False(examples.TryGetProperty("Default", out _));
        Assert.Equal("By reference", examples.GetProperty("default").GetProperty("summary").GetString());
        Assert.Equal("Exclusive", examples.GetProperty("second").GetProperty("summary").GetString());
        Assert.Equal("By reference", examples.GetProperty("readonly").GetProperty("summary").GetString());
        Assert.Equal("By reference", examples.GetProperty("writable").GetProperty("summary").GetString());
        Assert.False(examples.TryGetProperty("unsupported", out _));
        Assert.Equal("Boxed", examples.GetProperty("nullable").GetProperty("summary").GetString());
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
                        [RequestExample(typeof(Providers), "Shared", "Default")]
                        [RequestExample(typeof(Providers), "ReadOnly", "default", true)]
                        [RequestExample(typeof(Providers), "Exclusive", "second")]
                        [RequestExample(typeof(Providers), "ReadOnly", "readonly")]
                        [RequestExample(typeof(Providers), "Writable", "writable")]
                        [RequestExample(typeof(Providers), "Unsupported", "unsupported")]
                        [RequestExample(typeof(Providers), "Named")]
                        public IActionResult Post([FromBody] string value) => Ok();
                    }
                    """));
        }
    }
}
