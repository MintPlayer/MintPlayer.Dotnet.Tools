using System.Reflection;
using Microsoft.Extensions.Configuration;
using MintPlayer.SourceGenerators.Tests._Infrastructure;

namespace MintPlayer.SourceGenerators.Tests.Generators;

/// <summary>
/// Null guards in the generated constructor (#221). The member's nullable annotation is the whole specification: a
/// parameter is guarded when an <c>[Inject]</c> or <c>[Options]</c> member assigned from it has a reference type
/// annotated as not nullable. <c>IDep?</c> stays optional, nullable-oblivious code gets no guard, and the base class
/// owns the parameters that are only forwarded to it.
/// </summary>
public class InjectNullGuardTests
{
    private const string Generator = "InjectSourceGenerator";

    private static GeneratorRun Run(string source) => GeneratorHarness.Run(Generator, [Dependencies + source], "Demo");

    private const string Dependencies = """
        #nullable enable
        using MintPlayer.SourceGenerators.Attributes;
        using Microsoft.Extensions.Options;

        namespace Demo;

        public interface IDep { }
        public sealed class Dep : IDep { }
        public interface IOther { }
        public sealed class Other : IOther { }
        public struct Point { }
        public sealed class DatabaseOptions { public string Host { get; set; } = ""; }

        """;

    private static string Guard(string parameter)
        => $"if ({parameter} is null) throw new global::System.ArgumentNullException(nameof({parameter}));";

