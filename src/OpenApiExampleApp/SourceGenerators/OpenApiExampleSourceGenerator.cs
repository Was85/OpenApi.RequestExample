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

            context.RegisterSourceOutput(targets.Collect(), GenerateTransformer);
        }

        private static void GenerateTransformer(SourceProductionContext context, ImmutableArray<GeneratorAttributeSyntaxContext> targets)
        {
            var providers = new HashSet<string>();
            var resolver = new StringBuilder();
            foreach (var target in targets)
            {
                if (target.TargetSymbol is not IMethodSymbol method) continue;
                var verbs = method.GetAttributes().SelectMany(GetVerbs).ToArray();
                if (!verbs.Any(verb => verb is "GET" or "POST" or "PUT" or "DELETE" or "PATCH"))
                {
                    if (verbs.Length > 0 && verbs.All(verb => verb is "HEAD" or "OPTIONS")) continue;
                    context.ReportDiagnostic(Diagnostic.Create(s_unsupportedVerb, method.Locations.FirstOrDefault(), method.Name));
                    continue;
                }

                foreach (var attribute in target.Attributes)
                {
                    var arguments = attribute.ConstructorArguments;
                    if (arguments.Length == 0) continue;
                    var location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation();
                    if (arguments[0].IsNull)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(s_nullProvider, location));
                        continue;
                    }

                    if (arguments[0].Value is not ITypeSymbol provider) continue;
                    var property = arguments.Length > 1 ? arguments[1].Value as string : "Example";
                    var member = property == null || provider is not INamedTypeSymbol { IsUnboundGenericType: false }
                        ? null : provider.GetMembers(property).OfType<IPropertySymbol>()
                        .FirstOrDefault(p => p.IsStatic && p.GetMethod != null);
                    if (member == null || property == null)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(s_missingProperty, location, property, provider));
                        continue;
                    }

                    if (!CanSupplyExamples(target.SemanticModel.Compilation, member.Type))
                    {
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
                public class GeneratedOpenApiDocumentTransformer : global::Microsoft.AspNetCore.OpenApi.IOpenApiDocumentTransformer
                {
                    public global::System.Threading.Tasks.Task TransformAsync(
                        global::Microsoft.OpenApi.OpenApiDocument document,
                        global::Microsoft.AspNetCore.OpenApi.OpenApiDocumentTransformerContext context,
                        global::System.Threading.CancellationToken cancellationToken)
                    {
                        // API Explorer includes controllers from every application part. This generator
                        // only discovers attributes on methods declared in its own compilation.
                        var compilationAssembly = global::System.Reflection.Assembly.GetExecutingAssembly();
                        foreach (var group in context.DescriptionGroups)
                        foreach (var description in group.Items)
                        {
                            if (description.ActionDescriptor is not global::Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor action ||
                                action.MethodInfo.Module.Assembly != compilationAssembly ||
                                description.RelativePath is not string path || description.HttpMethod is not string verb ||
                                verb.ToUpperInvariant() is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE") ||
                                !document.Paths.TryGetValue("/" + path, out var item) ||
                                item.Operations is not { } operations ||
                                !operations.TryGetValue(new global::System.Net.Http.HttpMethod(verb), out var operation) ||
                                operation.RequestBody?.Content is not { } content ||
                                !content.TryGetValue("application/json", out var mediaType))
                                continue;

                            // DescriptionGroups can also contain actions from another document at the same path.
                            if (operation.Metadata?.TryGetValue("x-aspnetcore-id", out var id) != true || !action.Id.Equals(id))
                                continue;

                            if (!SupportsVerb(action.MethodInfo, verb)) continue;

                            // MVC endpoint metadata also contains controller attributes. Only actions register providers.
                            global::System.Collections.Generic.IDictionary<string, global::Microsoft.OpenApi.IOpenApiExample>? examples = null;
                            foreach (global::OpenApiExampleApp.Attributes.RequestExampleAttribute attribute in action.MethodInfo.GetCustomAttributes(
                                typeof(global::OpenApiExampleApp.Attributes.RequestExampleAttribute), inherit: false))
                            {
                                // Reflection returns subclasses too, unlike ForAttributeWithMetadataName.
                                if (attribute.GetType() != typeof(global::OpenApiExampleApp.Attributes.RequestExampleAttribute)) continue;
                                var provider = GetExamples(attribute);
                                if (provider is global::System.Collections.Generic.IDictionary<string, global::Microsoft.OpenApi.IOpenApiExample> named)
                                {
                                    foreach (var pair in named)
                                    {
                                        if (pair.Value is null) continue;
                                        examples ??= mediaType.Examples ??= new global::System.Collections.Generic.Dictionary<string, global::Microsoft.OpenApi.IOpenApiExample>();
                                        if (attribute.OverwriteExisting || !examples.ContainsKey(pair.Key))
                                            examples[pair.Key] = pair.Value;
                                    }
                                }
                                else if (provider is global::Microsoft.OpenApi.IOpenApiExample single)
                                {
                                    examples ??= mediaType.Examples ??= new global::System.Collections.Generic.Dictionary<string, global::Microsoft.OpenApi.IOpenApiExample>();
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
                        return global::System.Threading.Tasks.Task.CompletedTask;
                    }

                    private static bool SupportsVerb(global::System.Reflection.MethodInfo method, string verb)
                    {
                        var attributeType = verb.ToUpperInvariant() switch
                        {
                            "GET" => typeof(global::Microsoft.AspNetCore.Mvc.HttpGetAttribute),
                            "POST" => typeof(global::Microsoft.AspNetCore.Mvc.HttpPostAttribute),
                            "PUT" => typeof(global::Microsoft.AspNetCore.Mvc.HttpPutAttribute),
                            "DELETE" => typeof(global::Microsoft.AspNetCore.Mvc.HttpDeleteAttribute),
                            "PATCH" => typeof(global::Microsoft.AspNetCore.Mvc.HttpPatchAttribute),
                            _ => null
                        };
                        if (attributeType is null) return false;
                        if (method.IsDefined(attributeType, inherit: false)) return true;

                        foreach (global::Microsoft.AspNetCore.Mvc.AcceptVerbsAttribute provider in method.GetCustomAttributes(
                            typeof(global::Microsoft.AspNetCore.Mvc.AcceptVerbsAttribute), inherit: false))
                        {
                            foreach (var declared in provider.HttpMethods)
                                if (string.Equals(declared, verb, global::System.StringComparison.OrdinalIgnoreCase))
                                    return true;
                        }
                        return false;
                    }

                    private static object? GetExamples(global::OpenApiExampleApp.Attributes.RequestExampleAttribute attribute)
                    {
                {{resolver}}
                        // Other generators can emit actions after our compile-time discovery.
                        var type = attribute.ExampleProviderType;
                        var name = attribute.ExampleProviderProperty;
                        if (type is null || type.ContainsGenericParameters || string.IsNullOrEmpty(name)) return null;

                        const global::System.Reflection.BindingFlags flags =
                            global::System.Reflection.BindingFlags.Static | global::System.Reflection.BindingFlags.DeclaredOnly |
                            global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic;
                        var getter = type.GetProperty(name, flags)?.GetMethod;
                        if (getter is null || getter.IsAbstract || getter.GetParameters().Length != 0) return null;
                        if (!getter.IsPublic && !((getter.IsAssembly || getter.IsFamilyOrAssembly) &&
                            type.Assembly == global::System.Reflection.Assembly.GetExecutingAssembly())) return null;
                        return getter.Invoke(null, null);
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

        private static IEnumerable<string> GetVerbs(AttributeData attribute)
        {
            // Match MethodInfo.IsDefined, which also recognizes derived MVC verb attributes.
            for (var type = attribute.AttributeClass; type != null; type = type.BaseType)
            {
                switch (type.ToDisplayString())
                {
                    case "Microsoft.AspNetCore.Mvc.HttpGetAttribute": yield return "GET"; yield break;
                    case "Microsoft.AspNetCore.Mvc.HttpPostAttribute": yield return "POST"; yield break;
                    case "Microsoft.AspNetCore.Mvc.HttpPutAttribute": yield return "PUT"; yield break;
                    case "Microsoft.AspNetCore.Mvc.HttpDeleteAttribute": yield return "DELETE"; yield break;
                    case "Microsoft.AspNetCore.Mvc.HttpPatchAttribute": yield return "PATCH"; yield break;
                    case "Microsoft.AspNetCore.Mvc.HttpHeadAttribute": yield return "HEAD"; yield break;
                    case "Microsoft.AspNetCore.Mvc.HttpOptionsAttribute": yield return "OPTIONS"; yield break;
                    case "Microsoft.AspNetCore.Mvc.AcceptVerbsAttribute" when attribute.ConstructorArguments.Length == 1:
                        var argument = attribute.ConstructorArguments[0];
                        if (argument.IsNull) yield break;
                        if (argument.Kind == TypedConstantKind.Array)
                        {
                            foreach (var item in argument.Values)
                                if (item.Value is string method) yield return method.ToUpperInvariant();
                        }
                        else if (argument.Value is string verb)
                        {
                            yield return verb.ToUpperInvariant();
                        }
                        yield break;
                }
            }
        }
    }
}
