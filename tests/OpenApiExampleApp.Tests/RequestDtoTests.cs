using System.Text.Json;
using DemoApi.Dtos;

namespace OpenApiExampleApp.Tests;

public sealed class RequestDtoTests
{
    [Theory]
    [InlineData(typeof(WeatherForecastDto))]
    [InlineData(typeof(NamedExampleDto))]
    [InlineData(typeof(OverwriteExampleDto))]
    public void Deserialize_MissingSummary_ThrowsJsonException(Type requestType)
    {
        var exception = Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize("{}", requestType, JsonSerializerOptions.Web));

        Assert.Contains("summary", exception.Message, StringComparison.OrdinalIgnoreCase);
    }
}
