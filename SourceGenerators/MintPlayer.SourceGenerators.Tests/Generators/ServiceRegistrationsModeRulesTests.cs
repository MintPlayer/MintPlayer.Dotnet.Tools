using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using MintPlayer.SourceGenerators.Tests._Infrastructure;
using static MintPlayer.SourceGenerators.Tests._Infrastructure.RegistrationFixture;

namespace MintPlayer.SourceGenerators.Tests.Generators;

/// <summary>
/// The diagnostics of #225 (REGISTER006-012) and REGISTER011's code fix (<c>docs/PRD-RegisterModesAndForwarding.md</c>,
/// X1-X15).
/// </summary>
public class ServiceRegistrationsModeRulesTests
{
    /// <summary>X1 (D9): TryAddEnumerable on a self-registration would throw at run time.</summary>
    [Fact]
    public void X1_TryAddEnumerableOnASelfRegistration_IsREGISTER006()
    {
        var run = Run($$"""
            {{Preamble}}

            [Register(ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAddEnumerable)]
            public class Svc { }

            [Register(ServiceLifetime.Scoped)]
            public class Other { }
            """);

        run.Reported("REGISTER006").Should().ContainSingle().Which.TextAt().Should().Contain("Mode = ERegistrationMode.TryAddEnumerable");
        run.Errors.Should().OnlyContain(d => d.Id == "REGISTER006", run.ErrorText);
        run.AllSources.Should().NotContain("global::Demo.Svc");
        run.AllSources.Should().Contain("global::Demo.Other");
    }

    /// <summary>X2 (D9): a forward on the self-registration would resolve itself.</summary>
    [Fact]
    public void X2_ForwardOnASelfRegistration_IsREGISTER007()
    {
        var run = Run($$"""
            {{Preamble}}

            [Register(ServiceLifetime.Scoped, Forward = true)]
            public class Svc { }
            """);

        run.Reported("REGISTER007").Should().ContainSingle().Which.TextAt().Should().Contain("Forward = true");
        run.Errors.Should().OnlyContain(d => d.Id == "REGISTER007", run.ErrorText);
        run.AllSources.Should().NotContain("global::Demo.Svc");
    }

    /// <summary>X3 (D7): a forward whose class is not registered as itself is a warning, and still emitted.</summary>
    [Fact]
    public void X3_AForwardWithoutItsTarget_IsREGISTER008_AndStillEmitted()
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IBus { }

