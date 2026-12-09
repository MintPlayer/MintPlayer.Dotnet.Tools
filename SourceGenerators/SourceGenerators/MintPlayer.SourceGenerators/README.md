# Dependency-Injection generators
This library contains source-generators to simplify dependency-injection in your application

## Getting started
You need to install both [`MintPlayer.SourceGenerators`](https://nuget.org/packages/MintPlayer.SourceGenerators) and [`MintPlayer.SourceGenerators.Attributes`](https://nuget.org/packages/MintPlayer.SourceGenerators.Attributes) packages in your project:

```
dotnet add package MintPlayer.SourceGenerators
dotnet add package MintPlayer.SourceGenerators.Attributes
```

The generator is a development dependency, so `dotnet add package` and the Visual Studio package manager reference it
with `PrivateAssets="all"` and an `IncludeAssets` list without `compile`. That list applies to the generator's own
dependencies too: the attributes package is restored but not compiled against, and `[Inject]` is CS0246 until you
reference the attributes package yourself. A project that references yours sees the attributes but does not run the
generator, so every project that uses them needs its own generator reference.

## Service-registration

Place this class in your abstractions library:

```csharp
public interface ICustomerService { }
```

Place this class in your implementation library:

```csharp
[Register(typeof(ICustomerService), ServiceLifetime.Scoped)]
internal class CustomerService : ICustomerService { }
```

Now you get an extension method generated for you, which will register all services for you:

```csharp
var services = new ServiceCollection()
    .AddMyCompanyServices()  // Method name derived from assembly name
    .BuildServiceProvider();
```

### Method Name Resolution

The generated method name follows this precedence:

1. **Explicit hint** on `[Register]` attribute (e.g., `"CoreServices"`) → `AddCoreServices()`
2. **Assembly-level configuration** via `[assembly: ServiceRegistrationConfiguration]`
3. **Assembly name** (default) - sanitized and prefixed with "Add" (e.g., `MyCompany.Services` → `AddMyCompanyServices()`)

### Assembly-Level Configuration

You can configure the default method name, accessibility and [registration mode](#registration-modes) at the assembly
level:

```csharp
using MintPlayer.SourceGenerators.Attributes;

[assembly: ServiceRegistrationConfiguration(
    DefaultMethodName = "MyServices",
    DefaultAccessibility = EGeneratedAccessibility.Internal,
    DefaultMode = ERegistrationMode.TryAdd
)]
```

This will generate `AddMyServices()` as an `internal` method for all services without an explicit method hint, and
register every service without an explicit `Mode` with TryAdd.

### Explicit Method Hints

You can still specify a method hint on individual registrations to group services:

```csharp
[Register(typeof(ICustomerService), ServiceLifetime.Scoped, "DemoServices")]
internal class CustomerService : ICustomerService { }

[Register(typeof(IProductService), ServiceLifetime.Scoped, "DemoServices")]
internal class ProductService : IProductService { }
```

This generates:

```csharp
var services = new ServiceCollection()
    .AddDemoServices()  // Contains CustomerService and ProductService
    .BuildServiceProvider();
```

### Registering Third-Party Types

You can register types from NuGet packages or external libraries at the assembly level:

```csharp
using MintPlayer.SourceGenerators.Attributes;

// Self-registration (implementation = service type)
[assembly: Register(typeof(ThirdPartyClass), ServiceLifetime.Singleton)]

// Interface + implementation registration
[assembly: Register(typeof(IExternalService), typeof(ExternalServiceImpl), ServiceLifetime.Scoped)]
```

This generates (shortened: the generated code writes every type and every call fully qualified, with `global::`, so an
extension method of your own with the same name can never capture a call):

```csharp
public static IServiceCollection AddMyAssembly(this IServiceCollection services)
{
    ServiceCollectionServiceExtensions.AddSingleton<ThirdPartyClass>(services);
    ServiceCollectionServiceExtensions.AddScoped<IExternalService, ExternalServiceImpl>(services);
    return services;
}
```

### Registration modes

By default, `[Register]` adds a registration (`AddScoped<IService, Impl>()`). `Mode` chooses another way to add it:

| `Mode` | Generated call | Use it for |
|---|---|---|
| `Add` (default) | `AddScoped<IService, Impl>(services)` | an application's own services |
| `TryAdd` | `TryAddScoped<IService, Impl>(services)` | a library's default that the application can replace, before or after calling the generated method |
| `TryAddEnumerable` | `TryAddEnumerable(services, ServiceDescriptor.Scoped<IService, Impl>())` | one implementation among several (handlers, hosted services), added once however often the method runs |

```csharp
[Register(typeof(IMailSender), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]
internal class SmtpMailSender : IMailSender { }

[Register(typeof(IHandler), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAddEnumerable)]
internal class AuditHandler : IHandler { }

[Register(typeof(IHostedService), ServiceLifetime.Singleton, Mode = ERegistrationMode.TryAddEnumerable)]
internal class Sweeper : IHostedService { … }
```

A hosted service registered with `TryAddEnumerable` is exactly what `AddHostedService<Sweeper>()` registers, so the two
de-duplicate against each other.

`[assembly: ServiceRegistrationConfiguration(DefaultMode = ERegistrationMode.TryAdd)]` makes TryAdd the default for
every `[Register]` without a `Mode`; `Mode = ERegistrationMode.Add` on a registration overrides it. `TryAddEnumerable`
cannot be the default (REGISTER010): it needs a service type other than the class (REGISTER006).

Under `TryAddEnumerable`, a `[RegisterFactory]` must return the class, typed as the class: the container tells the
implementations apart by that type. A factory that returns the service type is left out of that registration
(REGISTER011), and a code fix changes its return type.

A TryAdd only applies when nothing registered the service type before it. Within one generated method the generator
can see that, and reports a TryAdd that never takes effect (REGISTER012); to keep several implementations of a service,
use `TryAddEnumerable`.

### Forwarding

`Forward = true` registers a service type that resolves the class's **own** registration, so every forwarded service
type gets the same instance (one per scope for a scoped class):

```csharp
[Register(ServiceLifetime.Scoped)]
[Register(typeof(IMessageBus), ServiceLifetime.Scoped, Forward = true)]
[Register(typeof(IMessageOutbox), ServiceLifetime.Scoped, Forward = true)]
internal class MessageBus : IMessageBus, IMessageOutbox { }
```

```csharp
// shortened: the generated code writes these with global::
ServiceCollectionServiceExtensions.AddScoped<MessageBus>(services);
ServiceCollectionServiceExtensions.AddScoped<IMessageBus, MessageBus>(services, sp => ServiceProviderServiceExtensions.GetRequiredService<MessageBus>(sp));
ServiceCollectionServiceExtensions.AddScoped<IMessageOutbox, MessageBus>(services, sp => ServiceProviderServiceExtensions.GetRequiredService<MessageBus>(sp));
```

Without `Forward`, each of the three would create its own `MessageBus`. The rules:

- The class must also be registered as itself, in the same generated method (REGISTER008). `Forward` cannot be on that
  self-registration (REGISTER007).
- A forward has its target's lifetime (REGISTER009, and the forward is not emitted). A scoped forward of a singleton
  disposes the singleton when the scope ends; a singleton forward of a scoped class keeps one scope's instance for the
  whole application, or throws under scope validation.
- `Mode` applies to the forward itself, so a TryAdd self-registration can have a `TryAddEnumerable` forward to
  `IHostedService`. The class's `[RegisterFactory]` serves its self-registration, and the forward resolves what it made.

### Registration order

The generated method registers class-level `[Register]`s first, in the order the compiler sees the source files and,
within a class, in attribute order; then the assembly-level ones, in attribute order. The order matters for TryAdd,
where the first registration of a service type wins, and for `GetServices<T>()`, which returns the implementations in
registration order.

### Registration Patterns Summary

| Pattern | Target | Example |
|---------|--------|---------|
| Self-registration | Class | `[Register(ServiceLifetime.Scoped)]` |
| Interface registration | Class | `[Register(typeof(IService), ServiceLifetime.Scoped)]` |
| Replaceable default | Class | `[Register(typeof(IService), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAdd)]` |
| One of several implementations | Class | `[Register(typeof(IHandler), ServiceLifetime.Scoped, Mode = ERegistrationMode.TryAddEnumerable)]` |
| Forward to the class's own instance | Class | `[Register(typeof(IService), ServiceLifetime.Scoped, Forward = true)]` |
| Third-party self-registration | Assembly | `[assembly: Register(typeof(Impl), ServiceLifetime.Scoped)]` |
| Third-party interface registration | Assembly | `[assembly: Register(typeof(IService), typeof(Impl), ServiceLifetime.Scoped)]` |

`Mode` and `Forward` work at the assembly level too.

`[Register]` works on records as well as classes. An open generic service on a non-generic class registers the
interface the class implements: `[Register(typeof(IRepository<>), ServiceLifetime.Scoped)]` on
`class PersonRepository : IRepository<string>` registers `IRepository<string>`.

### Registration Diagnostics

| Rule ID | Severity | Description |
|---------|----------|-------------|
| REGISTER001 | Error | Assembly-level `[Register]` requires at least the implementation type |
| REGISTER002 | Error | Class-level `[Register]` should not specify implementation type |
| REGISTER003 | Error | The type (or a type it is nested in) is not accessible from the generated registration method |
| REGISTER004 | Error | The lifetime is not a defined `ServiceLifetime` value |
| REGISTER005 | Error | The service type cannot be expressed in the generated registration (an open generic service the class implements more than once, or one that uses a type parameter of a containing type) |
| REGISTER006 | Error | `Mode = TryAddEnumerable` on a self-registration: .NET throws for it. Not emitted |
| REGISTER007 | Error | `Forward = true` on a self-registration: it would resolve itself. Not emitted |
| REGISTER008 | Warning | A forward without a self-registration of its class in the same generated method |
| REGISTER009 | Error | A forward whose lifetime differs from its target's. Not emitted |
| REGISTER010 | Error | An undefined `Mode` or `DefaultMode` value, or `DefaultMode = TryAddEnumerable`. The default mode is used |
| REGISTER011 | Warning | Under `TryAddEnumerable`, a `[RegisterFactory]` that returns the service type instead of the class. Left out of that registration; a code fix makes it return the class |
| REGISTER012 | Warning | A TryAdd that never takes effect: an earlier registration in the same generated method already registers the service type |

## Dependency Injection

Inject a registered service anywhere:

```csharp
public partial class CustomerController {
    [Inject] private readonly ICustomerService customerService;
}
```

The source-generator will generate the constructor for you. It supports DI when using inheritance too.

The type must be `partial`, and so must every type it is nested in; otherwise the generator reports INJECT006.
The constructor is `public`, unless a dependency's type is less accessible than the type itself: a public class
that injects an internal interface gets an `internal` constructor. Nullable dependencies (`IFoo? foo`) become
optional parameters, placed after the required ones.

`[Inject]` goes on a field, or on a get-only or init-only property. A property with an ordinary setter
(`{ get; set; }`) is not assigned by the generated constructor; the generator reports INJECT008 (a warning) for it.

The generated code needs C# 8 or later: every generated file starts with `#nullable enable`. A .NET Framework or
netstandard project defaults to C# 7.3, so set `<LangVersion>` there.

### Null checks

The member's nullable annotation says whether its dependency may be null, and the generated constructor enforces it.
A member whose type is a non-nullable reference type is checked before anything is assigned:

```csharp
public partial class Signer
{
    [Inject] private readonly ISigningKey key;       // checked
    [Inject] private readonly ILogger<Signer>? logger; // optional, may be null
}

// generated:
public Signer(ISigningKey key, ILogger<Signer>? logger = default)
{
    if (key is null) throw new global::System.ArgumentNullException(nameof(key));
    this.key = key;
    this.logger = logger;
}
```

- `IDep?` is optional and never checked. Write `?` on every dependency that may really be null.
- The same goes for `[Options]` members (`IOptions<T>`).
- Value types and `Nullable<T>` are never checked, nor is a type parameter unless it is constrained to `class`.
- A parameter that is only passed on to the base constructor is not checked here: the base checks its own.
- The `IConfiguration` parameter the generator adds for `[Config]` and `[ConnectionString]` is not checked.
- Code without nullable reference types (no `#nullable enable`, no `<Nullable>`) says nothing about null, so it gets
  no checks. To mark a dependency optional there, write `IDep?` (a CS8632 warning), or turn on annotations without
  the warnings: `#nullable enable annotations` around the member, or `<Nullable>annotations</Nullable>` in the project.
  Either one also turns on the checks for that code's non-nullable members.

### One parameter per service type, and inheritance

A dependency is identified by its **type**, not by the member's name. Every distinct service type is one constructor
parameter, however many members need it and wherever in the class hierarchy they are declared. When one member is
nullable and another is not, the parameter is required.

```csharp
public class ClassC { public ClassC(IDep1 dep1) { } }

public partial class ClassB : ClassC { [Inject] private readonly IDep2 dep2; }
// generated: public ClassB(IDep2 dep2, IDep1 dep1) : base(dep1)

public partial class ClassA : ClassB { [Inject] private readonly IDep1 dep1; }
// generated: public ClassA(IDep1 dep1, IDep2 dep2) : base(dep2, dep1)
```

The parameters are the type's own members in declaration order, then the base constructor's remaining parameters;
optional parameters go last. The `base(...)` call follows the base constructor's own signature, each argument picked
by type. A parameter takes the name it first appears with; a different type whose name is already taken gets a
numeric suffix (`dep2`). Members of the same type share one instance, also for a transient registration.

### Which base constructor is called

When the base class has several constructors, the generator forwards one of them:

1. Constructors the derived class cannot call are skipped: `private`, and `internal` or `private protected` in another
   assembly that does not grant it access (`InternalsVisibleTo`).
2. A constructor marked `[ActivatorUtilitiesConstructor]` comes first: the library's constructor for DI.
3. An `[Obsolete]` constructor comes after the current ones, and an `[Obsolete(..., error: true)]` one comes last.
4. Within the same rank, the longest constructor wins.

An obsolete constructor is never skipped, only ranked lower. A base whose constructors are all obsolete is still
forwarded, with the same CS0618 warning hand-written code would get. For ASP.NET Core's
`AuthenticationHandler<TOptions>`, this means the constructor without the obsolete `ISystemClock`:

```csharp
public partial class ApiTokenAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    [Inject] private readonly ISession session;
}
// generated: public ApiTokenAuthenticationHandler(ISession session, IOptionsMonitor<AuthenticationSchemeOptions> options,
//     ILoggerFactory logger, UrlEncoder encoder) : base(options, logger, encoder)
```

A marked constructor that is also `[Obsolete]` still beats an unmarked current one: a CS0618 warning is cheaper than
a constructor whose extra services DI cannot resolve at run time.

### Records and structs

`[Inject]` works on a `class`, `record` (or `record class`), `struct` and `record struct`, at top level or nested
in any of them (or in an interface). A value type's constructor chains `: this()`. Some consequences of the type kind:

- **Structs:** `default(S)` and `new S()` do not run the generated constructor, so the injected fields are `null`
  and `[PostConstruct]` does not run. Only a constructed instance (through the container, `ActivatorUtilities` or
  the generated constructor) has its dependencies.
- **Records:** the compiler-generated equality compares every field, so two records are equal only when they hold
  the same injected service instances.
- **`with` expressions** copy the injected fields into the new instance and do **not** run `[PostConstruct]` again.
- A type with a parameter list (a positional record, or a class or struct with a primary constructor) cannot get
  a second constructor: that is INJECT007. Take the dependencies as primary-constructor parameters instead.

### Post-Construction Initialization

If you need to run initialization logic after all dependencies are injected, use the `[PostConstruct]` attribute:

```csharp
public partial class CustomerController {
    [Inject] private readonly ICustomerService customerService;
    [Inject] private readonly ILogger<CustomerController> logger;

    [PostConstruct]
    private void OnInitialized()
    {
        logger.LogInformation("CustomerController initialized with {Service}", customerService.GetType().Name);
    }
}
```

The `[PostConstruct]` method will be called automatically at the end of the generated constructor, after all field assignments are complete.

**Rules:**
- The method must be parameterless
- The method must return `void`: a constructor cannot await a `Task`, so an async method would run fire-and-forget
- Only one `[PostConstruct]` method is allowed per class
- The method cannot be static
- Each class in an inheritance hierarchy can have its own `[PostConstruct]` method (base class method runs first)
- Nested classes each have their own scope for `[PostConstruct]`

**Diagnostics:**
| Rule ID | Severity | Description |
|---------|----------|-------------|
| INJECT001 | Error | PostConstruct method must be parameterless |
| INJECT002 | Error | Only one PostConstruct method allowed per class |
| INJECT003 | Error | PostConstruct method cannot be static |
| INJECT004 | Warning | PostConstruct method in class without `[Inject]` members |
| INJECT005 | Error | PostConstruct method must return void |
| INJECT006 | Error | The type, or a type it is nested in, is not partial (or is file-local, or an interface) |
| INJECT007 | Error | The type has a parameter list (positional record or primary constructor) |
| INJECT008 | Warning | `[Inject]` on a property with a setter, which the constructor does not assign |

## Configuration Binding

Simplify reading configuration values with `[Config]`, `[ConnectionString]`, and `[Options]` attributes:

```csharp
public partial class DatabaseService
{
    // Required config values (throws if missing)
    [Config("Database:Type")]
    private readonly DatabaseType databaseType;

    // Optional with default value
    [Config("Database:MaxRetries", DefaultValue = 3)]
    private readonly int maxRetries;

    // TimeSpan parsing
    [Config("Database:Timeout")]
    private readonly TimeSpan timeout;

    // Connection string
    [ConnectionString("DefaultConnection")]
    private readonly string connectionString;

    // Nullable = optional (won't throw if missing)
    [ConnectionString("OptionalDb")]
    private readonly string? optionalConnection;
}
```

### IOptions Pattern

`[Options]` injects an `IOptions<T>`, `IOptionsSnapshot<T>` or `IOptionsMonitor<T>` through the constructor. It
does **not** bind the options: the section argument is documentation only. Bind each options type once, where it
is registered:

```csharp
services.AddOptions<EmailSettings>().BindConfiguration("Email");
services.AddOptions<CustomerConfig>().BindConfiguration("Customer");
services.AddOptions<FeatureFlags>().BindConfiguration("Features");
```

```csharp
public partial class EmailService
{
    [Options("Email")]   // documents the section; the registration above does the binding
    private readonly IOptions<EmailSettings> emailOptions;

    [Options("Customer")]
    private readonly IOptionsSnapshot<CustomerConfig> customerOptions;

    [Options("Features")]
    private readonly IOptionsMonitor<FeatureFlags> featureFlags;
}
```

Keys and names (`[Config(Keys.Database)]`, `[ConnectionString(Names.Main)]`, `[Config("Db:" + "Host")]`) may be
any constant expression.

### IConfiguration Deduplication

When you inject `IConfiguration` explicitly, the generator reuses it:

```csharp
public partial class ConfigAwareService
{
    [Inject] private readonly IConfiguration configuration;

    [Config("App:Name")]
    private readonly string appName;  // Uses 'configuration' field

    public string GetCustomValue(string key) => configuration[key];
}
```

### Supported Types

| Category | Types |
|----------|-------|
| **Primitives** | `string`, `bool`, `char`, `byte`, `short`, `int`, `long`, `float`, `double`, `decimal` |
| **Nullable** | `int?`, `bool?`, `string?`, etc. |
| **Enums** | Any enum type |
| **Date/Time** | `DateTime`, `DateTimeOffset`, `TimeSpan`, `DateOnly`, `TimeOnly` |
| **Other** | `Guid`, `Uri` |
| **Complex** | POCO classes, arrays, `List<T>` |

### Default values

`DefaultValue` is the value assigned when the key is missing, on a nullable field as well as a non-nullable one. It
must be a constant the field can hold, otherwise the generator reports CONFIG005:

| Field type | Accepted `DefaultValue` |
|------------|-------------------------|
| `string` | a string |
| `bool`, `char` | a `bool`, a `char` |
| numeric | a number that fits the type without losing anything: `3` for a `double` or a `byte`, `1.5f` for a `double`; not `3.5` for an `int`, `300` for a `byte` or `3.5` for a `float` |
| enum | a member (`Level.High`), its name (`"High"`) or a number |
| `Uri` | a string |
| `DateTime`, `DateTimeOffset`, `TimeSpan`, `DateOnly`, `TimeOnly`, `Guid`, POCOs, collections | none: an attribute cannot hold such a constant |

`null` is accepted on a nullable field and on a reference type outside a nullable-enabled context.

### Configuration Diagnostics

| Rule ID | Severity | Description |
|---------|----------|-------------|
| CONFIG001 | Error | Type must be partial (classes, records, structs, record structs) |
| CONFIG002 | Error | Empty configuration key |
| CONFIG003 | Error | Unsupported field type |
| CONFIG005 | Error | `DefaultValue` cannot be used for the field's type (see below) |
| CONFIG006 | Error | Conflicting [Config] and [ConnectionString] |
| CONFIG007 | Warning | Duplicate configuration key in one class |
| CONFIG008 | Error | Conflicting [Config] and [Inject] |
| CONNSTR001 | Error | Empty connection string name |
| CONNSTR002 | Error | [ConnectionString] requires string type |
| CONNSTR003 | Error | Conflicting [ConnectionString] and [Inject] |
| OPTIONS001 | Error | Invalid options type |
| OPTIONS003 | Error | Conflicting [Options] and [Inject] |
| OPTIONS004 | Error | Conflicting [Options] and [Config] |
| OPTIONS005 | Error | Conflicting [Options] and [ConnectionString] |

## Interface Implementation

There's also an analyzer (INTF001) that will check if all `public` members of a class or struct are known on the implemented interface. The analyzer provides a code-fix to add the missing members.

```csharp
public interface ICustomerService { }

[Register(typeof(ICustomerService), ServiceLifetime.Scoped)]
internal class CustomerService : ICustomerService {
    public Task<Customer> GetCustomer(int id) => throw new NotImplementedException();
}
```

This also works when the interface resides in an abstractions-library and the class resides in an implementation-library. Which is why this analyzer is so powerful.

When a public property belongs to a class that uses `[ImplementInterface]`, INTF001 also offers **Move to interface**: the property is added to the interface and removed from the class, and the generator implements it from then on.

## Implementing interfaces with `[ImplementInterface]`

Interfaces that are mostly read/write properties (a database context exposing its collections, a settings bag) can be implemented by the generator. Mark the type `partial`:

```csharp
public interface ICustomerManagement { IRavenQueryable<Customer> Customers { get; set; } }
public interface IWarehouseManagement { IRavenQueryable<Part> Parts { get; set; } }

[ImplementInterface(typeof(ICustomerManagement), typeof(IWarehouseManagement))]
public partial class CarDealerContext { }
```

generates

```csharp
partial class CarDealerContext : ICustomerManagement, IWarehouseManagement
{
    public IRavenQueryable<Customer> Customers { get; set; } = default!;
    public IRavenQueryable<Part> Parts { get; set; } = default!;
}
```

- **Inherited interfaces** are implemented too, each member once, however often it is reached.
- **Members you write yourself win**, in any partial part or a base class. So do interfaces already in the base list.
- **`init` is mirrored** (a `set` cannot implement an `init`), and **static abstract** read/write properties become static auto-properties.
- **Non-nullable reference types get `= default!`**, so the type compiles without CS8618. Set `InitializeNonNullable = false` to initialise them yourself. Structs never get an initializer.
- **`Explicit = true`** implements that attribute's interfaces explicitly. Use several attributes to mix the two forms. When two interfaces declare the same property name with different types, the first listed keeps the public property and the other is implemented explicitly. A property whose type is less accessible than the class is implemented explicitly as well.
- **The generic form** `[ImplementInterface<IFoo>]` works the same way. Attributes on different partial parts are merged.
- **Abstract classes** get `public abstract` declarations for everything else: methods (including generic ones, with their constraints), get-only and set-only properties, indexers and events. Read/write properties stay concrete.

On a concrete type, only read/write properties are generated. Implement anything else by hand. The generator reports an error until you do, and it still emits what it can, so the rest of your code keeps compiling.

### Diagnostics and code fixes

| Id | Severity | Meaning | Code fix |
|---|---|---|---|
| IMPLINTF001 | Error | The type, or a type containing it, is not `partial` | Make partial |
| IMPLINTF002 | Error | The argument is not an interface, or is an open generic | |
| IMPLINTF003 | Error | A method, event, indexer or static member the generator cannot implement | |
| IMPLINTF004 | Error | A get-only, set-only, ref-returning or accessor-restricted property on a concrete type | |
| IMPLINTF005 | Error | Two interfaces declare members the generator cannot both implement | |
| IMPLINTF006 | Error | The target is an interface, a static class, or file-local | |
| IMPLINTF007 | Warning | The same interface is listed twice | |
| IMPLINTF008 | Info | A hand-written property is exactly what the generator would emit | Remove it |
| IMPLINTF009 | Error | A hand-written member has the interface member's name but does not implement it | Delete it |

For a class that lists an interface but does not implement it (CS0535), a code fix offers **Implement with [ImplementInterface]** when the attribute would help.

## Generic Method Overloads

`[GenericMethod]` turns a private method that takes one collection of `object` into public generic overloads, one per
arity, each passing its arguments to the method as one collection expression and returning its result:

```csharp
using MintPlayer.SourceGenerators.Attributes;

public partial class QueryBuilder
{
    [GenericMethod(3)]
    private QueryBuilder Where(object[] values) { /* ... */ return this; }
}

// Generated:
// public QueryBuilder Where<T1, T2>(T1 t1, T2 t2) { return this.Where([t1, t2]); }
// public QueryBuilder Where<T1, T2, T3>(T1 t1, T2 t2, T3 t3) { return this.Where([t1, t2, t3]); }
```

- **Count** (constructor argument or `Count = n`) is the highest arity, from 2 to 16. The default is 4. Constants,
  arithmetic and casts all work: `[GenericMethod(Count = MaxArity)]`.
- **The method** must be `private` (or have no accessibility modifier), must not be generic, and must take exactly one
  by-value parameter that a collection expression can build from `object` elements: `object[]`, `params object[]`,
  `IEnumerable<object>`, `IReadOnlyList<object>`, `List<object>`, `ReadOnlySpan<object>`, `ImmutableArray<object>`, ...
  It may be static, and may return anything (`void`, a value, `Task`, `ValueTask<T>`): the overloads return its result.
- **The type** may be a class, record, struct, record struct or interface, generic or not, nested or not, with any
  accessibility; it and every containing type must be `partial`. When a type parameter in scope is already called
  `T1`, the overloads use `TArg1`, `TArg2`, ... instead.
- **Nullable:** when the collection's elements are non-nullable `object`, each type parameter gets `where T1 : notnull`.
  Declare the elements as `object?` to accept null arguments.

There is no one-argument overload. `Where<T1>(T1 t1)` would also bind a call that passes a whole collection,
`Where(list)`, and wrap the list in a one-element collection.

### When to prefer `params` collections

Since C# 13, `params` works on any collection type, `params ReadOnlySpan<object>` included, without an array
allocation. If the method's callers need nothing more than "any number of arguments", a public
`Where(params ReadOnlySpan<object> values)` is simpler and needs no generator. `[GenericMethod]` is worth it when the
overloads have to be generic, for instance so that every argument keeps its static type at the call site (overload
resolution and analyzers see `T1`, `T2`, ... rather than `object`), or when the project targets a language version
before C# 13. Either way the arguments end up in one collection of `object`, so value types are boxed.

### Generic Method Diagnostics

| Rule ID | Severity | Description |
|---------|----------|-------------|
| GENMETHOD001 | Error | The type or a containing type is not partial (or is `file`-local) |
| GENMETHOD002 | Error | The method is not private |
| GENMETHOD003 | Error | The method's shape is unsupported: not exactly one parameter, not a collection of `object`, generic, `ref` |
| GENMETHOD004 | Error | `Count` is outside 2..16 |

## Descriptions from doc comments

The Description generator turns the `<summary>` of a type's `///` doc comment into a
`[System.ComponentModel.Description]` attribute on that type, so the text is available at run time
(`TypeDescriptor.GetAttributes(typeof(Invoice))`, `GetCustomAttribute<DescriptionAttribute>()`):

```csharp
namespace Billing;

/// <summary>An invoice sent to a <see cref="Customer"/>.</summary>
public partial record Invoice { }

// Generated (SymbolDescriptions.g.cs):
// namespace Billing
// {
//     [global::System.ComponentModel.Description("An invoice sent to a Customer.")]
//     partial record Invoice { }
// }
```

- **Which types:** a `partial` class, record, struct, record struct or interface that has a `///` comment with a
  `<summary>`, generic or not, at top level or nested. Every type it is nested in must be `partial` too. There is no
  attribute to add and no need for `GenerateDocumentationFile`.
- **Skipped, without a diagnostic:** a type that is not `partial` (or has a non-partial containing type), a `file`
  type, a type that already has a `[Description]` of its own, and documented members (methods, properties, ...).
  Every documented type is a candidate, so the generator does not report the ones it cannot extend.
- **The text:** only the `<summary>`. `<see cref="X"/>`, `<paramref name="x"/>` and `<typeparamref name="T"/>` become
  their name as written, other tags are dropped, entities are decoded and whitespace collapses to single spaces.
- A type with a summary on more than one partial part gets one attribute, from the first part.

## Class names

The ClassNames generator lists the classes declared in the project, in the project's root namespace (the
`RootNamespace` MSBuild property; `GeneratedCode` when it is empty):

```csharp
namespace MyApp.Services;

public class CustomerService { }
public static class Extensions { public class Nested { } }

// Generated:
// namespace MyApp
// {
//     public static class ClassNames
//     {
//         public const string CustomerService = "CustomerService";
//         public const string Extensions = "Extensions";
//         public const string Nested = "Nested";
//     }
//     public static class ClassNameList
//     {
//         public static string[] List => new string[] { "CustomerService", "Extensions", "Nested" };
//     }
// }
```

- **What it lists:** every `class` declaration in the project's own source, nested classes included, by simple name:
  no namespace, no containing type, no generic arity (`Repository<T>` is `"Repository"`). Records, structs,
  interfaces and enums are not listed, nor are classes from referenced assemblies.
- A name appears once, however many partial parts or namespaces declare it.
- `ClassNameList.List` returns a new array on every call.
- A class of your own named `ClassNames` or `ClassNameList` in the root namespace wins: that file is not generated.
  A class named `ClassNames` elsewhere gets no constant (a member cannot be named after its type).
