using Microsoft.CodeAnalysis;
using MintPlayer.SourceGenerators.Attributes;
using MintPlayer.SourceGenerators.Extensions;
using MintPlayer.SourceGenerators.Models;
using MintPlayer.SourceGenerators.Tools;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace MintPlayer.SourceGenerators.Generators;

/// <summary>
/// What <see cref="RegistrationsProducer"/> and the cross-registration checks must agree on (#225, N2): the generated
/// method a registration lands in, its resolved mode, and which forwards are not emitted (REGISTER009).
/// </summary>
/// <remarks>
/// Both see the registrations in the same order: class-level ones in syntax-tree order, then assembly-level ones in
/// attribute order (D11). The producer passes registrations without locations; the checks pass the same registrations
/// and map each finding back to its site.
/// </remarks>
public static class RegistrationPlan
{
    private const string MethodPrefix = "Add";
    private const string DefaultMethodNameFallback = "Services";

    /// <summary>
    /// The generated methods' names for one run: the hint, else the assembly's <c>DefaultMethodName</c>, else the
    /// assembly name, always starting with <c>Add</c>.
    /// </summary>
    /// <remarks>
    /// Create one per run and ask it for every registration. The default name is resolved once, here: sanitizing the
    /// assembly name for each registration allocated about 1 KB a time, three times per registration per run.
    /// </remarks>
    public sealed class MethodNames
    {
        private readonly string defaultName;

        public MethodNames(AssemblyRegistrationConfig config)
            => defaultName = WithPrefix(config.DefaultMethodName.NullIfEmpty() ?? SanitizeAssemblyName(config.AssemblyName));

        /// <summary>The name of the method a registration with <paramref name="hint"/> lands in.</summary>
        public string Of(string? hint) => hint.NullIfEmpty() is { } explicitHint ? WithPrefix(explicitHint) : defaultName;

        private static string WithPrefix(string name) => name.StartsWith(MethodPrefix, StringComparison.Ordinal) ? name : MethodPrefix + name;
    }

    /// <summary>The mode to emit: the registration's own, else the assembly's <c>DefaultMode</c>, else Add (D2, D3).</summary>
    public static ERegistrationMode ModeOf(ServiceRegistration registration, AssemblyRegistrationConfig config)
        => registration.Mode is not ERegistrationMode.Unspecified ? registration.Mode
            : config.DefaultMode is ERegistrationMode.TryAdd ? ERegistrationMode.TryAdd
            : ERegistrationMode.Add;

    /// <summary>
    /// Identifies the generated method: its name, and for a generic registration its arity and constraints, which
    /// decide which generic method of that name it goes in.
    /// </summary>
    public static string MethodKey(ServiceRegistration registration, MethodNames names)
        => registration.IsGeneric
            ? $"{names.Of(registration.MethodNameHint)}<{ConstraintSignature(registration.GenericInfo!)}>"
            : names.Of(registration.MethodNameHint);

    /// <summary>
    /// The arity and constraints of a generic registration. Registrations with the same signature share one generic
    /// method. Format: <c>2|where {0} : class|where {1} : global::System.IEquatable&lt;{0}&gt;</c>.
    /// </summary>
    public static string ConstraintSignature(GenericTypeInfo info)
        => $"{info.TypeParameterNames.Length}|{string.Join("|", info.ConstraintClauses.OrderBy(c => c, StringComparer.Ordinal))}";

    /// <summary>The service type as emitted (for a generic one, a template over the type parameters' positions).</summary>
    public static string ServiceKey(ServiceRegistration registration)
        => registration.IsGeneric ? registration.GenericInfo!.GenericServiceTypeName : registration.ServiceTypeName ?? registration.ImplementationTypeName!;

    /// <summary>The class as emitted (for a generic one, a template over the type parameters' positions).</summary>
    public static string ImplementationKey(ServiceRegistration registration)
        => registration.IsGeneric ? registration.GenericInfo!.GenericImplementationTypeName : registration.ImplementationTypeName!;

    /// <summary>A registration of the class as itself.</summary>
    public static bool IsSelf(ServiceRegistration registration) => ServiceKey(registration) == ImplementationKey(registration);

    /// <summary>
    /// The indexes into <paramref name="registrations"/> that are not emitted: forwards whose lifetime differs from
    /// their target's (REGISTER009).
    /// </summary>
    public static HashSet<int> NotEmitted(IReadOnlyList<ServiceRegistration> registrations, AssemblyRegistrationConfig config, CancellationToken ct)
        => new(Analyze(registrations, config, ct).Where(f => f.NotEmitted).Select(f => f.Index));

    /// <summary>REGISTER008, REGISTER009 and REGISTER012 over every site, each at its site's attribute.</summary>
    public static ImmutableArray<DiagnosticInfo> Check(IReadOnlyList<RegistrationSite> sites, AssemblyRegistrationConfig config, CancellationToken ct)
    {
        var findings = Analyze(sites.Select(s => s.Registration).ToList(), config, ct);
        if (findings.Count == 0)
            return ImmutableArray<DiagnosticInfo>.Empty;

        return findings
            .Select(f => new DiagnosticInfo(f.Rule, sites[f.Index].Location, f.Args.ToEquatableArray()))
            .ToImmutableArray();
    }

