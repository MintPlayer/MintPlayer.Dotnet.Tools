using Microsoft.Extensions.DependencyInjection;

namespace MintPlayer.SourceGenerators.Tests.Generators.InjectBaseConstructorFixtures;

// Compiled base classes for InjectBaseConstructorRankingTests: a fixture derives from them through a metadata
// reference to this assembly, so the generator sees their constructors as symbols from metadata, with [Obsolete],
// [ActivatorUtilitiesConstructor] and accessibility exactly as a NuGet package would show them.

public interface IRa { }
public sealed class Ra : IRa { }
public interface IRb { }
public sealed class Rb : IRb { }
public interface IRc { }
public sealed class Rc : IRc { }

/// <summary>The #222 shape: the longest constructor is obsolete, a shorter one is current.</summary>
public class ObsoleteLongestBase
{
    [Obsolete("Use the constructor without IRc.")]
    public ObsoleteLongestBase(IRa a, IRb b, IRc c) : this(a, b) => C = c;

    public ObsoleteLongestBase(IRa a, IRb b)
    {
        A = a;
        B = b;
    }

    public IRa A { get; }
    public IRb B { get; }
    public IRc? C { get; }
}

/// <summary>The only parameterized constructor is obsolete: it is still the one to call.</summary>
public class OnlyObsoleteBase
{
    [Obsolete("Nothing replaces it.")]
    public OnlyObsoleteBase(IRa a) => A = a;

    public IRa A { get; }
}

/// <summary>A longer error-obsolete constructor and a shorter warning-obsolete one.</summary>
public class WarningAndErrorObsoleteBase
{
    [Obsolete("Warns.")]
    public WarningAndErrorObsoleteBase(IRa a) => A = a;

    [Obsolete("Does not compile.", error: true)]
    public WarningAndErrorObsoleteBase(IRa a, IRb b) => A = a;

    public IRa A { get; }
}

/// <summary>An obsolete parameterized constructor and a current parameterless one.</summary>
public class ObsoleteWithCurrentParameterlessBase
{
    [Obsolete("Use the parameterless constructor.")]
    public ObsoleteWithCurrentParameterlessBase(IRa a, IRb b) { }

    public ObsoleteWithCurrentParameterlessBase() { }
}

/// <summary>A longer constructor another assembly cannot call.</summary>
public class InternalLongerBase
{
    internal InternalLongerBase(IRa a, IRb b) => A = a;

    public InternalLongerBase(IRa a) => A = a;

    public IRa A { get; }
}

/// <summary>A longer constructor only a derived class in this assembly can call.</summary>
public class PrivateProtectedLongerBase
{
    private protected PrivateProtectedLongerBase(IRa a, IRb b) => A = a;

    public PrivateProtectedLongerBase(IRa a) => A = a;

    public IRa A { get; }
}

/// <summary>A longer constructor every derived class can call.</summary>
public class ProtectedInternalLongerBase
{
    protected internal ProtectedInternalLongerBase(IRa a, IRb b) => A = a;

    public ProtectedInternalLongerBase(IRa a) => A = a;

    public IRa A { get; }
}

public interface IOpt<T> { }
public sealed class Opt<T> : IOpt<T> { }
public interface ILf { }
public sealed class Lf : ILf { }
public interface IEnc { }
public sealed class Enc : IEnc { }
public interface IClock { }
public sealed class Clock : IClock { }

/// <summary>Shaped like ASP.NET Core's <c>AuthenticationHandler&lt;TOptions&gt;</c> (#222).</summary>
public abstract class HandlerBase<TOptions> where TOptions : class
{
    [Obsolete("IClock is obsolete, use TimeProvider instead.")]
    protected HandlerBase(IOpt<TOptions> options, ILf logger, IEnc encoder, IClock clock) : this(options, logger, encoder) { }

    protected HandlerBase(IOpt<TOptions> options, ILf logger, IEnc encoder)
    {
        Options = options;
        Logger = logger;
        Encoder = encoder;
    }

    public IOpt<TOptions> Options { get; }
    public ILf Logger { get; }
    public IEnc Encoder { get; }
}

/// <summary>The constructor marked for DI is the shorter one.</summary>
public class MarkedShorterBase
{
    [ActivatorUtilitiesConstructor]
    public MarkedShorterBase(IRa a) => A = a;

    public MarkedShorterBase(IRa a, IRb b) => A = a;

    public IRa A { get; }
}

/// <summary>The constructor marked for DI is also warning-obsolete: the marker outranks the warning.</summary>
public class MarkedObsoleteBase
{
    [ActivatorUtilitiesConstructor, Obsolete("Marked and obsolete.")]
    public MarkedObsoleteBase(IRa a) => A = a;

    public MarkedObsoleteBase(IRa a, IRb b) => A = a;

    public IRa A { get; }
}

/// <summary>The constructor marked for DI is error-obsolete: it can never be called, so it never wins.</summary>
public class MarkedErrorObsoleteBase
{
    [ActivatorUtilitiesConstructor, Obsolete("Marked and removed.", error: true)]
    public MarkedErrorObsoleteBase(IRa a) => A = a;

    public MarkedErrorObsoleteBase(IRa a, IRb b) => A = a;

    public IRa A { get; }
}

/// <summary>Two marked constructors: the ordering decides between them.</summary>
public class TwoMarkedBase
{
    [ActivatorUtilitiesConstructor]
    public TwoMarkedBase(IRa a) => A = a;

    [ActivatorUtilitiesConstructor]
    public TwoMarkedBase(IRa a, IRb b) => A = a;

    public IRa A { get; }
}
