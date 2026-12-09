using MintPlayer.SourceGenerators.Attributes;
using MintPlayer.ValueComparerGenerator.Attributes;

namespace MintPlayer.SourceGenerators.Models;

/// <summary>
/// Holds assembly-level configuration for service registration generation.
/// </summary>
[GenerateEquality]
public partial class AssemblyRegistrationConfig
{
    /// <summary>
    /// The name of the assembly being processed.
    /// </summary>
    public string AssemblyName { get; set; } = string.Empty;

    /// <summary>
    /// The default method name configured via ServiceRegistrationConfigurationAttribute.
    /// Null if not specified.
    /// </summary>
    public string? DefaultMethodName { get; set; }

    /// <summary>
    /// The default accessibility configured via ServiceRegistrationConfigurationAttribute.
    /// </summary>
    public EGeneratedAccessibility DefaultAccessibility { get; set; } = EGeneratedAccessibility.Unspecified;

    /// <summary>
    /// The default mode configured via ServiceRegistrationConfigurationAttribute: <see cref="ERegistrationMode.Add"/>,
    /// <see cref="ERegistrationMode.TryAdd"/> or <see cref="ERegistrationMode.Unspecified"/>. Any other value was reported
    /// as REGISTER010 and is stored as <see cref="ERegistrationMode.Unspecified"/>.
    /// </summary>
    public ERegistrationMode DefaultMode { get; set; } = ERegistrationMode.Unspecified;
}
