using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace OpenApiExampleApp.SourceGenerators
{
    [Generator]
    public class OpenApiExampleSourceGenerator : IIncrementalGenerator
    {
        private static readonly DiagnosticDescriptor s_missingProperty = new(
            "GEN001", "Example Not Found",
            "The example provider '{0}' does not exist on the type '{1}'",
            "OpenApiExample", DiagnosticSeverity.Error, isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor s_nullProvider = new(
            "GEN002", "Missing request example provider",
            "RequestExample requires a non-null provider type. Use typeof(YourExampleProvider).",
            "OpenApiExample", DiagnosticSeverity.Error, isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor s_unsupportedVerb = new(
            "GEN003", "Unsupported request example action",
            "Cannot generate a request example for '{0}'. Specify one supported HTTP verb on the action.",
            "OpenApiExample", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var targets = context.SyntaxProvider.ForAttributeWithMetadataName(
                "OpenApiExampleApp.Attributes.RequestExampleAttribute",
                static (_, _) => true,
                static (ctx, _) => ctx);

            context.RegisterSourceOutput(targets, static (spc, target) =>
            {
                foreach (var attribute in target.Attributes)
                {
                    if (attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].IsNull)
                    {
                        var location = attribute.ApplicationSyntaxReference?.GetSyntax(spc.CancellationToken).GetLocation();
                        spc.ReportDiagnostic(Diagnostic.Create(s_nullProvider, location));
                    }
                }
            });

            var endpoints = targets.Select(static (target, _) => GetEndpointInfo(target));
            var compilationAndEndpoints = context.CompilationProvider.Combine(endpoints.Collect());

            context.RegisterSourceOutput(compilationAndEndpoints, (spc, source) => Execute(source.Left, source.Right, spc));
        }

        private static EndpointInfo? GetEndpointInfo(GeneratorAttributeSyntaxContext context)
        {
            if (context.TargetSymbol is not IMethodSymbol methodSymbol)
            {
                return null;
            }

            var attributeData = context.Attributes[0];
            if (attributeData.ConstructorArguments.Length == 0)
            {
                return null;
            }

            // Extract positional arguments (only exampleType is mandatory)
            var exampleType = attributeData.ConstructorArguments[0].Value?.ToString();
            if (exampleType == null) return null;

            // Handle named arguments with fallback to constructor arguments or defaults
            var exampleProviderProperty = GetArgumentValue(attributeData, "exampleProviderProperty", 1, "Example");
            var exampleName = GetArgumentValue(attributeData, "name", 2, "Default");
            var overwriteExisting = GetArgumentValue(attributeData, "overwriteExisting", 3, false);
            
            var endPointInfo = new EndpointInfo
            {
                Path = ExtractRoute(methodSymbol),
                OperationType = GetOperationType(methodSymbol),
                ExampleName = exampleName,
                ExampleType = exampleType,
                ExampleProviderProperty = exampleProviderProperty,
                OverwriteExisting = overwriteExisting,
                Symbol = methodSymbol
            };

            return endPointInfo;
        }

        /// <summary>
        /// Helper method to get argument values with fallback logic
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="attributeData"></param>
        /// <param name="namedArgument"></param>
        /// <param name="position"></param>
        /// <param name="defaultValue"></param>
        /// <returns></returns>
        private static T GetArgumentValue<T>(
            AttributeData attributeData,
            string namedArgument, 
            int position,
            T defaultValue)
        {
            if (attributeData.NamedArguments.FirstOrDefault(kv => kv.Key == namedArgument).Value.Value is T named)
            {
                return named;
            }

            return attributeData.ConstructorArguments.Length > position &&
                   attributeData.ConstructorArguments[position].Value is T value
                ? value
                : defaultValue;
        }

        private static void Execute(Compilation compilation, ImmutableArray<EndpointInfo?> endpoints, SourceProductionContext context)
        {
            var source = GenerateOpenApiTransformer(context, compilation, endpoints);
            context.AddSource("GeneratedOpenApiDocumentTransformer", SourceText.From(source, Encoding.UTF8));
        }

        private static string GenerateOpenApiTransformer(SourceProductionContext context,Compilation compilation, ImmutableArray<EndpointInfo?> endpoints)
        {
            var sb = new StringBuilder();

            sb.AppendLine("using Microsoft.OpenApi;");
            sb.AppendLine("using System.Collections.Generic;");
            sb.AppendLine("using Microsoft.AspNetCore.OpenApi;");
            sb.AppendLine("using System.Threading;");
            sb.AppendLine("using System.Threading.Tasks;");
            sb.AppendLine("using System.Net.Http;");

            sb.AppendLine("public class GeneratedOpenApiDocumentTransformer : IOpenApiDocumentTransformer");
            sb.AppendLine("{");
            sb.AppendLine("    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)");
            sb.AppendLine("    {");

            foreach (var endpoint in endpoints)
            {
                if (endpoint == null) continue;
                if (endpoint.OperationType.Length == 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(s_unsupportedVerb,
                        endpoint.Symbol?.Locations.FirstOrDefault(), endpoint.Symbol?.Name));
                    continue;
                }

                if (IsRequestExampleApplicable(endpoint.OperationType) == false)
                {
                    // Skip HEAD and OPTIONS methods
                    continue;
                }
                
                if (HasStaticProperty(endpoint.ExampleType, endpoint.ExampleProviderProperty, compilation) == false)
                {
                    context.ReportDiagnostic(Diagnostic.Create(s_missingProperty,
                        endpoint.Symbol?.Locations.FirstOrDefault(), endpoint.ExampleProviderProperty, endpoint.ExampleType));

                    continue;
                }

                sb.AppendLine($"        // Adding example(s) for {endpoint.Path} ({endpoint.OperationType})");
                sb.AppendLine($"        if (document.Paths.ContainsKey(\"{endpoint.Path}\"))");
                sb.AppendLine("        {");

                sb.AppendLine($"            if (document.Paths[\"{endpoint.Path}\"].Operations?.TryGetValue(HttpMethod.{endpoint.OperationType}, out var operation) == true &&");
                sb.AppendLine("                operation.RequestBody?.Content?.TryGetValue(\"application/json\", out var mediaType) == true)");
                sb.AppendLine("            {");
                sb.AppendLine("                var examples = mediaType.Examples ??= new Dictionary<string, IOpenApiExample>();");

                // Check if the ExampleProviderProperty is a dictionary of examples
                sb.AppendLine($"                var exampleProvider = {endpoint.ExampleType}.{endpoint.ExampleProviderProperty};");
                sb.AppendLine("                if (exampleProvider is IDictionary<string, IOpenApiExample> exampleDict)");
                sb.AppendLine("                {");
                sb.AppendLine("                    foreach (var kvp in exampleDict)");
                sb.AppendLine("                    {");

                // Overwrite logic for multiple examples
                if (endpoint.OverwriteExisting)
                {
                    sb.AppendLine("                        if (examples.ContainsKey(kvp.Key))");
                    sb.AppendLine("                        {");
                    sb.AppendLine("                            examples.Remove(kvp.Key);");
                    sb.AppendLine("                        }");
                    sb.AppendLine("                        examples.Add(kvp.Key, kvp.Value);");
                }
                else
                {
                    sb.AppendLine("                        if (!examples.ContainsKey(kvp.Key))");
                    sb.AppendLine("                        {");
                    sb.AppendLine("                            examples.Add(kvp.Key, kvp.Value);");
                    sb.AppendLine("                        }");
                }
                sb.AppendLine("                    }");
                sb.AppendLine("                }");
                sb.AppendLine("                else if (exampleProvider is IOpenApiExample singleExample)");
                sb.AppendLine("                {");

                // Overwrite logic for single example
                if (endpoint.OverwriteExisting)
                {
                    sb.AppendLine($"                    if (examples.ContainsKey(\"{endpoint.ExampleName}\"))");
                    sb.AppendLine("                    {");
                    sb.AppendLine($"                        examples.Remove(\"{endpoint.ExampleName}\");");
                    sb.AppendLine("                    }");
                    sb.AppendLine($"                    examples.Add(\"{endpoint.ExampleName}\", singleExample);");
                }
                else
                {
                    sb.AppendLine($"                    if (!examples.ContainsKey(\"{endpoint.ExampleName}\"))");
                    sb.AppendLine("                    {");
                    sb.AppendLine($"                        examples.Add(\"{endpoint.ExampleName}\", singleExample);");
                    sb.AppendLine("                    }");
                }
                sb.AppendLine("                }");

                // OpenAPI forbids emitting both example and examples on the same media type.
                sb.AppendLine("                if (mediaType.Example is { } existing)");
                sb.AppendLine("                {");
                sb.AppendLine("                    var key = \"Existing\";");
                sb.AppendLine("                    for (int suffix = 2; examples.ContainsKey(key); suffix++)");
                sb.AppendLine("                        key = \"Existing\" + suffix;");
                sb.AppendLine("                    examples.Add(key, new global::Microsoft.OpenApi.OpenApiExample { Value = existing });");
                sb.AppendLine("                    mediaType.Example = null;");
                sb.AppendLine("                }");
                sb.AppendLine("            }");
                sb.AppendLine("        }");

            }

            sb.AppendLine("        return Task.CompletedTask;");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            return sb.ToString();
        }

        private static bool HasStaticProperty(string typeName, string propertyName, Compilation compilation)
        {
            var type = compilation.GetTypeByMetadataName(typeName);
            return type?.GetMembers(propertyName).FirstOrDefault() is IPropertySymbol property && property.IsStatic;
        }

        private static string RemoveControllerSuffix(string typeName)
        {
            const string controllerSuffix = "Controller";
            if (typeName.EndsWith(controllerSuffix))
            {
                return typeName.Substring(0, typeName.Length - controllerSuffix.Length);
            }
            return typeName;
        }

        private static string GetOperationType(IMethodSymbol methodSymbol)
        {
            var attributes = methodSymbol.GetAttributes();
            if (attributes.Any(attr => attr.AttributeClass?.Name == "HttpGetAttribute"))
            {
                return "Get";
            }

            if (attributes.Any(attr => attr.AttributeClass?.Name == "HttpPostAttribute"))
            {
                return "Post";
            }

            if (attributes.Any(attr => attr.AttributeClass?.Name == "HttpPutAttribute"))
            {
                return "Put";
            }

            if (attributes.Any(attr => attr.AttributeClass?.Name == "HttpDeleteAttribute"))
            {
                return "Delete";
            }

            if (attributes.Any(attr => attr.AttributeClass?.Name == "HttpPatchAttribute"))
            {
                return "Patch";
            }

            if (attributes.Any(attr => attr.AttributeClass?.Name == "HttpHeadAttribute"))
            {
                return "Head";
            }

            if (attributes.Any(attr => attr.AttributeClass?.Name == "HttpOptionsAttribute"))
            {
                return "Options";
            }

            var acceptVerbs = attributes.FirstOrDefault(attr => attr.AttributeClass?.Name == "AcceptVerbsAttribute");
            if (acceptVerbs == null || acceptVerbs.ConstructorArguments.Length != 1) return string.Empty;

            var argument = acceptVerbs.ConstructorArguments[0];
            if (argument.Kind == TypedConstantKind.Array)
            {
                if (argument.IsNull || argument.Values.Length != 1) return string.Empty;
                argument = argument.Values[0];
            }

            return (argument.Value as string)?.ToUpperInvariant() switch
            {
                "GET" => "Get",
                "POST" => "Post",
                "PUT" => "Put",
                "DELETE" => "Delete",
                "PATCH" => "Patch",
                "HEAD" => "Head",
                "OPTIONS" => "Options",
                _ => string.Empty
            };
        }

        private static string ExtractRoute(IMethodSymbol methodSymbol)
        {
            var controllerSymbol = methodSymbol.ContainingType;

            // Get controller-level route if present
            var controllerRoute = controllerSymbol.GetAttributes()
                .FirstOrDefault(attr => attr.AttributeClass?.Name == "RouteAttribute")
                ?.ConstructorArguments.FirstOrDefault().Value?.ToString();

            // Handle token replacement (e.g., [controller])
            if (controllerRoute != null && !string.IsNullOrWhiteSpace(controllerRoute))
            {
                controllerRoute = controllerRoute.Replace("[controller]", RemoveControllerSuffix(controllerSymbol.Name));
            }

            // Get method-level route if present
            var methodRouteAttribute = methodSymbol.GetAttributes()
                .FirstOrDefault(attr => attr.AttributeClass?.Name == "HttpGetAttribute" ||
                                        attr.AttributeClass?.Name == "HttpPostAttribute" ||
                                        attr.AttributeClass?.Name == "HttpPutAttribute" ||
                                        attr.AttributeClass?.Name == "HttpDeleteAttribute" ||
                                        attr.AttributeClass?.Name == "HttpPatchAttribute" ||  
                                        attr.AttributeClass?.Name == "HttpHeadAttribute" ||   
                                        attr.AttributeClass?.Name == "HttpOptionsAttribute"); 

            var methodRoute = methodRouteAttribute?.ConstructorArguments.FirstOrDefault().Value?.ToString()
                ?? methodSymbol.GetAttributes().FirstOrDefault(attr => attr.AttributeClass?.Name == "AcceptVerbsAttribute")
                    ?.NamedArguments.FirstOrDefault(pair => pair.Key == "Route").Value.Value as string
                ?? methodSymbol.GetAttributes().FirstOrDefault(attr => attr.AttributeClass?.Name == "RouteAttribute")
                    ?.ConstructorArguments.FirstOrDefault().Value as string;

            // Construct full route: Controller Route + Method Route
            if (controllerRoute != null && !string.IsNullOrWhiteSpace(controllerRoute) && methodRoute != null && !string.IsNullOrWhiteSpace(methodRoute))
            {
                return $"/{controllerRoute.TrimEnd('/')}/{methodRoute.TrimStart('/')}";
            }

            if (controllerRoute != null && !string.IsNullOrWhiteSpace(controllerRoute))
            {
                return $"/{controllerRoute.TrimEnd('/')}";
            }

            if (methodRoute != null && !string.IsNullOrWhiteSpace(methodRoute))
            {
                return $"/{RemoveControllerSuffix(controllerSymbol.Name)}/{methodRoute.TrimStart('/')}";
            }

            // Fallback: Infer from controller name and method name
            return $"/{RemoveControllerSuffix(controllerSymbol.Name)}/{methodSymbol.Name}";
        }

        private static bool IsRequestExampleApplicable(string operationType)
        {
            // Exclude HEAD and OPTIONS as they don't typically have request bodies
            return operationType != "Head" && operationType != "Options";
        }
    }
}
