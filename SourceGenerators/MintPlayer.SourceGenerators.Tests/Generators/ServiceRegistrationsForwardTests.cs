using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MintPlayer.SourceGenerators.Tests._Infrastructure;
using static MintPlayer.SourceGenerators.Tests._Infrastructure.RegistrationFixture;

namespace MintPlayer.SourceGenerators.Tests.Generators;

/// <summary>
/// <c>[Register(…, Forward = true)]</c> (#225, <c>docs/PRD-RegisterModesAndForwarding.md</c>, F1-F8), and the .NET
/// facts the forward's emitted shape rests on (S2).
/// </summary>
public class ServiceRegistrationsForwardTests
{
    private const string MessageBus = """
        public interface IMessageBus { }
        public interface IMessageOutbox { }
        """;

    #region S2: what TryAddEnumerable accepts (DI 11.0.0, no generator)

    private sealed class Sweeper : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>S2a (F4): a forward typed as the service cannot be told apart, so TryAddEnumerable throws.</summary>
    [Fact]
    public void S2a_AForwardTypedAsTheService_IsRejectedByTryAddEnumerable()
    {
        var services = new ServiceCollection();
        var act = () => services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService>(sp => sp.GetRequiredService<Sweeper>()));
        act.Should().Throw<ArgumentException>();
    }

    /// <summary>S2b-d (F4, F5): a forward typed as the class is accepted, and de-duplicates against the plain pair and <c>AddHostedService</c>.</summary>
    [Fact]
    public void S2bcd_AForwardTypedAsTheClass_IsAccepted_AndDeduplicates()
    {
        var services = new ServiceCollection();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, Sweeper>(sp => sp.GetRequiredService<Sweeper>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, Sweeper>());
        services.AddHostedService<Sweeper>();

        services.Count(d => d.ServiceType == typeof(IHostedService)).Should().Be(1);
    }

    #endregion

    /// <summary>F1 (G3): one instance per scope under the class and both forwarded interfaces.</summary>
    [Fact]
    public void F1_Forwards_ResolveTheClasssOwnInstance()
    {
        var run = Run($$"""
            {{Preamble}}

            {{MessageBus}}

            [Register(ServiceLifetime.Scoped)]
            [Register(typeof(IMessageBus), ServiceLifetime.Scoped, Forward = true)]
            [Register(typeof(IMessageOutbox), ServiceLifetime.Scoped, Forward = true)]
            public class MessageBus : IMessageBus, IMessageOutbox { }
            """);

        run.AllSources.Should().Contain(
            $"{Scse}.AddScoped<global::Demo.IMessageBus, global::Demo.MessageBus>(services, sp => {Spse}.GetRequiredService<global::Demo.MessageBus>(sp));");
        run.Reported("REGISTER008").Should().BeEmpty();

        var emitted = new EmittedRegistrations(run);
        using var provider = emitted.Registered().BuildServiceProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        var bus = first.ServiceProvider.GetRequiredService(emitted.Type("MessageBus"));
        first.ServiceProvider.GetRequiredService(emitted.Type("IMessageBus")).Should().BeSameAs(bus);
        first.ServiceProvider.GetRequiredService(emitted.Type("IMessageOutbox")).Should().BeSameAs(bus);
        second.ServiceProvider.GetRequiredService(emitted.Type("IMessageBus")).Should().NotBeSameAs(bus);
    }

    /// <summary>F2: a TryAdd forward leaves the application's own registration of the service type in place.</summary>
    [Fact]
    public void F2_TryAddForwards_YieldToTheApplication()
    {
        var run = Run($$"""
            {{Preamble}}

            {{MessageBus}}

            [Register(ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]
            [Register(typeof(IMessageBus), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd, Forward = true)]
            [Register(typeof(IMessageOutbox), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd, Forward = true)]
            public class MessageBus : IMessageBus, IMessageOutbox { }

            public class AppBus : IMessageBus { }
            """);

        run.AllSources.Should().Contain(
            $"{Scde}.TryAddScoped<global::Demo.IMessageBus>(services, sp => {Spse}.GetRequiredService<global::Demo.MessageBus>(sp));");

        var emitted = new EmittedRegistrations(run);
        var services = new ServiceCollection();
        services.AddScoped(emitted.Type("IMessageBus"), emitted.Type("AppBus"));
        emitted.Call(services);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService(emitted.Type("IMessageBus")).GetType().Should().Be(emitted.Type("AppBus"));
        var bus = scope.ServiceProvider.GetRequiredService(emitted.Type("MessageBus"));
        scope.ServiceProvider.GetRequiredService(emitted.Type("IMessageOutbox")).Should().BeSameAs(bus);
    }

    /// <summary>F3 (F4, F5): a hosted service forwarded into TryAddEnumerable is the class's own singleton, added once.</summary>
    [Fact]
    public void F3_AHostedServiceForward_IsAddedOnce_AndIsTheSingleton()
    {
        var run = Run($$"""
            {{Preamble}}

            [Register(ServiceLifetime.Singleton, Mode = ERegistrationMode.TryAdd)]
            [Register(typeof(Microsoft.Extensions.Hosting.IHostedService), ServiceLifetime.Singleton, Mode = ERegistrationMode.TryAddEnumerable, Forward = true)]
            public class Sweeper : Microsoft.Extensions.Hosting.IHostedService
            {
                {{HostedServiceBody}}
            }
            """);

        run.AllSources.Should().Contain(
            $"{Scde}.TryAddEnumerable(services, {Sd}.Singleton<global::Microsoft.Extensions.Hosting.IHostedService, global::Demo.Sweeper>(sp => {Spse}.GetRequiredService<global::Demo.Sweeper>(sp)));");

        var emitted = new EmittedRegistrations(run);
        var services = emitted.Registered(times: 2);
        services.Count(d => d.ServiceType == typeof(IHostedService)).Should().Be(1);

        using var provider = services.BuildServiceProvider();
        provider.GetServices<IHostedService>().Single().Should().BeSameAs(provider.GetRequiredService(emitted.Type("Sweeper")));
    }

    /// <summary>F4: an assembly-level forward onto an assembly-level self-registration.</summary>
    [Fact]
    public void F4_AssemblyLevelForward_ResolvesTheSameInstance()
    {
        var run = Run("""
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            [assembly: Register(typeof(Demo.Ext), ServiceLifetime.Singleton)]
            [assembly: Register(typeof(Demo.IExt), typeof(Demo.Ext), ServiceLifetime.Singleton, Forward = true)]

            namespace Demo;

            public interface IExt { }
            public class Ext : IExt { }
            """);

        run.Reported("REGISTER008").Should().BeEmpty();
        var emitted = new EmittedRegistrations(run);
        using var provider = emitted.Registered().BuildServiceProvider();
        provider.GetRequiredService(emitted.Type("IExt")).Should().BeSameAs(provider.GetRequiredService(emitted.Type("Ext")));
    }

    /// <summary>F5 (D10): a generic class forwards inside its generic method.</summary>
    [Fact]
    public void F5_GenericForward_ResolvesTheSameInstance()
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IRepo<T> { }

            [Register(ServiceLifetime.Scoped)]
            [Register(typeof(IRepo<>), ServiceLifetime.Scoped, Forward = true)]
            public class Repo<T> : IRepo<T> { }
            """);

        run.AllSources.Should().Contain(
            $"{Scse}.AddScoped<global::Demo.IRepo<T>, global::Demo.Repo<T>>(services, sp => {Spse}.GetRequiredService<global::Demo.Repo<T>>(sp));");
        run.Reported("REGISTER008").Should().BeEmpty();

        var emitted = new EmittedRegistrations(run);
        using var provider = emitted.Registered(1, "AddTestInput", typeof(string)).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService(emitted.Type("Repo`1").MakeGenericType(typeof(string)));
        scope.ServiceProvider.GetRequiredService(emitted.Type("IRepo`1").MakeGenericType(typeof(string))).Should().BeSameAs(repo);
    }

    /// <summary>F6: the self-registration may sit on another part of a partial class.</summary>
    [Fact]
    public void F6_PartialClass_SelfOnOnePart_ForwardOnTheOther()
    {
        var run = Run(
            $$"""
            {{Preamble}}

            public interface IMessageBus { }

            [Register(ServiceLifetime.Scoped)]
            public partial class MessageBus : IMessageBus { }
            """,
            $$"""
            {{Preamble}}

            [Register(typeof(IMessageBus), ServiceLifetime.Scoped, Forward = true)]
            public partial class MessageBus { }
            """);

        run.Reported("REGISTER008").Should().BeEmpty();
        var emitted = new EmittedRegistrations(run);
        using var provider = emitted.Registered().BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService(emitted.Type("IMessageBus"))
            .Should().BeSameAs(scope.ServiceProvider.GetRequiredService(emitted.Type("MessageBus")));
    }

    /// <summary>F7 (D4): a factory serves the self-registration only; the forward resolves what it made.</summary>
    [Fact]
    public void F7_AFactory_ServesTheSelfRegistration_AndTheForwardResolvesItsInstance()
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IGreeter { string Name { get; } }

            [Register(ServiceLifetime.Scoped)]
            [Register(typeof(IGreeter), ServiceLifetime.Scoped, Forward = true)]
            public class Greeter : IGreeter
            {
                public string Name { get; init; } = "constructor";

                [RegisterFactory]
                public static Greeter Create() => new Greeter { Name = "factory" };
            }
            """);

        run.AllSources.Should().Contain($"{Scse}.AddScoped<global::Demo.Greeter>(services, sp => global::Demo.Greeter.Create());");
        run.AllSources.Should().Contain(
            $"{Scse}.AddScoped<global::Demo.IGreeter, global::Demo.Greeter>(services, sp => {Spse}.GetRequiredService<global::Demo.Greeter>(sp));");

        var emitted = new EmittedRegistrations(run);
        using var provider = emitted.Registered().BuildServiceProvider();
        using var scope = provider.CreateScope();
        var greeter = scope.ServiceProvider.GetRequiredService(emitted.Type("Greeter"));
        scope.ServiceProvider.GetRequiredService(emitted.Type("IGreeter")).Should().BeSameAs(greeter);
        greeter.GetType().GetProperty("Name")!.GetValue(greeter).Should().Be("factory");
    }

    /// <summary>F8 (F10): a same-lifetime forward of a disposable singleton leaves it alive when a scope ends.</summary>
    [Fact]
    public void F8_ASameLifetimeForward_DoesNotDisposeTheSingletonWithTheScope()
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IBus { }

            [Register(ServiceLifetime.Singleton)]
            [Register(typeof(IBus), ServiceLifetime.Singleton, Forward = true)]
            public class Bus : IBus, System.IDisposable
            {
                public int DisposeCount { get; private set; }
                public void Dispose() => DisposeCount++;
            }
            """);

        var emitted = new EmittedRegistrations(run);
        using var provider = emitted.Registered().BuildServiceProvider();
        var bus = provider.GetRequiredService(emitted.Type("Bus"));
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService(emitted.Type("IBus")).Should().BeSameAs(bus);

        bus.GetType().GetProperty("DisposeCount")!.GetValue(bus).Should().Be(0);
    }
}
