# PRD: `[Register]` modes (TryAdd, TryAddEnumerable) and forwarded registrations (#225)

> Issue: [#225](https://github.com/MintPlayer/MintPlayer.Dotnet.Tools/issues/225) · Branch `feat/225-register-modes` ·
> One pull request. Target: **MintPlayer.SourceGenerators 14.1.0** and **MintPlayer.SourceGenerators.Attributes 14.1.0**,
> one lockstep group per generator/Attributes pair (D12). Investigated 2026-12-09:
> - three read-only investigations: the generator internals at `5b2ada0`; the DI API in every cached
>   `Microsoft.Extensions.DependencyInjection.Abstractions` from 2.1.0 to 11.0.0; MintPlayer.Spark's registrations at
>   `f06e39420`;
> - two reflection probes against the 2.1.0 assembly;
> - two run-time probes against DI 11.0.0 (F10, F11);
> - a reading of the versioning engine (F12).
>
> Decisions locked in a design grill the same day (see "Decisions").

## Status (kept current during implementation; read this first after a context reset)

| Milestone | State | Notes |
|---|---|---|
| M1 Spikes / RED tests | done | 52 cases: 12 green, 40 red, each for the stated reason (S1). Green: S2a, S2bcd, O1-O3 (S4), M12, X7a, X14, and M8 (the mode is ignored, so a record registers with Add). Red X15 confirms F13. S3 compiled. |
| M2 Model and discovery | done | `RegistrationSite`/`Sites`, `Mode`, `IsForward`, `DefaultMode`; REGISTER006/007/010/011 in discovery; descriptors and `AnalyzerReleases.Unshipped.md` |
| M3 Producer | done | statement form via one `WriteRegistration`; grouped by resolved name (F13); 17 text assertions rewritten (3 became descriptor assertions); `ServiceRegistrations` snapshot rewritten by hand |
| M4 Cross-registration checks | done | `RegistrationPlan` (`ServiceRegistrationsGenerator.Plan.cs`) shared by producer and checks; S5 below |
| M5 Code fix | done | `Diagnostics/RegisterFactoryReturnTypeCodeFixProvider.cs` |
| M6 Docs, `coverage.yml`, full run, PR | done | README, CHANGELOG 14.1.0, `coverage.yml` groups. `MintPlayer.SourceGenerators.Tests` without the E2E packaging tests (no packaging change): 1210 passed, 0 failed, first run |

Implementation notes (decided while building; they refine the requirements):

- **N1 (R5).** Every registration *site* carries its attribute's `LocationKey`: `RegistrationSet` holds
  `RegistrationSite { Registration, Location }`. Only the cross-check pipeline sees the sites. The producer's input is
  `Sites.Select(s => s.Registration)`, which has no location, so an edit that moves a class down leaves the source
  output cached (`ReportDiagnosticsIncrementalityTests.AReporterWithNothingToReport_RunsNoOutputStepAfterAnEdit`).
- **N2.** "Same generated method" means the same *resolved* method name (hint > `DefaultMethodName` > assembly name),
  plus, for generic registrations, the same arity and constraint signature. The producer and the checks share one
  resolver. REGISTER009's forwards are dropped by the producer through the same shared analysis.
- **N3.** REGISTER012 counts every earlier registration of the service type in the method, TryAddEnumerable included:
  a `TryAddEnumerable` descriptor registers the service type, so a later TryAdd of it is dead too. A REGISTER009 forward
  is not emitted, so it doesn't count. A TryAdd with several factories (D4) is reported once, naming itself.
- **N4 (R3).** DiscoverAssembly reports the `DefaultMode` half of REGISTER010, since it already reads the assembly's
  attributes. The config provider only stores `Unspecified` for an invalid value, so it stays a plain value.
- **N5.** REGISTER006, 007 and 010 sit on the named argument (`Mode = …`, `Forward = true`, `DefaultMode = …`), which
  is the part to change. REGISTER008, 009 and 012 sit on the whole attribute. REGISTER011 sits on the factory's return
  type.
- **N6.** `[assembly: Register(typeof(Ext), typeof(Ext), …)]` counts as a self-registration for REGISTER006 and 007.
  Its emission is unchanged (`AddL<Ext, Ext>`).
- **N7 (allocations, B2's SG5 benchmark).** A relevant edit re-runs the producer and the checks, and both resolve the
  method name of every registration. With no hint, that meant sanitizing the assembly name each time, about 150 times
  per edit over SG5's 50 services. `RegistrationPlan.MethodNames` resolves the default name once per run. That took
  about 79 KB off SG5's relevant edit (3,225,752 to 3,146,576 B, measured locally). What remains of the growth over
  14.0.0 is the second post-`Collect` pass and the new pipeline nodes' state tables.

## Overview

Today `[Register]` emits `services.Add{Lifetime}<…>()` and nothing else. The issue asks for three more kinds of
registration that libraries need all the time, so that they too can be declared above the class:

1. **TryAdd.** A default that an app can replace, in either order: `TryAdd{Lifetime}<TService, TImplementation>()`.
   Some projects prefer it for every registration, so it is also an assembly-wide default.
2. **TryAddEnumerable.** One implementation among several of a service type, added once even when the generated
   method runs twice. This is how `AddHostedService<T>()` works.
3. **Forwarding.** One instance under several service types: `AddScoped<IMessageBus>(sp => sp.GetRequiredService<MessageBus>())`.

It also asks that the registration order be documented.

The shape:
- two named properties per attribute, `Mode = ERegistrationMode.TryAdd | TryAddEnumerable` and `Forward = true`;
- an assembly default, `[assembly: ServiceRegistrationConfiguration(DefaultMode = ERegistrationMode.TryAdd)]`;
- seven new diagnostics for what .NET would only reject at run time, or silently get wrong;
- a code fix for one of them.

The release also makes each generator move in lockstep with its Attributes package.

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
- **A code fix can fix a diagnostic the generator reports.** IMPLINTF001 is reported by
  `ImplementInterfaceSourceGenerator.Rules.cs:8` and fixed by `MakePartialCodeFixProvider`
  (`Diagnostics/ImplementInterfaceCodeFixes.cs:13`). The harness applies fixes (`GeneratorHarness.cs:495`, tests in
  `Diagnostics/CodeFixTests.cs`).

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
`ServiceRegistrationConfiguration`s.

Most Spark libraries mix the two verbs. Authorization has 18 TryAdd and 14 Add; MintPlayer.Spark has 6 TryAdd, 89 Add
and 67 `[Register]`. Only a few are TryAdd-only, such as Moderation (11 to 0), Contributions, SoftDelete, Logging and
History. No forward target carries `[Register]` yet. What stays hand-written whatever this issue does:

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

### F10: a forward with another lifetime than its target is a bug in both directions (probe, DI 11.0.0)

An `IDisposable` class, registered as itself and forwarded under `IBus`:

| Probe | Result |
|---|---|
| P1: singleton target, forwarded as **scoped** | **The singleton is disposed when the scope ends** |
| P2: singleton target, forwarded as **transient** | **The singleton is disposed when the scope ends** |
| P3: scoped target, forwarded as scoped | disposed once |
| P4: scoped target forwarded as singleton, with `ValidateScopes` | `InvalidOperationException: Cannot resolve scoped service 'Bus' from root provider.` |
| P5: the same without validation | one scoped instance shared across every scope |

The container disposes whatever a scoped or transient factory returns, even an object it registered elsewhere as a
singleton. A shorter forward disposes the target under its other users. A longer forward keeps a short-lived instance
alive.

### F11: a factory registers one instance; an array is never the answer (probe, DI 11.0.0)

- **E1.** Two `IHandler`s added with `TryAddEnumerable`, plus `AddScoped<IEnumerable<IHandler>>(sp => new IHandler[] {…})`:
  `GetServices<IHandler>()` returns only the array's two items. A registered `IEnumerable<T>` replaces the list the
  container composes from the separate registrations.
- **E2.** `TryAddEnumerable(ServiceDescriptor.Scoped<IHandler[]>(factory))` throws the F4 `ArgumentException`.

A `[RegisterFactory]` under TryAddEnumerable therefore creates one instance of its class, typed as the class.

### F12: lockstep groups in the versioning engine

From MintPlayer.Spark's `docs/code-coverage/versioning.md`, D13 of `docs/coverage_package_versioning_PRD.md`, and
`apps/CodeCoverage/CodeCoverage.Versioning/Releases/ReleasePlanner.cs`:

- **How a group works.** `versioning.groups` in `coverage.yml` lists the members. When one member releases, every
  member releases at the group's highest computed version (l.155-176), and each keeps its own tag.
- **Different majors block the release.** If the released members compute different majors, the group is refused:
  none of its members is released, and the versioning step fails (l.160-165, 200-203).
- **Hand tags count as fixed versions.** A tag pushed by hand on HEAD is read as the version (l.205-210), and it takes
  part in that majors check. Only a hand tag raises a free package's major.
- **An anchor can't align the pair.** `versioning.packages.<id>.anchor` takes the major from one of the package's own
  resolved dependencies (`AnchorOf`, l.405-416). The Attributes package doesn't depend on its generator; the
  dependency runs the other way.
- **Members match by wildcard** (`PathGlob.Segment`, l.10). `MintPlayer.SourceGenerators.*` would also match
  `MintPlayer.SourceGenerators.TestHarness`, which is tagged on its own line (v11.0.0).

This repository's `coverage.yml` has no group, although `SourceGenerators/CHANGELOG.md:3` says every package under
`SourceGenerators/` is "versioned in lockstep". Latest tags: `MintPlayer.SourceGenerators` 14.0.0; every other package
is on major 13 (CliGenerator 13.1.2 / Attributes 13.0.2, Mapper 13.1.0 / 13.0.1, ValueComparerGenerator 13.1.0 /
13.0.1, SourceGenerators.Attributes 13.1.2, Tools 13.0.1, ValueComparers.NewtonsoftJson 13.0.1). The two packages this
PR changes are depended on only by the tools `MintPlayer.SlnLaunch` and `MintPlayer.Solve`, which are in no group.

### F13: a hint equal to `DefaultMethodName` gives two methods of one name (found in M1, X15)

The producer groups registrations by their raw `MethodNameHint` and resolves each group's name afterwards. A
`[Register(…, "Demo")]` and a `[Register(…)]` under `[assembly: ServiceRegistrationConfiguration(DefaultMethodName =
"Demo")]` land in two groups that both resolve to `AddDemo`: CS0111 in the generated file. 14.0.0 already has this bug.
The fix is N2: group by the resolved name.

## Decisions (design grill, 2026-12-09)

| # | Decision |
|---|---|
| D1 | **Shape: two named properties per attribute.** `Mode` (`ERegistrationMode`) and `Forward` (`bool`) on `RegisterAttribute`. One attribute is one emitted registration, as today. Rejected: a list on the self-registration (`ForwardAs = new[] { typeof(IMessageBus) }`). It cannot express a forward whose mode differs from its target's (Spark's hosted-service forwards: target TryAdd, forward TryAddEnumerable), nor a forward onto a hand-written target. Also rejected: a separate `[RegisterForward]` attribute that takes the target's lifetime. It adds an attribute and saves only one diagnostic. |
| D2 | **`ERegistrationMode { Unspecified = 0, Add, TryAdd, TryAddEnumerable }`**, named like `EGeneratedAccessibility`. `Unspecified` takes the assembly's `DefaultMode`, and `Add` when there is none. Existing code is untouched. |
| D3 | **A per-project default.** `ServiceRegistrationConfigurationAttribute.DefaultMode` takes `Add` or `TryAdd`. It is resolved in the producer, next to the method name and accessibility. An explicit `Mode = Add` overrides a `TryAdd` default. `TryAddEnumerable` as a default would make every self-registration an error, so it is REGISTER010. Rejected: a default per method name hint; no project mixes modes per method. Accepted trap: in a `DefaultMode = TryAdd` project, a plain `[Register]` means TryAdd without saying so on the class. |
| D4 | **Emission** (table below). A forward never receives `[RegisterFactory]` factories: its factory is the `GetRequiredService` lambda. The class's other registrations keep them, so the forward resolves the factory-made instance. Several factories under TryAdd emit several TryAdds; only the first takes effect, as in hand-written code, and REGISTER012 reports the rest. |
| D5 | **Every call is fully qualified** (owner). `global::…ServiceCollectionServiceExtensions.AddScoped<…>(services)`, `global::…Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<…>(services)`, `global::…ServiceDescriptor.Scoped<…>()` and `global::…ServiceProviderServiceExtensions.GetRequiredService<C>(sp)`, existing `Add` calls included. A consumer's own `AddScoped`/`TryAddScoped` extension in its root namespace can no longer capture a call. The `using Microsoft.Extensions.DependencyInjection;` line goes. |
| D6 | **Statement form, no chaining helpers.** The body is one statement per registration, then `return services;`, in every generated method, Add-only ones included. A static call cannot chain, and `TryAdd*` returns `void` (F2). Rejected: generated `TryAdd…` helpers that return `IServiceCollection`. Callers gain nothing, since the generated `Add…()` method still returns `IServiceCollection` and still chains, and the generated class gains members that can collide. The registrations and their order don't change, so this isn't a breaking change, only snapshot churn (F9). Lambdas are not `static` (C# 9); the output's floor stays C# 8. |
| D7 | **REGISTER008 (warning): a forward without its target.** A `Forward = true` registration needs a non-forward registration of the same class as itself (any mode) in the **same generated method**. A target in another method only works when both methods are called. The forward is still emitted. A warning, because Spark has forwards onto hand-written targets; those suppress it or stay hand-written. Reported at the forward's attribute. |
| D8 | **REGISTER009 (error): a forward whose lifetime differs from its target's.** The forward is not emitted. F10 shows both directions fail at run time: a shorter forward disposes its singleton target when a scope ends, and a longer one captures a scoped instance, or throws under scope validation. Matching the lifetimes always fixes it. Accepted trap: a class that isn't `IDisposable`, forwarded shorter, works yet fails the build; and a forward onto a hand-written target can't be checked at all. |
| D9 | **Errors for what .NET rejects at run time.** REGISTER006: `Mode = TryAddEnumerable` on a self-registration (F4, `ArgumentException`). REGISTER007: `Forward = true` on a self-registration (it resolves itself: endless recursion). Neither registration is emitted. REGISTER010: an undefined `Mode` or `DefaultMode` value (a cast, like REGISTER004 for lifetimes), or `DefaultMode = TryAddEnumerable` (D3). |
| D10 | **Generic classes** follow the same table inside the generic method (`TryAddScoped<global::IRepo<T>, global::Repo<T>>(services)` and so on). `ServiceDescriptor`'s `TImpl : class, TService` holds for a class that implements its service. |
| D11 | **Order is not changed, only documented.** Class-level registrations come in syntax-tree order (S4), then assembly-level ones in attribute order; within a class, attribute order. The README says so, and says that among TryAdds the first one wins. |
| D12 | **Release: one lockstep group per generator/Attributes pair** (owner). `coverage.yml` gets four groups, members named explicitly (F12: a wildcard would catch the TestHarness): `MintPlayer.SourceGenerators` + `.Attributes`, `MintPlayer.CliGenerator` + `.Attributes`, `MintPlayer.Mapper` + `.Attributes`, `MintPlayer.ValueComparerGenerator` + `.Attributes`. `MintPlayer.SourceGenerators.Tools` and `MintPlayer.ValueComparers.NewtonsoftJson` stay independent. Only the first group has different majors today (14.0.0 / 13.1.2). This release needs **one hand tag**, `MintPlayer.SourceGenerators.Attributes/v14.1.0`, on the merge commit; an anchor can't replace it (F12). Nothing has to be cancelled. If the tag is there before the `publish-release` run (`dotnet-build-master.yml`) reaches its versioning step, both packages ship at 14.1.0. If the run gets there first, the engine refuses the group: nothing is published and the step fails. Push the tag, then re-run the failed jobs on that commit; the re-run reads the tag. The other three groups align on their next release, within major 13. Rejected: one group for the whole folder (nine major bumps with nothing breaking, and every fix republishes ten packages), and no group (a 14.1 generator next to 13.2 attributes, a number the withdrawn generator 13.2.0 already uses). Nothing breaks for consumers: `Unspecified` keeps every existing registration an `Add`, and D6 registers the same descriptors in the same order. |
| D13 | **The name is `Forward`** (owner). Its XML doc states it plainly: the service is resolved from this class's own registration, so callers get the same instance under every forwarded service type. The class must also be registered as itself, with the same lifetime (REGISTER008, REGISTER009), and `Forward` cannot be used on that self-registration (REGISTER007). The doc includes the `MessageBus` example. |
| D14 | **REGISTER011 (warning) plus a code fix: a factory that can't serve a TryAddEnumerable registration.** Under `Mode = TryAddEnumerable` the factory must return the class, typed as the class (F4, F11). A factory that returns only the service type is reported **at its return type**, and the registration is emitted without it. If the factory also serves another registration of the class, it keeps working there. The fix ("Return 'AuditHandler'") rewrites the return type to the class. If the body returns a value typed as the interface, the fix still applies and leaves the resulting CS0266 for the user. Rejected: a silent skip (it swaps the factory for the constructor unseen), an error (wrong when the factory serves another registration), and a cast (a run-time failure). |
| D15 | **REGISTER012 (warning): a TryAdd that can never take effect.** Within one generated method, a TryAdd of a service type that an earlier registration of that method already registers (Add or TryAdd, forwards included) is reported at its attribute. The message names the earlier registration and suggests `Mode = TryAddEnumerable` for a list. TryAdds in different methods are not reported. With D3, a project that switches to `DefaultMode = TryAdd` would otherwise lose every list registration but the first, silently. Accepted trap: the flagged one is the later in syntax-tree order, so moving a file can move the warning (and change which one wins). |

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
| service + factory | `SCSE.AddL<I>(services, f);` | `SCDE.TryAddL<I>(services, f);` | `SCDE.TryAddEnumerable(services, SD.L<I, C>(f));` when `f` returns `C`; otherwise REGISTER011 and the factory is left out (D14) |
| forward | `SCSE.AddL<I, C>(services, sp => SPSE.GetRequiredService<C>(sp));` | `SCDE.TryAddL<I>(services, sp => SPSE.GetRequiredService<C>(sp));` | `SCDE.TryAddEnumerable(services, SD.L<I, C>(sp => SPSE.GetRequiredService<C>(sp)));` |
| forward on self | REGISTER007 | REGISTER007 | REGISTER007 |
| forward, lifetime ≠ target's | REGISTER009 | REGISTER009 | REGISTER009 |

`AddL<I, C>(services, factory)` in Add mode records `C` as the descriptor's implementation type, so tools that inspect
the collection see the real class. TryAdd has no such overload (F3) and needs none: TryAdd compares service types only.

### Diagnostics

| Id | Severity | When | Emitted? |
|---|---|---|---|
| REGISTER006 | Error | `Mode = TryAddEnumerable` on a self-registration | no |
| REGISTER007 | Error | `Forward = true` on a self-registration | no |
| REGISTER008 | Warning | a forward with no self-registration of its class in the same generated method | yes |
| REGISTER009 | Error | a forward whose lifetime differs from its target's | no |
| REGISTER010 | Error | an undefined `Mode`/`DefaultMode` value, or `DefaultMode = TryAddEnumerable` | with the default mode |
| REGISTER011 | Warning (code fix) | under TryAddEnumerable, a `[RegisterFactory]` that returns only the service type | yes, without the factory |
| REGISTER012 | Warning | a TryAdd that an earlier registration in the same generated method makes dead | yes |

## Goals

- G1: Spark's mail-manager defaults (`SparkMailManagerExtensions.cs:70-79`) can move to `[Register(…, Mode = TryAdd)]`,
  and an app's own registration wins whether it comes before or after.
- G2: `[Register(typeof(IHostedService), ServiceLifetime.Singleton, Mode = TryAddEnumerable)]` behaves like
  `AddHostedService<T>()`. Calling the generated method twice leaves one descriptor, and it de-duplicates against
  `AddHostedService<T>()`.
- G3: `MessageBus` with `[Register(Scoped)]` and two `Forward = true` registrations gives one instance per scope under
  all three service types (Spark's `SparkMessagingExtensions.cs:22-24`).
- G4: whatever .NET would reject at run time, or silently get wrong, and the generator can see, is a diagnostic at
  compile time.
- G5: the registration order is documented.
- G6: each generator and its Attributes package always carry the same version.

## Non-goals

- Keyed services (one Spark use; needs Abstractions 8.0, F3).
- Open-generic `typeof(I<>)` registrations, registrations that close over a method's type parameter, instances
  (`TimeProvider.System`), conditional registrations, options. These stay hand-written (F8).
- Sorting the registrations (D11).
- `Replace`, `RemoveAll`.
- One lockstep group for the whole `SourceGenerators/` folder (D12).

## Requirements

**R1: Attributes.**
- `ERegistrationMode` (D2) goes in the Attributes project, with XML docs on every member.
- `RegisterAttribute` gets `public ERegistrationMode Mode { get; set; }` and `public bool Forward { get; set; }`.
- `ServiceRegistrationConfigurationAttribute` gets `public ERegistrationMode DefaultMode { get; set; }`.
- `Forward`'s XML doc follows D13.
- `Mode`'s XML doc says that TryAddEnumerable needs a service type other than the class, and that a factory serving it
  must return the class.

**R2: Model.** `ServiceRegistration` gains `Mode` (as written; `Unspecified` resolved in the producer) and `IsForward`.
Assembly config gains `DefaultMode`. Only enums and bools: `Guards/PipelineModelGuardTests` needs nothing new.

**R3: Discovery.**
- `DiscoverClass` and `DiscoverAssembly` read `Mode` and `Forward` with
  `GetArgument(nameof(RegisterAttribute.Mode), ERegistrationMode.Unspecified)` and
  `GetArgument(nameof(RegisterAttribute.Forward), false)`.
- They report REGISTER006, REGISTER007 and the `Mode` half of REGISTER010.
- They attach no factories to a forward.
- Under `TryAddEnumerable` they keep only factories whose return type converts by reference to `C`, and report
  REGISTER011 at the return type of each factory left out (D14).
- The assembly-config provider reads `DefaultMode`. `DiscoverAssembly` reports the `DefaultMode` half of REGISTER010
  (N4).

**R4: Producer.** D5 and D6, and the emission table, for the non-generic and the generic methods. One private helper
writes a registration statement, so the two methods can't drift apart (today they duplicate the `Add` logic).

**R5: Cross-registration checks.** REGISTER008, REGISTER009 and REGISTER012 run **after `Collect`**, over the
registrations of each resolved method (D7, D15). Method names and modes are resolved only there. Every registration
site carries its `LocationKey` for these checks, but the producer's input stays location-free (N1), so the existing
caching is unchanged (S5 measures it).

**R6: Rules.** Descriptors REGISTER006-012 in `ServiceRegistrationsGenerator.Rules.cs`: `static readonly`, one per id,
with the varying part in the arguments (`SourceGenerators/CLAUDE.md`).

**R7: Code fix (D14).** A `CodeFixProvider` for REGISTER011 in `Diagnostics/`, next to `ImplementInterfaceCodeFixes.cs`.
It rewrites the factory's return type to the class, with `WellKnownFixAllProviders.BatchFixer`.

**R8: Existing tests.** Rewrite the 18 exact-text assertions (F9) for the new call form, and turn them into
descriptor assertions at run time wherever the test is really about the registration. Review and accept the
`ServiceRegistrations` snapshot.

**R9: Docs and release (D12).**
- The `## Service-registration` section of the package README gets:
  - a `### Registration modes` subsection: TryAdd, TryAddEnumerable, `DefaultMode`, and the hosted-service equivalence;
  - a `### Forwarding` subsection, with the lifetime rule and why (F10);
  - a `### Registration order` subsection (D11);
  - rows in the patterns table;
  - REGISTER006-012 in the diagnostics table, with REGISTER011's code fix.
- `SourceGenerators/CHANGELOG.md`:
  - line 3 rewritten: each generator moves in lockstep with its Attributes package; generators are versioned
    independently, and each entry names the packages it releases;
  - a `## 14.1.0` entry for `MintPlayer.SourceGenerators` and `MintPlayer.SourceGenerators.Attributes`, with
    `### Added` (modes, `DefaultMode`, forwarding, the diagnostics and the code fix) and `### Changed` (the generated
    method's body is now statements with fully-qualified calls; the registrations and their order are the same; the
    Attributes package jumps from 13.1.2 to 14.1.0 to join its generator's version, with nothing breaking).
- `coverage.yml` gets the four `versioning.groups` of D12.
- The PR description carries the D12 hand-tag instruction.

## Spikes (each a RED test that stays as a test case, unless marked as a probe)

| # | Question | How | Settles |
|---|---|---|---|
| S1 | Confirm the gap | M1 adds the attribute surface (R1) with the generator still ignoring it. Then M*, F* and X* run red for the stated reason, which is that Add is emitted. Also pins today's hazards: the hosted service registered twice when the method runs twice; three `MessageBus` instances per scope. | the issue's diagnosis |
| S2 | F4 at run time (DI 11.0.0) | `ServiceDescriptor.Singleton<IHostedService>(sp => …)` throws in `TryAddEnumerable`; `<IHostedService, Sweeper>(sp => …)` does not; a forwarded and a plain `<I, C>` descriptor de-duplicate; both de-duplicate against `AddHostedService<Sweeper>()`. | D4's TryAddEnumerable column |
| S3 | Do all the emitted shapes compile against Abstractions **2.1.0**? | **Probe, not committed** (CI may not have that package cached). Compile M11's output with a `MetadataReference` to `~/.nuget/packages/microsoft.extensions.dependencyinjection.abstractions/2.1.0/lib/netstandard2.0`, then do the same with 11.0.0. | D5's names, F3 |
| S4 | Is the emitted order syntax-tree order, and does it survive incremental runs? | O1-O3: swap the trees; `RunKeystroke` on the first tree; add a tree at the front. | D11's wording. If the order is not stable across incremental runs, stop and ask. |
| S5 | What do the post-`Collect` checks (R5) cost incrementally? | `RunKeystroke`. An edit to the partial part that holds the self-registration updates the forward's REGISTER008 (F6, X7). An unrelated edit above a forwarded class re-runs only the checks, not the source output. An edit above a plain `Add` class re-runs nothing. | R5's `LocationKey` rule; whether to narrow which registrations carry one. |
| ~~S6~~ | ~~`[RegisterFactory]` under TryAddEnumerable~~ | Settled in the grill: D14 (F11). Its cases are X8-X10. | — |

**Spike results (M1, 2026-12-09).**

- **S1 confirmed.** Every red case fails because Add is emitted or no diagnostic exists. M4 registers the hosted
  service twice (application last) or three times (application first). F4, F6 and F8 resolve a second instance
  through the interface.
- **S2 green** against DI 11.0.0. The facts are pinned as `S2a_…` and `S2bcd_…` in `ServiceRegistrationsForwardTests`.
- **S3 compiled.** The M11 snapshot plus every other row of the emission table, generics included, was built as a
  `netstandard2.0` project with `LangVersion 8.0` against DI Abstractions 2.1.0 and Hosting Abstractions 2.1.0. The
  build had no errors and no warnings.
- **S4 green.** Syntax-tree order holds, class-level registrations come before assembly-level ones, and a keystroke
  or a tree added in front gives the same text as a fresh run (O1-O3). D11 stands as worded.
- **S5 (measured after M4).** Every site carries a location, yet the source output stays cached:
  - `IncrementalOutputCachingTests.AnIrrelevantEdit_IsServedFromCache` is green for both ServiceRegistrations
    fixtures (class-level, and assembly-level on a record) under leading, trailing, comment-only and other-file edits;
  - `ReportDiagnosticsIncrementalityTests.AReporterWithNothingToReport_RunsNoOutputStepAfterAnEdit` is green;
  - X7a (a TryAdd class with a TryAdd forward, edited above) runs no output step as Modified;
  - X7b raises REGISTER008 when the self-registration is removed from the other partial part.

  The checks re-run on such an edit and return equal (usually empty) results, so nothing needs narrowing.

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
| M10 | `[RegisterFactory]` returning `C` (both shapes) + `Mode = TryAddEnumerable` | `TryAddEnumerable(services, SD.Scoped<I, C>(f))`; the factory's instance resolves; method twice → one descriptor |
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
| F8 | A disposable singleton with a same-lifetime forward; scope disposed | the singleton is not disposed (F10's P1 can't be reached through `[Register]`) |

### `Generators/ServiceRegistrationsModeRulesTests.cs`

| ID | Scenario | Expected |
|---|---|---|
| X1 | `[Register(Scoped, Mode = TryAddEnumerable)]` | REGISTER006 at the attribute; nothing emitted for it |
| X2 | `[Register(Scoped, Forward = true)]` | REGISTER007; nothing emitted for it |
| X3 | Forward without a self-registration | REGISTER008 (warning); the forward is still emitted |
| X4 | Forward whose self-registration is under another `methodNameHint` | REGISTER008 |
| X5 | Self `Singleton`, forward `Scoped`; and self `Scoped`, forward `Singleton` | REGISTER009 (error), twice; neither forward emitted |
| X6 | `Mode = (ERegistrationMode)42`; `DefaultMode = TryAddEnumerable` | REGISTER010, twice |
| X7 | `RunGeneratorTwice` / `RunKeystroke` over a forwarding class | cached on a no-op; the diagnostics update per S5 |
| X8 | `Mode = TryAddEnumerable`, `[RegisterFactory] static IHandler Create()` | REGISTER011 at `IHandler` in the factory's signature; the registration is emitted without the factory |
| X9 | X8's code fix | the return type becomes `AuditHandler`; REGISTER011 gone; output as M10 |
| X10 | X8's factory also serving a `[Register(typeof(IHandler), Scoped)]` (Add) on the class; and a factory body `return existing;` typed `IHandler` | the Add registration keeps the factory; the fix is still offered and leaves CS0266 in the body |
| X11 | Two classes `[Register(typeof(IFoo), Scoped, Mode = TryAdd)]` in one method | REGISTER012 at the later one, naming the earlier |
| X12 | `DefaultMode = TryAdd`, two plain `[Register(typeof(IHandler), Scoped)]` | REGISTER012, with the TryAddEnumerable hint |
| X13 | Add then TryAdd of one service in one method; a TryAdd forward after an Add of its service | REGISTER012, both |
| X14 | The same two TryAdds in two different method hints; TryAddEnumerable after an Add of the same service | no REGISTER012 |
| X15 | Hint `"Demo"` on one class, no hint on another, `DefaultMethodName = "Demo"` | one `AddDemo`; compiles (F13) |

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

1. **M1 Spikes.** Add R1 (attribute surface only). Write M1-M12, F1-F8, X1-X14 and O1-O3, plus S2 as a test. Run S3 as
   a probe. Commit with the red/green tally in this table, and adjust D11 to what S4 found.
2. **M2 Model and discovery.** R2, R3, R6; X1, X2, X6 and X8 green.
3. **M3 Producer.** R4, R8, and grouping by the resolved name (N2, F13); M*, F1-F5, F7, F8, O* and X15 green; the
   snapshot reviewed and accepted.
4. **M4 Cross-registration checks.** R5; X3-X5, X7, X11-X14 and F6 green; S5's measurements recorded.
5. **M5 Code fix.** R7; X9, X10 green.
6. **M6 Docs and release.** R9, including the `coverage.yml` groups. Full `MintPlayer.SourceGenerators.Tests` run.
   Open the PR with `Fixes #225` and the D12 hand-tag instruction in the description.

## Acceptance criteria

- M1-M12, F1-F8, X1-X14 and O1-O3 green, and the full `MintPlayer.SourceGenerators.Tests` suite green.
- S3: M11's output compiles against Abstractions 2.1.0 and 11.0.0.
- Built against the local generator, a scratch project (not committed) moves `SparkMessagingExtensions.cs:22-24`
  and one hosted service to `[Register]`, and resolves the same instances as the hand-written code.
- README, CHANGELOG and `coverage.yml` carry R9.
- After the merge: `MintPlayer.SourceGenerators` 14.1.0 and `MintPlayer.SourceGenerators.Attributes` 14.1.0 are
  published, and their tags sit on the merge commit (D12).
