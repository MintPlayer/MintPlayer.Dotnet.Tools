# PRD: `[Inject]` base-constructor ranking (#222), null guards (#221), CLI option names (#220)

> Issues: [#222](https://github.com/MintPlayer/MintPlayer.Dotnet.Tools/issues/222) ·
> [#221](https://github.com/MintPlayer/MintPlayer.Dotnet.Tools/issues/221) ·
> [#220](https://github.com/MintPlayer/MintPlayer.Dotnet.Tools/issues/220) · Branch `fix/222-inject-obsolete-base-ctor` ·
> One pull request. Target: **MintPlayer.SourceGenerators 14.0.0** (manual tag), **MintPlayer.CliGenerator 13.1.2**
> (engine). Investigated 2026-12-07 (three read-only investigations plus two Roslyn probes, every claim checked against
> the code). Decisions locked in a design grill the same day (see "Decisions").

## Overview

Three generator issues, one pull request:

1. **#222.** When `[Inject]` forwards a base constructor, it takes the longest non-private one, even when that one is
   `[Obsolete]`. For `AuthenticationHandler<TOptions>`, the longest constructor takes an `ISystemClock` and is obsolete,
   so the generated constructor raises CS0618. The fix ranks constructors and never removes a callable one. The ranking
   also honours `[ActivatorUtilitiesConstructor]`. Constructors the derived class cannot call (`internal` in another
   assembly) are dropped, which fixes a CS0122 found along the way.
2. **#221.** The generated constructor throws `ArgumentNullException` for a null dependency **whenever the `[Inject]` or
   `[Options]` member is a non-nullable reference type** (`NotAnnotated`). The member's nullable annotation is the whole
   specification: there is no new attribute property, and it is always on.
3. **#220.** CliGenerator strips the dashes from the option name (`new Option<string>("entity", ["--entity"])`).
   System.CommandLine 2.0 matches an option's name as a token too, so a positional value `entity` is parsed as
   `--entity`. Keep the dashes.

Triage of the other open issues:

- **#176 needs no code.** It was fixed in 12.2.0 (#195). CONFIG005 is reported at `InjectSourceGenerator.cs:688`,
  OPTIONS004 at `:345`, OPTIONS002 was removed, and the 12.2.0 entry of `SourceGenerators/CHANGELOG.md` records all
  three. Closed with a pointer to 12.2.0.
- **#152** is an MSB3243 support question on Attributes 10.17.0 that could not be reproduced. Not in scope.

## Findings

### #222: base-constructor selection

`GetBaseParameters` (`SourceGenerators/SourceGenerators/MintPlayer.SourceGenerators/Generators/InjectSourceGenerator.cs:486-529`):

```csharp
var constructor = baseType.InstanceConstructors
    .Where(c => c.DeclaredAccessibility != Accessibility.Private && c.Parameters.Length > 0)
    .Where(c => !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, baseType)))
    .OrderByDescending(c => c.Parameters.Length)
    .FirstOrDefault();
// constructor found → its parameters; otherwise:
return generatesConstructor ? GetBaseParameters(baseType.BaseType, depth + 1, ct) : [];
```

- **F1: `[Obsolete]` is ignored (confirmed).** Microsoft.AspNetCore.App.Ref 11.0.0 still ships both
  `AuthenticationHandler(IOptionsMonitor<T>, ILoggerFactory, UrlEncoder, ISystemClock)` and
  `AuthenticationHandler(IOptionsMonitor<T>, ILoggerFactory, UrlEncoder)` (checked in
  `packs/Microsoft.AspNetCore.App.Ref/11.0.0/ref/net11.0/Microsoft.AspNetCore.Authentication.xml`). The 4-parameter
  one wins. Nothing in `InjectSourceGenerator.Producer.cs` suppresses CS0618/CS0619.
- **F2: the issue's two details are right.**
  - Today a parameterless constructor is filtered out, so `constructor` is null and the fallback runs. If a
    parameterless *winner* takes the same fallback, the behaviour is identical for every base without obsolete or
    marked constructors.
  - The fallback must stay conditional on `generatesConstructor`: recurse for a source base that will get a forwarding
    constructor, `[]` for anything else.
- **F3: a source base with an explicit `public Middle() {}` is safe.** One investigation claimed the recursion then
  targets a constructor that does not exist. Checked against `Discover` (`InjectSourceGenerator.cs:160-169`): an unmarked
  partial class whose base has dependencies gets a forwarding constructor next to its hand-written `Middle()`. It is
  suppressed only when a hand-written constructor has the same signature (`HasMatchingConstructor`, l.168), and in that
  case `GetBaseParameters` picks that hand-written constructor by length. Pinned by a regression test (T6), not RED.
- **F4: accessibility is not checked (confirmed by spike S3, narrower than expected).** The filter excludes only
  `private`. A `private protected` constructor of a base in a referenced assembly wins when it is the longest, and
  `base(...)` then fails with CS0122. A plain `internal` one does **not** reach the generator: Roslyn does not import
  `internal` members from metadata unless the assembly grants `InternalsVisibleTo`, and then the constructor is
  callable. The fix still checks both, so the rule holds whatever the import options. `IAssemblySymbol.GivesAccessTo`
  and `Compilation.IsSymbolAccessibleWithin` both exist in Roslyn 4.0.0 (checked in the package's XML docs), the
  oldest Roslyn the package targets.
- **F5: ties.** `OrderByDescending` is stable, so between two equally ranked constructors the declaration order
  (metadata-table order for a compiled base) decides. That is deterministic, and it stays.
- **F6: the harness.** A compiled base is a fixture class in `MintPlayer.SourceGenerators.Tests` passed as
  `referenceTypes: [typeof(X)]` (`InjectBaseMergeTests.cs:22`, fixtures in `InjectBaseMergeFixtures.cs`). `GeneratorResult`
  (`TestHarness/Results.cs:62`) exposes `Errors` only, so a "no CS0618" assertion reads
  `run.UpdatedCompilation.GetDiagnostics()`. The tests project has no ASP.NET Core `FrameworkReference`, so the
  `AuthenticationHandler` shape is modelled with fixture types. It does reference
  Microsoft.Extensions.DependencyInjection.Abstractions 11.0.0, so fixtures can use `[ActivatorUtilitiesConstructor]`.
  A derived class that is itself `[Obsolete]` hides CS0618, so the test classes must not be.

### #221: the constructor body and the nullable annotation

`WriteConstructor` (`InjectSourceGenerator.Producer.cs:36-78`) writes `: base(...)` (or `: this()` for a struct), then
`[Inject]`/`[Options]` assignments, `[Config]` and `[ConnectionString]` assignments, and the `[PostConstruct]` call.
Nothing checks for null. Parameters merge one per service type in `ComputeParameters` (`InjectSourceGenerator.cs:438`):
"required wins" (`IsOptional &= candidate.IsOptional`, l.447). A member is optional (`= default`) when `IsNullable`
(l.367-369): `Annotated`, or `Nullable<T>`.

**Probe 1: what the generator sees** (Roslyn 4.14, project-wide `NullableContextOptions.Disable`):

| Declaration | Context | Annotation | Compiler |
|---|---|---|---|
| `IDep plain;` | disabled | `None` | — |
| `IDep? questionMark;` | disabled | `Annotated` | CS8632 warning |
| `IDep plain;` | `#nullable enable annotations` | `NotAnnotated` | — |
| `IDep? questionMark;` | `#nullable enable annotations` | `Annotated` | — |

So a nullable-unaware project can already mark a dependency optional with `?`, which only warns (CS8632). The clean
routes are `#nullable enable annotations` around the member or `<Nullable>annotations</Nullable>` in the csproj.

**Probe 2: language versions** (errors only):

| C# | `#nullable enable` | `if (dep is null) throw …` |
|---|---|---|
| 6 | CS8059 | CS8059 |
| 7.0 | CS8107 | ok |
| 7.3 | CS8370 | ok |
| 8.0 | ok | ok |

Every generated file already starts with `#nullable enable` (`Tools/Producer.cs:73`, `:96-98`; the Inject producer
does not override it), so the output already needs C# 8. The guard needs C# 7.0 and narrows nothing. Pre-existing and
out of scope: a .NET Framework or netstandard project on its default C# 7.3 cannot compile any generated output without
`<LangVersion>` 8 or higher. The README says so.

### #220: CliGenerator option names

`GetOptionName` (`SourceGenerators/Cli/MintPlayer.CliGenerator/Generators/CliCommandSourceGenerator.Producer.cs:359`)
returns the first `--x` alias with `TrimStart('-')`. Its only caller is l.224, and l.228 emits
`new Option<T>(name, aliases[])`. Nothing else uses the name: `GetValue` uses the generated variable. Every consumer pins
System.CommandLine 2.0.15. No test asserts the old name, and the `CliCommandTree` snapshot has no options (its
`BuildCommand` has no parent, so it is dropped from the tree). No test parsed with the generated tree at run time.

Spike S5 confirmed the diagnosis, and found a second symptom. `add entity Invoice` fails with "Required argument
missing for command: 'add'." (twice), and help lists the options by their dash-less names, so the flags to type are
not shown at all:

```
Options:
  entity <entity>  The entity
  v
```

### Release mechanics

Every csproj carries `0.0.0-PLACEHOLDER`; versions come from per-package tags (`MintPlayer.SourceGenerators/v13.1.2`,
`MintPlayer.CliGenerator/v13.1.1`). The engine (MintPlayer.Spark `docs/coverage_package_versioning_PRD.md`) picks
**minor when the public API hash changed, otherwise patch** (D8, "a breaking change is also a minor"). `netstandard`
packages are **free**: the owner raises the major by pushing a tag (D7). A tag on HEAD is read as a fixed version when the
release workflow runs, and "a manual tag on a commit no workflow runs on is never published" (l.154). This PR changes no
public API, so without a tag the engine would ship `MintPlayer.SourceGenerators` 13.1.3. The Attributes package does not
change and is not released.

## Decisions (design grill 2026-12-07)

| # | Decision |
|---|---|
| D1 | **Base-constructor choice.** First drop a record's copy constructor and every constructor the derived class cannot call (D2). Then order by: (1) `[Obsolete(..., error: true)]` last; (2) `[ActivatorUtilitiesConstructor]` first; (3) warning-`[Obsolete]` last; (4) longest first; a tie keeps declaration order (F5). Without marked constructors this is #222's design: current → obsolete → obsolete-error, longest within each rank. A callable constructor is never removed, only lowered. |
| D2 | **Accessible** = `public`, `protected`, `protected internal`, or `internal`/`private protected` in an assembly that `GivesAccessTo` the compilation's assembly. Every type that calls a base constructor is in source, so the compilation's assembly is the right "within". When only inaccessible constructors exist, the error moves (CS7036/CS0122) and no diagnostic is added. |
| D3 | **`[ActivatorUtilitiesConstructor]`** is recognised by name (`Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructorAttribute`); no package reference needed. Several marked constructors: the ordering decides among them. The rationale for ranking it above warning-obsolete: a CS0618 warning is cheaper than a run-time "unable to resolve" from forwarding an unmarked constructor whose extra services DI doesn't have. Error-obsolete still never wins while anything else exists. The generated constructor itself is **not** marked: a user's marked hand-written constructor plus a marked generated one would make `ActivatorUtilities` throw. |
| D4 | Parameterless constructors stay in the ranking. A parameterless winner takes today's fallback: recurse when the base gets a generated constructor, otherwise forward nothing (`base()`). |
| D5 | Obsolete is read from the `System.ObsoleteAttribute` symbol: error when its second constructor argument is `true`. A `DiagnosticId` changes the reported id, not the rank. When only obsolete constructors remain, one is forwarded and its warning or error shows, as in hand-written code: no `#pragma`, no `[Obsolete]` on the generated constructor. |
| D6 | **Null guards follow the member's nullable annotation only.** No attribute property, no switch, always on. A parameter is guarded when at least one `[Inject]` or `[Options]` member assigned from it has a reference type (`IsReferenceType`) annotated `NotAnnotated`. Not guarded: `Annotated` (`IDep?`, already optional), `None` (nullable-oblivious code), value types and `Nullable<T>`, unconstrained `T` and `T : notnull` (not `IsReferenceType`; `Repo<string?>` may legally receive null). `T : class` is guarded. |
| D7 | Not guarded either: the `IConfiguration` parameter the generator adds for `[Config]`/`[ConnectionString]` (no member stands behind it; a null still fails at the first `GetSection` as today), and parameters only forwarded to `base(...)` (the base owns them; a source base with `[Inject]` guards in its own generated constructor). |
| D8 | **Guard form:** the first statements of the body, one per guarded parameter, in parameter order: `if (dep is null) throw new global::System.ArgumentNullException(nameof(dep));`. Nothing is assigned and `[PostConstruct]` does not run when a guard throws. One form for every target (C# 7.0+, probe 2), no compilation capability check. |
| D9 | CliGenerator: the option's name is its first `--` alias **verbatim**, otherwise its first alias verbatim, otherwise `--` plus the kebab-case property name (a bare name has the same bug). The aliases passed alongside are the **other** aliases: the name is not repeated, as in System.CommandLine 2.0's own `new Option<T>("--name", "-n")`. |
| D10 | **Release.** `MintPlayer.SourceGenerators` **14.0.0**: a null passed for a non-nullable member now throws at run time, with no compile-time signal (unit tests passing `null!`); #222 changes the generated signature over bases with a longer obsolete constructor. The owner pushes `MintPlayer.SourceGenerators/v14.0.0` on the merge commit before the release workflow's versioning step, or pushes it and re-runs `dotnet-build-master` on that commit; otherwise the engine silently ships 13.1.3. `MintPlayer.CliGenerator`: whatever the engine computes (expected 13.1.2, patch). |

## Goals

- G1: A class deriving from `AuthenticationHandler<TOptions>` with `[Inject]` members compiles without CS0618, and its
  constructor takes no `ISystemClock`.
- G2: The generator never forwards a base constructor the derived class cannot call (CS0122) while an accessible one
  exists, never leaves a base with constructors uncalled (CS7036), and prefers the constructor a library marked for DI.
- G3: A generated constructor rejects null for every dependency its members declare non-nullable, so the hand-written
  null-checking constructors of the #221 examples can become `[Inject]` members.
- G4: `tool add entity Invoice` parses `entity` as the positional value.

## Non-goals

- A diagnostic for equally ranked base constructors (F5), or for a base with only inaccessible constructors (D2).
- `[Experimental]` in the ranking.
- `ArgumentException.ThrowIfNullOrEmpty` for strings (the issue's second example): emptiness is a value rule, not a
  nullability rule.
- An opt-out from the guards other than the annotation itself (`IDep?`).
- Making generated output compile under C# 7.3 (probe 2: pre-existing).

## Requirements

**R1: Ranking (#222, D1/D3-D5).** Rewrite the selection in `GetBaseParameters`. Keep parameterless constructors, filter
per R2 and the copy constructor, order by the four D1 keys, and return the winner's parameters only when it has any;
otherwise the D4 fallback. Use the existing attribute helper (`IsAttribute`) rather than display-string compares.

**R2: Accessibility (D2).** Pass the compilation's assembly (`type.ContainingAssembly` of the type being generated) from
`ComputeParameters` into `GetBaseParameters` and drop inaccessible constructors before ranking.

**R3: Guard computation (#221, D6/D7).** In `ComputeParameters`, mark a parameter `Guarded` when a member assigned from it
qualifies (D6), OR-ed across merged members. The model gets `InjectField.ThrowIfNull` (a `bool`; no Roslyn types, so
the pipeline guard and generated equality need nothing new). Forwarded-only parameters and the `IConfiguration`
parameter are never marked.

**R4: Emission (#221, D8).** `WriteConstructor` writes the guards before the first assignment.

**R5: Existing tests and snapshots.** `ProducerSnapshotTests.InjectConstructors.verified.txt` and any snapshot with a
non-nullable `[Inject]` member gain guards: review and accept. Any existing test that constructs a generated type with
null arguments is updated to pass instances (or the member becomes `?` where null is the point of the test).

**R6: Option names (#220, D9).** `GetOptionName` returns the alias untouched; the alias array excludes the name.

**R7: Docs and release (D10).**
- `SourceGenerators/CHANGELOG.md`, new top entry `## 14.0.0` naming `MintPlayer.SourceGenerators`, with:
  - `### Breaking changes`:
    - Null guards. A member's annotation now has a run-time meaning: `IDep` throws on null, `IDep?` stays optional.
      Migration: annotate the members that may be null with `?`, and pass instances in tests instead of `null!`.
    - Signature change over bases with a longer obsolete constructor: the obsolete-only parameters (e.g. `ISystemClock`)
      disappear, and hand-written `new X(...)` calls lose that argument. DI is unaffected.
  - `### Fixed`: #222, and the CS0122 from F4.
  - `### Added`: `[ActivatorUtilitiesConstructor]` is honoured.
- A `MintPlayer.CliGenerator` bullet under `### Changed`: dashes kept in option names, error text names
  `'--entity'`, and a name lookup `GetValue("entity")` must become `"--entity"`.
- The `[Inject]` section of the package README covers:
  - the null rule (D6/D7) and its form (D8);
  - how a nullable-unaware project marks an optional dependency (`?`, or `#nullable enable annotations` /
    `<Nullable>annotations</Nullable>`), and that oblivious members get no guard;
  - the base-constructor rule (D1);
  - the C# 8 requirement (probe 2).

## Spikes (each a RED test that stays as a test case)

| # | Question | How | Outcome on master (M1: 22 of 37 tests red, every one for the stated reason) |
|---|---|---|---|
| S1 | Confirm #222 | T1-T4, T7, T10 | **Confirmed.** The obsolete longest constructor is forwarded (CS0618); an error-obsolete one gives CS0619 (T3); an obsolete one beats a current parameterless one (T4). T2 green: an only-obsolete base was already forwarded. |
| S2 | Do the source-chain regressions hold? | T5, T6 (F2, F3) | **Green**, as predicted, and they stay green. |
| S3 | Confirm F4 | T8, T9 | **Confirmed for `private protected`** (CS0122). `internal` and `protected internal` green: `internal` is not imported from metadata (F4). T9 green. |
| S4 | Does the guard compile everywhere the output already does? | probes 1 and 2 | **Done before M1:** yes (C# 7.0+; the output already needs 8.0). |
| S5 | Is #220's diagnosis right? | the issue's `AddCommand`, parsed with System.CommandLine 2.0.15 | **Confirmed**, plus the help symptom (see #220 findings). Settled D9: the name is not repeated as an alias. |

The marker tests: T11 and T12 red; T13 and T14 green (the longest constructor already won there); T15 green, a pin.
The null-guard tests: every guarded case red (no guard emitted); the unguarded cases (N2, N3, N6 without `class`, N7)
green, pins.

## Test cases

`run.Errors.Should().BeEmpty(run.ErrorText)` everywhere. For run-time behaviour: `run.Emit()`, create the instance,
check the members.

### `Generators/InjectBaseConstructorRankingTests.cs` (fixtures next to `InjectBaseMergeFixtures.cs`)

| ID | Scenario | Expected |
|---|---|---|
| T1 | Compiled base `[Obsolete] (A, B, C)` + `(A, B)`; derived `[Inject] D` | `(D d, A a, B b) : base(a, b)`; no obsolete diagnostic at all |
| T2 | Compiled base whose only parameterized ctor is `[Obsolete]` | forwarded; CS0618 present, no errors |
| T3 | `[Obsolete] (A)` + `[Obsolete(error: true)] (A, B)` | `: base(a)`; no CS0619 |
| T4 | `[Obsolete] (A, B)` + current `()` | `(D d)`, no base call; no CS0618 |
| T5 | Unmarked partial chain over a source base without explicit ctors, grandparent with `[Inject]` deps | grandparent's parameters still forwarded (regression) |
| T6 | As T5, but the middle class declares `public Middle() {}` (F3) | still forwarded; compiles |
| T7 | Unmarked partial derived from T1's base, with and without a hand-written `(A, B)` ctor | a generated `(A, B)` forwarding ctor; none when the hand-written one exists |
| T8 | Compiled base `internal (A, B)` + `public (A)`; also `private protected (A, B)`; also `protected internal (A, B)` | `: base(a)`, `: base(a)`, `: base(a, b)` (only `private protected` was red: F4) |
| T9 | Source base in the same compilation with `internal (A, B)` + `public (A)` | `: base(a, b)` |
| T10 | Generic compiled base shaped like `AuthenticationHandler<TOptions>` (`IOpt<T>, ILf, IEnc` current; `+ IClock` obsolete); derived `: Handler<MyOptions>` with `[Inject] ISession` | `(ISession session, IOpt<MyOptions> options, ILf lf, IEnc enc) : base(options, lf, enc)`; no CS0618; run-time member check |
| T11 | `[ActivatorUtilitiesConstructor] (A)` + `(A, B)` | `: base(a)` |
| T12 | `[ActivatorUtilitiesConstructor][Obsolete] (A)` + current `(A, B)` | `: base(a)`; CS0618 present (D3) |
| T13 | `[ActivatorUtilitiesConstructor][Obsolete(error: true)] (A)` + current `(A, B)` | `: base(a, b)`; no CS0619 |
| T14 | Two marked: `(A)` and `(A, B)` | `: base(a, b)` |
| T15 | Derived class with a hand-written `[ActivatorUtilitiesConstructor]` ctor and `[Inject]` members | the generated ctor carries no `[ActivatorUtilitiesConstructor]`; `ActivatorUtilities.CreateInstance` picks the marked one |

### `Generators/InjectNullGuardTests.cs`

| ID | Scenario | Expected |
|---|---|---|
| N1 | `[Inject] IDep dep` under `#nullable enable` | guard is the first statement; null → `ArgumentNullException` with `ParamName == "dep"`; non-null → assigned |
| N2 | `[Inject] IDep? dep` | optional, no guard; null accepted |
| N3 | `[Inject] IDep dep` under `#nullable disable` (oblivious) | no guard; null accepted |
| N4 | `[Inject] IDep dep` under `#nullable enable annotations` | guarded |
| N5 | Two members of one type, one `IDep`, one `IDep?` | one parameter, required, one guard |
| N6 | `partial class Repo<T>` with `[Inject] T dep`: unconstrained, `where T : notnull`, `where T : class` | guard only for `T : class`; all compile |
| N7 | `[Inject] int`, `[Inject] int?`, `[Inject] SomeStruct` | no guards |
| N8 | Guard plus `[PostConstruct]` and `[Config]` | null throws before any assignment and before `PostConstruct`; the `IConfiguration` parameter has no guard |
| N9 | `[Options] IOptions<Settings> options` | guarded |
| N10 | In-source base with `[Inject] IDep dep`; derived adds `[Inject] IOther other` | derived guards only `other`; null for `dep` still throws (from the base) |
| N11 | `[Inject] IDep dep` in a `struct`, a `record` and a `record struct` | compiles; guard present (type kinds, #193) |

### `Generators/CliCommandFeatureTests.cs` (plus a run-time parse test)

| ID | Scenario | Expected |
|---|---|---|
| C1 | `[CliOption("--entity")]` | emitted `new Option<string>("--entity", ...)` per S5 |
| C2 | Issue's `AddCommand`, parse `add entity Invoice` | `Item == "entity"`, `Name == "Invoice"`, no parse errors (RED today) |
| C3 | `add foo Invoice --entity X` | `Entity == "X"` |
| C4 | Help output | `--entity` listed once |
| C5 | Option with only `-v` | name `-v` |

Run during development: `dotnet test SourceGenerators/MintPlayer.SourceGenerators.Tests --filter "FullyQualifiedName~InjectBaseConstructorRankingTests|FullyQualifiedName~InjectNullGuardTests|FullyQualifiedName~CliCommand"`.
Run the full suite once, at the end.

## Milestones (red → green, one PR)

1. **M1 Spikes.** S1-S3 and S5 written as the RED tests above (T1-T15, N1-N11, C2). Commit. Adjust D9 to S5's outcome.
2. **M2 #222.** R1 + R2. T1-T15 green.
3. **M3 #221.** R3-R5. N1-N11 green; snapshots reviewed and accepted.
4. **M4 #220.** R6. C1-C5 green.
5. **M5 Docs.** R7. Full `MintPlayer.SourceGenerators.Tests` run. Open the PR with `Fixes #220`, `Fixes #221`,
   `Fixes #222`, and the D10 tag instruction in the description.

## Acceptance criteria

- T1-T15, N1-N11 and C1-C5 green, and the full `MintPlayer.SourceGenerators.Tests` suite green.
- A scratch project (not committed) with `FrameworkReference Microsoft.AspNetCore.App`, a
  `partial class ApiTokenAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>` with one
  `[Inject]` member, built against the local generator, has no CS0618 and a constructor without `ISystemClock`. This
  is the change that lets MintPlayer.Spark drop its hand-written handler constructors (MintPlayer/MintPlayer.Spark#776).
- CHANGELOG and README carry R7.
