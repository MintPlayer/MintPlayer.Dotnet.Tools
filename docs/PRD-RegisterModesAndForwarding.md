# PRD: `[Register]` modes (TryAdd, TryAddEnumerable) and forwarded registrations (#225)

> Issue: [#225](https://github.com/MintPlayer/MintPlayer.Dotnet.Tools/issues/225) · Branch `feat/225-register-modes` ·
> One pull request. Target: **MintPlayer.SourceGenerators 14.1.0** and **MintPlayer.SourceGenerators.Attributes 13.2.0**
> (the versions the engine is expected to compute; no manual tag). Investigated 2026-12-09: three read-only
> investigations (generator internals at `5b2ada0`; the DI API in every cached
> `Microsoft.Extensions.DependencyInjection.Abstractions` from 2.1.0 to 11.0.0; MintPlayer.Spark's registrations at
> `f06e39420`), plus two reflection probes against the 2.1.0 assembly. The decisions below are **proposed**. A design
> grill confirms them before M2. The owner set D5 on 2026-12-09; D6 follows from D5 and F2.

## Overview

Today `[Register]` emits `services.Add{Lifetime}<…>()` and nothing else. The issue asks for three more kinds of
registration that libraries need all the time, so that they too can be declared above the class:

1. **TryAdd.** A default that an app can replace, in either order: `TryAdd{Lifetime}<TService, TImplementation>()`.
   Some projects prefer it for every registration, so it is also an assembly-wide default.
2. **TryAddEnumerable.** One implementation among several of a service type, added once even when the generated
   method runs twice. This is how `AddHostedService<T>()` works.
3. **Forwarding.** One instance under several service types: `AddScoped<IMessageBus>(sp => sp.GetRequiredService<MessageBus>())`.

It also asks that the registration order be documented.

The shape: two named properties per attribute, `Mode = ERegistrationMode.TryAdd | TryAddEnumerable` and
`Forward = true`, an assembly default `[assembly: ServiceRegistrationConfiguration(DefaultMode = ERegistrationMode.TryAdd)]`,
and five new diagnostics for the cases .NET would only reject at run time.

## Findings

### F1: emission today

`RegistrationsProducer.GenerateNonGenericMethod`
(`SourceGenerators/SourceGenerators/MintPlayer.SourceGenerators/Generators/ServiceRegistrationsGenerator.Producer.cs:102-158`)
writes one fluent chain, `return services.AddX<…>().AddY<…>();`, and relies on `using Microsoft.Extensions.DependencyInjection;`
(l.41) to bind the `Add…` extension calls. The issue's line reference (l.122-146) is right. The generic methods do the
same (l.247-266). The emitted text and the issue's diagnosis agree: Add is the only verb.

### F2: `TryAdd*` returns `void`, so the chain cannot stay

Reflection over `microsoft.extensions.dependencyinjection.abstractions/2.1.0/lib/netstandard2.0`:

- Every `TryAddSingleton/Scoped/Transient` overload, `TryAdd` and both `TryAddEnumerable` overloads return `void`.
- Every `Add{Lifetime}` returns `IServiceCollection`.

A TryAdd cannot sit in a fluent chain. The method body has to be one statement per registration, then `return services;`.

### F3: the DI API the new shapes need exists from 2.1.0

The oldest cached Abstractions package is 2.1.0. It has every API the new shapes need (XML docs plus reflection):

- `TryAdd{Lifetime}<T>()`, `<TService, TImpl>()` and `<TService>(Func<IServiceProvider, TService>)`. There is **no**
  `TryAdd{Lifetime}<TService, TImpl>(Func<…, TImpl>)`.
- `TryAddEnumerable(ServiceDescriptor)`.
- `ServiceDescriptor.{Lifetime}<TService, TImpl>()` and `<TService, TImpl>(Func<IServiceProvider, TImpl>)`, with
  `TService : class` and `TImpl : class, TService`.
- `Add{Lifetime}<TService, TImpl>(Func<IServiceProvider, TImpl>)`.

Keyed services (`TryAddKeyed…`, `ServiceDescriptor.Keyed…`) first appear in 8.0.0; they are absent from 6.0.0.
The generator gates on `GetTypeByMetadataName("Microsoft.Extensions.DependencyInjection.IServiceCollection")`
(`ServiceRegistrationsGenerator.cs:42-43`). That check covers every new shape.

### F4: TryAddEnumerable throws on a descriptor it cannot tell apart

The IL of 2.1.0 and of 8.0.2 shows how `TryAddEnumerable` takes the implementation type from the descriptor:

- For a type descriptor, it is the implementation type.
- For a factory descriptor, it is the last type argument of the delegate's **run-time** type.

It throws `ArgumentException` ("Implementation type cannot be '{0}' because it is indistinguishable from other services
registered for '{1}'.") when that type is `object` **or equals the service type**. Two consequences:

- **Self-registration cannot be enumerable.** `ServiceDescriptor.Scoped<C, C>()` always throws.
- **A forward has to name the class.** `ServiceDescriptor.Singleton<IHostedService>(sp => sp.GetRequiredService<Sweeper>())`
  is a `Func<IServiceProvider, IHostedService>` and throws. `ServiceDescriptor.Singleton<IHostedService, Sweeper>(sp => …)`
  is a `Func<IServiceProvider, Sweeper>` and works.

Two descriptors are duplicates when both the service type and the implementation type match (from 8.0, the key too).
So a forwarded descriptor and a plain one for the same pair de-duplicate against each other.

### F5: `AddHostedService<T>()` is `TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, T>())`

The IL of Hosting.Abstractions 3.0.0 and 8.0.1 shows this. A `[Register(typeof(IHostedService), Singleton, Mode = TryAddEnumerable)]`
is therefore exactly `AddHostedService<T>()`, and de-duplicates against it. The tests project already references
`Microsoft.Extensions.Hosting` 11.0.0, so this can be tested for real.

### F6: discovery and the model

- **Discovery** builds one `ServiceRegistration` per attribute:
  - class level: `DiscoverClass`, `ServiceRegistrationsGenerator.cs:104-251`;
  - assembly level: `DiscoverAssembly`, `:258-`.
- **The model** (`Models/ServiceRegistration.cs`) is a `public` `[GenerateEquality]` class: service type (null for
  self), implementation type, lifetime, hint, `FactoryExpressions`, accessibility and generic info.
- **Attribute arguments** are read by name through `GetArgument`
  (`MintPlayer.SourceGenerators.Tools/Extensions/AttributeExtensions.cs:109-154`). It checks `NamedArguments` first,
  then the constructor parameters. Named properties have precedent:
  - `ServiceRegistrationConfiguration.DefaultMethodName` and `DefaultAccessibility`;
  - `[ImplementInterface]`'s `Explicit`;
  - `[Config]`'s `DefaultValue`.

  A property that isn't set is absent from `NamedArguments`, so the fallback must repeat the attribute's default.
- **The method name and accessibility** are resolved in the producer, from hint, assembly config and assembly name
  (`Producer.cs:50-72`).
- **`[RegisterFactory]` factories** become ready-to-emit expressions (`global::X.Create` or `sp => global::X.Create()`).
  They are attached to every non-generic registration of the class whose service type the factory's return type
  converts to by reference (`IsUsableFactoryReturn`, `:447`). A factory that fits no registration is skipped without a
  diagnostic.
- Diagnostics REGISTER001-005 are in `ServiceRegistrationsGenerator.Rules.cs`. **REGISTER006 is the next free id.**

### F7: order

Class-level registrations are `Collect`ed (`ServiceRegistrationsGenerator.cs:35`) and assembly-level ones are appended
after them (`:67`). Nothing sorts or removes duplicates; the producer only groups by hint (`Producer.cs:50`), and the
generic methods by arity (l.167-169). Within a class, the attributes keep their order. That `Collect` follows
syntax-tree order is Roslyn behaviour, unverified here (S4). Order matters more once TryAdd exists: among TryAdds of
one service type, the first one wins.

### F8: what MintPlayer.Spark needs (libs/ and apps/, tests excluded, at `f06e39420`)

| Category | Issue | Measured | Shapes |
|---|---|---|---|
| `TryAdd{Lifetime}` | 114 | 114 | 27 `<I, T>`, 56 `<T>`, 20 instances (19 × `TimeProvider.System`), 9 factories (4 are forwards), 2 runtime `Type`. 12 close over a method's type parameter (`TUser`, `TProcessor`, …). No Transient. |
| `TryAddEnumerable` | 34 | **32** (2 hits are doc comments) | 28 `ServiceDescriptor.{L}<I, T>()`, 3 `(typeof, typeof)`, 1 runtime type; no factory. 25 Scoped, 7 Singleton. |
| `AddHostedService` | 20 | **25** | 4 of them forward (`AddHostedService(sp => sp.GetRequiredService<X>())`). |
| Forwards | 22 | **21** | Every forward has the same lifetime as its target: 4 TryAdd→TryAdd, 10 Add→Add, 2 onto a hand-written factory target, 2 onto a target that another helper registers, 4 into `AddHostedService`. |

`[Register]` is used 193 times today, always as `(typeof(I), Lifetime)` or `(Lifetime)`, with no hint, together with 8
`ServiceRegistrationConfiguration`s. No forward target carries `[Register]` yet. What stays hand-written whatever this
issue does:

- about 80 `Add*` factories and instances;
- `Configure<`, `AddOptions<` and `AddHttpClient`;
- about 61 `Any`/`RemoveAll` guards;
- registrations that close over a method's type parameter;
- keyed registrations (1);
- open-generic `typeof(I<>)` registrations (2).

### F9: tests affected by the new emission

18 assertions match the emitted text exactly, such as `.AddScoped<global::Demo.Svc>()` (16 in
`ServiceRegistrationsRobustnessTests.cs`, 2 in `ServiceRegistrationsShapesTests.cs`). Add to those
`Snapshots/ProducerSnapshotTests.ServiceRegistrations.verified.txt`. The bare `"AddScoped"` checks in
`ServiceRegistrationsGeneratorTests.cs` keep matching. The harness pieces:

- `GeneratorHarness.Run`, `RunIncremental` and `RunKeystroke` (`_Infrastructure/GeneratorHarness.cs:68, 80, 97`);
- `EmitAndLoad.GetGeneratedMethod`;
- a run-time example: `Runtime/GeneratedCodeBehaviourTests.cs:93-111`.

## Decisions (proposed; D5 set by the owner)

| # | Decision |
|---|---|
| D1 | **Shape: two named properties per attribute.** `Mode` (`ERegistrationMode`) and `Forward` (`bool`) on `RegisterAttribute`. One attribute is one emitted registration, as today. Considered and rejected: a list on the self-registration (`Forwards = new[] { typeof(IMessageBus) }`). It rules out D7 and D8 by construction, but it cannot express a forward whose mode differs from its target's (Spark's 4 hosted-service forwards: target TryAdd, forward TryAddEnumerable), nor a forward onto a hand-written target. |
| D2 | **`ERegistrationMode { Unspecified = 0, Add, TryAdd, TryAddEnumerable }`**, named like `EGeneratedAccessibility`. `Unspecified` takes the assembly's `DefaultMode`, and `Add` when there is none. Existing code is untouched. |
| D3 | **Assembly default.** `ServiceRegistrationConfigurationAttribute.DefaultMode` takes `Add` or `TryAdd`. It is resolved in the producer, next to the method name and accessibility. `TryAddEnumerable` as a default would make every self-registration an error, so it is REGISTER010. An explicit `Mode = Add` overrides a `TryAdd` default. |
| D4 | **Emission** (table below). A forward never receives `[RegisterFactory]` factories: its factory is the `GetRequiredService` lambda. The class's other registrations keep them, so the forward resolves the factory-made instance. Several factories under TryAdd emit several TryAdds, and only the first takes effect, as in hand-written code. |
| D5 | **Every call is fully qualified** (owner, 2026-12-09): `global::…ServiceCollectionServiceExtensions.AddScoped<…>(services)`, `global::…Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<…>(services)`, `global::…ServiceDescriptor.Scoped<…>()` and `global::…ServiceProviderServiceExtensions.GetRequiredService<C>(sp)`. Existing `Add` calls included. A consumer's own `AddScoped`/`TryAddScoped` extension in its root namespace can no longer capture a call. The `using Microsoft.Extensions.DependencyInjection;` line goes. |
| D6 | **Statement form, no chaining helpers** (follows from D5). The body is one statement per registration, then `return services;`, in every generated method, Add-only ones included: one form. A static call cannot chain anyway, and `TryAdd*` returns `void` (F2). Considered and rejected: generated `TryAdd…` helpers that return `IServiceCollection`. Callers would gain nothing, since the generated `Add…()` method still returns `IServiceCollection` and still chains. The generated class would gain members that can collide. The registrations and their order do not change, so this is not a breaking change, only snapshot churn (F9). Lambdas are not `static` (C# 9); the output's floor stays C# 8. |
| D7 | **REGISTER008 (warning): a forward without its target.** A `Forward = true` registration needs a non-forward self-registration of the same class (any mode) in the **same generated method**. A target in another method only works when both methods are called. It is a warning, not an error: 4 of Spark's 21 forwards target a hand-written registration. Those keep the forward hand-written or suppress the warning. Reported at the forward's attribute. Where the check runs is S5. |
| D8 | **REGISTER009 (warning): a forward whose lifetime differs from its target's.** For example a scoped instance forwarded as a singleton: a captive dependency, or with scope validation a run-time throw. A warning, because a singleton forwarded as scoped is harmless. Spark has no mismatch. |
| D9 | **Errors for what .NET rejects at run time.** REGISTER006: `Mode = TryAddEnumerable` on a self-registration (F4, `ArgumentException`). REGISTER007: `Forward = true` on a self-registration (it resolves itself: endless recursion). Neither registration is emitted. REGISTER010: an undefined `Mode` or `DefaultMode` value (a cast, like REGISTER004 for lifetimes), or `DefaultMode = TryAddEnumerable` (D3). The registration falls back to the default; the configuration is ignored. |
| D10 | **Generic classes** follow the same table inside the generic method (`TryAddScoped<global::IRepo<T>, global::Repo<T>>(services)` and so on). `ServiceDescriptor`'s `TImpl : class, TService` holds for a class that implements its service. |
| D11 | **Order is not changed, only documented.** Class-level registrations come in syntax-tree order (S4), then assembly-level ones in attribute order; within a class, attribute order. The README says so, and says that among TryAdds the first one wins. |
| D12 | **Release.** New public API in the Attributes package (enum, `Mode`, `Forward`, `DefaultMode`) and in the generator's public model (`ServiceRegistration` gains fields). The engine computes a minor for both: expected `MintPlayer.SourceGenerators` 14.1.0 and `MintPlayer.SourceGenerators.Attributes` 13.2.0 (a different package id from the withdrawn `MintPlayer.SourceGenerators` 13.2.0). No manual tag. Nothing breaks: `Unspecified` keeps every existing registration an `Add`, and D6 registers the same descriptors in the same order. |

### Emission table (D4, D5)

Abbreviations, each `global::Microsoft.Extensions.DependencyInjection.`-qualified in the output:

- `SCSE` = `ServiceCollectionServiceExtensions`
- `SCDE` = `Extensions.ServiceCollectionDescriptorExtensions`
- `SD` = `ServiceDescriptor`
- `SPSE` = `ServiceProviderServiceExtensions`

`L` is the lifetime, `I` the service type, `C` the class and `f` a factory expression.

| Registration | `Add` | `TryAdd` | `TryAddEnumerable` |
|---|---|---|---|
| self | `SCSE.AddL<C>(services);` | `SCDE.TryAddL<C>(services);` | REGISTER006 |
| self + factory | `SCSE.AddL<C>(services, f);` | `SCDE.TryAddL<C>(services, f);` | REGISTER006 |
| service | `SCSE.AddL<I, C>(services);` | `SCDE.TryAddL<I, C>(services);` | `SCDE.TryAddEnumerable(services, SD.L<I, C>());` |
| service + factory | `SCSE.AddL<I>(services, f);` | `SCDE.TryAddL<I>(services, f);` | `SCDE.TryAddEnumerable(services, SD.L<I, C>(f));` if `f` returns `C` (S6) |
| forward | `SCSE.AddL<I, C>(services, sp => SPSE.GetRequiredService<C>(sp));` | `SCDE.TryAddL<I>(services, sp => SPSE.GetRequiredService<C>(sp));` | `SCDE.TryAddEnumerable(services, SD.L<I, C>(sp => SPSE.GetRequiredService<C>(sp)));` |
| forward on self | REGISTER007 | REGISTER007 | REGISTER007 |

`AddL<I, C>(services, factory)` in Add mode records `C` as the descriptor's implementation type, so tools that inspect
the collection see the real class. TryAdd has no such overload (F3) and needs none: TryAdd compares service types only.

## Goals

- G1: Spark's mail-manager defaults (`SparkMailManagerExtensions.cs:70-79`) can move to `[Register(…, Mode = TryAdd)]`,
  and an app's own registration wins whether it comes before or after.
- G2: `[Register(typeof(IHostedService), ServiceLifetime.Singleton, Mode = TryAddEnumerable)]` behaves like
  `AddHostedService<T>()`. Calling the generated method twice leaves one descriptor, and it de-duplicates against
  `AddHostedService<T>()`.
- G3: `MessageBus` with `[Register(Scoped)]` and two `Forward = true` registrations gives one instance per scope under
  all three service types (Spark's `SparkMessagingExtensions.cs:22-24`).
- G4: whatever .NET would reject only at run time, and the generator can see, is a diagnostic at compile time.
- G5: the registration order is documented.

## Non-goals

- Keyed services (one Spark use; needs Abstractions 8.0, F3).
- Open-generic `typeof(I<>)` registrations, registrations that close over a method's type parameter, instances
  (`TimeProvider.System`), conditional registrations, options. These stay hand-written (F8).
- A warning for a TryAdd that can never apply (two TryAdds of one service type in one method). It can be filed as an
  issue.
- Sorting the registrations (D11).
- `Replace`, `RemoveAll`.

## Requirements

**R1: Attributes.** `ERegistrationMode` (D2) goes in the Attributes project, with XML docs on every member.
`RegisterAttribute` gets `public ERegistrationMode Mode { get; set; }` and `public bool Forward { get; set; }`.
`ServiceRegistrationConfigurationAttribute` gets `public ERegistrationMode DefaultMode { get; set; }`. The XML docs
state D4's rules: TryAddEnumerable needs a service type, Forward needs a service type and a target.

**R2: Model.** `ServiceRegistration` gains `Mode` (as written; `Unspecified` resolved in the producer) and `IsForward`.
Assembly config gains `DefaultMode`. Only enums and bools: `Guards/PipelineModelGuardTests` needs nothing new.

**R3: Discovery.**
- `DiscoverClass` and `DiscoverAssembly` read `Mode` and `Forward` with
  `GetArgument(nameof(RegisterAttribute.Mode), ERegistrationMode.Unspecified)` and
  `GetArgument(nameof(RegisterAttribute.Forward), false)`.
- They report REGISTER006, REGISTER007 and the `Mode` half of REGISTER010.
- They attach no factories to a forward.
- `[RegisterFactory]` under `TryAddEnumerable` keeps only factories whose return type converts by reference to `C` (S6).
- The assembly-config provider reads `DefaultMode` and reports the `DefaultMode` half of REGISTER010.

**R4: Producer.** D5 and D6, and the emission table, for the non-generic and the generic methods. One private helper
writes a registration statement, so the two methods can't drift apart (today they duplicate the `Add` logic).

**R5: Forward checks.** REGISTER008 and REGISTER009 (D7, D8), wherever S5 settles.

**R6: Rules.** Descriptors REGISTER006-010 in `ServiceRegistrationsGenerator.Rules.cs`: `static readonly`, one per id,
with the varying part in the arguments (`SourceGenerators/CLAUDE.md`).

**R7: Existing tests.** Rewrite the 18 exact-text assertions (F9) for the new call form, and turn them into
descriptor assertions at run time wherever the test is really about the registration. Review and accept the
`ServiceRegistrations` snapshot.

**R8: Docs and release (D12).**
- The `## Service-registration` section of the package README gets:
  - a `### Registration modes` subsection: TryAdd, TryAddEnumerable, `DefaultMode`, and the hosted-service equivalence;
  - a `### Forwarding` subsection;
  - a `### Registration order` subsection (D11);
  - rows in the patterns table;
  - REGISTER006-010 in the diagnostics table.
- `SourceGenerators/CHANGELOG.md` gets a `## 14.1.0` entry:
  - `### Added`: modes, `DefaultMode`, forwarding and the diagnostics;
  - `### Changed`: the generated method's body is now statements with fully-qualified calls; the registrations and
    their order are the same.

## Spikes (each a RED test that stays as a test case, unless marked as a probe)

| # | Question | How | Settles |
|---|---|---|---|
| S1 | Confirm the gap | M1 adds the attribute surface (R1) with the generator still ignoring it. Then M*, F* and X* run red for the stated reason, which is that Add is emitted. Also pins today's hazards: the hosted service registered twice when the method runs twice; three `MessageBus` instances per scope. | the issue's diagnosis |
| S2 | F4 at run time (DI 11.0.0) | `ServiceDescriptor.Singleton<IHostedService>(sp => …)` throws in `TryAddEnumerable`; `<IHostedService, Sweeper>(sp => …)` does not; a forwarded and a plain `<I, C>` descriptor de-duplicate; both de-duplicate against `AddHostedService<Sweeper>()`. | D4's TryAddEnumerable column |
| S3 | Do all the emitted shapes compile against Abstractions **2.1.0**? | **Probe, not committed** (CI may not have that package cached). Compile M11's output with a `MetadataReference` to `~/.nuget/packages/microsoft.extensions.dependencyinjection.abstractions/2.1.0/lib/netstandard2.0`, then do the same with 11.0.0. | D5's names, F3 |
| S4 | Is the emitted order syntax-tree order, and does it survive incremental runs? | O1-O3: swap the trees; `RunKeystroke` on the first tree; add a tree at the front. | D11's wording. If the order is not stable across incremental runs, stop and ask. |
| S5 | Where do REGISTER008 and REGISTER009 run? | (a) per declaration, from `type.GetAttributes()`, which sees every partial part; or (b) after `Collect`, over every registration of the same resolved method, with forward registrations carrying a `LocationKey`. Measure with `RunKeystroke`: an edit to the part that holds the self-registration must update the forward's diagnostic (F6, X7); an unrelated edit above a forward class must not re-run the output step. | R5. (b) is the honest "same method" check (D7), because method names are only resolved in the producer. |
| S6 | `[RegisterFactory]` under TryAdd and TryAddEnumerable | Both factory shapes (`Create()` and `Create(IServiceProvider)`) returning `C`, and one returning `I`. | D4's factory rows. Proposed: under TryAddEnumerable a factory returning only `I` is skipped, like today's unusable factories (F6). |

## Test cases

`run.Errors.Should().BeEmpty(run.ErrorText)` everywhere. For run-time behaviour: `run.Emit()`, call the generated
method on a `ServiceCollection` (twice where it matters), and assert on the descriptors and on resolved instances.

### `Generators/ServiceRegistrationsModeTests.cs`

| ID | Scenario | Expected |
|---|---|---|
| M1 | `[Register(typeof(IFoo), Scoped, Mode = TryAdd)]` on `Foo` | `TryAddScoped<IFoo, Foo>(services)`. An app's `AddScoped<IFoo, AppFoo>()` before → `AppFoo`; after → `AppFoo`; none → `Foo`. |
| M2 | Self, `Mode = TryAdd`, method called twice | one descriptor |
| M3 | Two classes, `[Register(typeof(IHandler), Scoped, Mode = TryAddEnumerable)]`, method called twice | two descriptors; `GetServices<IHandler>()` yields each once |
| M4 | `[Register(typeof(IHostedService), Singleton, Mode = TryAddEnumerable)]` plus `AddHostedService<Sweeper>()`, both orders | one `IHostedService` descriptor (G2) |
| M5 | `[assembly: ServiceRegistrationConfiguration(DefaultMode = TryAdd)]`; one plain `[Register]`, one with `Mode = Add` | TryAdd and Add respectively |
| M6 | Assembly-level `[assembly: Register(typeof(I), typeof(Ext), Scoped, Mode = TryAdd)]`, and self | TryAdd forms; run-time check |
| M7 | Generic `Repo<T> : IRepo<T>` under each mode | compiles; `AddX<string>()` resolves `IRepo<string>`; TryAddEnumerable de-duplicates |
| M8 | A `record` under each mode | compiles; resolves |
| M9 | `[RegisterFactory]` (both shapes) + `Mode = TryAdd` | `TryAddScoped<I>(services, f)`; an app's registration wins |
| M10 | `[RegisterFactory]` + `Mode = TryAddEnumerable` | per S6 |
| M11 | Snapshot: one method mixing Add, TryAdd, TryAddEnumerable and forward | statement form, fully-qualified calls, `return services;`, no `using` |
| M12 | An Add-only input from the existing corpus | the same `(ServiceType, ImplementationType, Lifetime)` list in the same order as on master (D6 changes no behaviour) |

### `Generators/ServiceRegistrationsForwardTests.cs`

| ID | Scenario | Expected |
|---|---|---|
| F1 | `MessageBus`: `[Register(Scoped)]` + `Forward` for `IMessageBus` and `IMessageOutbox` | one instance per scope under all three (G3); two scopes, two instances |
| F2 | Target and forwards all `Mode = TryAdd`; the app registers its own `IMessageBus` first | the app's wins; `MessageBus` still resolves |
| F3 | `[Register(Singleton, Mode = TryAdd)]` + `[Register(typeof(IHostedService), Singleton, Mode = TryAddEnumerable, Forward = true)]` | no `ArgumentException`; method twice → one descriptor; the hosted instance is `GetRequiredService<Sweeper>()` |
| F4 | Assembly-level forward onto an assembly-level self-registration | works |
| F5 | Generic forward (`Repo<T>`) | works |
| F6 | Partial class: self on one part, forward on the other | no REGISTER008 |
| F7 | `[RegisterFactory]` + self + forward | factory on the self-registration only; the forward resolves the factory-made instance |

### `Generators/ServiceRegistrationsModeRulesTests.cs`

| ID | Scenario | Expected |
|---|---|---|
| X1 | `[Register(Scoped, Mode = TryAddEnumerable)]` | REGISTER006 at the attribute; nothing emitted for it |
| X2 | `[Register(Scoped, Forward = true)]` | REGISTER007 |
| X3 | Forward without a self-registration | REGISTER008 (warning); the forward is still emitted |
| X4 | Forward whose self-registration is under another `methodNameHint` | REGISTER008 |
| X5 | Self `Scoped`, forward `Singleton` | REGISTER009 |
| X6 | `Mode = (ERegistrationMode)42`; `DefaultMode = TryAddEnumerable` | REGISTER010, twice |
| X7 | `RunGeneratorTwice` / `RunKeystroke` over a forwarding class | cached on a no-op; the diagnostics update per S5 |

### `Generators/ServiceRegistrationsOrderTests.cs`

| ID | Scenario | Expected |
|---|---|---|
| O1 | Tree A (`IFoo` → `A`), tree B (`IFoo` → `B`); then reversed | `GetServices<IFoo>()` is `[A, B]`, then `[B, A]` |
| O2 | A class-level and an assembly-level registration of one service | class-level first |
| O3 | `RunKeystroke` on tree A; a new tree inserted first | per S4 |

`Guards/FixedFileSetGuardTests` needs nothing: the generator still writes one file.

Run during development: `dotnet test SourceGenerators/MintPlayer.SourceGenerators.Tests --filter "FullyQualifiedName~ServiceRegistrations"`.
Run the full suite once, at the end.

## Milestones (red → green, one PR)

1. **M1 Spikes.** Add R1 (attribute surface only). Write M1-M12, F1-F7, X1-X7 and O1-O3, plus S2 as a test. Run S3 as
   a probe. Commit with the red/green tally in this table, and adjust D4, D7 and D11 to what S2-S6 found.
2. **M2 Model and discovery.** R2, R3; X1, X2, X6 green.
3. **M3 Producer.** R4, R7; M*, F1-F5, F7 and O* green; the snapshot reviewed and accepted.
4. **M4 Forward checks.** R5, R6; X3-X5, X7 and F6 green.
5. **M5 Docs.** R8. Full `MintPlayer.SourceGenerators.Tests` run. Open the PR with `Fixes #225`.

## Acceptance criteria

- M1-M12, F1-F7, X1-X7 and O1-O3 green, and the full `MintPlayer.SourceGenerators.Tests` suite green.
- S3: M11's output compiles against Abstractions 2.1.0 and 11.0.0.
- Built against the local generator, a scratch project (not committed) moves `SparkMessagingExtensions.cs:22-24`
  and one hosted service to `[Register]`, and resolves the same instances as the hand-written code.
- README and CHANGELOG carry R8.

## Open questions for the design grill

1. D7: REGISTER008 a warning (proposed) or an error?
2. D3: `DefaultMode` per assembly only, or per method name hint as well?
3. Non-goals: is the "TryAdd that can never apply" warning wanted in this PR after all?
4. Naming: `Forward` (the issue's suggestion) or something more explicit, such as `ForwardToSelf` or `ResolveFromImplementation`?
