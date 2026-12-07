using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using MintPlayer.SourceGenerators.Tests._Infrastructure;
using MintPlayer.SourceGenerators.Tests.Generators.InjectBaseConstructorFixtures;

namespace MintPlayer.SourceGenerators.Tests.Generators;

/// <summary>
/// Which base constructor the generated <c>: base(...)</c> calls (#222). A constructor the derived class cannot call
/// is dropped; the rest are ordered: error-<c>[Obsolete]</c> last, <c>[ActivatorUtilitiesConstructor]</c> first,
/// warning-<c>[Obsolete]</c> last, then the longest. <c>[Obsolete]</c> lowers a constructor but never removes it.
/// </summary>
/// <remarks>
/// The compiled bases live in <c>InjectBaseConstructorFixtures.cs</c>, so the generator sees them from metadata, as a
/// package's base class. No fixture class here is itself <c>[Obsolete]</c>: that would hide CS0618.
/// </remarks>
public class InjectBaseConstructorRankingTests
{
    private const string Generator = "InjectSourceGenerator";
    private const string F = "global::MintPlayer.SourceGenerators.Tests.Generators.InjectBaseConstructorFixtures.";

    private static GeneratorRun Run(string source) => GeneratorHarness.Run(Generator, [Dependencies + source], "Demo",
        referenceTypes: [typeof(ObsoleteLongestBase)]);

    private const string Dependencies = """
        #nullable enable
        using MintPlayer.SourceGenerators.Attributes;
        using Microsoft.Extensions.DependencyInjection;
        using F = MintPlayer.SourceGenerators.Tests.Generators.InjectBaseConstructorFixtures;

        namespace Demo;

        public interface IA { }
        public sealed class A : IA { }
        public interface IB { }
        public sealed class B : IB { }
        public interface IDep { }
        public sealed class Dep : IDep { }
        public interface IOther { }
        public sealed class Other : IOther { }
        public interface ISession { }
        public sealed class Session : ISession { }
        public sealed class MyOptions { }

        """;

    #region [Obsolete]

