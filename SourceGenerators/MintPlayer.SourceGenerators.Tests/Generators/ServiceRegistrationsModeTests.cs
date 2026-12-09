using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MintPlayer.SourceGenerators.Tests._Infrastructure;
using static MintPlayer.SourceGenerators.Tests._Infrastructure.RegistrationFixture;

namespace MintPlayer.SourceGenerators.Tests.Generators;

/// <summary>
/// <c>[Register(…, Mode = …)]</c> and <c>DefaultMode</c> (#225, <c>docs/PRD-RegisterModesAndForwarding.md</c>, M1-M12).
/// Each test asserts what the generated method does to a real <see cref="ServiceCollection"/>, and the emitted call
/// where its exact shape is a decision (D4, D5).
/// </summary>
public class ServiceRegistrationsModeTests
{
    private static Type ResolvedType(IServiceCollection services, Type serviceType)
    {
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService(serviceType).GetType();
    }

    private static int CountOf(IServiceCollection services, Type serviceType) => services.Count(d => d.ServiceType == serviceType);

    private static string NameOf(object instance) => (string)instance.GetType().GetProperty("Name")!.GetValue(instance)!;

    /// <summary>M1: a TryAdd default yields to an application's own registration, before or after it.</summary>
    [Fact]
    public void M1_TryAdd_LetsTheApplicationsOwnRegistrationWin_InEitherOrder()
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IFoo { }

            [Register(typeof(IFoo), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]
            public class Foo : IFoo { }

            public class AppFoo : IFoo { }
            """);

        run.AllSources.Should().Contain($"{Scde}.TryAddScoped<global::Demo.IFoo, global::Demo.Foo>(services);");
        var emitted = new EmittedRegistrations(run);
        Type iFoo = emitted.Type("IFoo"), foo = emitted.Type("Foo"), appFoo = emitted.Type("AppFoo");

        var before = new ServiceCollection();
        before.AddScoped(iFoo, appFoo);
        emitted.Call(before);
        ResolvedType(before, iFoo).Should().Be(appFoo, "the application registered first, and TryAdd leaves it alone");

        var after = emitted.Registered();
        after.AddScoped(iFoo, appFoo);
        ResolvedType(after, iFoo).Should().Be(appFoo, "the application's later registration wins a single resolve");

        ResolvedType(emitted.Registered(), iFoo).Should().Be(foo);
    }

    /// <summary>M2: a self-registration under TryAdd is added once, however often the method runs.</summary>
    [Fact]
    public void M2_SelfRegistrationUnderTryAdd_IsAddedOnce()
    {
        var run = Run($$"""
            {{Preamble}}

            [Register(ServiceLifetime.Singleton, Mode = ERegistrationMode.TryAdd)]
            public class Foo { }
            """);

        run.AllSources.Should().Contain($"{Scde}.TryAddSingleton<global::Demo.Foo>(services);");
        var emitted = new EmittedRegistrations(run);
        CountOf(emitted.Registered(times: 2), emitted.Type("Foo")).Should().Be(1);
    }

    /// <summary>M3: TryAddEnumerable keeps every implementation, each once.</summary>
    [Fact]
    public void M3_TryAddEnumerable_KeepsEachImplementationOnce()
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IHandler { }

            [Register(typeof(IHandler), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAddEnumerable)]
            public class AuditHandler : IHandler { }

            [Register(typeof(IHandler), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAddEnumerable)]
            public class MailHandler : IHandler { }
            """);

        run.AllSources.Should().Contain($"{Scde}.TryAddEnumerable(services, {Sd}.Scoped<global::Demo.IHandler, global::Demo.AuditHandler>());");
        var emitted = new EmittedRegistrations(run);
        var services = emitted.Registered(times: 2);
        var iHandler = emitted.Type("IHandler");

