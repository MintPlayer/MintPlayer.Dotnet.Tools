using Microsoft.Extensions.DependencyInjection;
using MintPlayer.SourceGenerators.Attributes;
using MintPlayer.SourceGenerators.Models;
using MintPlayer.SourceGenerators.Tools;
using System.CodeDom.Compiler;
using System.Globalization;

namespace MintPlayer.SourceGenerators.Generators;

public class RegistrationsProducer : Producer
{
    // Every call is fully qualified (D5): a consumer's own AddScoped or TryAddScoped extension in its root namespace
    // cannot capture it, and the file needs no using.
    private const string ServiceCollectionServiceExtensions = "global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions";
    private const string ServiceCollectionDescriptorExtensions = "global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions";
    private const string ServiceDescriptor = "global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor";
    private const string ServiceProviderServiceExtensions = "global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions";

    private readonly IReadOnlyList<ServiceRegistration> serviceRegistrations;
    private readonly bool knowsDependencyInjectionAbstractions;
    private readonly AssemblyRegistrationConfig assemblyConfig;
    private readonly Dictionary<ServiceLifetime, string> lifetimeNames = new()
    {
        { ServiceLifetime.Singleton, nameof(ServiceLifetime.Singleton) },
        { ServiceLifetime.Scoped, nameof(ServiceLifetime.Scoped) },
        { ServiceLifetime.Transient, nameof(ServiceLifetime.Transient) },
    };

    public RegistrationsProducer(IEnumerable<ServiceRegistration> serviceRegistrations, bool knowsDependencyInjectionAbstractions, string rootNamespace, AssemblyRegistrationConfig assemblyConfig) : base(rootNamespace, "ServiceMethods.g.cs")
    {
        this.serviceRegistrations = serviceRegistrations.ToList();
        this.knowsDependencyInjectionAbstractions = knowsDependencyInjectionAbstractions;
        this.assemblyConfig = assemblyConfig;
    }

    protected override bool WritePreamble => true;

