namespace DemoApi.Dtos;

public class WeatherForecastDto
{
    public DateTime Date { get; set; }
    public int TemperatureC { get; set; }
    public required string Summary { get; set; }
}