        CountOf(services, iHandler).Should().Be(2);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetServices(iHandler).Select(h => h!.GetType().Name).Should().Equal("AuditHandler", "MailHandler");
    }

    /// <summary>M4 (G2): TryAddEnumerable of <see cref="IHostedService"/> is exactly <c>AddHostedService&lt;T&gt;()</c>.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void M4_HostedServiceUnderTryAddEnumerable_DeduplicatesAgainstAddHostedService(bool applicationFirst)
    {
        var run = Run($$"""
            {{Preamble}}

            [Register(typeof(Microsoft.Extensions.Hosting.IHostedService), ServiceLifetime.Singleton, Mode = ERegistrationMode.TryAddEnumerable)]
            public class Sweeper : Microsoft.Extensions.Hosting.IHostedService
            {
                {{HostedServiceBody}}
            }
            """);

        var emitted = new EmittedRegistrations(run);
        var addHostedService = typeof(ServiceCollectionHostedServiceExtensions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == nameof(ServiceCollectionHostedServiceExtensions.AddHostedService) && m.GetParameters().Length == 1)
            .MakeGenericMethod(emitted.Type("Sweeper"));

        var services = new ServiceCollection();
        if (applicationFirst) addHostedService.Invoke(null, [services]);
        emitted.Call(services);
        emitted.Call(services);
        if (!applicationFirst) addHostedService.Invoke(null, [services]);

        CountOf(services, typeof(IHostedService)).Should().Be(1);
    }

    /// <summary>M5 (D3): <c>DefaultMode = TryAdd</c> applies to a <c>[Register]</c> without a mode; <c>Mode = Add</c> overrides it.</summary>
    [Fact]
    public void M5_DefaultModeTryAdd_AppliesUnlessTheRegistrationSaysAdd()
    {
        var run = Run("""
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            [assembly: ServiceRegistrationConfiguration(DefaultMode = ERegistrationMode.TryAdd)]

            namespace Demo;

            public interface IFoo { }
            public interface IBar { }

            [Register(typeof(IFoo), ServiceLifetime.Scoped)]
            public class Foo : IFoo { }

            [Register(typeof(IBar), ServiceLifetime.Scoped, Mode = ERegistrationMode.Add)]
            public class Bar : IBar { }

            public class AppFoo : IFoo { }
            public class AppBar : IBar { }
            """);

        run.AllSources.Should().Contain($"{Scde}.TryAddScoped<global::Demo.IFoo, global::Demo.Foo>(services);");
        run.AllSources.Should().Contain($"{Scse}.AddScoped<global::Demo.IBar, global::Demo.Bar>(services);");

        var emitted = new EmittedRegistrations(run);
        var services = new ServiceCollection();
        services.AddScoped(emitted.Type("IFoo"), emitted.Type("AppFoo"));
        services.AddScoped(emitted.Type("IBar"), emitted.Type("AppBar"));
        emitted.Call(services);

        ResolvedType(services, emitted.Type("IFoo")).Should().Be(emitted.Type("AppFoo"));
        ResolvedType(services, emitted.Type("IBar")).Should().Be(emitted.Type("Bar"));
    }

    /// <summary>M6: an assembly-level <c>[Register]</c> takes a mode too.</summary>
    [Fact]
    public void M6_AssemblyLevelRegistrations_TakeAMode()
    {
        var run = Run("""
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            [assembly: Register(typeof(Demo.IExt), typeof(Demo.Ext), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]
            [assembly: Register(typeof(Demo.Other), ServiceLifetime.Singleton, Mode = ERegistrationMode.TryAdd)]

            namespace Demo;

            public interface IExt { }
            public class Ext : IExt { }
            public class AppExt : IExt { }
            public class Other { }
            """);

        run.AllSources.Should().Contain($"{Scde}.TryAddScoped<global::Demo.IExt, global::Demo.Ext>(services);");
        run.AllSources.Should().Contain($"{Scde}.TryAddSingleton<global::Demo.Other>(services);");

        var emitted = new EmittedRegistrations(run);
        var twice = emitted.Registered(times: 2);
        CountOf(twice, emitted.Type("IExt")).Should().Be(1);
        CountOf(twice, emitted.Type("Other")).Should().Be(1);

        var services = new ServiceCollection();
        services.AddScoped(emitted.Type("IExt"), emitted.Type("AppExt"));
        emitted.Call(services);
        ResolvedType(services, emitted.Type("IExt")).Should().Be(emitted.Type("AppExt"));
    }

    /// <summary>M7 (D10): a generic class follows the same modes inside its generic method.</summary>
    [Theory]
    [InlineData("Add", 2, "{0}.AddScoped<global::Demo.IRepo<T>, global::Demo.Repo<T>>(services);")]
    [InlineData("TryAdd", 1, "{1}.TryAddScoped<global::Demo.IRepo<T>, global::Demo.Repo<T>>(services);")]
    [InlineData("TryAddEnumerable", 1, "{1}.TryAddEnumerable(services, {2}.Scoped<global::Demo.IRepo<T>, global::Demo.Repo<T>>());")]
    public void M7_GenericClasses_FollowTheMode(string mode, int descriptorsAfterTwoCalls, string emittedCall)
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IRepo<T> { }

            [Register(typeof(IRepo<>), ServiceLifetime.Scoped, Mode = ERegistrationMode.{{mode}})]
            public class Repo<T> : IRepo<T> { }
            """);

        run.AllSources.Should().Contain(string.Format(emittedCall, Scse, Scde, Sd));
        var emitted = new EmittedRegistrations(run);
        var services = emitted.Registered(2, "AddTestInput", typeof(string));
        var closed = emitted.Type("IRepo`1").MakeGenericType(typeof(string));

        CountOf(services, closed).Should().Be(descriptorsAfterTwoCalls);
        ResolvedType(services, closed).Should().Be(emitted.Type("Repo`1").MakeGenericType(typeof(string)));
    }

    /// <summary>M8: a record registers under every mode.</summary>
    [Theory]
    [InlineData("Add")]
    [InlineData("TryAdd")]
    [InlineData("TryAddEnumerable")]
    public void M8_Records_RegisterUnderEveryMode(string mode)
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IFoo { }

            [Register(typeof(IFoo), ServiceLifetime.Scoped, Mode = ERegistrationMode.{{mode}})]
            public record Foo : IFoo;
            """);

        var emitted = new EmittedRegistrations(run);
        ResolvedType(emitted.Registered(), emitted.Type("IFoo")).Should().Be(emitted.Type("Foo"));
    }

    /// <summary>M9: a <c>[RegisterFactory]</c> under TryAdd is passed to <c>TryAdd{Lifetime}&lt;TService&gt;(factory)</c>.</summary>
    [Theory]
    [InlineData("Create()", "sp => global::Demo.Greeter.Create()")]
    [InlineData("Create(System.IServiceProvider sp)", "global::Demo.Greeter.Create")]
    public void M9_FactoryUnderTryAdd_IsUsed_AndYieldsToTheApplication(string signature, string factoryExpression)
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IGreeter { string Name { get; } }

            [Register(typeof(IGreeter), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]
            public class Greeter : IGreeter
            {
                public string Name { get; init; } = "constructor";

                [RegisterFactory]
                public static Greeter {{signature}} => new Greeter { Name = "factory" };
            }

            public class AppGreeter : IGreeter { public string Name => "application"; }
            """);

        run.AllSources.Should().Contain($"{Scde}.TryAddScoped<global::Demo.IGreeter>(services, {factoryExpression});");
        var emitted = new EmittedRegistrations(run);
        var iGreeter = emitted.Type("IGreeter");

        using (var provider = emitted.Registered().BuildServiceProvider())
            NameOf(provider.CreateScope().ServiceProvider.GetRequiredService(iGreeter)).Should().Be("factory");

        var services = new ServiceCollection();
        services.AddScoped(iGreeter, emitted.Type("AppGreeter"));
        emitted.Call(services);
        ResolvedType(services, iGreeter).Should().Be(emitted.Type("AppGreeter"));
    }

    /// <summary>M10 (D14): under TryAddEnumerable a factory returning the class becomes <c>ServiceDescriptor.{L}&lt;I, C&gt;(factory)</c>.</summary>
    [Theory]
    [InlineData("Create()", "sp => global::Demo.AuditHandler.Create()")]
    [InlineData("Create(System.IServiceProvider sp)", "global::Demo.AuditHandler.Create")]
    public void M10_FactoryReturningTheClass_UnderTryAddEnumerable_IsUsedOnce(string signature, string factoryExpression)
    {
        var run = Run($$"""
            {{Preamble}}

            public interface IHandler { string Name { get; } }

            [Register(typeof(IHandler), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAddEnumerable)]
            public class AuditHandler : IHandler
            {
                public string Name { get; init; } = "constructor";

                [RegisterFactory]
                public static AuditHandler {{signature}} => new AuditHandler { Name = "factory" };
            }
            """);

        run.AllSources.Should().Contain($"{Scde}.TryAddEnumerable(services, {Sd}.Scoped<global::Demo.IHandler, global::Demo.AuditHandler>({factoryExpression}));");
        run.Reported("REGISTER011").Should().BeEmpty();

        var emitted = new EmittedRegistrations(run);
        var services = emitted.Registered(times: 2);
        var iHandler = emitted.Type("IHandler");
        CountOf(services, iHandler).Should().Be(1);

        using var provider = services.BuildServiceProvider();
        NameOf(provider.CreateScope().ServiceProvider.GetServices(iHandler).Single()!).Should().Be("factory");
    }

    /// <summary>
    /// M12 (D6): an Add-only project registers the same descriptors, in the same order, as before the statement form.
    /// The expected list is what 14.0.0 registers for this input.
    /// </summary>
    [Fact]
    public void M12_AddOnlyRegistrations_AreUnchanged()
    {
        var run = Run("""
            using Microsoft.Extensions.DependencyInjection;
            using MintPlayer.SourceGenerators.Attributes;

            [assembly: Register(typeof(Demo.IExt), typeof(Demo.Ext), ServiceLifetime.Singleton)]
            [assembly: Register(typeof(Demo.Ext), ServiceLifetime.Transient)]

            namespace Demo;

            public interface IGreeter { }
            public interface IClock { }
            public interface IExt { }

            [Register(typeof(IGreeter), ServiceLifetime.Scoped)]
            [Register(ServiceLifetime.Transient)]
            public class Greeter : IGreeter { }

            [Register(typeof(IClock), ServiceLifetime.Singleton)]
            public class Clock : IClock
            {
                [RegisterFactory]
                public static Clock Create() => new Clock();
            }

            public class Ext : IExt { }
            """);

        var emitted = new EmittedRegistrations(run);
        emitted.Registered()
            .Select(d => $"{d.ServiceType.Name}:{d.ImplementationType?.Name ?? (d.ImplementationFactory is null ? "?" : "factory")}:{d.Lifetime}")
            .Should().Equal(
                "IGreeter:Greeter:Scoped",
                "Greeter:Greeter:Transient",
                "IClock:factory:Singleton",
                "IExt:Ext:Singleton",
                "Ext:Ext:Transient");
    }
}
