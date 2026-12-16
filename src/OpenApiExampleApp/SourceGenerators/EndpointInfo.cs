using Microsoft.CodeAnalysis;

public class EndpointInfo
{
    /// <summary>
    /// The route path for the endpoint (e.g., "/LogAPI/api/LogEvent").
    /// </summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// The HTTP operation type (e.g., "Get", "Post", "Put", "Delete").
    /// </summary>
    public string OperationType { get; set; } = string.Empty;

    /// <summary>
    /// The name of the example in the OpenAPI Examples dictionary (e.g., "LogEvent Example").
    /// </summary>
    public string ExampleName { get; set; } = string.Empty;

    /// <summary>
    /// The fully qualified type name of the example provider class (e.g., "Namespace.LogEventExamples").
    /// </summary>
    public string ExampleType { get; set; } = string.Empty;

    /// <summary>
    /// The name of the static property on the example provider class (e.g., "Example").
    /// </summary>
    public string ExampleProviderProperty { get; set; } = string.Empty;

    /// <summary>
    /// The method symbol representing the endpoint. Used for diagnostics.
    /// </summary>
    public ISymbol? Symbol { get; set; }

    /// <summary>
    /// The Overwrite flag provides flexibility to control when examples should be replaced.
    /// </summary>
    public bool OverwriteExisting { get; set; }
}
