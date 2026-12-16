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
