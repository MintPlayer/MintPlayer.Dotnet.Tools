using Microsoft.Extensions.DependencyInjection;
using MintPlayer.SourceGenerators.Tests._Infrastructure;
using static MintPlayer.SourceGenerators.Tests._Infrastructure.RegistrationFixture;

namespace MintPlayer.SourceGenerators.Tests.Generators;

/// <summary>
/// The order the generated method registers in (#225, D11, spike S4): class-level registrations in syntax-tree order,
/// then assembly-level ones in attribute order. With TryAdd the first one wins, so the order is part of the contract.
/// </summary>
public class ServiceRegistrationsOrderTests
{
    private static string ClassTree(string name) => $$"""
        {{Preamble}}

        [Register(typeof(IFoo), ServiceLifetime.Scoped)]
        public class {{name}} : IFoo { }
        """;

    private static readonly string Interface = $$"""
        {{Preamble}}

        public interface IFoo { }
        """;

    private static IEnumerable<string> ResolvedNames(GeneratorRun run)
    {
        var emitted = new EmittedRegistrations(run);
        using var provider = emitted.Registered().BuildServiceProvider();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetServices(emitted.Type("IFoo")).Select(s => s!.GetType().Name).ToList();
    }

    /// <summary>O1: the trees' order decides.</summary>
    [Fact]
    public void O1_ClassLevelRegistrations_FollowTheSyntaxTreeOrder()
    {
        ResolvedNames(Run(Interface, ClassTree("A"), ClassTree("B"))).Should().Equal("A", "B");
        ResolvedNames(Run(Interface, ClassTree("B"), ClassTree("A"))).Should().Equal("B", "A");
    }

    /// <summary>O2: class-level registrations come before assembly-level ones, wherever the assembly attribute is.</summary>
    [Fact]
    public void O2_ClassLevelRegistrations_ComeBeforeAssemblyLevelOnes()
    {
        const string assemblyTree = """
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            [assembly: Register(typeof(Demo.IFoo), typeof(Demo.Ext), ServiceLifetime.Scoped)]

            namespace Demo;

            public class Ext : IFoo { }
            """;

        ResolvedNames(Run(assemblyTree, Interface, ClassTree("A"))).Should().Equal("A", "Ext");
    }

    /// <summary>O3a (S4): an edit to the first tree leaves the order as a fresh run of the edited trees has it.</summary>
    [Fact]
    public void O3a_AKeystroke_KeepsTheOrderOfAFreshRun()
    {
        string[] sources = [Interface, ClassTree("A"), ClassTree("B")];
        static string Edit(string text) => text.Replace("public class A : IFoo { }", "public class A : IFoo { public int Touched => 1; }");

        var incremental = GeneratorHarness.RunKeystroke(Generator, sources, 1, Edit);
        var fresh = Run(Interface, Edit(ClassTree("A")), ClassTree("B"));

        GeneratedText(incremental.Second).Should().Be(fresh.AllSources);
        fresh.AllSources.IndexOf("global::Demo.A>").Should().BeLessThan(fresh.AllSources.IndexOf("global::Demo.B>"));
    }

    /// <summary>O3b (S4): a tree added in front reorders the registrations as a fresh run does.</summary>
    [Fact]
    public void O3b_ATreeAddedInFront_OrdersAsAFreshRun()
    {
        var incremental = GeneratorHarness.RunIncremental(Generator,
            [Interface, ClassTree("A"), ClassTree("B")],
            [ClassTree("C"), Interface, ClassTree("A"), ClassTree("B")]);
        var fresh = Run(ClassTree("C"), Interface, ClassTree("A"), ClassTree("B"));

        GeneratedText(incremental.Second).Should().Be(fresh.AllSources);
        ResolvedNames(fresh).Should().Equal("C", "A", "B");
    }

    private static string GeneratedText(Microsoft.CodeAnalysis.GeneratorRunResult result)
        => string.Join(Environment.NewLine, result.GeneratedSources.Select(s => s.SourceText.ToString()));
}