    private sealed class Finding(int index, DiagnosticDescriptor rule, bool notEmitted, params string[] args)
    {
        public int Index { get; } = index;
        public DiagnosticDescriptor Rule { get; } = rule;
        public bool NotEmitted { get; } = notEmitted;
        public string[] Args { get; } = args;
    }

    private static List<Finding> Analyze(IReadOnlyList<ServiceRegistration> registrations, AssemblyRegistrationConfig config, CancellationToken ct)
    {
        var findings = new List<Finding>();
        var names = new MethodNames(config);

        // GroupBy keeps the order of first appearance, and each group the input order.
        var methods = registrations
            .Select((registration, index) => (Registration: registration, Index: index))
            .GroupBy(r => MethodKey(r.Registration, names), StringComparer.Ordinal);

        foreach (var method in methods)
        {
            ct.ThrowIfCancellationRequested();
            var members = method.ToList();
            var methodName = names.Of(members[0].Registration.MethodNameHint);
            var notEmitted = new HashSet<int>();

            // D7, D8: a forward needs a self-registration of its class in this method, with its own lifetime.
            foreach (var (forward, index) in members.Where(m => m.Registration.IsForward))
            {
                var targets = members
                    .Where(m => !m.Registration.IsForward && IsSelf(m.Registration) && ImplementationKey(m.Registration) == ImplementationKey(forward))
                    .Select(m => m.Registration)
                    .ToList();

                if (targets.Count == 0)
                {
                    findings.Add(new Finding(index, DiagnosticRules.RegisterForwardWithoutTarget, false,
                        Display(forward, ImplementationKey(forward)), Display(forward, ServiceKey(forward)), methodName, forward.Lifetime.ToString()));
                }
                else if (targets.FirstOrDefault(t => t.Lifetime != forward.Lifetime) is { } target)
                {
                    findings.Add(new Finding(index, DiagnosticRules.RegisterForwardLifetimeMismatch, true,
                        Display(forward, ImplementationKey(forward)), Display(forward, ServiceKey(forward)), forward.Lifetime.ToString(), target.Lifetime.ToString()));
                    notEmitted.Add(index);
                }
            }

            // D15, N3: a TryAdd of a service type that an earlier statement of this method registers never applies.
            // Every emitted registration counts, whatever its mode; a TryAdd with several factories is several
            // statements, so its own first one makes the rest dead (D4).
            var firstRegistrant = new Dictionary<string, ServiceRegistration>(StringComparer.Ordinal);
            foreach (var (registration, index) in members)
            {
                if (notEmitted.Contains(index))
                    continue;

                var service = ServiceKey(registration);
                if (ModeOf(registration, config) == ERegistrationMode.TryAdd)
                {
                    var earlier = firstRegistrant.TryGetValue(service, out var found) ? found
                        : registration.FactoryExpressions.Length > 1 ? registration
                        : null;
                    if (earlier is not null)
                    {
                        findings.Add(new Finding(index, DiagnosticRules.RegisterTryAddNeverApplies, false,
                            Display(earlier, ImplementationKey(earlier)), Display(registration, service), methodName, Display(registration, ImplementationKey(registration))));
                    }
                }

                if (!firstRegistrant.ContainsKey(service))
                    firstRegistrant[service] = registration;
            }
        }

        return findings;
    }

    /// <summary>A type as a message shows it: without <c>global::</c>, a generic one with its own type parameters.</summary>
    private static string Display(ServiceRegistration registration, string typeName)
    {
        if (registration.IsGeneric)
            typeName = string.Format(CultureInfo.InvariantCulture, typeName, registration.GenericInfo!.TypeParameterNames);
        return typeName.Replace("global::", string.Empty);
    }

    /// <summary>
    /// Sanitizes an assembly name for use as a method name suffix.
    /// Splits by dots, capitalizes each part, joins them, and removes invalid characters.
    /// </summary>
    private static string SanitizeAssemblyName(string assemblyName)
    {
        if (string.IsNullOrEmpty(assemblyName))
            return DefaultMethodNameFallback;

        // Split by dots, capitalize each part, join
        var parts = assemblyName.Split('.')
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1));

        var result = string.Join("", parts);

        // Remove invalid identifier characters
        var sanitized = new StringBuilder();
        foreach (var c in result)
        {
            if (char.IsLetterOrDigit(c) || c == '_')
                sanitized.Append(c);
        }

        // Ensure doesn't start with digit
        if (sanitized.Length > 0 && char.IsDigit(sanitized[0]))
            sanitized.Insert(0, '_');

        return sanitized.Length > 0 ? sanitized.ToString() : DefaultMethodNameFallback;
    }
}
