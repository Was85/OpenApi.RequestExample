using DemoApi.Dtos;
using DemoApi.RequestExamples;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace DemoApi.Controllers;

[ApiController]
public sealed class OrdersController : ControllerBase
{
    [HttpPost]
    [Route("Orders/Create")]
    [RequestExample(typeof(NamedExamples))]
    public IActionResult Create(NamedExampleDto input) => Ok(input);
}

[ApiController]
[Route("products")]
public sealed class RoutingController : ControllerBase
{
    [HttpPost]
    [Route(@"{id:regex(^\d+$)}")]
    [RequestExample(typeof(NamedExamples))]
    public IActionResult ById(int id, NamedExampleDto input) => Ok(input);

    [HttpPost]
    [AcceptVerbs("PUT", Route = "replace")]
    [RequestExample(typeof(NamedExamples))]
    public IActionResult Save(NamedExampleDto input) => Ok(input);

    [HttpPost("replace")]
    public IActionResult Unrelated(NamedExampleDto input) => Ok(input);

    [AcceptVerbs("POST", "PUT", Route = "multi")]
    [RequestExample(typeof(NamedExamples))]
    public IActionResult Multi(NamedExampleDto input) => Ok(input);

    [HttpPost]
    [Route("~/absolute")]
    [RequestExample(typeof(NamedExamples))]
    public IActionResult Absolute(NamedExampleDto input) => Ok(input);

    [HttpPost("/other")]
    [RequestExample(typeof(NamedExamples))]
    public IActionResult Other(NamedExampleDto input) => Ok(input);
}
