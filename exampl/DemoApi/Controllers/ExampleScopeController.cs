using DemoApi.Dtos;
using DemoApi.RequestExamples;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace DemoApi.Controllers;

[ApiController]
[Route("examples")]
[RequestExample(typeof(OverwriteExamples))]
public sealed class ExampleScopeController : ControllerBase
{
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

    [HttpPost("null-keep")]
    [RequestExample(typeof(NamedExamples), name: null)]
    public IActionResult NullName(NamedExampleDto input) => Ok(input);

    [HttpPost("null-overwrite")]
    [RequestExample(typeof(NamedExamples), name: null, overwriteExisting: true)]
    public IActionResult NullNameOverwrite(NamedExampleDto input) => Ok(input);

    [HttpPost("keep")]
    [RequestExample(typeof(NamedExamples))]
    [RequestExample(typeof(OverwriteExamples), name: "Existing")]
    public IActionResult Keep(NamedExampleDto input) => Ok(input);

    [HttpPost("overwrite")]
    [RequestExample(typeof(NamedExamples))]
    [RequestExample(typeof(OverwriteExamples), name: "Existing", overwriteExisting: true)]
    public IActionResult Overwrite(NamedExampleDto input) => Ok(input);
}
