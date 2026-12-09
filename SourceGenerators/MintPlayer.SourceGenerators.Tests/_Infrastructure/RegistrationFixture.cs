using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace MintPlayer.SourceGenerators.Tests._Infrastructure;

/// <summary>
/// Shared by the <c>[Register]</c> mode, forward, rule and order tests (#225, <c>docs/PRD-RegisterModesAndForwarding.md</c>).
/// </summary>
internal static class RegistrationFixture
{
    public const string Generator = "ServiceRegistrationsGenerator";

    /// <summary>The fully-qualified names the generated registrations call (D5).</summary>
    public const string Scse = "global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions";
    public const string Scde = "global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions";
    public const string Sd = "global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor";
    public const string Spse = "global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions";

    public const string Preamble = """
        using Microsoft.Extensions.DependencyInjection;
        using MintPlayer.SourceGenerators.Attributes;

        namespace Demo;
        """;

    /// <summary>A minimal hosted service, for fixtures that register one.</summary>
    public const string HostedServiceBody = """
        public System.Threading.Tasks.Task StartAsync(System.Threading.CancellationToken cancellationToken) => System.Threading.Tasks.Task.CompletedTask;
        public System.Threading.Tasks.Task StopAsync(System.Threading.CancellationToken cancellationToken) => System.Threading.Tasks.Task.CompletedTask;
        """;

    public static GeneratorRun Run(params string[] sources) => GeneratorHarness.Run(Generator, sources);

    /// <summary>The generator's diagnostics with <paramref name="id"/>, after the run compiled.</summary>
    public static IReadOnlyList<Diagnostic> Reported(this GeneratorRun run, string id) => run.Of(id);

    /// <summary>The source text a diagnostic points at.</summary>
    public static string TextAt(this Diagnostic diagnostic)
        => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan);
}

/// <summary>A generator run, emitted and loaded, with helpers to call the generated method and resolve services.</summary>
internal sealed class EmittedRegistrations
{
    public EmittedRegistrations(GeneratorRun run)
    {
        run.Errors.Should().BeEmpty(run.ErrorText);
        Assembly = run.Emit();
    }

    public Assembly Assembly { get; }

    /// <summary>A type of the fixture, by its name in namespace <c>Demo</c>.</summary>
    public Type Type(string name) => Assembly.GetGeneratedType("Demo." + name);

    /// <summary>Calls the generated method <paramref name="method"/> on <paramref name="services"/>.</summary>
    public IServiceCollection Call(IServiceCollection services, string method = "AddTestInput", params Type[] typeArguments)
    {
        var candidates = Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            .Where(m => m.Name == method && m.GetGenericArguments().Length == typeArguments.Length && m.GetParameters().Length == 1)
            .ToList();
        candidates.Should().ContainSingle($"one generated method {method} with {typeArguments.Length} type parameter(s)");

        var target = typeArguments.Length == 0 ? candidates[0] : candidates[0].MakeGenericMethod(typeArguments);
        target.Invoke(null, [services]);
        return services;
    }

    /// <summary>A new collection with the generated method called <paramref name="times"/> times.</summary>
    public ServiceCollection Registered(int times = 1, string method = "AddTestInput", params Type[] typeArguments)
    {
        var services = new ServiceCollection();
        for (var i = 0; i < times; i++)
            Call(services, method, typeArguments);
        return services;
    }
}
