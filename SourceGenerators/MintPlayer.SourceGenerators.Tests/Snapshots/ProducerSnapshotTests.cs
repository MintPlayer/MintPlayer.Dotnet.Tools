using MintPlayer.SourceGenerators.Tests._Infrastructure;

namespace MintPlayer.SourceGenerators.Tests.Snapshots;

/// <summary>
/// Layer 4, over the four large producers (Mapper ~25KB, Inject ~20KB, Registrations ~14KB,
/// Cli ~17KB) where hand-written assertions over the whole output are unmaintainable.
///
/// Every test here also asserts the generated code compiles. A snapshot only proves the output
/// did not change; without the compile check an accepted-but-wrong snapshot locks the bug in.
/// </summary>
public class ProducerSnapshotTests
{
    private static void Verify(GeneratorRun run, string? snapshotOverride = null,
        [System.Runtime.CompilerServices.CallerMemberName] string caller = "")
    {
        run.Errors.Should().BeEmpty(run.ErrorText);
        run.GeneratedSources.Should().NotBeEmpty();

        var text = string.Join(
            Environment.NewLine,
            run.GeneratedSources.Select(s =>
                $"//---- {s.HintName} ----{Environment.NewLine}{s.Source}"));

        Snapshot.Match(text, caller: snapshotOverride ?? caller);
    }

    [Fact]
    public void ServiceRegistrations()
        => Verify(GeneratorHarness.Run("ServiceRegistrationsGenerator", ["""
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            namespace Demo;

            public interface IGreeter { }
            public interface IClock { }

            [Register(typeof(IGreeter), ServiceLifetime.Scoped)]
            public class Greeter : IGreeter { }

            [Register(typeof(IClock), ServiceLifetime.Singleton)]
            public class Clock : IClock { }
            """], "Demo"));

    /// <summary>
    /// #225 M11 (D4-D6): every mode and a forward in one method. One statement per registration, fully-qualified calls,
    /// <c>return services;</c>, and no <c>using</c>.
    /// </summary>
    [Fact]
    public void ServiceRegistrationModes()
        => Verify(GeneratorHarness.Run("ServiceRegistrationsGenerator", ["""
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            namespace Demo;

            public interface IGreeter { }
            public interface IClock { }
            public interface IHandler { }
            public interface IMessageBus { }

            [Register(typeof(IGreeter), ServiceLifetime.Scoped)]
            public class Greeter : IGreeter { }

            [Register(typeof(IClock), ServiceLifetime.Singleton, Mode = ERegistrationMode.TryAdd)]
            public class Clock : IClock { }

            [Register(typeof(IHandler), ServiceLifetime.Transient, Mode = ERegistrationMode.TryAddEnumerable)]
            public class AuditHandler : IHandler { }

            [Register(ServiceLifetime.Scoped)]
            [Register(typeof(IMessageBus), ServiceLifetime.Scoped, Forward = true)]
            public class MessageBus : IMessageBus { }
            """], "Demo"));

    [Fact]
    public void InjectConstructors()
        => Verify(GeneratorHarness.Run("InjectSourceGenerator", ["""
            using MintPlayer.SourceGenerators.Attributes;

            namespace Demo;

            public interface IA { }
            public interface IB { }

            public partial class Consumer
            {
                [Inject] private readonly IA a;
                [Inject] private readonly IB b;
            }
            """], "Demo"));

    [Fact]
    public void Mapper()
        => Verify(GeneratorHarness.Run("MapperGenerator", ["""
            using MintPlayer.Mapper.Attributes;

            namespace Demo;

            public class PersonDto
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
            }

            [GenerateMapper(typeof(PersonDto))]
            public class Person
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
            }
            """], "Demo", generatorAssemblyName: "MintPlayer.Mapper"));

    [Fact]
    public void CliCommandTree()
        => Verify(GeneratorHarness.Run("CliCommandSourceGenerator", ["""
            using System.Threading;
            using System.Threading.Tasks;
            using MintPlayer.CliGenerator.Attributes;

            namespace Demo;

            [CliRootCommand("Demo tool")]
            public partial class RootCommand : ICliCommand
            {
                public Task<int> Execute(CancellationToken cancellationToken) => Task.FromResult(0);
            }

            [CliCommand("build")]
            public partial class BuildCommand : ICliCommand
            {
                [CliOption("--verbose")] public bool Verbose { get; set; }

                public Task<int> Execute(CancellationToken cancellationToken) => Task.FromResult(0);
            }
            """], "Demo", generatorAssemblyName: "MintPlayer.CliGenerator"));

    [Fact]
    public void ValueComparers()
        => Verify(GeneratorHarness.Run("ValueComparerGenerator", ["""
            using MintPlayer.ValueComparerGenerator.Attributes;

            namespace Demo;

            [GenerateEquality]
            public abstract partial class Shape
            {
                public string Name { get; set; } = "";
            }

            public partial class Circle : Shape
            {
                public double Radius { get; set; }
            }
            """], "Demo", generatorAssemblyName: "MintPlayer.ValueComparerGenerator"));

    // One snapshot per generated equality shape (PRD D1 to D4). Each also has to compile, which the S3 matrix
    // in EqualityCompileMatrixTests checks again under warnings-as-errors and several language versions.

    private static GeneratorRun Equality(string source)
        => GeneratorHarness.Run("ValueComparerGenerator", [source], "Demo", generatorAssemblyName: "MintPlayer.ValueComparerGenerator");

    [Fact]
    public void EqualitySealedClass() => Verify(Equality(EqualityShapes.SealedClass));

    [Fact]
    public void EqualityNonSealedClass() => Verify(Equality(EqualityShapes.NonSealedClass));

    [Fact]
    public void EqualityAbstractTree() => Verify(Equality(EqualityShapes.AbstractTree));

    [Fact]
    public void EqualityRecord() => Verify(Equality(EqualityShapes.Record));

    [Fact]
    public void EqualitySealedRecord() => Verify(Equality(EqualityShapes.SealedRecord));

    [Fact]
    public void EqualityDerivedRecord() => Verify(Equality(EqualityShapes.DerivedRecord));

    [Fact]
    public void EqualityStruct() => Verify(Equality(EqualityShapes.Struct));

    [Fact]
    public void EqualityRecordStruct() => Verify(Equality(EqualityShapes.RecordStruct));

    [Fact]
    public void EqualityGeneric() => Verify(Equality(EqualityShapes.Generic));

    [Fact]
    public void EqualityNested() => Verify(Equality(EqualityShapes.Nested));

    [Fact]
    public void EqualityUserDeclared() => Verify(Equality(EqualityShapes.UserDeclared));

    [Fact]
    public void EqualityUseEqualityComparer() => Verify(Equality(EqualityShapes.UseEqualityComparer));

    [Fact]
    public void EqualityNestedCollections() => Verify(Equality(EqualityShapes.NestedCollections));
}