            [Register(typeof(IBus), ServiceLifetime.Scoped, Forward = true)]
            public class Bus : IBus { }
            """);

        var warning = run.Reported("REGISTER008").Should().ContainSingle().Which;
        warning.Severity.Should().Be(DiagnosticSeverity.Warning);
        warning.TextAt().Should().Contain("Forward = true");
        run.Errors.Should().BeEmpty(run.ErrorText);
        run.AllSources.Should().Contain($"{Spse}.GetRequiredService<global::Demo.Bus>(sp)");
    }

    /// <summary>X4 (D7): a target in another generated method does not count.</summary>
    [Fact]
    public void X4_ATargetInAnotherGeneratedMethod_IsREGISTER008()
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IBus { }

            [Register(ServiceLifetime.Scoped, "Other")]
            [Register(typeof(IBus), ServiceLifetime.Scoped, Forward = true)]
            public class Bus : IBus { }
            """);

        run.Reported("REGISTER008").Should().ContainSingle();
    }

    /// <summary>X5 (D8, F10): a forward with another lifetime than its target is an error, and not emitted.</summary>
    [Theory]
    [InlineData("Singleton", "Scoped")]
    [InlineData("Scoped", "Singleton")]
    public void X5_AForwardWithAnotherLifetime_IsREGISTER009_AndNotEmitted(string targetLifetime, string forwardLifetime)
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IBus { }

            [Register(ServiceLifetime.{{targetLifetime}})]
            [Register(typeof(IBus), ServiceLifetime.{{forwardLifetime}}, Forward = true)]
            public class Bus : IBus { }
            """);

        var error = run.Reported("REGISTER009").Should().ContainSingle().Which;
        error.TextAt().Should().Contain("Forward = true");
        error.GetMessage().Should().Contain(targetLifetime);
        run.Errors.Should().OnlyContain(d => d.Id == "REGISTER009", run.ErrorText);
        run.AllSources.Should().NotContain("GetRequiredService");
        run.AllSources.Should().Contain("global::Demo.Bus");
    }

    /// <summary>X6a (D9): an undefined mode value.</summary>
    [Fact]
    public void X6a_AnUndefinedMode_IsREGISTER010()
    {
        var run = Run($$"""
            {{Preamble}}

            [Register(ServiceLifetime.Scoped, Mode = (ERegistrationMode)42)]
            public class Svc { }
            """);

        run.Reported("REGISTER010").Should().ContainSingle().Which.GetMessage().Should().Contain("42");
    }

    /// <summary>X6b (D3, D9): TryAddEnumerable cannot be a default.</summary>
    [Fact]
    public void X6b_DefaultModeTryAddEnumerable_IsREGISTER010()
    {
        var run = Run("""
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            [assembly: ServiceRegistrationConfiguration(DefaultMode = ERegistrationMode.TryAddEnumerable)]

            namespace Demo;

            [Register(ServiceLifetime.Scoped)]
            public class Svc { }
            """);

        run.Reported("REGISTER010").Should().ContainSingle().Which.GetMessage().Should().Contain("TryAddEnumerable");
        run.Reported("REGISTER006").Should().BeEmpty("the default falls back to Add, so the self-registration is fine");
        run.AllSources.Should().Contain($"{Scse}.AddScoped<global::Demo.Svc>(services);");
    }

    /// <summary>X7a (S5, N1): moving a forwarding class down re-runs no output step.</summary>
    [Fact]
    public void X7a_AnEditAboveAForwardingClass_RunsNoOutputStep()
    {
        const string source = """
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            namespace Demo;

            public static class Leading { public static int Touch() { return 1; } }

            public interface IBus { }

            [Register(ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]
            [Register(typeof(IBus), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd, Forward = true)]
            public class Bus : IBus { }
            """;

        var run = GeneratorHarness.RunKeystroke(Generator, [source], 0, text => text.Replace(
            "public static class Leading { public static int Touch() { return 1; } }",
            "public static class Leading\n{\n    public static int Touch()\n    {\n        return 42;\n    }\n}"));

        run.First.GeneratedSources.Should().NotBeEmpty();
        run.Second.Diagnostics.Should().BeEmpty();
        run.OutputReasons.Should().NotBeEmpty();
        run.OutputReasons.Should().NotContain(IncrementalStepRunReason.Modified,
            $"a moved class changes no registration. OutputReasons: [{string.Join(", ", run.OutputReasons)}]");
    }

    /// <summary>X7b (S5, F6): removing the self-registration from the other part of a partial class raises REGISTER008.</summary>
    [Fact]
    public void X7b_RemovingTheTargetFromAnotherPart_RaisesREGISTER008()
    {
        var run = GeneratorHarness.RunKeystroke(Generator,
            [
                $$"""
                {{Preamble}}

                public interface IBus { }

                [Register(typeof(IBus), ServiceLifetime.Scoped, Forward = true)]
                public partial class Bus : IBus { }
                """,
                $$"""
                {{Preamble}}

                [Register(ServiceLifetime.Scoped)]
                public partial class Bus { }
                """,
            ],
            1,
            text => text.Replace("[Register(ServiceLifetime.Scoped)]", ""));

        run.First.Diagnostics.Where(d => d.Id == "REGISTER008").Should().BeEmpty();
        run.Second.Diagnostics.Where(d => d.Id == "REGISTER008").Should().ContainSingle();
    }

    private const string FactoryReturningTheInterface = """
        using Microsoft.Extensions.DependencyInjection;
        using MintPlayer.SourceGenerators.Attributes;

        namespace Demo;

        public interface IHandler { }

        [Register(typeof(IHandler), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAddEnumerable)]
        public class AuditHandler : IHandler
        {
            [RegisterFactory]
            public static IHandler Create() => new AuditHandler();
        }
        """;

    /// <summary>X8 (D14): under TryAddEnumerable, a factory returning the interface is reported at its return type and left out.</summary>
    [Fact]
    public void X8_AFactoryReturningTheInterface_UnderTryAddEnumerable_IsREGISTER011()
    {
        var run = Run(FactoryReturningTheInterface);

        var warning = run.Reported("REGISTER011").Should().ContainSingle().Which;
        warning.Severity.Should().Be(DiagnosticSeverity.Warning);
        warning.TextAt().Should().Be("IHandler");
        warning.GetMessage().Should().Contain("AuditHandler");
        run.Errors.Should().BeEmpty(run.ErrorText);
        run.AllSources.Should().Contain($"{Scde}.TryAddEnumerable(services, {Sd}.Scoped<global::Demo.IHandler, global::Demo.AuditHandler>());");
    }

    /// <summary>X9 (D14): the code fix makes the factory return the class, after which it is used.</summary>
    [Fact]
    public async Task X9_TheCodeFix_ReturnsTheClass()
    {
        var (fixedSource, title) = await ApplyRegister011FixAsync(FactoryReturningTheInterface);

        title.Should().Be("Return 'AuditHandler'");
        fixedSource.Should().Contain("public static AuditHandler Create() => new AuditHandler();");

        var run = Run(fixedSource);
        run.Reported("REGISTER011").Should().BeEmpty();
        run.AllSources.Should().Contain(
            $"{Scde}.TryAddEnumerable(services, {Sd}.Scoped<global::Demo.IHandler, global::Demo.AuditHandler>(sp => global::Demo.AuditHandler.Create()));");
    }

    /// <summary>X10a (D14): the factory keeps serving the class's other registration.</summary>
    [Fact]
    public void X10a_TheFactory_KeepsServingAnAddRegistration()
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IHandler { }

            [Register(typeof(IHandler), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAddEnumerable)]
            [Register(typeof(IHandler), ServiceLifetime.Scoped, "Other")]
            public class AuditHandler : IHandler
            {
                [RegisterFactory]
                public static IHandler Create() => new AuditHandler();
            }
            """);

        run.Reported("REGISTER011").Should().ContainSingle();
        run.AllSources.Should().Contain($"{Scse}.AddScoped<global::Demo.IHandler>(services, sp => global::Demo.AuditHandler.Create());");
    }

    /// <summary>X10b (D14): with a body that returns the interface, the fix still applies and leaves CS0266 behind.</summary>
    [Fact]
    public async Task X10b_TheFix_StillApplies_WhenTheBodyReturnsTheInterface()
    {
        const string source = """
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            namespace Demo;

            public interface IHandler { }

            [Register(typeof(IHandler), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAddEnumerable)]
            public class AuditHandler : IHandler
            {
                private static readonly IHandler existing = new AuditHandler();

                [RegisterFactory]
                public static IHandler Create() => existing;
            }
            """;

        var (fixedSource, _) = await ApplyRegister011FixAsync(source);

        fixedSource.Should().Contain("public static AuditHandler Create() => existing;");
        Run(fixedSource).Errors.Should().Contain(d => d.Id == "CS0266");
    }

    /// <summary>X11 (D15): a second TryAdd of one service type in one method never applies.</summary>
    [Fact]
    public void X11_ASecondTryAddOfAServiceType_IsREGISTER012()
    {
        var source = $$"""
            {{Preamble}}

            public interface IFoo { }

            [Register(typeof(IFoo), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]
            public class First : IFoo { }

            [Register(typeof(IFoo), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]
            public class Second : IFoo { }
            """;
        var run = Run(source);
        var secondsAttributeLine = source.Split('\n').ToList().FindIndex(l => l.Contains("public class Second")) - 1;

        var warning = run.Reported("REGISTER012").Should().ContainSingle().Which;
        warning.Severity.Should().Be(DiagnosticSeverity.Warning);
        warning.Location.GetLineSpan().StartLinePosition.Line.Should().Be(secondsAttributeLine, "it is the later registration, on Second");
        warning.GetMessage().Should().Contain("First");
    }

    /// <summary>X12 (D15): DefaultMode = TryAdd over a list registration names the fix.</summary>
    [Fact]
    public void X12_DefaultModeTryAdd_OverAList_IsREGISTER012_WithTheTryAddEnumerableHint()
    {
        var run = Run("""
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            [assembly: ServiceRegistrationConfiguration(DefaultMode = ERegistrationMode.TryAdd)]

            namespace Demo;

            public interface IHandler { }

            [Register(typeof(IHandler), ServiceLifetime.Scoped)]
            public class AuditHandler : IHandler { }

            [Register(typeof(IHandler), ServiceLifetime.Scoped)]
            public class MailHandler : IHandler { }
            """);

        run.Reported("REGISTER012").Should().ContainSingle().Which.GetMessage().Should().Contain("TryAddEnumerable");
    }

    /// <summary>X13 (D15): an earlier Add makes a later TryAdd dead, a forward included.</summary>
    [Fact]
    public void X13_AnEarlierAdd_MakesALaterTryAddDead_ForwardsIncluded()
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IFoo { }
            public interface IBar { }

            [Register(typeof(IFoo), ServiceLifetime.Scoped)]
            [Register(typeof(IBar), ServiceLifetime.Scoped)]
            public class Plain : IFoo, IBar { }

            [Register(typeof(IFoo), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]
            public class Late : IFoo { }

            [Register(ServiceLifetime.Scoped)]
            [Register(typeof(IBar), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd, Forward = true)]
            public class Forwarded : IBar { }
            """);

        run.Reported("REGISTER012").Should().HaveCount(2);
    }

    /// <summary>X14 (D15): TryAdds in different methods, and TryAddEnumerable after an Add, are fine.</summary>
    [Fact]
    public void X14_NoREGISTER012_AcrossMethods_OrForTryAddEnumerable()
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IFoo { }

            [Register(typeof(IFoo), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]
            public class First : IFoo { }

            [Register(typeof(IFoo), ServiceLifetime.Scoped, "Other", Mode = ERegistrationMode.TryAdd)]
            public class Second : IFoo { }

            [Register(typeof(IFoo), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAddEnumerable)]
            public class Third : IFoo { }
            """);

        run.Reported("REGISTER012").Should().BeEmpty();
        run.Errors.Should().BeEmpty(run.ErrorText);
    }

    /// <summary>
    /// X15 (found along the way): a hint equal to <c>DefaultMethodName</c> names the same method as no hint. The producer
    /// grouped by the raw hint, so both groups emitted an <c>AddDemo</c>: CS0111.
    /// </summary>
    [Fact]
    public void X15_AHintEqualToTheDefaultMethodName_GivesOneMethod()
    {
        var run = Run("""
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            [assembly: ServiceRegistrationConfiguration(DefaultMethodName = "Demo")]

            namespace Demo;

            [Register(ServiceLifetime.Scoped, "Demo")]
            public class A { }

            [Register(ServiceLifetime.Scoped)]
            public class B { }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.AllSources.Split("IServiceCollection AddDemo(").Length.Should().Be(2, "one AddDemo method");
    }

    /// <summary>
    /// Runs the generator, re-creates its REGISTER011 on a workspace document at the same span, and applies the fix
    /// (as <c>ImplementInterfaceTests.ApplyGeneratorFixAsync</c> does for IMPLINTF001).
    /// </summary>
    private static async Task<(string Source, string Title)> ApplyRegister011FixAsync(string source)
    {
        var reported = Run(source).Reported("REGISTER011");
        reported.Should().NotBeEmpty();

        var provider = (CodeFixProvider)Activator.CreateInstance(
            Type.GetType("MintPlayer.SourceGenerators.Diagnostics.RegisterFactoryReturnTypeCodeFixProvider, MintPlayer.SourceGenerators", throwOnError: true)!)!;
        provider.FixableDiagnosticIds.Should().Contain("REGISTER011");

        using var workspace = new AdhocWorkspace();
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(typeof(Attributes.RegisterAttribute).Assembly.Location));
        var project = workspace.CurrentSolution
            .AddProject("App", "App", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(references);
        var document = project.AddDocument("Thing.cs", SourceText.From(source), filePath: "/App/Thing.cs");
        var tree = (await document.GetSyntaxTreeAsync())!;

        var actions = new List<CodeAction>();
        var diagnostic = Diagnostic.Create(reported[0].Descriptor, Location.Create(tree, reported[0].Location.SourceSpan));
        await provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (a, _) => actions.Add(a), default));
        actions.Should().ContainSingle();

        var operation = (await actions[0].GetOperationsAsync(default)).OfType<ApplyChangesOperation>().Single();
        var text = (await operation.ChangedSolution.GetDocument(document.Id)!.GetTextAsync()).ToString();
        return (text, actions[0].Title);
    }
}
