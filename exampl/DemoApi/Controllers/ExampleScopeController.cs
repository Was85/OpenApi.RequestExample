using DemoApi.Dtos;
using DemoApi.RequestExamples;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;
using Microsoft.OpenApi;

namespace DemoApi.Controllers;

[ApiController]
[Route("examples")]
[RequestExample(typeof(OverwriteExamples))]
public sealed class ExampleScopeController : ControllerBase
{
    [AcceptVerbs("POST", "TRACE", Route = "/verbs")]
    [RequestExample(typeof(NamedExamples))]
    public IActionResult Verbs([FromBody] NamedExampleDto input) => Ok(input);

    [HttpPost("derived-shared"), DerivedExample(typeof(NamedExamples))]
    public IActionResult DerivedShared(NamedExampleDto input) => Ok(input);

    [HttpPost("derived-exclusive"), DerivedExample(typeof(ExampleScopeController))]
    public IActionResult DerivedExclusive(NamedExampleDto input) => Ok(input);

    public static IOpenApiExample Example => NamedExamples.Example;

    [HttpPost("plain")]
    public IActionResult Plain(NamedExampleDto input) => Ok(input);

    [HttpPost("action")]
    [RequestExample(typeof(NamedExamples))]
    public IActionResult ActionExample(NamedExampleDto input) => Ok(input);
}

[ApiController]
[Route("examples")]
public sealed class ExampleMergeController : ControllerBase
{
    [HttpPost("dictionary-keep")]
    [RequestExample(typeof(BasicExamples))]
    public IActionResult KeepDictionary(NamedExampleDto input) => Ok(input);

    [HttpPost("dictionary-overwrite")]
    [RequestExample(typeof(BasicExamples), overwriteExisting: true)]
    public IActionResult OverwriteDictionary(NamedExampleDto input) => Ok(input);

    [HttpPost("empty")]
    [RequestExample(typeof(ExampleMergeController), nameof(EmptyExamples))]
    public IActionResult EmptyProvider(NamedExampleDto input) => Ok(input);

    public static IDictionary<string, Microsoft.OpenApi.IOpenApiExample> EmptyExamples =>
        new Dictionary<string, Microsoft.OpenApi.IOpenApiExample>();

    [HttpPost("unsupported-value")]
    [RequestExample(typeof(ExampleMergeController), nameof(UnsupportedValue))]
    public IActionResult UnsupportedProviderValue(NamedExampleDto input) => Ok(input);

    public static object UnsupportedValue => "not an OpenAPI example";

    [HttpPost("null-only")]
    [RequestExample(typeof(ExampleMergeController), nameof(NullEntries))]
    public IActionResult NullOnly(NamedExampleDto input) => Ok(input);

    [HttpPost("null-replacement")]
    [RequestExample(typeof(NamedExamples))]
    [RequestExample(typeof(ExampleMergeController), nameof(NullEntries), overwriteExisting: true)]
    public IActionResult NullReplacement(NamedExampleDto input) => Ok(input);

    public static IDictionary<string, IOpenApiExample?> NullEntries =>
        new Dictionary<string, IOpenApiExample?> { ["Default"] = null };

    [Submit("shared")]
    [RequestExample(typeof(NamedExamples))]
    public IActionResult Shared(NamedExampleDto input) => Ok(input);

    [Submit("exclusive")]
    [RequestExample(typeof(ExampleMergeController), nameof(ExclusiveExample))]
    public IActionResult Exclusive(NamedExampleDto input) => Ok(input);

    public static IOpenApiExample ExclusiveExample => OverwriteExamples.Example;

    [HttpPost("null-keep")]
    [RequestExample(typeof(NamedExamples), name: null)]
    public IActionResult NullName(NamedExampleDto input) => Ok(input);

    [HttpPost("null-overwrite")]
    [RequestExample(typeof(NamedExamples), name: null, overwriteExisting: true)]
    public IActionResult NullNameOverwrite(NamedExampleDto input) => Ok(input);

    [HttpPost("keep")]
    [RequestExample(typeof(NamedExamples))]
    [RequestExample(typeof(ExampleMergeController), nameof(KeepExample), name: "Existing")]
    public IActionResult Keep(NamedExampleDto input) => Ok(input);

    [HttpPost("overwrite")]
    [RequestExample(typeof(NamedExamples))]
    [RequestExample(typeof(ExampleMergeController), nameof(ReplaceExample), name: "Existing", overwriteExisting: true)]
    public IActionResult Overwrite(NamedExampleDto input) => Ok(input);

    public static IOpenApiExample KeepExample => new OpenApiExample { Summary = "Second keep provider" };
    public static IOpenApiExample ReplaceExample => new OpenApiExample { Summary = "Second overwrite provider" };

    [ApiExplorerSettings(GroupName = "public")]
    [HttpPost("orders/{id:int}")]
    [RequestExample(typeof(NamedExamples), name: "Public")]
    public IActionResult PublicOrder(int id, NamedExampleDto input) => Ok(input);

    [ApiExplorerSettings(GroupName = "internal")]
    [HttpPost("orders/{id:guid}")]
    [RequestExample(typeof(OverwriteExamples), name: "Internal")]
    public IActionResult InternalOrder(Guid id, NamedExampleDto input) => Ok(input);
}

public sealed class SubmitAttribute(string template) : HttpPostAttribute(template);

public sealed class DerivedExampleAttribute(Type provider) : RequestExampleAttribute(provider);