    [Fact]
    public void AnObsoleteLongerConstructor_LosesToACurrentShorterOne()
    {
        var run = Run("""
            public partial class Derived : F.ObsoleteLongestBase { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain($"public Derived(global::Demo.IDep dep, {F}IRa a, {F}IRb b)")
            .And.Contain(": base(a, b)");
        Warnings(run, "CS0618").Should().BeEmpty();

        var (derived, args) = Construct(run, "Demo.Derived");
        Property(derived, "A").Should().BeSameAs(args["IRa"]);
        Property(derived, "B").Should().BeSameAs(args["IRb"]);
    }

    [Fact]
    public void AnObsoleteConstructor_IsStillForwarded_WhenItIsTheOnlyOne()
    {
        var run = Run("""
            public partial class Derived : F.OnlyObsoleteBase { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain($"public Derived(global::Demo.IDep dep, {F}IRa a)")
            .And.Contain(": base(a)");
        Warnings(run, "CS0618").Should().NotBeEmpty("an obsolete base constructor warns, as in hand-written code");
    }

    [Fact]
    public void AWarningObsoleteConstructor_BeatsALongerErrorObsoleteOne()
    {
        var run = Run("""
            public partial class Derived : F.WarningAndErrorObsoleteBase { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain($"public Derived(global::Demo.IDep dep, {F}IRa a)")
            .And.Contain(": base(a)");
    }

    [Fact]
    public void ACurrentParameterlessConstructor_BeatsAnObsoleteParameterizedOne()
    {
        var run = Run("""
            public partial class Derived : F.ObsoleteWithCurrentParameterlessBase { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain("public Derived(global::Demo.IDep dep)")
            .And.NotContain(": base(");
        Warnings(run, "CS0618").Should().BeEmpty();
    }

    [Fact]
    public void AnUnmarkedPartial_ForwardsTheCurrentConstructor()
    {
        var run = Run("""
            public partial class Handler : F.ObsoleteLongestBase { }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain($"public Handler({F}IRa a, {F}IRb b)")
            .And.Contain(": base(a, b)");
        Warnings(run, "CS0618").Should().BeEmpty();
    }

    [Fact]
    public void AnUnmarkedPartial_WithTheCurrentConstructorHandWritten_GetsNone()
    {
        var run = Run("""
            public partial class Handler : F.ObsoleteLongestBase
            {
                public Handler(F.IRa a, F.IRb b) : base(a, b) { }
            }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.AllSources.Should().NotContain("Handler(");
        Warnings(run, "CS0618").Should().BeEmpty();
    }

    /// <summary>The #222 case itself, with fixture types in place of ASP.NET Core's.</summary>
    [Fact]
    public void AnAuthenticationHandlerShapedBase_IsForwardedWithoutTheClock()
    {
        var run = Run("""
            public partial class TokenHandler : F.HandlerBase<MyOptions> { [Inject] private readonly ISession session; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should()
            .Contain($"public TokenHandler(global::Demo.ISession session, {F}IOpt<global::Demo.MyOptions> options, {F}ILf logger, {F}IEnc encoder)")
            .And.Contain(": base(options, logger, encoder)")
            .And.NotContain("IClock");
        Warnings(run, "CS0618").Should().BeEmpty();

        var (handler, args) = Construct(run, "Demo.TokenHandler");
        Property(handler, "Options").Should().BeSameAs(args["IOpt`1"]);
        Property(handler, "Logger").Should().BeSameAs(args["ILf"]);
        Property(handler, "Encoder").Should().BeSameAs(args["IEnc"]);
    }

    #endregion

    #region Source chains (regression)

    [Fact]
    public void AnUnmarkedSourceBaseWithoutConstructors_StillForwardsItsBase()
    {
        var run = Run("""
            public partial class GrandParent { [Inject] private readonly IA a; }
            public partial class Middle : GrandParent { }
            public partial class Leaf : Middle { [Inject] private readonly IB b; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain("public Middle(global::Demo.IA a)")
            .And.Contain("public Leaf(global::Demo.IB b, global::Demo.IA a)");
    }

    [Fact]
    public void AnUnmarkedSourceBaseWithAnExplicitParameterlessConstructor_StillForwardsItsBase()
    {
        var run = Run("""
            public partial class GrandParent { [Inject] private readonly IA a; }
            public partial class Middle : GrandParent { public Middle() : base(new A()) { } }
            public partial class Leaf : Middle { [Inject] private readonly IB b; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain("public Middle(global::Demo.IA a)")
            .And.Contain("public Leaf(global::Demo.IB b, global::Demo.IA a)");
    }

    #endregion

    #region Accessibility

    [Theory]
    [InlineData(nameof(InternalLongerBase), ": base(a)")]
    [InlineData(nameof(PrivateProtectedLongerBase), ": base(a)")]
    [InlineData(nameof(ProtectedInternalLongerBase), ": base(a, b)")]
    public void AConstructorTheDerivedClassCannotCall_IsNeverForwarded(string baseName, string baseCall)
    {
        var run = Run($$"""
            public partial class Derived : F.{{baseName}} { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        // ": base(a)" is not a substring of ": base(a, b)", so a plain Contain tells the two apart.
        run.SourceFor("Inject.g.cs").Should().Contain(baseCall);
    }

    [Fact]
    public void AnInternalConstructorInTheSameCompilation_IsForwarded()
    {
        var run = Run("""
            public class SourceBase
            {
                internal SourceBase(IA a, IB b) { }
                public SourceBase(IA a) { }
            }

            public partial class Derived : SourceBase { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain("public Derived(global::Demo.IDep dep, global::Demo.IA a, global::Demo.IB b)")
            .And.Contain(": base(a, b)");
    }

    #endregion

    #region [ActivatorUtilitiesConstructor]

    [Fact]
    public void AConstructorMarkedForDI_BeatsALongerOne()
    {
        var run = Run("""
            public partial class Derived : F.MarkedShorterBase { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain($"public Derived(global::Demo.IDep dep, {F}IRa a)")
            .And.Contain(": base(a)");
    }

    [Fact]
    public void AConstructorMarkedForDI_BeatsACurrentOne_EvenWhenWarningObsolete()
    {
        var run = Run("""
            public partial class Derived : F.MarkedObsoleteBase { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain(": base(a)");
        Warnings(run, "CS0618").Should().NotBeEmpty("a warning is cheaper than a constructor DI cannot resolve");
    }

    [Fact]
    public void AConstructorMarkedForDI_NeverWins_WhenErrorObsolete()
    {
        var run = Run("""
            public partial class Derived : F.MarkedErrorObsoleteBase { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain(": base(a, b)");
    }

    [Fact]
    public void TwoConstructorsMarkedForDI_TheLongestWins()
    {
        var run = Run("""
            public partial class Derived : F.TwoMarkedBase { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain(": base(a, b)");
    }

    /// <summary>
    /// The generated constructor is never marked: a user's own marked constructor and a marked generated one would
    /// make <c>ActivatorUtilities</c> throw.
    /// </summary>
    [Fact]
    public void TheGeneratedConstructor_IsNotMarked_SoAHandWrittenMarkedOneStillWins()
    {
        var run = Run("""
            public partial class Svc
            {
                [Inject] private readonly IDep dep;

                [ActivatorUtilitiesConstructor]
                public Svc(IDep dep, IOther other)
                {
                    this.dep = dep;
                    ViaMarked = true;
                }

                public bool ViaMarked { get; }
            }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain("public Svc(global::Demo.IDep dep)")
            .And.NotContain("ActivatorUtilitiesConstructor");

        var assembly = run.Emit();
        var provider = new ServiceCollection()
            .AddSingleton(assembly.GetGeneratedType("Demo.IDep"), assembly.GetGeneratedType("Demo.Dep"))
            .AddSingleton(assembly.GetGeneratedType("Demo.IOther"), assembly.GetGeneratedType("Demo.Other"))
            .BuildServiceProvider();
        var svc = ActivatorUtilities.CreateInstance(provider, assembly.GetGeneratedType("Demo.Svc"));
        ((bool)Property(svc, "ViaMarked")!).Should().BeTrue();
    }

    #endregion

    #region Helpers

    private static IReadOnlyList<Diagnostic> Warnings(GeneratorRun run, string id)
        => run.UpdatedCompilation.GetDiagnostics().Where(d => d.Id == id).ToList();

    /// <summary>
    /// Builds <paramref name="typeName"/> through its generated constructor, with a fresh instance per parameter type,
    /// keyed by the parameter type's name.
    /// </summary>
    private static (object Instance, Dictionary<string, object> Args) Construct(GeneratorRun run, string typeName)
    {
        var assembly = run.Emit();
        var constructor = assembly.GetGeneratedType(typeName).GetConstructors().Single(c => c.GetParameters().Length > 0);
        var parameters = constructor.GetParameters();
        var args = parameters.ToDictionary(p => p.ParameterType.Name, p => Implementation(assembly, p.ParameterType));
        return (constructor.Invoke(parameters.Select(p => args[p.ParameterType.Name]).ToArray()), args);
    }

    private static object Implementation(Assembly assembly, Type service)
    {
        var candidates = assembly.GetTypes().Concat(typeof(ObsoleteLongestBase).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(ObsoleteLongestBase).Namespace));

        var closed = candidates.FirstOrDefault(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters && service.IsAssignableFrom(t));
        if (closed is not null) return Activator.CreateInstance(closed)!;

        var open = candidates.First(t => t.IsGenericTypeDefinition && service.IsGenericType
            && t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == service.GetGenericTypeDefinition()));
        return Activator.CreateInstance(open.MakeGenericType(service.GetGenericArguments()))!;
    }

    private static object? Property(object instance, string property)
        => instance.GetType().GetProperty(property)!.GetValue(instance);

    #endregion
}