    protected override void ProduceSource(IndentedTextWriter writer, CancellationToken cancellationToken)
    {
        if (!knowsDependencyInjectionAbstractions)
        {
            writer.WriteLine("// Cannot generate service registration methods because the project does not reference Microsoft.Extensions.DependencyInjection.Abstractions");
            return;
        }

        // The discovery step only lets the three defined lifetimes through (REGISTER004 otherwise); the filter keeps an
        // undefined one from ever reaching the lookup and taking the whole file down.
        var registrations = serviceRegistrations.Where(sr => sr is not null && lifetimeNames.ContainsKey(sr.Lifetime)).ToList();

        // A forward with another lifetime than its target is REGISTER009 and is not emitted; the checks report it from
        // the same analysis.
        var notEmitted = RegistrationPlan.NotEmitted(registrations, assemblyConfig, cancellationToken);
        var emitted = registrations.Where((_, index) => !notEmitted.Contains(index));
        var methodNames = new RegistrationPlan.MethodNames(assemblyConfig);

        using (writer.OpenBlock($"namespace {RootNamespace}"))
        {
            writer.WriteLine("/// <summary>Extension methods that register this project's <c>[Register]</c> services.</summary>");
            using (writer.OpenBlock("public static class DependencyInjectionExtensionMethods"))
            {
                // Grouped by the resolved name, not the raw hint: a hint equal to DefaultMethodName names the same
                // method as no hint, and grouping by the hint emitted that method twice (F13, CS0111).
                foreach (var methodGroup in emitted.GroupBy(sr => methodNames.Of(sr.MethodNameHint), StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var methodName = methodGroup.Key;

                    // Resolve accessibility with precedence: explicit registration > assembly config > default (Public)
                    var accessibility = methodGroup.Select(m => m.Accessibility).Where(a => a is not EGeneratedAccessibility.Unspecified).ToArray() is { Length: > 0 } items
                        ? items.First()
                        : assemblyConfig.DefaultAccessibility is not EGeneratedAccessibility.Unspecified
                            ? assemblyConfig.DefaultAccessibility
                            : EGeneratedAccessibility.Public;
                    var accessibilityString = accessibility switch
                    {
                        EGeneratedAccessibility.Internal => "internal",
                        _ => "public",
                    };

                    // Separate non-generic and generic services
                    var nonGenericServices = methodGroup.Where(s => !s.IsGeneric).ToList();
                    var genericServices = methodGroup.Where(s => s.IsGeneric).ToList();

                    // 1. Generate non-generic method if any non-generic services exist
                    if (nonGenericServices.Count > 0)
                    {
                        GenerateNonGenericMethod(writer, methodName, accessibilityString, nonGenericServices, cancellationToken);
                    }

                    // 2. Generate generic methods
                    if (genericServices.Count > 0)
                    {
                        GenerateGenericMethods(writer, methodName, accessibilityString, genericServices, cancellationToken);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Generates a non-generic extension method for the given services.
    /// </summary>
    private void GenerateNonGenericMethod(IndentedTextWriter writer, string methodName, string accessibilityString, List<ServiceRegistration> services, CancellationToken cancellationToken)
    {
        writer.WriteLine("/// <summary>Registers the services marked with <c>[Register]</c> for this method, and returns the service collection.</summary>");
        using (writer.OpenBlock($"{accessibilityString} static global::Microsoft.Extensions.DependencyInjection.IServiceCollection {methodName}(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)"))
        {
            foreach (var svc in services)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteRegistration(writer, svc, svc.ServiceTypeName ?? svc.ImplementationTypeName!, svc.ImplementationTypeName!);
            }

            writer.WriteLine("return services;");
        }
    }

    /// <summary>
    /// Generates generic extension methods for the given services.
    /// Groups by arity (type parameter count), then by constraint signature.
    /// </summary>
    private void GenerateGenericMethods(IndentedTextWriter writer, string methodName, string accessibilityString, List<ServiceRegistration> genericServices, CancellationToken cancellationToken)
    {
        // Group by type parameter count (arity)
        var byArity = genericServices
            .GroupBy(s => s.GenericInfo!.TypeParameterNames.Length)
            .OrderBy(g => g.Key);

        foreach (var arityGroup in byArity)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Within same arity, group by constraint signature
            var byConstraints = arityGroup
                .GroupBy(s => RegistrationPlan.ConstraintSignature(s.GenericInfo!))
                .ToList();

            if (byConstraints.Count == 1)
            {
                // All services at this arity have compatible constraints - generate single method
                var services = byConstraints[0].ToList();
                GenerateSingleGenericMethod(writer, methodName, accessibilityString, services, cancellationToken);
            }
            else
            {
                // Multiple incompatible constraint groups at same arity
                // First group gets the clean name, rest get suffixes
                bool isFirst = true;
                foreach (var constraintGroup in byConstraints)
                {
                    var services = constraintGroup.ToList();
                    if (isFirst)
                    {
                        GenerateSingleGenericMethod(writer, methodName, accessibilityString, services, cancellationToken);
                        isFirst = false;
                    }
                    else
                    {
                        // Use first implementation type name as suffix
                        var suffix = services[0].GenericInfo!.ImplementationSimpleName;
                        GenerateSingleGenericMethod(writer, $"{methodName}_{suffix}", accessibilityString, services, cancellationToken);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Generates a single generic extension method for services with compatible type parameters.
    /// </summary>
    private void GenerateSingleGenericMethod(IndentedTextWriter writer, string methodName, string accessibilityString, List<ServiceRegistration> services, CancellationToken cancellationToken)
    {
        // The first service names the method's type parameters. Every service's types and constraints are templates
        // over positions, so the others are substituted by position: Repo<T> and Cache<TItem> share AddX<T>, and
        // Cache<TItem> is emitted as Cache<T> (P9). Filling them in by name left TItem undeclared: CS0246.
        var genericInfo = services[0].GenericInfo!;
        var typeParameterNames = genericInfo.TypeParameterNames;
        string Fill(string template) => string.Format(CultureInfo.InvariantCulture, template, typeParameterNames);
        var typeParamList = $"<{string.Join(", ", typeParameterNames)}>";

        // Build method signature
        var methodSignature = $"{accessibilityString} static global::Microsoft.Extensions.DependencyInjection.IServiceCollection {methodName}{typeParamList}(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)";

        writer.WriteLine("/// <summary>Registers the generic services marked with <c>[Register]</c> for this method with the given type arguments, and returns the service collection.</summary>");
        writer.WriteLine(methodSignature);

        // Add constraint clauses
        if (genericInfo.ConstraintClauses.Length > 0)
        {
            writer.Indent++;
            foreach (var constraint in genericInfo.ConstraintClauses)
            {
                writer.WriteLine(Fill(constraint));
            }
            writer.Indent--;
        }

        writer.WriteLine("{");
        writer.Indent++;

        foreach (var svc in services)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = svc.GenericInfo!;
            WriteRegistration(writer, svc, Fill(info.GenericServiceTypeName), Fill(info.GenericImplementationTypeName));
        }

        writer.WriteLine("return services;");
        writer.Indent--;
        writer.WriteLine("}");
    }

    /// <summary>
    /// Writes one registration as statements, one per factory or one without (D4, D6). The emission table in
    /// <c>docs/PRD-RegisterModesAndForwarding.md</c>; the non-generic and the generic methods both use it.
    /// </summary>
    /// <param name="serviceType">The service type; the class itself for a self-registration.</param>
    /// <param name="implementationType">The class.</param>
    private void WriteRegistration(IndentedTextWriter writer, ServiceRegistration svc, string serviceType, string implementationType)
    {
        var lifetime = lifetimeNames[svc.Lifetime];
        var mode = RegistrationPlan.ModeOf(svc, assemblyConfig);

        if (svc.IsForward)
        {
            // The class's own registration supplies the instance, so every forwarded service type gets the same one.
            var resolve = $"sp => {ServiceProviderServiceExtensions}.GetRequiredService<{implementationType}>(sp)";
            writer.WriteLine(mode switch
            {
                ERegistrationMode.TryAdd => $"{ServiceCollectionDescriptorExtensions}.TryAdd{lifetime}<{serviceType}>(services, {resolve});",
                // Typed as the class, so TryAddEnumerable can tell it apart (F4).
                ERegistrationMode.TryAddEnumerable => $"{ServiceCollectionDescriptorExtensions}.TryAddEnumerable(services, {ServiceDescriptor}.{lifetime}<{serviceType}, {implementationType}>({resolve}));",
                _ => $"{ServiceCollectionServiceExtensions}.Add{lifetime}<{serviceType}, {implementationType}>(services, {resolve});",
            });
            return;
        }

        if (svc.FactoryExpressions.Length == 0)
        {
            var typeArguments = serviceType == implementationType ? implementationType : $"{serviceType}, {implementationType}";
            writer.WriteLine(mode switch
            {
                ERegistrationMode.TryAdd => $"{ServiceCollectionDescriptorExtensions}.TryAdd{lifetime}<{typeArguments}>(services);",
                ERegistrationMode.TryAddEnumerable => $"{ServiceCollectionDescriptorExtensions}.TryAddEnumerable(services, {ServiceDescriptor}.{lifetime}<{serviceType}, {implementationType}>());",
                _ => $"{ServiceCollectionServiceExtensions}.Add{lifetime}<{typeArguments}>(services);",
            });
            return;
        }

        // Under TryAddEnumerable, discovery kept only factories typed as the class (D14, REGISTER011).
        foreach (var factory in svc.FactoryExpressions)
        {
            writer.WriteLine(mode switch
            {
                ERegistrationMode.TryAdd => $"{ServiceCollectionDescriptorExtensions}.TryAdd{lifetime}<{serviceType}>(services, {factory});",
                ERegistrationMode.TryAddEnumerable => $"{ServiceCollectionDescriptorExtensions}.TryAddEnumerable(services, {ServiceDescriptor}.{lifetime}<{serviceType}, {implementationType}>({factory}));",
                _ => $"{ServiceCollectionServiceExtensions}.Add{lifetime}<{serviceType}>(services, {factory});",
            });
        }
    }
}
