using System.CommandLine;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using MintPlayer.SourceGenerators.Tests._Infrastructure;

namespace MintPlayer.SourceGenerators.Tests.Generators;

/// <summary>
/// An option's name keeps its dashes (#220). System.CommandLine 2.0 matches an option's name as a token too, so an
/// option named <c>entity</c> swallowed a positional value <c>entity</c> as <c>--entity</c>.
/// </summary>
/// <remarks>
/// These tests build the generated command tree and parse with it, which no other test does: the generated text was
/// right by every substring assertion while the parser read it differently.
/// </remarks>
public class CliOptionNameTests
{
    private static GeneratorRun Run(string source)
        => GeneratorHarness.Run("CliCommandSourceGenerator", [source], generatorAssemblyName: "MintPlayer.CliGenerator");

    private const string Source = """
        #nullable enable
        using System.Threading;
        using System.Threading.Tasks;
        using MintPlayer.CliGenerator.Attributes;
        using MintPlayer.SourceGenerators.Attributes;

        namespace Demo;

        [CliRootCommand(Name = "tool", Description = "Demo tool")]
        public partial class RootCommand : ICliCommand
        {
            public Task<int> Execute(CancellationToken cancellationToken) => Task.FromResult(0);
        }

        [CliCommand("add", Description = "Adds an item")]
        [CliParentCommand(typeof(RootCommand))]
        public partial class AddCommand : ICliCommand
        {
            public static AddCommand? Last;

            [CliArgument(0, Name = "item"), NoInterfaceMember]
            public string Item { get; set; } = "";

            [CliArgument(1, Name = "name"), NoInterfaceMember]
            public string Name { get; set; } = "";

            [CliOption("--entity", Description = "The entity"), NoInterfaceMember]
            public string? Entity { get; set; }

            [CliOption("-v"), NoInterfaceMember]
            public bool Verbose { get; set; }

            public Task<int> Execute(CancellationToken cancellationToken)
            {
                Last = this;
                return Task.FromResult(0);
            }
        }
        """;

    [Fact]
    public void TheOptionName_KeepsItsDashes()
    {
        var run = Run(Source);

        run.Errors.Should().BeEmpty(run.ErrorText);
        run.AllSources.Should().Contain(">(\"--entity\", ")
            .And.Contain(">(\"-v\", ");
    }

    [Fact]
    public void APositionalValueEqualToAnOptionName_IsParsedAsTheValue()
    {
        var (root, add) = Build(Run(Source));

        var result = root.Parse(["add", "entity", "Invoice"]);

        result.Errors.Select(e => e.Message).Should().BeEmpty();
        result.Invoke().Should().Be(0);
        ((string?)Value(add, "Item")).Should().Be("entity");
        ((string?)Value(add, "Name")).Should().Be("Invoice");
        ((string?)Value(add, "Entity")).Should().BeNull();
    }

    [Fact]
    public void TheOption_StillBindsByItsAlias()
    {
        var (root, add) = Build(Run(Source));

        var result = root.Parse(["add", "foo", "Invoice", "--entity", "X", "-v"]);

        result.Errors.Select(e => e.Message).Should().BeEmpty();
        result.Invoke().Should().Be(0);
        ((string?)Value(add, "Entity")).Should().Be("X");
        ((bool)Value(add, "Verbose")!).Should().BeTrue();
    }

    [Fact]
    public void TheHelp_ListsTheOptionOnce()
    {
        var (root, _) = Build(Run(Source));
        var output = new StringWriter();

        root.Parse(["add", "--help"]).Invoke(new InvocationConfiguration { Output = output });

        var help = output.ToString();
        help.Should().Contain("--entity");
        help.Should().NotContain("--entity, --entity");
        Occurrences(help, "--entity").Should().Be(1, help);
    }

    #region Helpers

    /// <summary>The generated root command, and the <c>AddCommand</c> type whose static <c>Last</c> the action sets.</summary>
    private static (RootCommand Root, Type Add) Build(GeneratorRun run)
    {
        var assembly = run.Emit();
        var add = assembly.GetGeneratedType("Demo.AddCommand");
        var provider = new ServiceCollection()
            .AddTransient(assembly.GetGeneratedType("Demo.RootCommand"))
            .AddTransient(add)
            .BuildServiceProvider();

        var build = assembly.GetGeneratedType("Demo.RootCommand")
            .GetMethod("BuildCliRootCommand", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        return ((RootCommand)build.Invoke(null, [provider])!, add);
    }

    private static object? Value(Type add, string property)
    {
        var last = add.GetField("Last")!.GetValue(null) ?? throw new InvalidOperationException("The add command did not run.");
        return add.GetProperty(property)!.GetValue(last);
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    #endregion
}
