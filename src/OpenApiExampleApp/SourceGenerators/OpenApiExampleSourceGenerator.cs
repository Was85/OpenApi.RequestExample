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

        private static readonly DiagnosticDescriptor s_inaccessibleGetter = new(
            "GEN005", "Unreadable example provider",
            "Cannot read '{0}' from the generated transformer. Use an accessible static getter.",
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

                    // Private nested and file-local providers can be named inside the controller only.
                    // The runtime attribute still carries their actual Type.
                    var compilation = target.SemanticModel.Compilation;
                    if (member.GetMethod is not { } getter) continue;
                    if (getter.IsAbstract || getter.IsVirtual ||
                        !compilation.IsSymbolAccessibleWithin(provider, compilation.Assembly) ||
                        !compilation.IsSymbolAccessibleWithin(getter, compilation.Assembly) || IsFileLocal(provider))
                    {
                        var sameAssembly = SymbolEqualityComparer.Default.Equals(getter.ContainingAssembly, compilation.Assembly);
                        var readable = getter.DeclaredAccessibility == Accessibility.Public ||
                            (sameAssembly && getter.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal);
                        if (!readable || getter.IsAbstract)
                            context.ReportDiagnostic(Diagnostic.Create(s_inaccessibleGetter, location, member));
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
                        var actions = new global::System.Collections.Generic.Dictionary<(string Id, string Verb), global::System.Reflection.MethodInfo>();
                        foreach (var group in context.DescriptionGroups)
                        foreach (var description in group.Items)
                        {
                            if (description.ActionDescriptor is global::Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor action &&
                                action.MethodInfo.Module.Assembly == compilationAssembly && description.HttpMethod is string verb)
                                actions[(action.Id, verb.ToUpperInvariant())] = action.MethodInfo;
                        }

                        // Paths can be normalized or rewritten. Match the document's own operations by MVC identity.
                        var processed = new global::System.Collections.Generic.HashSet<global::Microsoft.OpenApi.OpenApiOperation>(
                            global::System.Collections.Generic.ReferenceEqualityComparer.Instance);
                        foreach (var item in document.Paths.Values)
                        {
                            if (ResolvePath(item, document)?.Operations is not { } operations) continue;
                            foreach (var pair in operations)
                            {
                                var operation = pair.Value;
                                var verb = pair.Key.Method.ToUpperInvariant();
                                if (operation.Metadata?.TryGetValue("x-aspnetcore-id", out var id) != true || id is not string actionId ||
                                    !actions.TryGetValue((actionId, verb), out var method) || !SupportsVerb(method, verb) ||
                                    ResolveBody(operation.RequestBody, document, out var descriptionOverride) is not global::Microsoft.OpenApi.OpenApiRequestBody body ||
                                    body.Content is not { } content)
                                    continue;
                                string? jsonKey = null;
                                foreach (var key in content.Keys)
                                {
                                    if (!string.Equals(key, "application/json", global::System.StringComparison.OrdinalIgnoreCase)) continue;
                                    jsonKey = key;
                                    if (key == "application/json") break;
                                }
                                if (jsonKey is null || !processed.Add(operation)) continue;
                                var mediaType = content[jsonKey];
                                var examples = GetMergedExamples(method, mediaType);
                                if (examples is null) continue;

                                // Keep references as references, but detach mutable inline example values.
                                foreach (var name in new global::System.Collections.Generic.List<string>(examples.Keys))
                                {
                                    if (examples[name] is not global::Microsoft.OpenApi.OpenApiExample inline) continue;
                                    var copy = (global::Microsoft.OpenApi.OpenApiExample)CloneObject(inline);
                                    copy.Value = inline.Value?.DeepClone();
                                    examples[name] = copy;
                                }

                                // Request body references can resolve to the same component on several operations.
                                var localContent = CopyMap(content, isContent: true);
                                var merged = (global::Microsoft.OpenApi.OpenApiMediaType)CloneObject(mediaType);
                                merged.Example = null;
                                merged.Examples = examples;
                                localContent[jsonKey] = merged;
                                var localBody = (global::Microsoft.OpenApi.OpenApiRequestBody)CloneObject(body);
                                if (descriptionOverride is not null) localBody.Description = descriptionOverride;
                                localBody.Content = localContent;
                                operation.RequestBody = localBody;
                            }
                        }
                        return global::System.Threading.Tasks.Task.CompletedTask;
                    }

                    // Base copy constructors lose derived serializers and can rewrite schema fragments.
                    [global::System.Runtime.CompilerServices.UnsafeAccessorAttribute(
                        global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "MemberwiseClone")]
                    private static extern object CloneObject(object instance);

                    private static string? ComponentKey(string? id, string prefix)
                    {
                        if (id is null || !id.StartsWith("#/", global::System.StringComparison.Ordinal)) return id;
                        if (!id.StartsWith(prefix, global::System.StringComparison.Ordinal)) return null;
                        var token = id.Substring(prefix.Length);
                        return token.Contains('/') ? null : token.Replace("~1", "/").Replace("~0", "~");
                    }

                    private static global::Microsoft.OpenApi.IOpenApiPathItem? ResolvePath(
                        global::Microsoft.OpenApi.IOpenApiPathItem item, global::Microsoft.OpenApi.OpenApiDocument document)
                    {
                        global::System.Collections.Generic.HashSet<string>? visited = null;
                        while (item is global::Microsoft.OpenApi.OpenApiPathItemReference reference)
                        {
                            visited ??= new global::System.Collections.Generic.HashSet<string>(global::System.StringComparer.Ordinal);
                            var link = reference.Reference;
                            if (link.IsExternal || (link.HostDocument is { } host && host != document) ||
                                ComponentKey(link.Id, "#/components/pathItems/") is not string id || !visited.Add(id) ||
                                document.Components?.PathItems is not { } paths || !paths.TryGetValue(id, out var target))
                                return null;
                            item = target;
                        }
                        return item;
                    }

                    private static global::Microsoft.OpenApi.IOpenApiRequestBody? ResolveBody(
                        global::Microsoft.OpenApi.IOpenApiRequestBody? body, global::Microsoft.OpenApi.OpenApiDocument document,
                        out string? descriptionOverride)
                    {
                        // The workspace can still contain an earlier version of a component during transformation.
                        descriptionOverride = null;
                        global::System.Collections.Generic.HashSet<string>? visited = null;
                        while (body is global::Microsoft.OpenApi.OpenApiRequestBodyReference reference)
                        {
                            visited ??= new global::System.Collections.Generic.HashSet<string>(global::System.StringComparer.Ordinal);
                            var link = reference.Reference;
                            if (link.IsExternal || (link.HostDocument is { } host && host != document) ||
                                ComponentKey(link.Id, "#/components/requestBodies/") is not string id || !visited.Add(id) ||
                                document.Components?.RequestBodies is not { } bodies || !bodies.TryGetValue(id, out body))
                                return null;
                            descriptionOverride ??= link.Description;
                        }
                        return body;
                    }

                    private static global::System.Collections.Generic.IDictionary<string, global::Microsoft.OpenApi.IOpenApiExample>? GetMergedExamples(
                        global::System.Reflection.MethodInfo method, global::Microsoft.OpenApi.OpenApiMediaType mediaType)
                    {
                        // MVC endpoint metadata also contains controller attributes. Only actions register providers.
                        global::System.Collections.Generic.IDictionary<string, global::Microsoft.OpenApi.IOpenApiExample>? examples = null;
                        var changed = false;
                        void Merge(string name, global::Microsoft.OpenApi.IOpenApiExample value, bool overwrite)
                        {
                            examples ??= CopyMap(mediaType.Examples);
                            if (examples is WrappedMap<global::Microsoft.OpenApi.IOpenApiExample> wrapped && mediaType.Examples is { } original)
                            {
                                if (!wrapped.Matches.TryGetValue(name, out var matches) && original.TryGetValue(name, out var prior))
                                    wrapped.Matches[name] = matches = FindStoredKeys(original, name, prior);
                                // An intervening transformer can introduce an exact key after an ambiguous match.
                                if (wrapped.ContainsKey(name))
                                {
                                    if (!overwrite) return;
                                    wrapped[name] = value;
                                    changed = true;
                                    return;
                                }
                                if (matches is { Length: > 1 })
                                {
                                    // An intervening transformer may have removed every ambiguous candidate.
                                    foreach (var candidate in matches)
                                        if (wrapped.ContainsKey(candidate)) return;
                                }
                                if (matches is { Length: 1 })
                                {
                                    var stored = matches[0];
                                    var current = wrapped.Renamed.TryGetValue(stored, out var previous) && wrapped.ContainsKey(previous)
                                        ? previous : stored;
                                    if (!overwrite && examples.ContainsKey(current)) return;
                                    examples.Remove(current);
                                    wrapped.Renamed[stored] = name;
                                }
                            }
                            // Reinsert to use the provider's spelling even for case-insensitive maps.
                            if (overwrite) examples.Remove(name);
                            else if (examples.ContainsKey(name)) return;
                            examples.Add(name, value);
                            changed = true;
                        }

                        foreach (global::OpenApiExampleApp.Attributes.RequestExampleAttribute attribute in method.GetCustomAttributes(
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
                                    Merge(pair.Key, pair.Value, attribute.OverwriteExisting);
                                }
                            }
                            else if (provider is global::Microsoft.OpenApi.IOpenApiExample single)
                            {
                                Merge(attribute.Name, single, attribute.OverwriteExisting);
                            }
                        }

                        // Reserve a unique key only after every provider has claimed its names.
                        if (examples is null || mediaType.Example is not { } existing) return changed ? examples : null;
                        var key = FindAvailableKey(examples, examples is WrappedMap<global::Microsoft.OpenApi.IOpenApiExample> ? mediaType.Examples : null);
                        if (key is null)
                        {
                            // A prefix comparer can consider every suffix equal. JSON keys are ordinal.
                            examples = new global::System.Collections.Generic.Dictionary<string, global::Microsoft.OpenApi.IOpenApiExample>(
                                examples, global::System.StringComparer.Ordinal);
                            key = FindAvailableKey(examples) ?? throw new global::System.InvalidOperationException("No available example key.");
                        }
                        examples.Add(key, new global::Microsoft.OpenApi.OpenApiExample { Value = existing });
                        return examples;
                    }

                    private static string[] FindStoredKeys(global::System.Collections.Generic.IDictionary<string, global::Microsoft.OpenApi.IOpenApiExample> original,
                        string name, global::Microsoft.OpenApi.IOpenApiExample? prior)
                    {
                        // An opaque comparer may match several spellings. Never guess between keys sharing a value.
                        var matches = new global::System.Collections.Generic.List<string>();
                        foreach (var entry in original)
                        {
                            if (entry.Key == name) return new[] { name };
                            if (!object.ReferenceEquals(entry.Value, prior)) continue;
                            matches.Add(entry.Key);
                        }
                        return matches.ToArray();
                    }

                    private static string? FindAvailableKey(global::System.Collections.Generic.IDictionary<string, global::Microsoft.OpenApi.IOpenApiExample> examples,
                        global::System.Collections.Generic.IDictionary<string, global::Microsoft.OpenApi.IOpenApiExample>? original = null)
                    {
                        // N + 1 distinct names guarantee a free key under ordinal comparison.
                        for (long index = 0; index <= examples.Count; index++)
                        {
                            var key = index == 0 ? "Existing" : "Existing" + (index + 1);
                            if (!examples.ContainsKey(key) && original?.ContainsKey(key) != true) return key;
                        }
                        return null;
                    }

                    // Retain the lookup semantics of an opaque wrapper across registrations. Each pass
                    // merges into the current entries, including any edits by intervening transformers.
                    private sealed class WrappedMap<T> : global::System.Collections.Generic.Dictionary<string, T>
                    {
                        public global::System.Collections.Generic.Dictionary<string, string[]> Matches { get; }
                        public global::System.Collections.Generic.Dictionary<string, string> Renamed { get; }

                        public WrappedMap(global::System.Collections.Generic.IDictionary<string, T> source)
                            : base(source, global::System.StringComparer.Ordinal)
                        {
                            var previous = source as WrappedMap<T>;
                            Matches = previous is null ? new() : new(previous.Matches);
                            Renamed = previous is null ? new() : new(previous.Renamed);
                        }
                    }

                    // Earlier transformers may share a dictionary across operations or supply a read-only view.
                    private static global::System.Collections.Generic.IDictionary<string, T> CopyMap<T>(
                        global::System.Collections.Generic.IDictionary<string, T>? source, bool isContent = false)
                    {
                        if (source is null) return new global::System.Collections.Generic.Dictionary<string, T>();
                        if (source is WrappedMap<T> wrapped && wrapped.Count != 0) return new WrappedMap<T>(wrapped);
                        var order = source switch
                        {
                            global::System.Collections.Generic.SortedDictionary<string, T> sorted => sorted.Comparer,
                            global::System.Collections.Generic.SortedList<string, T> list => list.Comparer,
                            global::System.Collections.Immutable.ImmutableSortedDictionary<string, T> immutable => immutable.KeyComparer,
                            _ => null
                        };
                        if (order is not null) return new global::System.Collections.Generic.SortedDictionary<string, T>(source, order);
                        var equality = source switch
                        {
                            global::System.Collections.Generic.Dictionary<string, T> dictionary => dictionary.Comparer,
                            global::System.Collections.Generic.OrderedDictionary<string, T> ordered => ordered.Comparer,
                            global::System.Collections.Concurrent.ConcurrentDictionary<string, T> concurrent => concurrent.Comparer,
                            global::System.Collections.Immutable.ImmutableDictionary<string, T> immutable => immutable.KeyComparer,
                            global::System.Collections.Frozen.FrozenDictionary<string, T> frozen => frozen.Comparer,
                            _ => null
                        };
                        if (equality is not null)
                            return new global::System.Collections.Generic.Dictionary<string, T>(source, equality);

                        if (!isContent) return new WrappedMap<T>(source);
                        // Read-only content wrappers hide their comparer. Check an alternate spelling against
                        // the original map, but never combine keys that the original stored separately.
                        var copy = new global::System.Collections.Generic.Dictionary<string, T>(source.Count, global::System.StringComparer.OrdinalIgnoreCase);
                        var ignoresCase = false;
                        foreach (var entry in source)
                        {
                            if (!copy.TryAdd(entry.Key, entry.Value))
                                return new global::System.Collections.Generic.Dictionary<string, T>(source, global::System.StringComparer.Ordinal);
                            if (ignoresCase) continue;
                            var variant = entry.Key.ToUpperInvariant();
                            if (variant == entry.Key) variant = entry.Key.ToLowerInvariant();
                            ignoresCase = variant != entry.Key && source.ContainsKey(variant);
                        }
                        return ignoresCase ? copy : new global::System.Collections.Generic.Dictionary<string, T>(source, global::System.StringComparer.Ordinal);
                    }

                    private static bool SupportsVerb(global::System.Reflection.MethodInfo method, string verb)
                    {
                        var attributeType = verb switch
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

                    private delegate ref readonly T ReferenceGetter<T>();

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
                        var byReference = getter.ReturnType.IsByRef;
                        var result = byReference ? getter.ReturnType.GetElementType() : getter.ReturnType;
                        if (result is null || result.IsByRefLike || result.IsPointer || result.IsFunctionPointer) return null;
                        var boxed = global::System.Nullable.GetUnderlyingType(result) ?? result;
                        if (boxed.IsSealed && !typeof(global::Microsoft.OpenApi.IOpenApiExample).IsAssignableFrom(boxed) &&
                            !typeof(global::System.Collections.Generic.IDictionary<string, global::Microsoft.OpenApi.IOpenApiExample>).IsAssignableFrom(boxed))
                            return null;
                        // MethodInfo.Invoke rejects even static methods declared on a ref struct.
                        // DynamicInvoke copies the referenced value before returning it as an object.
                        if (byReference) return getter.CreateDelegate(typeof(ReferenceGetter<>).MakeGenericType(result)).DynamicInvoke();
                        if (!result.IsValueType) return getter.CreateDelegate<global::System.Func<object?>>()();
                        return getter.CreateDelegate(typeof(global::System.Func<>).MakeGenericType(result)).DynamicInvoke();
                    }
                }
                """;
            context.AddSource("GeneratedOpenApiDocumentTransformer", SourceText.From(source, Encoding.UTF8));
        }

        private static bool IsFileLocal(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol array) return IsFileLocal(array.ElementType);
            return type is INamedTypeSymbol named && (named.IsFileLocal ||
                named.TypeArguments.Any(IsFileLocal) || (named.ContainingType != null && IsFileLocal(named.ContainingType)));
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
