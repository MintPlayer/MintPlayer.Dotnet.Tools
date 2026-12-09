namespace MintPlayer.SourceGenerators.Attributes;

/// <summary>
/// How the generated registration method adds a <c>[Register]</c> service to the service collection.
/// </summary>
/// <remarks>
/// Set it per registration with <see cref="RegisterAttribute.Mode"/>, or for the whole project with
/// <see cref="ServiceRegistrationConfigurationAttribute.DefaultMode"/>.
/// </remarks>
public enum ERegistrationMode
{
    /// <summary>
    /// Not set: the project's <see cref="ServiceRegistrationConfigurationAttribute.DefaultMode"/> applies, and
    /// <see cref="Add"/> when there is none.
    /// </summary>
    Unspecified,

    /// <summary>
    /// Always adds the registration: <c>services.AddScoped&lt;IService, Service&gt;()</c>. A later registration of the
    /// same service type wins when one service is resolved; every registration shows up in <c>IEnumerable&lt;T&gt;</c>.
    /// </summary>
    Add,

    /// <summary>
    /// Adds the registration only when the service type is not registered yet:
    /// <c>services.TryAddScoped&lt;IService, Service&gt;()</c>. Use it for a default that an application can replace,
    /// whether the application registers its own implementation before or after calling the generated method.
    /// </summary>
    /// <remarks>
    /// Within one generated method the first registration of a service type wins, so a second TryAdd of the same
    /// service type never applies (REGISTER012).
    /// </remarks>
    TryAdd,

    /// <summary>
    /// Adds this implementation to the implementations of the service type, unless this exact pair is already there:
    /// <c>services.TryAddEnumerable(ServiceDescriptor.Scoped&lt;IService, Service&gt;())</c>. Use it for one of several
    /// implementations resolved as <c>IEnumerable&lt;IService&gt;</c>, added once even when the generated method runs
    /// twice. <c>[Register(typeof(IHostedService), ServiceLifetime.Singleton, Mode = ERegistrationMode.TryAddEnumerable)]</c>
    /// registers a hosted service exactly as <c>AddHostedService&lt;T&gt;()</c> does.
    /// </summary>
    /// <remarks>
    /// Needs a service type other than the class itself (REGISTER006): .NET cannot tell such a registration apart from
    /// others and throws. A <c>[RegisterFactory]</c> method used here must return the class, typed as the class
    /// (REGISTER011).
    /// </remarks>
    TryAddEnumerable,
}
