using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
            "Cannot generate a request example for '{0}'. Specify a supported HTTP verb on the action.",
            "OpenApiExample", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor s_invalidExampleType = new(
            "GEN004", "Incompatible example provider type",
            "Property '{0}' of type '{1}' cannot supply IOpenApiExample or IDictionary<string, IOpenApiExample>",
            "OpenApiExample", DiagnosticSeverity.Error, isEnabledByDefault: true);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var targets = context.SyntaxProvider.ForAttributeWithMetadataName(
                "OpenApiExampleApp.Attributes.RequestExampleAttribute",
                static (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax,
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

            context.RegisterSourceOutput(targets.Collect(), GenerateTransformer);
        }

        private static void GenerateTransformer(SourceProductionContext context, ImmutableArray<GeneratorAttributeSyntaxContext> targets)
        {
            var providers = new HashSet<string>();
            var resolver = new StringBuilder();
            foreach (var target in targets)
            {
                if (target.TargetSymbol is not IMethodSymbol method) continue;
                if (!method.GetAttributes().Any(IsSupportedVerb))
                {
                    context.ReportDiagnostic(Diagnostic.Create(s_unsupportedVerb, method.Locations.FirstOrDefault(), method.Name));
                    continue;
                }

                foreach (var attribute in target.Attributes)
                {
                    var arguments = attribute.ConstructorArguments;
                    if (arguments.Length == 0 || arguments[0].Value is not INamedTypeSymbol provider) continue;
                    var property = arguments.Length > 1 ? arguments[1].Value as string : "Example";
                    var member = property == null ? null : provider.GetMembers(property).OfType<IPropertySymbol>()
                        .FirstOrDefault(p => p.IsStatic && p.GetMethod != null);
                    if (member == null || property == null)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(s_missingProperty, method.Locations.FirstOrDefault(), property, provider));
                        continue;
                    }

                    if (!CanSupplyExamples(target.SemanticModel.Compilation, member.Type))
                    {
                        var location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation();
                        context.ReportDiagnostic(Diagnostic.Create(s_invalidExampleType, location, member, member.Type));
                        continue;
                    }

                    var type = provider.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    if (!providers.Add(type + "." + property)) continue;
                    var literal = SymbolDisplay.FormatLiteral(property, quote: true);
                    resolver.AppendLine($"        if (attribute.ExampleProviderType == typeof({type}) && attribute.ExampleProviderProperty == {literal})");
                    resolver.AppendLine($"            return {type}.@{property};");
                }
            }

            var source = $$"""
                #nullable enable
                using System.Collections.Generic;
                using System.Net.Http;
                using System.Threading;
                using System.Threading.Tasks;
                using Microsoft.AspNetCore.OpenApi;
                using Microsoft.OpenApi;
                using OpenApiExampleApp.Attributes;

                public class GeneratedOpenApiDocumentTransformer : IOpenApiDocumentTransformer
                {
                    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
                    {
                        // API Explorer resolves each MVC selector into its own path and HTTP method.
                        foreach (var group in context.DescriptionGroups)
                        foreach (var description in group.Items)
                        {
                            if (description.ActionDescriptor is not global::Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor action ||
                                description.RelativePath is not string path || description.HttpMethod is not string verb ||
                                verb.ToUpperInvariant() is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE") ||
                                !document.Paths.TryGetValue("/" + path, out var item) ||
                                item.Operations is not { } operations ||
                                !operations.TryGetValue(new HttpMethod(verb), out var operation) ||
                                operation.RequestBody?.Content is not { } content ||
                                !content.TryGetValue("application/json", out var mediaType))
                                continue;

                            // DescriptionGroups can also contain actions from another document at the same path.
                            if (operation.Metadata?.TryGetValue("x-aspnetcore-id", out var id) == true && !action.Id.Equals(id))
                                continue;

                            if (!SupportsVerb(action.MethodInfo, verb)) continue;

                            // MVC endpoint metadata also contains controller attributes. Only actions register providers.
                            IDictionary<string, IOpenApiExample>? examples = null;
                            foreach (RequestExampleAttribute attribute in action.MethodInfo.GetCustomAttributes(
                                typeof(RequestExampleAttribute), inherit: false))
                            {
                                var provider = GetExamples(attribute);
                                if (provider is IDictionary<string, IOpenApiExample> named)
                                {
                                    foreach (var pair in named)
                                    {
                                        examples ??= mediaType.Examples ??= new Dictionary<string, IOpenApiExample>();
                                        if (attribute.OverwriteExisting || !examples.ContainsKey(pair.Key))
                                            examples[pair.Key] = pair.Value;
                                    }
                                }
                                else if (provider is IOpenApiExample single)
                                {
                                    examples ??= mediaType.Examples ??= new Dictionary<string, IOpenApiExample>();
                                    if (attribute.OverwriteExisting || !examples.ContainsKey(attribute.Name))
                                        examples[attribute.Name] = single;
                                }
                            }

                            // Reserve a unique key only after every provider has claimed its names.
                            if (examples is not null && mediaType.Example is { } existing)
                            {
                                var key = "Existing";
                                for (var suffix = 2; examples.ContainsKey(key); suffix++)
                                    key = "Existing" + suffix;
                                examples.Add(key, new global::Microsoft.OpenApi.OpenApiExample { Value = existing });
                                mediaType.Example = null;
                            }
                        }
                        return Task.CompletedTask;
                    }

                    private static bool SupportsVerb(global::System.Reflection.MethodInfo method, string verb)
                    {
                        foreach (var attribute in method.GetCustomAttributes(typeof(global::Microsoft.AspNetCore.Mvc.Routing.IActionHttpMethodProvider), false))
                        {
                            if (attribute is not global::Microsoft.AspNetCore.Mvc.Routing.IActionHttpMethodProvider provider ||
                                attribute.GetType().Name is not ("HttpGetAttribute" or "HttpPostAttribute" or "HttpPutAttribute"
                                    or "HttpDeleteAttribute" or "HttpPatchAttribute" or "AcceptVerbsAttribute"))
                                continue;

                            foreach (var declared in provider.HttpMethods)
                                if (string.Equals(declared, verb, global::System.StringComparison.OrdinalIgnoreCase))
                                    return true;
                        }
                        return false;
                    }

                    private static object? GetExamples(RequestExampleAttribute attribute)
                    {
                {{resolver}}
                        return null;
                    }
                }
                """;
            context.AddSource("GeneratedOpenApiDocumentTransformer", SourceText.From(source, Encoding.UTF8));
        }

        private static bool CanSupplyExamples(Compilation compilation, ITypeSymbol type)
        {
            var example = compilation.GetTypeByMetadataName("Microsoft.OpenApi.IOpenApiExample");
            var dictionary = compilation.GetTypeByMetadataName("System.Collections.Generic.IDictionary`2");
            if (example == null || dictionary == null) return false;

            var named = dictionary.Construct(compilation.GetSpecialType(SpecialType.System_String), example);
            return CanMatch(example) || CanMatch(named);

            // An object or interface can still hold a valid runtime value.
            bool CanMatch(ITypeSymbol destination)
            {
                var conversion = compilation.ClassifyConversion(type, destination);
                return conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing || conversion.IsDynamic;
            }
        }

        private static bool IsSupportedVerb(AttributeData attribute)
        {
            if (attribute.AttributeClass?.Name is "HttpGetAttribute" or "HttpPostAttribute" or "HttpPutAttribute"
                or "HttpDeleteAttribute" or "HttpPatchAttribute" or "HttpHeadAttribute" or "HttpOptionsAttribute")
                return true;

            if (attribute.AttributeClass?.Name != "AcceptVerbsAttribute" || attribute.ConstructorArguments.Length != 1)
                return false;

            var argument = attribute.ConstructorArguments[0];
            return argument.Kind == TypedConstantKind.Array
                ? !argument.IsNull && argument.Values.Any(IsSupportedMethod)
                : IsSupportedMethod(argument);
        }

        private static bool IsSupportedMethod(TypedConstant argument) =>
            (argument.Value as string)?.ToUpperInvariant() is "GET" or "POST" or "PUT" or "DELETE" or "PATCH" or "HEAD" or "OPTIONS";
    }
}
