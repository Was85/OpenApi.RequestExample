using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DemoApi.Controllers;
using DemoApi.Dtos;
using DemoApi.RequestExamples;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using OpenApiExampleApp.Attributes;

namespace OpenApiExampleApp.Tests;

public sealed class DemoApiTests : IAsyncLifetime
{
    private readonly WebApplication _app;
    private readonly HttpClient _client = new();
    private readonly Dictionary<string, IOpenApiExample> _shared = new()
    {
        ["Default"] = new OpenApiExample { Summary = "Shared" }
    };

    public DemoApiTests()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddTransient<IApiDescriptionProvider, LeadingSlashProvider>();
        builder.Services.AddControllers().AddApplicationPart(typeof(BasicController).Assembly)
            .AddApplicationPart(typeof(ExternalController).Assembly);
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
                foreach (var path in new[] { "/examples/keep", "/examples/overwrite", "/examples/empty", "/examples/unsupported-value", "/examples/null-only" })
                {
                    var target = document.Paths[path].Operations?[HttpMethod.Post]
                        .RequestBody?.Content?["application/json"];
                    Assert.NotNull(target);
                    target.Example = new JsonObject { ["summary"] = "Original" };
                }
                foreach (var path in new[] { "null-keep", "null-overwrite", "dictionary-keep", "dictionary-overwrite" })
                {
                    var target = document.Paths["/examples/" + path].Operations?[HttpMethod.Post]
                        .RequestBody?.Content?["application/json"];
                    Assert.NotNull(target);
                    var key = path.StartsWith("dictionary", StringComparison.Ordinal) ? "SunnyExample" : "Default";
                    target.Examples = new Dictionary<string, IOpenApiExample>
                    {
                        [key] = new OpenApiExample { Value = new JsonObject { ["Summary"] = "Original" } }
                    };
                }
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
        });
        foreach (var group in new[] { "public", "internal" })
        {
            builder.Services.AddOpenApi(group, options =>
            {
                options.ShouldInclude = description => description.GroupName == group;
                if (group == "public")
                {
                    options.AddDocumentTransformer((document, _, _) =>
                    {
                        var operation = document.Paths["/examples/orders/{id}"].Operations?[HttpMethod.Post];
                        Assert.NotNull(operation);
                        operation.Metadata?.Clear();
                        return Task.CompletedTask;
                    });
                }
                options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
            });
        }
        foreach (var name in new[] { "first", "second", "readonly", "distinct" })
        {
            builder.Services.AddOpenApi(name, options =>
            {
                options.AddDocumentTransformer((document, _, _) =>
                {
                    var media = document.Paths["/examples/action"].Operations?[HttpMethod.Post]
                        .RequestBody?.Content?["application/json"];
                    Assert.NotNull(media);
                    media.Examples = name == "readonly" ? _shared.AsReadOnly() : _shared;
                    if (name == "distinct")
                        media.Examples = new Dictionary<string, IOpenApiExample>(_shared, StringComparer.Ordinal)
                        {
                            ["default"] = new OpenApiExample { Summary = "Lowercase" }
                        }.AsReadOnly();
                    media.Example = new JsonObject { ["document"] = name };
                    return Task.CompletedTask;
                });
                options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
            });
        }
        foreach (var kind in new[] { "sorted", "concurrent", "list", "immutable", "frozen", "immutable-sorted", "dictionary", "ordered", "wrapped" })
        {
            builder.Services.AddOpenApi(kind, options =>
            {
                options.AddDocumentTransformer((document, _, _) =>
                {
                    var comparer = StringComparer.OrdinalIgnoreCase;
                    var seed = new Dictionary<string, IOpenApiExample>(comparer)
                    {
                        ["default"] = new OpenApiExample { Value = new JsonObject { ["Summary"] = "Original" } }
                    };
                    IDictionary<string, IOpenApiExample> examples = kind switch
                    {
                        "sorted" => new SortedDictionary<string, IOpenApiExample>(seed, comparer),
                        "ordered" => new OrderedDictionary<string, IOpenApiExample>(seed, comparer),
                        "wrapped" => seed.AsReadOnly(),
                        "list" => new SortedList<string, IOpenApiExample>(seed, comparer),
                        "concurrent" => new System.Collections.Concurrent.ConcurrentDictionary<string, IOpenApiExample>(seed, comparer),
                        "immutable" => System.Collections.Immutable.ImmutableDictionary.CreateRange(comparer, seed),
                        "immutable-sorted" => System.Collections.Immutable.ImmutableSortedDictionary.CreateRange(comparer, seed),
                        "frozen" => System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(seed, comparer),
                        _ => seed
                    };
                    foreach (var path in new[] { "/examples/null-keep", "/examples/null-overwrite" })
                    {
                        var media = document.Paths[path].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                        Assert.NotNull(media);
                        media.Examples = examples;
                    }
                    foreach (var path in new[] { "/examples/dictionary-keep", "/examples/dictionary-overwrite" })
                    {
                        var media = document.Paths[path].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                        Assert.NotNull(media);
                        media.Examples = new Dictionary<string, IOpenApiExample>(comparer)
                        {
                            ["sunnyexample"] = seed["default"]
                        };
                    }
                    return Task.CompletedTask;
                });
                options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
            });
        }
        foreach (var name in new[] { "ambiguous", "cleared", "exact" })
        builder.Services.AddOpenApi(name, options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                var media = document.Paths["/examples/overwrite"].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                Assert.NotNull(media);
                var shared = new OpenApiExample { Summary = "Original" };
                var prefix = Comparer<string>.Create((left, right) => string.CompareOrdinal(left, 0, right, 0, 8));
                media.Examples = new SortedDictionary<string, IOpenApiExample>(prefix)
                {
                    ["Auxiliary"] = shared,
                    ["Existing1"] = shared
                }.AsReadOnly();
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
            if (name != "ambiguous")
            {
                options.AddDocumentTransformer((document, _, _) =>
                {
                    var media = document.Paths["/examples/overwrite"].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                    Assert.NotNull(media?.Examples);
                    if (name == "cleared") media.Examples.Clear();
                    else
                    {
                        Assert.True(media.Examples.Remove("Existing1"));
                        media.Examples.Add("Existing", new OpenApiExample { Summary = "Exact" });
                    }
                    return Task.CompletedTask;
                });
                options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
            }
        });
        foreach (var registration in new[] { "aliases", "repeated", "clear", "replace", "edit", "mutate", "unrelated", "backing" })
        builder.Services.AddOpenApi(registration, options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                var item = document.Paths["/examples/dictionary-keep"];
                var media = item.Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                Assert.NotNull(media);
                var backing = new Dictionary<string, IOpenApiExample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["sunnyexample"] = new OpenApiExample { Summary = "Original" }
                };
                media.Examples = backing.AsReadOnly();
                var plain = document.Paths["/examples/plain"].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                Assert.NotNull(plain);
                plain.Examples = backing;
                document.Components ??= new OpenApiComponents();
                document.Components.PathItems ??= new Dictionary<string, IOpenApiPathItem>();
                document.Components.PathItems["Shared"] = item;
                document.Paths["/examples/dictionary-keep"] = new OpenApiPathItemReference("Shared", document);
                document.Paths["/other"] = new OpenApiPathItemReference("Shared", document);
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
            if (registration == "backing")
            {
                options.AddDocumentTransformer((document, _, _) =>
                {
                    var plain = document.Paths["/examples/plain"].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                    Assert.NotNull(plain?.Examples);
                    plain.Examples.Clear();
                    return Task.CompletedTask;
                });
            }
            if (registration == "unrelated")
            {
                options.AddDocumentTransformer((document, _, _) =>
                {
                    var media = document.Components?.PathItems?["Shared"].Operations?[HttpMethod.Post]
                        .RequestBody?.Content?["application/json"];
                    Assert.NotNull(media?.Examples);
                    media.Examples.Add("Other", new OpenApiExample { Summary = "Other" });
                    return Task.CompletedTask;
                });
            }
            if (registration is "clear" or "replace" or "edit" or "mutate")
            {
                options.AddDocumentTransformer((document, _, _) =>
                {
                    var media = document.Paths["/examples/dictionary-overwrite"].Operations?[HttpMethod.Post]
                        .RequestBody?.Content?["application/json"];
                    Assert.NotNull(media);
                    Assert.NotNull(media.Examples);
                    Assert.True(media.Examples.ContainsKey("SunnyExample"));
                    if (registration == "clear") media.Examples.Clear();
                    else if (registration == "replace") media.Examples = new Dictionary<string, IOpenApiExample>();
                    else if (registration == "mutate")
                    {
                        var current = Assert.IsType<OpenApiExample>(media.Examples["SunnyExample"]);
                        Assert.IsType<JsonObject>(current.Value)["Summary"] = "Edited";
                    }
                    else media.Examples["SunnyExample"] = new OpenApiExample { Summary = "Replaced" };
                    return Task.CompletedTask;
                });
            }
            if (registration == "repeated")
            {
                options.AddDocumentTransformer((document, _, _) =>
                {
                    var media = document.Paths["/examples/null-overwrite"].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                    Assert.NotNull(media);
                    media.Examples = new Dictionary<string, IOpenApiExample>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["default"] = new OpenApiExample { Summary = "Original" }
                    }.AsReadOnly();
                    return Task.CompletedTask;
                });
            }
            if (registration != "aliases")
                options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
            if (registration == "repeated")
            {
                options.AddDocumentTransformer((document, _, _) =>
                {
                    var examples = document.Paths["/examples/null-overwrite"].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"].Examples;
                    Assert.NotNull(examples);
                    Assert.True(examples.Remove("Default"));
                    examples.Add("default", new OpenApiExample { Summary = "Restored" });
                    return Task.CompletedTask;
                });
                options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
            }
        });
        builder.Services.AddOpenApi("turkish", options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                var comparer = StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("tr-TR"), true);
                var examples = new Dictionary<string, IOpenApiExample>(comparer)
                {
                    ["Default"] = new OpenApiExample { Summary = "Original" },
                    ["EXISTING"] = new OpenApiExample { Summary = "Uppercase" }
                }.AsReadOnly();
                Assert.True(examples.ContainsKey("DEFAULT"));
                Assert.False(examples.ContainsKey("Existing"));
                foreach (var path in new[] { "/examples/keep", "/examples/overwrite" })
                {
                    var media = document.Paths[path].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                    Assert.NotNull(media);
                    media.Examples = examples;
                }
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
        });
        foreach (var name in new[] { "localpath", "externalpath", "pointerpath" })
        {
            builder.Services.AddOpenApi(name, options =>
            {
                options.AddDocumentTransformer((document, _, _) =>
                {
                    var item = document.Paths["/examples/action"];
                    document.Paths.Remove("/examples/action");
                    document.Workspace ??= new OpenApiWorkspace();
                    var owner = name != "externalpath" ? document : new OpenApiDocument { Workspace = document.Workspace };
                    owner.Components ??= new OpenApiComponents();
                    owner.Components.PathItems ??= new Dictionary<string, IOpenApiPathItem>();
                    owner.Components.PathItems["Shared"] = item;
                    if (name == "externalpath")
                    {
                        owner.RegisterComponents();
                        document.Workspace.AddDocumentId("paths.json", owner.BaseUri);
                        var link = new OpenApiPathItemReference("Shared", document, "paths.json");
                        Assert.Same(item, link.Target);
                        document.Paths["/rewritten"] = link;
                    }
                    else
                    {
                        owner.Components.PathItems["Alias"] = new OpenApiPathItemReference("Shared", document);
                        document.Paths["/rewritten"] = new OpenApiPathItemReference(name == "pointerpath" ? "#/components/pathItems/Alias" : "Alias", document);
                    }
                    return Task.CompletedTask;
                });
                options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
                options.AddDocumentTransformer((document, _, _) =>
                {
                    if (name == "externalpath")
                    {
                        var media = document.Paths["/rewritten"].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                        Assert.NotNull(media);
                        Assert.False(media.Examples?.ContainsKey("Default") == true);
                    }
                    return Task.CompletedTask;
                });
            });
        }
        builder.Services.AddOpenApi("external", options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Components ??= new OpenApiComponents();
                document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
                document.Components.Schemas["Order"] = new OpenApiSchema { Type = JsonSchemaType.Integer };
                document.Workspace ??= new OpenApiWorkspace();
                var shared = new OpenApiDocument
                {
                    Workspace = document.Workspace,
                    Components = new OpenApiComponents
                    {
                        Schemas = new Dictionary<string, IOpenApiSchema>
                        {
                            ["Order"] = new OpenApiSchema { Type = JsonSchemaType.String }
                        },
                        RequestBodies = new Dictionary<string, IOpenApiRequestBody>()
                    }
                };
                shared.Components.RequestBodies["Shared"] = new OpenApiRequestBody
                {
                    Content = new Dictionary<string, OpenApiMediaType>
                    {
                        ["application/json"] = new OpenApiMediaType { Schema = new OpenApiSchemaReference("Order", shared) }
                    }
                };
                shared.RegisterComponents();
                document.Workspace.AddDocumentId("shared.json", shared.BaseUri);
                var reference = new OpenApiRequestBodyReference("Shared", document, "shared.json");
                Assert.Equal(JsonSchemaType.String, reference.Content?["application/json"].Schema?.Type);
                var operation = document.Paths["/examples/action"].Operations?[HttpMethod.Post];
                Assert.NotNull(operation);
                operation.RequestBody = reference;
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
        });
        builder.Services.AddOpenApi("custom", options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                var operation = document.Paths["/examples/action"].Operations?[HttpMethod.Post];
                Assert.NotNull(operation);
                operation.RequestBody = new CustomBody
                {
                    Content = new Dictionary<string, OpenApiMediaType> { ["application/json"] = new CustomMedia() }
                };
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
        });
        builder.Services.AddOpenApi("component", options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                var schema = new OpenApiSchemaReference("Order", document, "schemas.json")
                {
                    Reference = new JsonSchemaReference
                    {
                        Id = "Order", Type = ReferenceType.Schema, ExternalResource = "schemas.json",
                        HostDocument = document, IsFragment = true
                    }
                };
                var media = new OpenApiMediaType { Schema = schema, Example = new JsonObject { ["source"] = "component" } };
                media.Examples = new Dictionary<string, IOpenApiExample>
                {
                    ["Named"] = new OpenApiExample { Summary = "Shared", Value = new JsonObject { ["source"] = "component" } }
                };
                media.Examples.Add("Custom", new CustomExample { Summary = "Raw" });
                var body = new OpenApiRequestBody
                {
                    Description = "Shared request",
                    Required = true,
                    Content = new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Application/Json"] = media,
                        ["text/plain"] = new OpenApiMediaType()
                    }.AsReadOnly()
                };
                document.Components ??= new OpenApiComponents();
                document.Components.RequestBodies ??= new Dictionary<string, IOpenApiRequestBody>();
                document.Components.RequestBodies.Add("Shared", body);
                document.RegisterComponents();
                foreach (var path in new[] { "/examples/action", "/examples/plain" })
                {
                    var operation = document.Paths[path].Operations?[HttpMethod.Post];
                    Assert.NotNull(operation);
                    operation.RequestBody = new OpenApiRequestBodyReference("Shared", document);
                }
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
            options.AddDocumentTransformer((document, _, _) =>
            {
                var content = document.Paths["/examples/action"].Operations?[HttpMethod.Post].RequestBody?.Content;
                Assert.NotNull(content);
                Assert.True(content["application/json"].Examples?.ContainsKey("Default"));
                var existing = Assert.IsType<OpenApiExample>(content["application/json"].Examples?["Existing"]);
                Assert.IsType<JsonObject>(existing.Value)["source"] = "operation";
                var named = Assert.IsType<OpenApiExample>(content["application/json"].Examples?["Named"]);
                Assert.IsType<JsonObject>(named.Value)["source"] = "operation";
                return Task.CompletedTask;
            });
        });
        foreach (var name in new[] { "unregistered", "replaced", "collision", "chain", "pointerbody" })
        {
            builder.Services.AddOpenApi(name, options =>
            {
                options.AddDocumentTransformer((document, _, _) =>
                {
                    document.Components ??= new OpenApiComponents();
                    var bodies = document.Components.RequestBodies ??= new Dictionary<string, IOpenApiRequestBody>();
                    var media = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.Integer } };
                    if (name == "collision")
                        media.Examples = new Dictionary<string, IOpenApiExample>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["default"] = new OpenApiExample { Summary = "Original" }
                        }.AsReadOnly();
                    var current = new OpenApiRequestBody
                    {
                        Required = true,
                        Description = "Current",
                        Content = new Dictionary<string, OpenApiMediaType> { ["application/json"] = media }
                    };
                    bodies["Current"] = name == "replaced" ? new OpenApiRequestBody
                    {
                        Content = new Dictionary<string, OpenApiMediaType>
                        {
                            ["application/json"] = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String } }
                        }
                    } : current;
                    if (name is "replaced" or "collision") document.RegisterComponents();
                    bodies["Current"] = current;
                    var operation = document.Paths["/examples/action"].Operations?[HttpMethod.Post];
                    Assert.NotNull(operation);
                    var reference = new OpenApiRequestBodyReference(name == "pointerbody" ? "#/components/requestBodies/Current" : "Current", document);
                    if (name == "chain")
                    {
                        reference.Description = "Override";
                        bodies["Alias"] = reference;
                        reference = new OpenApiRequestBodyReference("Alias", document);
                    }
                    operation.RequestBody = reference;
                    return Task.CompletedTask;
                });
                options.AddDocumentTransformer<GeneratedOpenApiDocumentTransformer>();
                if (name == "collision")
                {
                    options.AddDocumentTransformer((document, _, _) =>
                    {
                        var body = Assert.IsType<OpenApiRequestBody>(document.Components?.RequestBodies?["Current"]);
                        body.Description = "Later";
                        return Task.CompletedTask;
                    });
                }
            });
        }
        builder.Services.AddOpenApi("prefix", options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                var media = document.Paths["/examples/action"].Operations?[HttpMethod.Post].RequestBody?.Content?["application/json"];
                Assert.NotNull(media);
                var comparisons = 0;
                var comparer = Comparer<string>.Create((left, right) =>
                {
                    Assert.True(++comparisons < 100, "Suffix search did not terminate");
                    return string.CompareOrdinal(left, 0, right, 0, 8);
                });
                media.Examples = new SortedDictionary<string, IOpenApiExample>(comparer)
                {
                    ["Existing"] = new OpenApiExample { Summary = "Reserved" }
                };
                media.Example = new JsonObject { ["source"] = "original" };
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

    private sealed class CustomBody : OpenApiRequestBody
    {
        public override void SerializeAsV31(IOpenApiWriter writer) =>
            new OpenApiRequestBody { Description = "Custom", Content = Content }.SerializeAsV31(writer);
    }

    private sealed class CustomMedia : OpenApiMediaType
    {
        public override void SerializeAsV31(IOpenApiWriter writer) =>
            new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String }, Examples = Examples }.SerializeAsV31(writer);
    }

    [Fact]
    public async Task OpenApi_CustomBodyAndMedia_PreserveSerializers()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/custom.json");
        var body = document.GetProperty("paths").GetProperty("/examples/action").GetProperty("post").GetProperty("requestBody");
        Assert.Equal("Custom", body.GetProperty("description").GetString());
        var media = body.GetProperty("content").GetProperty("application/json");
        Assert.Equal("string", media.GetProperty("schema").GetProperty("type").GetString());
        Assert.True(media.GetProperty("examples").TryGetProperty("Default", out _));
    }

    private sealed class CustomExample : OpenApiExample
    {
        public override void SerializeAsV31(IOpenApiWriter writer) =>
            new OpenApiExample { Summary = "Serialized" }.SerializeAsV31(writer);
    }

    [Fact]
    public async Task OpenApi_InlineCustomExample_PreservesSerializer()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/component.json");
        var examples = document.GetProperty("paths").GetProperty("/examples/action").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("Application/Json").GetProperty("examples");
        Assert.Equal("Serialized", examples.GetProperty("Custom").GetProperty("summary").GetString());
    }

    [Theory]
    [InlineData("cleared")]
    [InlineData("exact")]
    public async Task OpenApi_ClearedWrappedMap_DiscardsObsoleteCollisions(string name)
    {
        var document = await _client.GetFromJsonAsync<JsonElement>($"/openapi/{name}.json");
        var examples = document.GetProperty("paths").GetProperty("/examples/overwrite").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
        Assert.Equal(name == "exact" ? 3 : 2, examples.EnumerateObject().Count());
        if (name == "exact") Assert.Equal("Original", examples.GetProperty("Auxiliary").GetProperty("summary").GetString());
        Assert.True(examples.TryGetProperty("Default", out _));
        Assert.Equal("Second overwrite provider", examples.GetProperty("Existing").GetProperty("summary").GetString());
    }

    [Fact]
    public async Task OpenApi_AmbiguousWrappedOverwrite_LeavesSharedValuesIntact()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/ambiguous.json");
        var examples = document.GetProperty("paths").GetProperty("/examples/overwrite").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
        Assert.Equal("Original", examples.GetProperty("Auxiliary").GetProperty("summary").GetString());
        Assert.Equal("Original", examples.GetProperty("Existing1").GetProperty("summary").GetString());
        Assert.False(examples.TryGetProperty("Existing", out _));
        Assert.True(examples.TryGetProperty("Default", out _));
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("replace")]
    [InlineData("edit")]
    [InlineData("mutate")]
    public async Task OpenApi_InterveningChange_ReappliesProviders(string registration)
    {
        var document = await _client.GetFromJsonAsync<JsonElement>($"/openapi/{registration}.json");
        var examples = document.GetProperty("paths").GetProperty("/examples/dictionary-overwrite").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
        Assert.Equal("Sunny", examples.GetProperty("SunnyExample").GetProperty("value").GetProperty("Summary").GetString());
        Assert.True(examples.TryGetProperty("RainyExample", out _));
    }

    [Fact]
    public async Task OpenApi_RestoredOriginalKey_OverwritesOnlyOnce()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/repeated.json");
        var examples = document.GetProperty("paths").GetProperty("/examples/null-overwrite").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
        Assert.Equal("Default", Assert.Single(examples.EnumerateObject()).Name);
        Assert.Equal("Cloudy", examples.GetProperty("Default").GetProperty("value").GetProperty("Summary").GetString());
    }

    [Theory]
    [InlineData("aliases")]
    [InlineData("repeated")]
    [InlineData("unrelated")]
    [InlineData("backing")]
    public async Task OpenApi_Aliases_MergeTheSharedOperationOnce(string registration)
    {
        var document = await _client.GetFromJsonAsync<JsonElement>($"/openapi/{registration}.json");
        var examples = document.GetProperty("components").GetProperty("pathItems").GetProperty("Shared").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
        Assert.Equal(registration == "unrelated" ? 3 : 2, examples.EnumerateObject().Count());
        Assert.Equal(registration == "unrelated", examples.TryGetProperty("Other", out _));
        Assert.False(examples.TryGetProperty("SunnyExample", out _));
        Assert.Equal("Original", examples.GetProperty("sunnyexample").GetProperty("summary").GetString());
        Assert.True(examples.TryGetProperty("RainyExample", out _));
    }

    [Fact]
    public async Task OpenApi_WrappedTurkishKeys_PreserveDistinctExamples()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/turkish.json");
        foreach (var (path, summary) in new[] { ("/examples/keep", "Second keep provider"), ("/examples/overwrite", "Second overwrite provider") })
        {
            var examples = document.GetProperty("paths").GetProperty(path).GetProperty("post")
                .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
            Assert.Equal("Uppercase", examples.GetProperty("EXISTING").GetProperty("summary").GetString());
            Assert.Equal(summary, examples.GetProperty("Existing").GetProperty("summary").GetString());
        }
    }

    [Theory]
    [InlineData("localpath")]
    [InlineData("pointerpath")]
    [InlineData("externalpath")]
    public async Task OpenApi_ReferencedPath_OnlyChangesOwnedOperations(string name)
    {
        var document = await _client.GetFromJsonAsync<JsonElement>($"/openapi/{name}.json");
        var path = document.GetProperty("paths").GetProperty("/rewritten");
        if (name == "externalpath")
            Assert.Equal("paths.json#/components/pathItems/Shared", path.GetProperty("$ref").GetString());
        else
        {
            var media = document.GetProperty("components").GetProperty("pathItems").GetProperty("Shared").GetProperty("post")
                .GetProperty("requestBody").GetProperty("content").GetProperty("application/json");
            Assert.True(media.GetProperty("examples").TryGetProperty("Default", out _));
        }
    }

    [Fact]
    public async Task OpenApi_CollisionWithoutWrite_PreservesSharedReference()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/collision.json");
        var body = document.GetProperty("paths").GetProperty("/examples/action").GetProperty("post").GetProperty("requestBody");
        Assert.Equal("#/components/requestBodies/Current", body.GetProperty("$ref").GetString());
        var current = document.GetProperty("components").GetProperty("requestBodies").GetProperty("Current");
        Assert.Equal("Later", current.GetProperty("description").GetString());
    }

    [Theory]
    [InlineData("unregistered", "Current")]
    [InlineData("pointerbody", "Current")]
    [InlineData("replaced", "Current")]
    [InlineData("chain", "Override")]
    public async Task OpenApi_LocalBody_UsesCurrentComponent(string name, string description)
    {
        var document = await _client.GetFromJsonAsync<JsonElement>($"/openapi/{name}.json");
        var body = document.GetProperty("paths").GetProperty("/examples/action").GetProperty("post").GetProperty("requestBody");
        Assert.True(body.GetProperty("required").GetBoolean());
        Assert.Equal(description, body.GetProperty("description").GetString());
        var media = body.GetProperty("content").GetProperty("application/json");
        Assert.Equal("integer", media.GetProperty("schema").GetProperty("type").GetString());
        Assert.True(media.GetProperty("examples").TryGetProperty("Default", out _));
    }

    [Fact]
    public async Task OpenApi_ExternalBody_KeepsRelativeSchemaInOriginalDocument()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/external.json");
        var body = document.GetProperty("paths").GetProperty("/examples/action").GetProperty("post").GetProperty("requestBody");
        Assert.Equal("shared.json#/components/requestBodies/Shared", body.GetProperty("$ref").GetString());
        Assert.Equal("integer", document.GetProperty("components").GetProperty("schemas").GetProperty("Order").GetProperty("type").GetString());
    }

    [Fact]
    public async Task OpenApi_ExternalFragment_KeepsExactSchemaReference()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/component.json");
        var content = document.GetProperty("paths").GetProperty("/examples/action").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content");
        var media = Assert.Single(content.EnumerateObject(), entry => entry.Value.TryGetProperty("examples", out _));
        Assert.Equal("schemas.json#Order", media.Value.GetProperty("schema").GetProperty("$ref").GetString());
    }

    [Fact]
    public async Task OpenApi_SharedBodyReference_OnlyAnnotatedActionGetsExamples()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/component.json");
        var paths = document.GetProperty("paths");
        var plain = paths.GetProperty("/examples/plain").GetProperty("post").GetProperty("requestBody");
        Assert.Equal("#/components/requestBodies/Shared", plain.GetProperty("$ref").GetString());
        var shared = document.GetProperty("components").GetProperty("requestBodies").GetProperty("Shared")
            .GetProperty("content").GetProperty("Application/Json");
        var original = shared.GetProperty("examples");
        Assert.Equal(2, original.EnumerateObject().Count());
        Assert.Equal("component", original.GetProperty("Named").GetProperty("value").GetProperty("source").GetString());
        Assert.Equal("component", shared.GetProperty("example").GetProperty("source").GetString());
        var body = paths.GetProperty("/examples/action").GetProperty("post").GetProperty("requestBody");
        Assert.Equal("Shared request", body.GetProperty("description").GetString());
        Assert.True(body.GetProperty("required").GetBoolean());
        var content = body.GetProperty("content");
        Assert.True(content.TryGetProperty("text/plain", out _));
        Assert.Single(content.EnumerateObject(), entry => entry.Name.Equals("application/json", StringComparison.OrdinalIgnoreCase));
        var examples = content.GetProperty("Application/Json").GetProperty("examples");
        Assert.True(examples.TryGetProperty("Default", out _));
        Assert.Equal("operation", examples.GetProperty("Existing").GetProperty("value").GetProperty("source").GetString());
        Assert.Equal("operation", examples.GetProperty("Named").GetProperty("value").GetProperty("source").GetString());
        Assert.Equal("Shared", examples.GetProperty("Named").GetProperty("summary").GetString());
    }

    [Fact]
    public async Task OpenApi_PrefixComparer_PreservesBothExistingValues()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/prefix.json");
        var examples = document.GetProperty("paths").GetProperty("/examples/action").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
        Assert.Equal("Reserved", examples.GetProperty("Existing").GetProperty("summary").GetString());
        Assert.Equal("original", examples.GetProperty("Existing2").GetProperty("value").GetProperty("source").GetString());
        Assert.True(examples.TryGetProperty("Default", out _));
    }

    [Theory]
    [InlineData("sorted")]
    [InlineData("concurrent")]
    [InlineData("list")]
    [InlineData("immutable")]
    [InlineData("immutable-sorted")]
    [InlineData("frozen")]
    [InlineData("dictionary")]
    [InlineData("ordered")]
    [InlineData("wrapped")]
    public async Task OpenApi_CaseInsensitiveKeys_RespectsOverwrite(string kind)
    {
        var document = await _client.GetFromJsonAsync<JsonElement>($"/openapi/{kind}.json");
        foreach (var (path, expected) in new[] { ("/examples/null-keep", "Original"), ("/examples/null-overwrite", "Cloudy") })
        {
            var examples = document.GetProperty("paths").GetProperty(path).GetProperty("post")
                .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
            var entry = Assert.Single(examples.EnumerateObject());
            Assert.Equal(expected == "Original" ? "default" : "Default", entry.Name);
            Assert.Equal(expected, entry.Value.GetProperty("value").GetProperty("Summary").GetString());
        }
    }

    [Fact]
    public async Task OpenApi_DictionaryOverwrite_UsesProviderKeySpelling()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/dictionary.json");
        foreach (var (path, key, expected) in new[]
        {
            ("/examples/dictionary-keep", "sunnyexample", "Original"),
            ("/examples/dictionary-overwrite", "SunnyExample", "Sunny")
        })
        {
            var examples = document.GetProperty("paths").GetProperty(path).GetProperty("post")
                .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
            Assert.Equal(2, examples.EnumerateObject().Count());
            Assert.True(examples.TryGetProperty("RainyExample", out _));
            Assert.Equal(expected, examples.GetProperty(key).GetProperty("value").GetProperty("Summary").GetString());
        }
    }

    [Fact]
    public async Task OpenApi_ReadOnlyOrdinalMap_PreservesDistinctSpellings()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/distinct.json");
        var examples = document.GetProperty("paths").GetProperty("/examples/action").GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
        Assert.Equal("Shared", examples.GetProperty("Default").GetProperty("summary").GetString());
        Assert.Equal("Lowercase", examples.GetProperty("default").GetProperty("summary").GetString());
        Assert.True(examples.TryGetProperty("Existing", out _));
    }

    [Theory]
    [InlineData("first", "second")]
    [InlineData("readonly", "readonly")]
    public async Task OpenApi_SharedExamples_PreservesOnlyCurrentDocument(string first, string second)
    {
        foreach (var name in new[] { first, second })
        {
            var document = await _client.GetFromJsonAsync<JsonElement>($"/openapi/{name}.json");
            var examples = document.GetProperty("paths").GetProperty("/examples/action").GetProperty("post")
                .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("examples");
            Assert.Equal("Shared", examples.GetProperty("Default").GetProperty("summary").GetString());
            Assert.Equal(name, examples.GetProperty("Existing").GetProperty("value").GetProperty("document").GetString());
            Assert.False(examples.TryGetProperty("Existing2", out _));
        }
        Assert.Equal("Default", Assert.Single(_shared).Key);
    }

    private sealed class LeadingSlashProvider : IApiDescriptionProvider
    {
        public int Order => int.MaxValue;

        public void OnProvidersExecuting(ApiDescriptionProviderContext context)
        {
            foreach (var description in context.Results)
                if (description.RelativePath == "examples/action")
                    description.RelativePath = "/examples/action";
        }

        public void OnProvidersExecuted(ApiDescriptionProviderContext context) { }
    }

    [Fact]
    public async Task OpenApi_LeadingSlashInApiExplorer_KeepsActionExamples()
    {
        var explorer = _app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>();
        Assert.Contains(explorer.ApiDescriptionGroups.Items.SelectMany(group => group.Items),
            description => description.RelativePath == "/examples/action");
        var media = await GetPostMediaAsync("/examples/action");
        var example = media.GetProperty("examples").GetProperty("Default").GetProperty("value");
        Assert.Equal("Cloudy", example.GetProperty("Summary").GetString());
    }

    private async Task<JsonElement> GetPostMediaAsync(string path)
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        return document.GetProperty("paths").GetProperty(path).GetProperty("post")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json");
    }

    [Theory]
    [InlineData("/examples/null-keep", "Default", "Original")]
    [InlineData("/examples/null-overwrite", "Default", "Cloudy")]
    [InlineData("/examples/dictionary-keep", "SunnyExample", "Original")]
    [InlineData("/examples/dictionary-overwrite", "SunnyExample", "Sunny")]
    public async Task OpenApi_NamedKeyCollision_RespectsOverwrite(string path, string key, string expected)
    {
        var media = await GetPostMediaAsync(path);
        var examples = media.GetProperty("examples");
        Assert.Equal(expected, examples.GetProperty(key).GetProperty("value").GetProperty("Summary").GetString());
        if (key == "SunnyExample")
            Assert.True(examples.TryGetProperty("RainyExample", out _));
        else
            Assert.Single(examples.EnumerateObject());
    }

    [Theory]
    [InlineData("/examples/empty")]
    [InlineData("/examples/unsupported-value")]
    [InlineData("/examples/null-only")]
    public async Task OpenApi_NoUsableExamples_LeavesSingularExampleUnchanged(string path)
    {
        var media = await GetPostMediaAsync(path);
        Assert.Equal("Original", media.GetProperty("example").GetProperty("summary").GetString());
        Assert.False(media.TryGetProperty("examples", out _));
    }

    [Theory]
    [InlineData("/examples/shared", "Cloudy")]
    [InlineData("/examples/exclusive", "Stormy")]
    public async Task OpenApi_DerivedPostAttribute_UsesProviderRegardlessOfOtherActions(string path, string summary)
    {
        var media = await GetPostMediaAsync(path);
        var example = media.GetProperty("examples").GetProperty("Default").GetProperty("value");
        Assert.Equal(summary, example.GetProperty("Summary").GetString());
    }

    [Fact]
    public async Task OpenApi_NullDictionaryReplacement_PreservesEarlierProvider()
    {
        var media = await GetPostMediaAsync("/examples/null-replacement");
        var example = media.GetProperty("examples").GetProperty("Default").GetProperty("value");
        Assert.Equal("Cloudy", example.GetProperty("Summary").GetString());
    }

    [Theory]
    [InlineData("/external/shared")]
    [InlineData("/external/exclusive")]
    [InlineData("/examples/derived-shared")]
    [InlineData("/examples/derived-exclusive")]
    public async Task OpenApi_OutsideDiscoveryScope_IgnoresSharedAndExclusiveProviders(string path)
    {
        var media = await GetPostMediaAsync(path);
        Assert.False(media.TryGetProperty("examples", out _));
    }

    [Fact]
    public async Task OpenApi_SharedProvider_SkipsUnsupportedVerb()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var path = document.GetProperty("paths").GetProperty("/verbs");
        var post = path.GetProperty("post").GetProperty("requestBody").GetProperty("content").GetProperty("application/json");
        var trace = path.GetProperty("trace").GetProperty("requestBody").GetProperty("content").GetProperty("application/json");
        Assert.True(post.GetProperty("examples").TryGetProperty("Default", out _));
        Assert.False(trace.TryGetProperty("examples", out _));
    }

    [Theory]
    [InlineData("/examples/keep", "Second keep provider")]
    [InlineData("/examples/overwrite", "Second overwrite provider")]
    public async Task OpenApi_MultipleProviders_PreservesOriginalAfterMerging(string path, string summary)
    {
        var media = await GetPostMediaAsync(path);
        Assert.False(media.TryGetProperty("example", out _));
        var examples = media.GetProperty("examples");
        Assert.Equal(summary, examples.GetProperty("Existing").GetProperty("summary").GetString());
        Assert.Equal("Original", examples.GetProperty("Existing2").GetProperty("value").GetProperty("summary").GetString());
        Assert.Equal("Cloudy", examples.GetProperty("Default").GetProperty("value").GetProperty("Summary").GetString());
    }

    [Fact]
    public async Task OpenApi_CollidingDocumentPaths_RequiresActionIdentity()
    {
        var internalDocument = await _client.GetFromJsonAsync<JsonElement>("/openapi/internal.json");
        var publicDocument = await _client.GetFromJsonAsync<JsonElement>("/openapi/public.json");

        static JsonElement Media(JsonElement document) =>
            document.GetProperty("paths").GetProperty("/examples/orders/{id}").GetProperty("post")
                .GetProperty("requestBody").GetProperty("content").GetProperty("application/json");

        var named = Assert.Single(Media(internalDocument).GetProperty("examples").EnumerateObject());
        Assert.Equal("Internal", named.Name);
        Assert.False(Media(publicDocument).TryGetProperty("examples", out _));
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

[ApiController]
[Route("external")]
public sealed class ExternalController : ControllerBase
{
    [HttpPost("shared"), RequestExample(typeof(NamedExamples))]
    public IActionResult Shared(NamedExampleDto input) => Ok(input);

    [HttpPost("exclusive"), RequestExample(typeof(ExternalController))]
    public IActionResult Exclusive(NamedExampleDto input) => Ok(input);

    public static IOpenApiExample Example => NamedExamples.Example;
}
