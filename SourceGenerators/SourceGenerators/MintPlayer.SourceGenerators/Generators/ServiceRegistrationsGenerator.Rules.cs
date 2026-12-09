using Microsoft.CodeAnalysis;

namespace MintPlayer.SourceGenerators.Generators;

public static partial class DiagnosticRules
{
    public static readonly DiagnosticDescriptor RegisterAttributeAssemblyRequiresType = new(
        id: "REGISTER001",
        title: "When applied to assembly, [Register] must specify at least the implementation type",
        messageFormat: "When applied to assembly, [Register] must specify at least the implementation type. Use [assembly: Register(typeof(Implementation), ServiceLifetime.Scoped)] or [assembly: Register(typeof(IService), typeof(Implementation), ServiceLifetime.Scoped)]",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterAttributeClassRequiresLifetime = new(
        id: "REGISTER002",
        title: "When applied to class, [Register] must not have implementation type",
        messageFormat: "When applied to class, [Register] should not specify implementation type. Use [Register(typeof(IInterface), ServiceLifetime.Scoped)] instead",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterTypeNotAccessible = new(
        id: "REGISTER003",
        title: "[Register] type is not accessible from the generated registration method",
        messageFormat: "'{0}' is {1}, so the generated registration method cannot reference it. Make it internal or public, or remove [Register].",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterLifetimeUndefined = new(
        id: "REGISTER004",
        title: "[Register] lifetime is not a defined ServiceLifetime",
        messageFormat: "{0} is not a defined ServiceLifetime. Use ServiceLifetime.Singleton, Scoped or Transient.",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterServiceTypeNotExpressible = new(
        id: "REGISTER005",
        title: "[Register] service type cannot be expressed in the generated registration",
        messageFormat: "'{0}' cannot be registered as '{1}': {2}",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterTryAddEnumerableOnSelf = new(
        id: "REGISTER006",
        title: "TryAddEnumerable needs a service type other than the class",
        messageFormat: "'{0}' cannot be registered as itself with TryAddEnumerable: .NET throws an ArgumentException for a descriptor whose implementation type is its service type. Register it as a service type it implements, or use Add or TryAdd.",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterForwardOnSelf = new(
        id: "REGISTER007",
        title: "A self-registration cannot be a forward",
        messageFormat: "'{0}' cannot be forwarded to itself: it would resolve itself, endlessly. Put Forward = true on a registration with a service type, and keep this one as the target.",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterForwardWithoutTarget = new(
        id: "REGISTER008",
        title: "A forward needs a self-registration of its class in the same generated method",
        messageFormat: "'{1}' is forwarded to '{0}', but {2} does not register '{0}' as itself, so resolving '{1}' throws unless the application registers '{0}'. Add [Register(ServiceLifetime.{3})] for the same method.",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterForwardLifetimeMismatch = new(
        id: "REGISTER009",
        title: "A forward must have its target's lifetime",
        messageFormat: "'{1}' is forwarded to '{0}' as {2}, but '{0}' is registered as {3}. A shorter forward disposes the target when its scope ends; a longer one captures a shorter-lived instance. Use ServiceLifetime.{3}. The forward is not emitted.",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterModeUndefined = new(
        id: "REGISTER010",
        title: "Registration mode is not valid",
        messageFormat: "{0} = {1} is not valid: {2}. {3} is used instead.",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterFactoryNotUsableForTryAddEnumerable = new(
        id: "REGISTER011",
        title: "A factory for a TryAddEnumerable registration must return the class",
        messageFormat: "'{0}' returns '{1}', but TryAddEnumerable tells implementations apart by their type, so a factory for it must return '{2}'. The TryAddEnumerable registration of '{2}' is emitted without this factory.",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegisterTryAddNeverApplies = new(
        id: "REGISTER012",
        title: "This TryAdd never takes effect",
        messageFormat: "'{1}' is already registered by '{0}' earlier in {2}, so this TryAdd of '{3}' never takes effect. Use Mode = ERegistrationMode.TryAddEnumerable to keep every implementation in the list, or register '{1}' only once.",
        category: "MintPlayer.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);
}
