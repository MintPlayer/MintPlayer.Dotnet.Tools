# PRD: `[Inject]` base-constructor ranking (#222), opt-in null guards (#221), CLI option names (#220)

> Issues: [#222](https://github.com/MintPlayer/MintPlayer.Dotnet.Tools/issues/222) ·
> [#221](https://github.com/MintPlayer/MintPlayer.Dotnet.Tools/issues/221) ·
> [#220](https://github.com/MintPlayer/MintPlayer.Dotnet.Tools/issues/220) · Branch `fix/222-inject-obsolete-base-ctor` ·
> One pull request. Investigated 2026-12-07 (three read-only investigations, findings checked against the code;
> see "Findings"). Decisions marked **proposed** still need the owner's confirmation (see "Open decisions").

## Overview

Three generator issues, one pull request:

1. **#222.** When `[Inject]` forwards a base constructor, it takes the longest non-private one, even when that one is
   `[Obsolete]`. For `AuthenticationHandler<TOptions>`, the longest constructor takes an `ISystemClock` and is obsolete,
   so the generated constructor raises CS0618. The fix ranks the constructors (current, then obsolete-warning, then
   obsolete-error, longest first within each rank) and never removes one. The same selection also accepts constructors
   the derived class cannot call (`internal` in another assembly), which this PR fixes too.
2. **#221.** `[Inject(ThrowIfNull = true)]` makes the generated constructor throw `ArgumentNullException` for a null
   dependency, like a hand-written `?? throw new ArgumentNullException(nameof(x))`.
3. **#220.** CliGenerator strips the dashes from the option name (`new Option<string>("entity", ["--entity"])`).
   System.CommandLine 2.0 matches an option's name as a token too, so a positional value `entity` is parsed as
   `--entity`. Keep the dashes.

Triage of the other open issues:

- **#176 needs no code.** It was fixed in 13.0.0. CONFIG005 is reported at `InjectSourceGenerator.cs:688`, OPTIONS004 at
  `:345`, OPTIONS002 was removed, and `SourceGenerators/CHANGELOG.md` records all three (13.0.0, lines 113-116 and 200).
  Close the issue with a pointer to 13.0.0.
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
- **F2: the issue's proposed code is right, including its two details.**
  - Today a parameterless constructor is filtered out, so `constructor` is null and the fallback runs. If a
    parameterless *winner* takes the same fallback, the behaviour is identical for every base that has no obsolete
    constructor.
  - The fallback must stay conditional on `generatesConstructor`: recurse for a source base that will get a forwarding
    constructor, `[]` for anything else.
- **F3: a source base with an explicit `public Middle() {}` is safe.** One investigation claimed the recursion then
  targets a constructor that does not exist. Checked against `Discover` (`InjectSourceGenerator.cs:160-169`): an unmarked
  partial class whose base has dependencies gets a forwarding constructor next to its hand-written `Middle()`. It is
  suppressed only when a hand-written constructor has the same signature (`HasMatchingConstructor`, l.168), and in that
  case `GetBaseParameters` picks that hand-written constructor by length. Pinned by a regression test (T6), not RED.
- **F4: accessibility is not checked (new; to confirm by spike S3).** The filter excludes only `private`. An `internal`
  or `private protected` constructor of a base in a referenced assembly wins when it is the longest, and `base(...)`
  then fails with CS0122. Nothing in the Inject generator calls `IsSymbolAccessibleWithin` or `GivesAccessTo`. Both
  APIs exist in Roslyn 4.0.0 (checked in the package's XML docs), the oldest Roslyn the package targets.
- **F5: ties.** `OrderByDescending` is stable, so between two equally long constructors the declaration order
  (metadata-table order for a compiled base) decides. That is deterministic, and it stays.
- **F6: the harness.** A compiled base is a fixture class in `MintPlayer.SourceGenerators.Tests` passed as
  `referenceTypes: [typeof(X)]` (`InjectBaseMergeTests.cs:22`, fixtures in `InjectBaseMergeFixtures.cs`). `GeneratorResult`
  (`TestHarness/Results.cs:62`) exposes `Errors` only, so a "no CS0618" assertion reads
  `run.UpdatedCompilation.GetDiagnostics()`. The tests project has no ASP.NET Core `FrameworkReference`, so the
  `AuthenticationHandler` shape is modelled with fixture types. A derived class that is itself `[Obsolete]` hides
  CS0618, so the test classes must not be.

### #221: the constructor body today

`WriteConstructor` (`InjectSourceGenerator.Producer.cs:36-78`) writes `: base(...)` (or `: this()` for a struct), then
`[Inject]`/`[Options]` assignments, `[Config]` and `[ConnectionString]` assignments, and the `[PostConstruct]` call.
Nothing checks for null. `InjectAttribute` has no properties. Parameters are merged one per service type in
`ComputeParameters` (`InjectSourceGenerator.cs:438`), where "required wins" (`IsOptional &= candidate.IsOptional`, l.447).
No package uses `CompilerVisibleProperty`, so an MSBuild switch would need new plumbing (package props, `AnalyzerInfo`,
`Settings`, the harness stub). Every generated file is `#nullable enable`.

### #220: CliGenerator option names

`GetOptionName` (`SourceGenerators/Cli/MintPlayer.CliGenerator/Generators/CliCommandSourceGenerator.Producer.cs:359`)
returns the first `--x` alias with `TrimStart('-')`. Its only caller is l.224, and l.228 emits
`new Option<T>(name, aliases[])`. Nothing else uses the name: `GetValue` uses the generated variable. Every consumer pins
System.CommandLine 2.0.15. That 2.0 matches an option's name as a token is **unverified** in this repo (spike S5). No
test asserts the old name, and the `CliCommandTree` snapshot has no options. No test parses with the generated tree at
run time yet.

## Decisions

| # | Decision | Status |
|---|---|---|
| D1 | Base-constructor choice: drop the constructors the derived class cannot call (F4) and a record's copy constructor; rank the rest **current → `[Obsolete]` → `[Obsolete(error: true)]`**; the longest wins within a rank; a tie keeps declaration order (F5). `[Obsolete]` lowers a constructor's priority and never removes it. | proposed (#222's design + F4) |
| D2 | Parameterless constructors stay in the ranking. A parameterless winner takes today's fallback: recurse when the base gets a generated constructor, otherwise forward nothing (`base()`). | proposed (#222) |
| D3 | Obsolete is read from the `System.ObsoleteAttribute` symbol: error when its second constructor argument is `true`. A `DiagnosticId` changes the reported id, not the rank. | proposed |
| D4 | When only obsolete constructors remain, the generator forwards one and the warning (or error) shows, as in hand-written code. No `#pragma` suppression, no `[Obsolete]` on the generated constructor. | proposed (#222) |
| D5 | Accessible = `public`, `protected`, `protected internal`, or `internal`/`private protected` in an assembly that `GivesAccessTo` the compilation's assembly. Every type that calls a base constructor is in source, so the compilation's assembly is the right "within". | proposed (F4) |
| D6 | `[Inject(ThrowIfNull = true)]`, per member, default `false`. Nothing changes for existing code, and the snapshots stay put. | **open: Q1, Q2** |
| D7 | Guard emitted as the first statements of the body, one per guarded parameter in parameter order: `if (x is null) throw new global::System.ArgumentNullException(nameof(x));`. One form for every target framework and C# 7+, with no compilation capability check (`ArgumentNullException.ThrowIfNull` needs .NET 6). | proposed |
| D8 | A parameter is guarded when any member assigned from it has `ThrowIfNull`, the parameter is required (not `= default`), and its type can be null (not a value type, `Nullable<T>`, or a type parameter constrained to `struct`). Parameters only forwarded to `base(...)` are not guarded: the base owns them. | proposed |
| D9 | `ThrowIfNull` on a member that can never be guarded (value type, nullable-annotated `IDep?`) reports **INJECT009** (warning, "has no effect"). | proposed |
| D10 | CliGenerator: the option's name is its first `--` alias **verbatim**, otherwise its first alias verbatim. The alias list passed alongside is settled by S5 (with or without the name). | proposed (#220) |
| D11 | `[ActivatorUtilitiesConstructor]` is not honoured: it names the constructor for activation, not for `: base(...)`, MS.DI's `CallSiteFactory` ignores it, and no failing case needs it. | proposed |

## Goals

- G1: A class deriving from `AuthenticationHandler<TOptions>` with `[Inject]` members compiles without CS0618, and its
  constructor takes no `ISystemClock`.
- G2: The generator never forwards a base constructor the derived class cannot call (CS0122) while an accessible one
  exists, and never leaves a base with constructors uncalled (CS7036).
- G3: `[Inject(ThrowIfNull = true)]` replaces the hand-written null-checking constructors of the #221 examples.
- G4: `tool add entity Invoice` parses `entity` as the positional value.

## Non-goals

- A diagnostic for equally long base constructors (F5): no failing case.
- `[ActivatorUtilitiesConstructor]` (D11), `[Experimental]` ranking.
- `ArgumentException.ThrowIfNullOrEmpty` for strings (the issue's second example): an injected `string` is unusual, and
  emptiness is a value rule, not a null rule.
- Guards on `[Options]`, `[Config]` and `[ConnectionString]` members. `[Config]` already throws
  `InvalidOperationException` for a missing value.
- A project-wide default for `ThrowIfNull`, unless Q1 decides otherwise.

## Requirements

**R1: Ranking (#222).** Rewrite the selection in `GetBaseParameters` per D1-D3. Keep parameterless constructors, order
by `ObsoleteRank` then by length descending, and return the winner's parameters only when it has any. Use the existing
attribute helper (`IsAttribute`) rather than a display-string compare.

**R2: Accessibility (F4).** Thread the compilation's assembly (`type.ContainingAssembly` of the type being generated)
from `ComputeParameters` into `GetBaseParameters`, and drop inaccessible constructors before ranking (D5).

**R3: `ThrowIfNull` (#221).** Add `public bool ThrowIfNull { get; set; }` to `InjectAttribute`, with XML docs (it
throws on null, has no effect on value types and nullable members, and forwarded-only parameters are not checked).
Read the named argument where `[Inject]` is collected (`InjectSourceGenerator.cs:294`). Carry it on the merged
`Parameter` (OR across members) and decide D8 in the transform stage. The model gets
`InjectField.ThrowIfNull` (a `bool`; no Roslyn types, so the pipeline guard and equality need nothing new).

**R4: Emission (#221).** `WriteConstructor` writes the guards (D7) before the first assignment, so a null never reaches
a member or `[PostConstruct]`.

**R5: INJECT009 (#221).** Descriptor in `InjectSourceGenerator.Rules.cs`, an entry in `AnalyzerReleases.Unshipped.md`,
and an emit site in member collection (D9).

**R6: Option names (#220).** `GetOptionName` returns the alias untouched. Set the alias list per S5.

**R7: Docs and release.** `SourceGenerators/CHANGELOG.md` gets a new top entry (expected `13.2.0`: new public API
`InjectAttribute.ThrowIfNull` and INJECT009). Every csproj carries `0.0.0-PLACEHOLDER`, because versions come from the
per-package tags (`MintPlayer.SourceGenerators/v13.1.2`, `MintPlayer.CliGenerator/v13.1.1`), so no csproj changes. The
CliGenerator bullet names its own package, which has its own version line. Behaviour changes to list:

- A base with a longer obsolete constructor is now forwarded through the current one, so the generated signature drops
  the obsolete-only parameters (e.g. `ISystemClock`). Hand-written `new X(...)` calls lose that argument. DI is
  unaffected.
- CLI error messages read `Option '--entity' is required.` instead of `Option 'entity' ...`.

Also update the `[Inject]` section of the package README with `ThrowIfNull` and the base-constructor rule.

## Spikes (each a RED test that stays as a test case)

| # | Question | How | Expect |
|---|---|---|---|
| S1 | Confirm #222 on master | T1/T10 fixture: compiled base with `[Obsolete] (IMa, IMb, IMc)` and `(IMa, IMb)`, derived `[Inject] IMd` | today `(IMd, IMa, IMb, IMc) : base(a, b, c)` plus CS0618 → RED |
| S2 | Do the source-chain regressions hold on master? | T5, T6 (F2, F3) | green today, and they must stay green |
| S3 | Confirm F4, and that `GivesAccessTo` covers the same-assembly case | T8 (compiled base, `internal (IMa, IMb)` + `public (IMa)`), T9 (source base, `internal` ctor) | T8 CS0122 today → RED; T9 green |
| S4 | Does the D7 guard compile warning-free under `#nullable enable` for an interface, an unconstrained `T`, and `T : class`, and with C# 7.3 parse options? | hand-written expected output through the harness | no warnings; settles D7 (fall back to `?? throw` on assignment if not) |
| S5 | Is #220's diagnosis right, and what alias list should go with the name? | emit the issue's `AddCommand`, parse `add entity Invoice` with System.CommandLine 2.0.15; then try the name `"--entity"` with aliases `["--entity"]` and `[]`; check parse, help text and error text | RED today; choose the variant that parses and lists `--entity` once in help |

## Test cases

`run.Errors.Should().BeEmpty(run.ErrorText)` everywhere. Where the behaviour is run-time behaviour, `run.Emit()`,
create the instance, and check the members.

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
| T8 | Compiled base `internal (A, B)` + `public (A)`; also `private protected (A, B)`; also `protected internal (A, B)` | `: base(a)`, `: base(a)`, `: base(a, b)` |
| T9 | Source base in the same compilation with `internal (A, B)` + `public (A)` | `: base(a, b)` |
| T10 | Generic compiled base shaped like `AuthenticationHandler<TOptions>` (`IOpt<T>, ILf, IEnc` current; `+ IClock` obsolete); derived `: Handler<MyOptions>` with `[Inject] ISession` | `(ISession session, IOpt<MyOptions> options, ILf lf, IEnc enc) : base(options, lf, enc)`; no CS0618; run-time member check |

### `Generators/InjectNullGuardTests.cs`

| ID | Scenario | Expected |
|---|---|---|
| N1 | `[Inject(ThrowIfNull = true)] IDep dep` | guard is the first statement; null → `ArgumentNullException` with `ParamName == "dep"`; non-null → assigned |
| N2 | No flag | no guard; `ProducerSnapshotTests.InjectConstructors` unchanged |
| N3 | Two members of one type, one flagged | one guard on the merged parameter |
| N4 | Flag on `IDep?` and on `int` | INJECT009 for each, no guard |
| N5 | Flag on `T dep` in `partial class Repo<T>`; also `where T : class` | guard compiles; null throws at run time |
| N6 | Guard plus `[PostConstruct]` | null throws before `PostConstruct` runs |
| N7 | In-source base with a flagged member; derived adds an unflagged one | derived has no guard for the forwarded parameter; null still throws (from the base) |
| N8 | Flag on a member of a `struct` and of a `record` | compiles; guard present (type kinds, #193) |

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

1. **M1 Spikes.** S1-S5 written as the RED tests above (T1-T10, C2), plus the S4 probe. Commit. Adjust D7/D10 to the
   outcomes before going on.
2. **M2 #222.** R1 + R2. T1-T10 green.
3. **M3 #221.** R3-R5. N1-N8 green.
4. **M4 #220.** R6. C1-C5 green.
5. **M5 Docs.** R7: CHANGELOG, README, `AnalyzerReleases.Unshipped.md`. Full `MintPlayer.SourceGenerators.Tests`
   run. Open the PR with `Fixes #220`, `Fixes #221`, `Fixes #222`.

## Open decisions (owner)

| # | Question | Recommendation |
|---|---|---|
| Q1 | `ThrowIfNull` only per member, or also a project-wide default (MSBuild property or `[assembly: ...]`)? | Per member only. A project default needs `CompilerVisibleProperty` plumbing no package has yet, and turning it on changes every generated constructor. |
| Q2 | Name: `ThrowIfNull`, `ThrowOnNull` or `NullCheck`? | `ThrowIfNull`, after `ArgumentNullException.ThrowIfNull`. |
| Q3 | Release #222's signature change as a minor (`13.2.0`) or a major? | Minor. Only classes over a base with a longer obsolete constructor change, and their old output warned. Unlike #196 (13.0.0), common shapes are untouched. |

## Acceptance criteria

- T1-T10, N1-N8 and C1-C5 green, and the full `MintPlayer.SourceGenerators.Tests` suite green.
- A scratch project (not committed) with `FrameworkReference Microsoft.AspNetCore.App`, a
  `partial class ApiTokenAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>` with one
  `[Inject]` member, built against the local generator, has no CS0618 and a constructor without `ISystemClock`. This
  is the change that lets MintPlayer.Spark drop its hand-written handler constructors (MintPlayer/MintPlayer.Spark#776).
- CHANGELOG lists the behaviour changes from R7.