    [Fact]
    public void ANonNullableMember_IsGuarded_BeforeItIsAssigned()
    {
        var run = Run("""
            public partial class Service { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        var source = run.SourceFor("Inject.g.cs")!;
        source.Should().Contain(Guard("dep"));
        source.IndexOf(Guard("dep"), StringComparison.Ordinal).Should()
            .BeLessThan(source.IndexOf("this.dep = dep;", StringComparison.Ordinal));

        var constructor = Constructor(run, "Demo.Service");
        ThrowsArgumentNull(() => constructor.Invoke([null])).ParamName.Should().Be("dep");
    }

    [Fact]
    public void ANullableMember_IsOptional_AndNotGuarded()
    {
        var run = Run("""
            public partial class Service { [Inject] private readonly IDep? dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain("global::Demo.IDep? dep = default")
            .And.NotContain("ArgumentNullException");

        Constructor(run, "Demo.Service").Invoke([null]).Should().NotBeNull();
    }

    [Fact]
    public void AMemberInNullableObliviousCode_IsNotGuarded()
    {
        var run = Run("""
            #nullable disable
            public partial class Service { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().NotContain("ArgumentNullException");

        Constructor(run, "Demo.Service").Invoke([null]).Should().NotBeNull();
    }

    [Fact]
    public void AMemberUnderNullableAnnotationsOnly_IsGuarded()
    {
        var run = Run("""
            #nullable disable
            #nullable enable annotations
            public partial class Service { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain(Guard("dep"));
    }

    [Fact]
    public void AParameterSharedByANullableAndANonNullableMember_IsRequired_AndGuardedOnce()
    {
        var run = Run("""
            public partial class Service
            {
                [Inject] private readonly IDep first;
                [Inject] private readonly IDep? second;
            }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        var source = run.SourceFor("Inject.g.cs")!;
        source.Should().Contain("public Service(global::Demo.IDep first)");
        Occurrences(source, "ArgumentNullException").Should().Be(1);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(" where T : notnull", false)]
    [InlineData(" where T : class", true)]
    public void ATypeParameter_IsGuardedOnlyWhenItIsANonNullableReferenceType(string constraint, bool guarded)
    {
        var run = Run($$"""
            public partial class Repo<T>{{constraint}} { [Inject] private readonly T dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        if (guarded)
            run.SourceFor("Inject.g.cs").Should().Contain(Guard("dep"));
        else
            run.SourceFor("Inject.g.cs").Should().NotContain("ArgumentNullException");
    }

    [Fact]
    public void ValueTypes_AreNeverGuarded()
    {
        var run = Run("""
            public partial class Service
            {
                [Inject] private readonly int number;
                [Inject] private readonly int? maybe;
                [Inject] private readonly Point point;
            }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().NotContain("ArgumentNullException");
    }

    [Fact]
    public void AGuard_RunsBeforeConfigAndPostConstruct_AndTheConfigurationParameterIsNotGuarded()
    {
        var run = Run("""
            public partial class Service
            {
                public static int Initialized;

                [Inject] private readonly IDep dep;
                [Config("Name")] private readonly string name;

                [PostConstruct] private void Init() => Initialized++;
            }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        var source = run.SourceFor("Inject.g.cs")!;
        Occurrences(source, "ArgumentNullException(").Should().Be(1, "only dep is guarded");
        source.Should().Contain(Guard("dep"));

        var assembly = run.Emit();
        var type = assembly.GetGeneratedType("Demo.Service");
        var constructor = type.GetConstructors().Single(c => c.GetParameters().Length > 0);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Name"] = "x" })
            .Build();
        var args = constructor.GetParameters()
            .Select(p => p.ParameterType == typeof(IConfiguration) ? (object?)configuration : null)
            .ToArray();

        ThrowsArgumentNull(() => constructor.Invoke(args)).ParamName.Should().Be("dep");
        ((int)type.GetField("Initialized")!.GetValue(null)!).Should().Be(0, "PostConstruct must not run on a guard failure");
    }

    [Fact]
    public void AnOptionsMember_IsGuarded()
    {
        var run = Run("""
            public partial class Service { [Options("Database")] private readonly IOptions<DatabaseOptions> options; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain(Guard("options"));
    }

    [Fact]
    public void AParameterOnlyForwardedToTheBase_IsGuardedByTheBase()
    {
        var run = Run("""
            public partial class Base { [Inject] private readonly IDep dep; }
            public partial class Derived : Base { [Inject] private readonly IOther other; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        var source = run.SourceFor("Inject.g.cs")!;
        var derived = ConstructorText(source, "Derived");
        derived.Should().Contain(Guard("other")).And.NotContain(Guard("dep"));
        ConstructorText(source, "Base").Should().Contain(Guard("dep"));

        var assembly = run.Emit();
        var constructor = assembly.GetGeneratedType("Demo.Derived").GetConstructors().Single();
        var other = Activator.CreateInstance(assembly.GetGeneratedType("Demo.Other"));
        var args = constructor.GetParameters().Select(p => p.Name == "other" ? other : null).ToArray();
        ThrowsArgumentNull(() => constructor.Invoke(args)).ParamName.Should().Be("dep");
    }

    [Theory]
    [InlineData("struct")]
    [InlineData("record")]
    [InlineData("record struct")]
    public void EveryTypeKind_IsGuarded(string kind)
    {
        var run = Run($$"""
            public partial {{kind}} Service { [Inject] private readonly IDep dep; }
            """);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.SourceFor("Inject.g.cs").Should().Contain(Guard("dep"));
    }

    #region Helpers

    private static ConstructorInfo Constructor(GeneratorRun run, string typeName)
        => run.Emit().GetGeneratedType(typeName).GetConstructors().Single(c => c.GetParameters().Length > 0);

    private static ArgumentNullException ThrowsArgumentNull(Action construct)
    {
        var wrapper = Assert.Throws<TargetInvocationException>(construct);
        return Assert.IsType<ArgumentNullException>(wrapper.InnerException);
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    /// <summary>The generated constructor of <paramref name="className"/>, up to the next re-declared type.</summary>
    private static string ConstructorText(string source, string className)
    {
        var start = source.IndexOf($" {className}(", StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, $"a constructor for {className} is generated");
        var end = source.IndexOf("partial ", start, StringComparison.Ordinal);
        return end < 0 ? source[start..] : source[start..end];
    }

    #endregion
}
