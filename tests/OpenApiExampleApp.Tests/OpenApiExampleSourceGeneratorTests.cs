using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using OpenApiExampleApp.SourceGenerators;

namespace OpenApiExampleApp.Tests;

public class OpenApiExampleSourceGeneratorTests
{
    [Fact]
    public void Generator_PrivateGetter_ReportsErrorAtAttribute()
    {
        const string source = """
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.OpenApi;
            using OpenApiExampleApp.Attributes;
            public class SampleController : ControllerBase
            {
                private static IOpenApiExample Example => new OpenApiExample();
                [HttpPost, RequestExample(typeof(SampleController))]
                public IActionResult Post() => Ok();
            }
            """;
        var (compilation, driver) = CreateCompilationAndDriver(source);
        var result = driver.GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("GEN005", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("RequestExample(typeof(SampleController))", source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
        AssertCompiles(compilation, result);
    }

    [Fact]
    public void Generator_ReferencedTransformer_CompilesWithTypeConflictsAsErrors()
    {
        var compilation = CreateCompilation("public class Consumer { }")
            .AddReferences(MetadataReference.CreateFromFile(typeof(DemoApi.Controllers.BasicController).Assembly.Location));
        compilation = compilation.WithOptions(compilation.Options.WithSpecificDiagnosticOptions(
            compilation.Options.SpecificDiagnosticOptions.SetItem("CS0436", ReportDiagnostic.Error)));
        var driver = CSharpGeneratorDriver.Create(new OpenApiExampleSourceGenerator());
        var result = driver.RunGenerators(compilation).GetRunResult();
        Assert.Empty(result.Diagnostics);
        AssertCompiles(compilation, result);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Missing")]
    public void Generator_DerivedHttpPost_ValidatesAndRegistersProvider(string property)
    {
        var source = $$"""
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.OpenApi;
            using OpenApiExampleApp.Attributes;
            public sealed class SubmitAttribute : HttpPostAttribute { }
            public static class Samples
            {
                public static IOpenApiExample Exclusive => new OpenApiExample();
            }
            public class SampleController : ControllerBase
            {
                [Submit, RequestExample(typeof(Samples), "{{property}}")]
                public IActionResult Post() => Ok();
            }
            """;

        var (compilation, driver) = CreateCompilationAndDriver(source);
        var result = driver.GetRunResult();
        if (property == "Missing")
        {
            Assert.Equal("GEN001", Assert.Single(result.Diagnostics).Id);
        }
        else
        {
            Assert.Empty(result.Diagnostics);
            Assert.Contains("return global::Samples.@Exclusive;", Assert.Single(result.GeneratedTrees).ToString());
        }
        AssertCompiles(compilation, result);
    }

    [Fact]
    public void Generator_MultipleProviders_EmitsDirectAccessForEachProperty()
    {
        const string source = """
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.OpenApi;
            using OpenApiExampleApp.Attributes;
            public static class Samples
            {
                public static IOpenApiExample First => new OpenApiExample();
                public static IOpenApiExample Second => new OpenApiExample();
            }
            public class SampleController : ControllerBase
            {
                [HttpPost]
                [RequestExample(typeof(Samples), "First", "one")]
                [RequestExample(typeof(Samples), "Second", "two")]
                public IActionResult Post() => Ok();
            }
            """;

        var (compilation, driver) = CreateCompilationAndDriver(source);
        var result = driver.GetRunResult();
        Assert.Empty(result.Diagnostics);
        var generated = Assert.Single(result.GeneratedTrees).ToString();
        Assert.Contains("return global::Samples.@First;", generated);
        Assert.Contains("return global::Samples.@Second;", generated);
        AssertCompiles(compilation, result);
    }

    [Fact]
    public void Generator_ArrayProvider_ReportsMissingProviderProperty()
    {
        const string source = """
            using Microsoft.AspNetCore.Mvc;
            using OpenApiExampleApp.Attributes;
            public class ForecastDto { }
            public class ForecastController : ControllerBase
            {
                [HttpPost, RequestExample(typeof(ForecastDto[]))]
                public IActionResult Post() => Ok();
            }
            """;

        var (compilation, driver) = CreateCompilationAndDriver(source);
        var result = driver.GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("GEN001", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("ForecastDto[]", diagnostic.GetMessage());
        AssertCompiles(compilation, result);
    }

    [Fact]
    public void Generator_CompetingGlobalAttribute_CompilesQualifiedReferences()
    {
        const string source = """
            using Microsoft.AspNetCore.Mvc;
            public sealed class RequestExampleAttribute : System.Attribute { }
            public sealed class Task { }
            public sealed class HttpMethod { }
            public sealed class OpenApiDocument { }
            public sealed class IOpenApiExample { }
            public static class Samples
            {
                public static Microsoft.OpenApi.IOpenApiExample Example => new Microsoft.OpenApi.OpenApiExample();
            }
            public class SampleController : ControllerBase
            {
                [HttpPost, global::OpenApiExampleApp.Attributes.RequestExampleAttribute(typeof(Samples))]
                public IActionResult Post() => Ok();
            }
            """;

        var (compilation, driver) = CreateCompilationAndDriver(source);
        var result = driver.GetRunResult();
        Assert.Empty(result.Diagnostics);
        Assert.Contains("global::Samples", Assert.Single(result.GeneratedTrees).ToString());
        AssertCompiles(compilation, result);
    }

    [Theory]
    [InlineData("HttpHead")]
    [InlineData("HttpOptions")]
    [InlineData("AcceptVerbs(\"HEAD\", \"OPTIONS\")")]
    public void Generator_BodylessActions_SkipsProviderValidationButKeepsMixedVerbs(string attribute)
    {
        var source = $$"""
            using Microsoft.AspNetCore.Mvc;
            using OpenApiExampleApp.Attributes;
            public static class Samples
            {
                public static Microsoft.OpenApi.IOpenApiExample Example => new Microsoft.OpenApi.OpenApiExample();
            }
            public class SampleController : ControllerBase
            {
                [{{attribute}}, RequestExample(typeof(SampleController))]
                public IActionResult Bodyless() => Ok();
                [AcceptVerbs("HEAD", "POST"), RequestExample(typeof(Samples))]
                public IActionResult Mixed() => Ok();
            }
            """;

        var (compilation, driver) = CreateCompilationAndDriver(source);
        var result = driver.GetRunResult();
        Assert.Empty(result.Diagnostics);
        Assert.Contains("global::Samples", Assert.Single(result.GeneratedTrees).ToString());
        AssertCompiles(compilation, result);
    }

    [Theory]
    [InlineData("string", "\"invalid\"")]
    [InlineData("int", "42")]
    public void Generator_IncompatibleProvider_ReportsErrorAtAttribute(string type, string value)
    {
        var source = $$"""
            using Microsoft.AspNetCore.Mvc;
            using OpenApiExampleApp.Attributes;
            public static class Samples
            {
                public static {{type}} Example => {{value}};
            }
            public class SampleController : ControllerBase
            {
                [HttpPost, RequestExample(typeof(Samples))]
                public IActionResult Save() => Ok();
            }
            """;

        var (compilation, driver) = CreateCompilationAndDriver(source);
        var result = driver.GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("GEN004", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("RequestExample(typeof(Samples))", diagnostic.Location.SourceTree?.GetText().ToString(diagnostic.Location.SourceSpan));
        AssertCompiles(compilation, result);
    }

    [Fact]
    public void Generator_OpenApiExampleNamespace_CompilesTransformer()
    {
        const string source = """
            using Microsoft.AspNetCore.Mvc;
            using OpenApiExampleApp.Attributes;
            namespace OpenApiExample;

            public static class Samples
            {
                public static Microsoft.OpenApi.IOpenApiExample Example => new Microsoft.OpenApi.OpenApiExample();
            }

            [Route("orders")]
            public class OrdersController : ControllerBase
            {
                [HttpPost, RequestExample(typeof(Samples))]
                public IActionResult Create() => Ok();
            }
            """;

        var (compilation, driver) = CreateCompilationAndDriver(source);
        var result = driver.GetRunResult();
        Assert.Empty(result.Diagnostics);
        Assert.Contains("global::OpenApiExample.Samples", Assert.Single(result.GeneratedTrees).ToString());
        AssertCompiles(compilation, result);
    }

    [Theory]
    [InlineData("\"POST\"")]
    [InlineData("new[] { \"patch\" }, Route = \"edit\"")]
    [InlineData("\"POST\", \"PUT\"")]
    public void Generator_AliasedAcceptVerbs_CompilesValidActionsAndReportsUnsupportedAction(
        string arguments)
    {
        var source = $$"""
            using Microsoft.AspNetCore.Mvc;
            using Sample = OpenApiExampleApp.Attributes.RequestExampleAttribute;
            namespace Api;

            public static class Samples
            {
                public static Microsoft.OpenApi.IOpenApiExample Example => new Microsoft.OpenApi.OpenApiExample();
            }

            [Route("orders")]
            public class OrdersController : ControllerBase
            {
                [AcceptVerbs({{arguments}}), Sample(typeof(Samples))]
                public IActionResult Save() => Ok();

                [AcceptVerbs("TRACE"), Sample(typeof(Samples))]
                public IActionResult Unsupported() => Ok();

                [HttpPut("replace"), Sample(typeof(Samples))]
                public IActionResult Replace() => Ok();
            }
            """;

        var (compilation, driver) = CreateCompilationAndDriver(source);
        var result = driver.GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("GEN003", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal("Unsupported", diagnostic.Location.SourceTree?.GetText().ToString(diagnostic.Location.SourceSpan));
        var generated = Assert.Single(result.GeneratedTrees).ToString();
        Assert.Contains("global::Api.Samples", generated);
        AssertCompiles(compilation, result);
    }

    private static void AssertCompiles(Compilation compilation, GeneratorDriverRunResult result)
    {
        var output = compilation.AddSyntaxTrees(result.GeneratedTrees).Emit(Stream.Null);
        Assert.True(output.Success, string.Join(Environment.NewLine, output.Diagnostics));
    }

    [Fact]
    public void Generator_NullProvider_ReportsErrorAtAttribute()
    {
        const string source = """
            using Microsoft.AspNetCore.Mvc;
            using OpenApiExampleApp.Attributes;
            public class SampleController : ControllerBase
            {
                [HttpPost]
                [RequestExample(null)]
                public IActionResult Post() => Ok();
            }
            """;

        var (_, driver) = CreateCompilationAndDriver(source);
        var diagnostic = Assert.Single(driver.GetRunResult().Diagnostics);
        Assert.Equal("GEN002", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("RequestExample(null)", source.Substring(diagnostic.Location.SourceSpan.Start,
            diagnostic.Location.SourceSpan.Length));
    }

    [Fact]
    public void Generator_CanBeInstantiated()
    {
        // Arrange & Act
        var generator = new OpenApiExampleSourceGenerator();

        // Assert
        Assert.NotNull(generator);
    }

    [Fact]
    public void Generator_WithValidAttribute_GeneratesOutput()
    {
        // Arrange
        var source = @"
using System;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace TestNamespace
{
    public static class TestExamples
    {
        public static Microsoft.OpenApi.IOpenApiExample Example => null;
    }

    [ApiController]
    [Route(""api/test"")]
    public class TestController : ControllerBase
    {
        [HttpPost]
        [RequestExample(typeof(TestExamples))]
        public IActionResult Post()
        {
            return Ok();
        }
    }
}";

        // Act
        var (compilation, driver) = CreateCompilationAndDriver(source);
        var runResult = driver.GetRunResult();

        // Assert
        Assert.Empty(runResult.Diagnostics);
        var transformer = Assert.Single(runResult.GeneratedTrees).ToString();
        Assert.Contains("examples ??= CopyMap(mediaType.Examples, out hiddenComparer)", transformer);
        Assert.Contains("Examples = examples", transformer);
        AssertCompiles(compilation, runResult);
    }

    [Fact]
    public void Generator_WithHttpGetAttribute_DoesNotThrow()
    {
        // Arrange
        var source = @"
using System;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace TestNamespace
{
    public static class TestExamples
    {
        public static Microsoft.OpenApi.IOpenApiExample Example => null;
    }

    [ApiController]
    [Route(""api/test"")]
    public class TestController : ControllerBase
    {
        [HttpGet]
        [RequestExample(typeof(TestExamples))]
        public IActionResult Get()
        {
            return Ok();
        }
    }
}";

        // Act
        var (compilation, driver) = CreateCompilationAndDriver(source);
        var exception = Record.Exception(() => driver.GetRunResult());

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public void Generator_WithHttpPutAttribute_DoesNotThrow()
    {
        // Arrange
        var source = @"
using System;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace TestNamespace
{
    public static class TestExamples
    {
        public static Microsoft.OpenApi.IOpenApiExample Example => null;
    }

    [ApiController]
    [Route(""api/test"")]
    public class TestController : ControllerBase
    {
        [HttpPut]
        [RequestExample(typeof(TestExamples))]
        public IActionResult Put()
        {
            return Ok();
        }
    }
}";

        // Act
        var (compilation, driver) = CreateCompilationAndDriver(source);
        var exception = Record.Exception(() => driver.GetRunResult());

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public void Generator_WithHttpDeleteAttribute_DoesNotThrow()
    {
        // Arrange
        var source = @"
using System;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace TestNamespace
{
    public static class TestExamples
    {
        public static Microsoft.OpenApi.IOpenApiExample Example => null;
    }

    [ApiController]
    [Route(""api/test"")]
    public class TestController : ControllerBase
    {
        [HttpDelete]
        [RequestExample(typeof(TestExamples))]
        public IActionResult Delete()
        {
            return Ok();
        }
    }
}";

        // Act
        var (compilation, driver) = CreateCompilationAndDriver(source);
        var exception = Record.Exception(() => driver.GetRunResult());

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public void Generator_WithHttpPatchAttribute_DoesNotThrow()
    {
        // Arrange
        var source = @"
using System;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace TestNamespace
{
    public static class TestExamples
    {
        public static Microsoft.OpenApi.IOpenApiExample Example => null;
    }

    [ApiController]
    [Route(""api/test"")]
    public class TestController : ControllerBase
    {
        [HttpPatch]
        [RequestExample(typeof(TestExamples))]
        public IActionResult Patch()
        {
            return Ok();
        }
    }
}";

        // Act
        var (compilation, driver) = CreateCompilationAndDriver(source);
        var exception = Record.Exception(() => driver.GetRunResult());

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public void Generator_WithHttpOptionsAttribute_DoesNotThrow()
    {
        // Arrange
        var source = @"
using System;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace TestNamespace
{
    public static class TestExamples
    {
        public static Microsoft.OpenApi.IOpenApiExample Example => null;
    }

    [ApiController]
    [Route(""api/test"")]
    public class TestController : ControllerBase
    {
        [HttpOptions]
        [RequestExample(typeof(TestExamples))]
        public IActionResult Options()
        {
            return Ok();
        }
    }
}";

        // Act
        var (compilation, driver) = CreateCompilationAndDriver(source);
        var exception = Record.Exception(() => driver.GetRunResult());

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public void Generator_WithMissingExampleProperty_ReportsError()
    {
        // Arrange
        var source = @"
using System;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace TestNamespace
{
    public static class TestExamples
    {
        // Missing Example property
    }

    [ApiController]
    [Route(""api/test"")]
    public class TestController : ControllerBase
    {
        [HttpPost]
        [RequestExample(typeof(TestExamples))]
        public IActionResult Post()
        {
            return Ok();
        }
    }
}";

        // Act
        var (compilation, driver) = CreateCompilationAndDriver(source);
        var runResult = driver.GetRunResult();

        Assert.Equal("GEN001", Assert.Single(runResult.Diagnostics).Id);
    }

    [Fact]
    public void Generator_WithCustomExampleName_DoesNotThrow()
    {
        // Arrange
        var source = @"
using System;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace TestNamespace
{
    public static class TestExamples
    {
        public static Microsoft.OpenApi.IOpenApiExample Example => null;
    }

    [ApiController]
    [Route(""api/test"")]
    public class TestController : ControllerBase
    {
        [HttpPost]
        [RequestExample(typeof(TestExamples), name: ""CustomExampleName"")]
        public IActionResult Post()
        {
            return Ok();
        }
    }
}";

        // Act
        var (compilation, driver) = CreateCompilationAndDriver(source);
        var exception = Record.Exception(() => driver.GetRunResult());

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public void Generator_WithControllerRoute_DoesNotThrow()
    {
        // Arrange
        var source = @"
using System;
using Microsoft.AspNetCore.Mvc;
using OpenApiExampleApp.Attributes;

namespace TestNamespace
{
    public static class TestExamples
    {
        public static Microsoft.OpenApi.IOpenApiExample Example => null;
    }

    [ApiController]
    [Route(""api/[controller]"")]
    public class TestController : ControllerBase
    {
        [HttpPost(""create"")]
        [RequestExample(typeof(TestExamples))]
        public IActionResult Post()
        {
            return Ok();
        }
    }
}";

        // Act
        var (compilation, driver) = CreateCompilationAndDriver(source);
        var exception = Record.Exception(() => driver.GetRunResult());

        // Assert
        Assert.Null(exception);
    }

    private static (Compilation compilation, GeneratorDriver driver) CreateCompilationAndDriver(string source)
    {
        var compilation = CreateCompilation(source);
        var driver = CSharpGeneratorDriver.Create(new OpenApiExampleSourceGenerator());
        return (compilation, driver.RunGenerators(compilation));
    }

    public static CSharpCompilation CreateCompilation(string source)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);

        // Add references to necessary assemblies
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(OpenApiExampleApp.Attributes.RequestExampleAttribute).Assembly.Location),
            MetadataReference.CreateFromFile(System.Reflection.Assembly.Load("System.Runtime").Location),
            MetadataReference.CreateFromFile(typeof(Microsoft.AspNetCore.Mvc.ControllerBase).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Microsoft.AspNetCore.Mvc.IActionResult).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescriptionGroup).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Microsoft.CSharp.RuntimeBinder.CSharpArgumentInfo).Assembly.Location),
            MetadataReference.CreateFromFile(System.Reflection.Assembly.Load("netstandard").Location),
            MetadataReference.CreateFromFile(typeof(System.Linq.Enumerable).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Microsoft.OpenApi.IOpenApiExample).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Microsoft.AspNetCore.OpenApi.IOpenApiDocumentTransformer).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(HttpMethod).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Text.Json.Nodes.JsonNode).Assembly.Location),
            MetadataReference.CreateFromFile(System.Reflection.Assembly.Load("System.Collections").Location),
            MetadataReference.CreateFromFile(typeof(System.Collections.Immutable.ImmutableDictionary<,>).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Collections.Concurrent.ConcurrentDictionary<,>).Assembly.Location),
        };

        return CSharpCompilation.Create(
            "TestAssembly",
            new[] { syntaxTree },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    }
}
