using Microsoft.Extensions.DependencyInjection;
using MintPlayer.SourceGenerators.Tools;
using MintPlayer.ValueComparerGenerator.Attributes;

namespace MintPlayer.SourceGenerators.Models;

/// <summary>
/// Represents a service registration extracted from a [Register] attribute.
/// </summary>
[GenerateEquality]
public partial class ServiceRegistration
{
    /// <summary>
    /// The fully-qualified name of the service type (interface or class).
    /// Null when registering a class as itself (self-registration).
    /// </summary>
    public string? ServiceTypeName { get; set; }

    /// <summary>
    /// The fully-qualified name of the implementation type.
    /// </summary>
    public string? ImplementationTypeName { get; set; }

    /// <summary>
    /// The service lifetime (Singleton, Scoped, or Transient).
    /// </summary>
    public ServiceLifetime Lifetime { get; set; }

    /// <summary>
    /// Optional hint for the generated extension method name.
    /// When null, the default method name based on assembly name is used.
    /// </summary>
    public string? MethodNameHint { get; set; } = string.Empty;

    /// <summary>
    /// Ready-to-emit argument expressions for the static factories marked with
    /// <c>[RegisterFactory]</c> that create this service — for example
    /// <c>global::Demo.Greeter.Create</c> or <c>sp =&gt; global::Demo.Greeter.Create()</c>.
    /// </summary>
    /// <remarks>
    /// Full expressions rather than bare method names, because whether a factory can be passed as
    /// a method group depends on its signature, and only the generator has the symbol information
    /// to decide. A parameterless factory has to be wrapped in a lambda: the
    /// <c>AddScoped&lt;T&gt;</c> overload takes <c>Func&lt;IServiceProvider, T&gt;</c>, so passing
    /// the method group directly produces CS1503 in the consumer's build.
    /// </remarks>
    public string[] FactoryExpressions { get; set; } = [];

    /// <summary>
    /// The accessibility level of the generated extension method (Public or Internal).
    /// </summary>
    public Attributes.EGeneratedAccessibility Accessibility { get; set; }

    /// <summary>
    /// Indicates whether this registration is for an open generic type.
    /// </summary>
    public bool IsGeneric { get; set; }

    /// <summary>
    /// Contains type parameter and constraint information for generic registrations.
    /// Null when IsGeneric is false.
    /// </summary>
    public GenericTypeInfo? GenericInfo { get; set; }

    /// <summary>
    /// The mode as written on the attribute, a defined value. <see cref="Attributes.ERegistrationMode.Unspecified"/> is
    /// resolved against the assembly's <c>DefaultMode</c> after <c>Collect</c>, by <see cref="Generators.RegistrationPlan"/>.
    /// </summary>
    public Attributes.ERegistrationMode Mode { get; set; }

    /// <summary>
    /// A forward: the service type is resolved from the class's own registration (<c>Forward = true</c>). Never true
    /// for a self-registration (REGISTER007), and a forward carries no <see cref="FactoryExpressions"/>.
    /// </summary>
    public bool IsForward { get; set; }
}

/// <summary>
/// One registration with the location of its attribute, for the cross-registration checks (REGISTER008, 009, 012).
/// </summary>
/// <remarks>
/// The producer never sees a site, only <see cref="Registration"/>: a location moves with every edit above the class,
/// and the source output must not re-run for that.
/// </remarks>
[GenerateEquality]
public partial class RegistrationSite
{
    public ServiceRegistration Registration { get; set; } = new();

    /// <summary>The attribute's location, or null when it has none.</summary>
    public LocationKey? Location { get; set; }
}

/// <summary>
/// The registrations one <c>[Register]</c>-attributed declaration (or the assembly) contributes, in attribute order.
/// </summary>
[GenerateEquality]
public partial class RegistrationSet
{
    public EquatableArray<RegistrationSite> Sites { get; set; } = EquatableArray<RegistrationSite>.Empty;
}
