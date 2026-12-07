using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using MintPlayer.SourceGenerators.Models;
using MintPlayer.SourceGenerators.Tools;
using System.Collections.Immutable;

namespace MintPlayer.SourceGenerators.Generators;

[Generator(LanguageNames.CSharp)]
public class InjectSourceGenerator : IncrementalGenerator
{
    private const string AttributesNamespace = "MintPlayer.SourceGenerators.Attributes.";
    internal const string InjectAttributeName = AttributesNamespace + "InjectAttribute";
    internal const string PostConstructAttributeName = AttributesNamespace + "PostConstructAttribute";
    internal const string ConfigAttributeName = AttributesNamespace + "ConfigAttribute";
    internal const string ConnectionStringAttributeName = AttributesNamespace + "ConnectionStringAttribute";
    internal const string OptionsAttributeName = AttributesNamespace + "OptionsAttribute";

    private const string IConfigurationType = "global::Microsoft.Extensions.Configuration.IConfiguration";

    // Read off a base class's constructors to choose the one the generated : base(...) calls (#222).
    private const string ObsoleteAttributeName = "System.ObsoleteAttribute";
    private const string ActivatorUtilitiesConstructorAttributeName = "Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructorAttribute";

    /// <summary>The attributes that opt a type in. Any one of them on a member makes the type a target.</summary>
    private static readonly string[] MarkerAttributeNames =
    [
        InjectAttributeName,
        PostConstructAttributeName,
        ConfigAttributeName,
        ConnectionStringAttributeName,
        OptionsAttributeName,
    ];

    /// <summary>Parameter types as written in the constructor: keeps the <c>?</c> of a nullable reference type.</summary>
    private static readonly SymbolDisplayFormat ParameterTypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>The format <see cref="SymbolExtensions.HasMatchingConstructor"/> compares with.</summary>
    private static readonly SymbolDisplayFormat MatchTypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithGenericsOptions(SymbolDisplayGenericsOptions.IncludeTypeParameters);

    // Measure performance of the Analyzer
    // https://www.meziantou.net/measuring-performance-of-roslyn-source-generators.htm
    public override void Initialize(IncrementalGeneratorInitializationContext context, IncrementalValueProvider<Settings> settingsProvider)
    {
        // One provider per marker attribute: ForAttributeWithMetadataName only visits members that carry it, so
        // unrelated code (a [GeneratedRegex] in a record, say) never reaches a transform. Each transform discovers
        // the whole type, but only from the type's first marked member, so a type is discovered once however many
        // members and partial parts carry markers (W4).
        var discovered = context.SyntaxProvider.ForAttribute<Models.ClassWithBaseDependenciesAndInjectFields>(InjectAttributeName, IsMember, DiscoverFromMember).Collect();
        discovered = Concat(discovered, context.SyntaxProvider.ForAttribute<Models.ClassWithBaseDependenciesAndInjectFields>(PostConstructAttributeName, IsMember, DiscoverFromMember));
        discovered = Concat(discovered, context.SyntaxProvider.ForAttribute<Models.ClassWithBaseDependenciesAndInjectFields>(ConfigAttributeName, IsMember, DiscoverFromMember));
        discovered = Concat(discovered, context.SyntaxProvider.ForAttribute<Models.ClassWithBaseDependenciesAndInjectFields>(ConnectionStringAttributeName, IsMember, DiscoverFromMember));
        discovered = Concat(discovered, context.SyntaxProvider.ForAttribute<Models.ClassWithBaseDependenciesAndInjectFields>(OptionsAttributeName, IsMember, DiscoverFromMember));

        // A partial class without markers of its own still gets a constructor that forwards its base class's
        // dependencies. No attribute marks it, so this one provider is syntax-driven.
        discovered = Concat(discovered, context.SyntaxProvider
            .CreateSyntaxProvider(IsPartialDerivedType, DiscoverFromDerivedType)
            .Where(static d => d is not null)
            .Select(static (d, ct) => d!));

        // A member carrying two markers is discovered by two providers; the results are equal, so Distinct
        // leaves one. The models are compared by value, so an edit that changes no model keeps the output cached.
        var models = discovered.Select(static (all, ct) => all
            .Select(d => d.Model)
            .Where(m => m is not null)
            .Select(m => m!)
            .Distinct()
            .ToEquatableArray());

        var diagnostics = discovered.SelectMany(static (all, ct) => all
            .SelectMany(d => d.Diagnostics)
            .Distinct()
            .ToImmutableArray());

        var classesSourceProvider = models
            .Join(settingsProvider)
            .Select(static Producer (providers, ct) => new InjectProducer(providers.Item1, providers.Item2.RootNamespace!));

        context.ProduceCode(classesSourceProvider);
        context.ReportDiagnostics(diagnostics);
    }

    private static IncrementalValueProvider<ImmutableArray<T>> Concat<T>(IncrementalValueProvider<ImmutableArray<T>> left, IncrementalValuesProvider<T> right)
        => left.Combine(right.Collect()).Select(static (pair, ct) => pair.Left.AddRange(pair.Right));

    private static bool IsMember(SyntaxNode node, CancellationToken ct)
        => node is VariableDeclaratorSyntax or FieldDeclarationSyntax or PropertyDeclarationSyntax or MethodDeclarationSyntax;

    private static bool IsPartialDerivedType(SyntaxNode node, CancellationToken ct)
        => node is TypeDeclarationSyntax { BaseList.Types.Count: > 0 } type
            // A struct has no base class to forward to.
            && (node is ClassDeclarationSyntax || (node is RecordDeclarationSyntax record && !record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword)))
            && type.Modifiers.Any(SyntaxKind.PartialKeyword);

    private static Discovered<Models.ClassWithBaseDependenciesAndInjectFields>? DiscoverFromMember(GeneratorAttributeSyntaxContext context, CancellationToken ct)
    {
        if (context.TargetSymbol.ContainingType is not { } type) return null;

        // Only the first marked member (across every partial part) discovers the type.
        var first = type.GetMembers().FirstOrDefault(HasMarker);
        if (!SymbolEqualityComparer.Default.Equals(first, context.TargetSymbol)) return null;

        return Discover(type, ct);
    }

    private static Discovered<Models.ClassWithBaseDependenciesAndInjectFields>? DiscoverFromDerivedType(GeneratorSyntaxContext context, CancellationToken ct)
    {
        if (context.SemanticModel.GetDeclaredSymbol(context.Node, ct) is not INamedTypeSymbol type) return null;

        // A marked type is discovered from its members; this provider is only for the unmarked ones.
        if (type.GetMembers().Any(HasMarker)) return null;

        return Discover(type, ct);
    }

    private static bool HasMarker(ISymbol member)
        => member is IFieldSymbol or IPropertySymbol or IMethodSymbol
            && member.GetAttributes().Any(a => MarkerAttributeNames.Any(name => a.AttributeClass.IsAttribute(name)));

    /// <summary>
    /// The model for <paramref name="type"/>, with its diagnostics. Null when an unmarked type has nothing to forward.
    /// </summary>
    private static Discovered<Models.ClassWithBaseDependenciesAndInjectFields>? Discover(INamedTypeSymbol type, CancellationToken ct)
    {
        var diagnostics = new List<DiagnosticInfo>();
        var pathSpec = type.GetPathSpec(ct);
        var location = type.Locations.FirstOrDefault();

        var unsupportedReason = GetUnsupportedReason(type, pathSpec);
        // CONFIG001 names the type itself, so it is only right when that type is not partial. A file-local type, a
        // partial type in a non-partial parent and an interface get INJECT006, which names the offender and the reason.
        var extensibility = unsupportedReason is null ? Extensibility.Extensible
            : type.TypeKind != TypeKind.Interface && pathSpec?.UnsupportedReason == EPathSpecUnsupportedReason.TargetNotPartial
                ? Extensibility.TargetNotPartial
                : Extensibility.CannotExtend;
        var members = CollectMembers(type, diagnostics, extensibility, ct);

        if (unsupportedReason is not null)
        {
            // An unmarked type never opted in: say nothing. CONFIG001 already named the problem on each config member.
            if (members.HasMarkers && !diagnostics.Any(d => d.RuleId == DiagnosticRules.ConfigNonPartialClass.Id))
                diagnostics.Add(DiagnosticInfo.Create(DiagnosticRules.InjectTypeCannotBeExtended, location, type.Name, unsupportedReason));
            return Result(null, diagnostics, members.HasMarkers);
        }

        if (HasParameterList(type, ct))
        {
            if (members.HasMarkers)
                diagnostics.Add(DiagnosticInfo.Create(DiagnosticRules.InjectTypeHasParameterList, location, type.Name));
            return Result(null, diagnostics, members.HasMarkers);
        }

        var computed = ComputeParameters(type, members, depth: 0, ct);
        var (parameters, baseParameters) = (computed.Parameters, computed.BaseParameters);

        var hasConfigWork = members.ConfigFields.Count > 0 || members.ConnectionStringFields.Count > 0;
        var hasDependencies = parameters.Count > 0 || hasConfigWork;
        var postConstructMethodName = GetPostConstructMethod(members.PostConstructMethods, type.Name, hasDependencies, diagnostics);

        // An unmarked type is only a target when its base class has dependencies to forward.
        if (!members.HasMarkers && baseParameters.Count == 0)
            return null;

        if (parameters.Count == 0 && !hasConfigWork)
            return Result(null, diagnostics, members.HasMarkers);

        // A constructor with the same signature exists already: generating another would be CS0111.
        if (parameters.Count > 0 && type.HasMatchingConstructor(parameters.Select(p => p.MatchType).ToList()))
            return Result(null, diagnostics, members.HasMarkers);

        var model = new Models.ClassWithBaseDependenciesAndInjectFields
        {
            PathSpec = pathSpec,
            ClassName = SymbolExtensions.EscapeIdentifier(type.Name),
            IsGeneric = type.TypeParameters.Length > 0,
            IsValueType = type.IsValueType,
            ConstructorAccessibility = GetConstructorAccessibility(type, parameters),
            Parameters = parameters.Select(p => new Models.InjectField { Type = p.Type, Name = p.Name, IsNullable = p.IsOptional, ThrowIfNull = p.ThrowIfNull }).ToList(),
            BaseConstructorArguments = computed.BaseArguments,
            Assignments = computed.Assignments,
            ConfigFields = members.ConfigFields,
            ConnectionStringFields = members.ConnectionStringFields,
            PostConstructMethodName = postConstructMethodName,
            // The IConfiguration parameter, whichever member or base it was merged from.
            ConfigurationParameterName = hasConfigWork
                ? parameters.FirstOrDefault(p => p.MatchType == IConfigurationType)?.Name
                : null,
        };

        return new Discovered<Models.ClassWithBaseDependenciesAndInjectFields>(model, diagnostics.ToEquatableArray());
    }

    private static Discovered<Models.ClassWithBaseDependenciesAndInjectFields>? Result(Models.ClassWithBaseDependenciesAndInjectFields? model, List<DiagnosticInfo> diagnostics, bool hasMarkers)
        => !hasMarkers && model is null && diagnostics.Count == 0
            ? null
            : new Discovered<Models.ClassWithBaseDependenciesAndInjectFields>(model, diagnostics.ToEquatableArray());

    /// <summary>Why no partial of <paramref name="type"/> can be emitted, as a message fragment; null when one can.</summary>
    private static string? GetUnsupportedReason(INamedTypeSymbol type, PathSpec? pathSpec)
    {
        if (type.TypeKind == TypeKind.Interface)
            return $"'{type.Name}' is an interface, which has no constructor";
        if (pathSpec is null)
            return $"'{type.Name}' cannot be re-declared";

        var name = pathSpec.UnsupportedTypeName ?? type.Name;
        return pathSpec.UnsupportedReason switch
        {
            EPathSpecUnsupportedReason.None => null,
            EPathSpecUnsupportedReason.TargetNotPartial => $"'{name}' is not partial",
            EPathSpecUnsupportedReason.ParentNotPartial => $"its containing type '{name}' is not partial",
            EPathSpecUnsupportedReason.FileLocal => $"'{name}' is file-local, so a generated file cannot extend it",
            _ => $"'{name}' is not a class, record or struct",
        };
    }

    /// <summary>A positional record, or a class or struct with a primary constructor.</summary>
    private static bool HasParameterList(INamedTypeSymbol type, CancellationToken ct)
        => type.DeclaringSyntaxReferences
            .Select(r => r.GetSyntax(ct))
            .OfType<TypeDeclarationSyntax>()
            .Any(d => d.ParameterList is not null);

    #region Members

    /// <summary>Whether a partial of the type can be emitted, and if not, which diagnostic says so.</summary>
    private enum Extensibility
    {
        Extensible,
        /// <summary>The type itself is not partial: CONFIG001 on each config member.</summary>
        TargetNotPartial,
        /// <summary>Any other reason (file-local, a non-partial parent, an interface): INJECT006 on the type.</summary>
        CannotExtend,
    }

    private sealed class Members
    {
        public bool HasMarkers;
        public readonly List<(Models.InjectField Field, ITypeSymbol Type)> InjectFields = [];
        public readonly List<(OptionsField Field, ITypeSymbol Type)> OptionsFields = [];
        public readonly List<ConfigField> ConfigFields = [];
        public readonly List<ConnectionStringField> ConnectionStringFields = [];
        public readonly List<IMethodSymbol> PostConstructMethods = [];
        public string? ExplicitIConfigurationName;

        /// <summary>Whether the type gets a constructor of its own (as opposed to only forwarding its base's).</summary>
        public bool HasGeneratedMembers => InjectFields.Count > 0 || OptionsFields.Count > 0 || ConfigFields.Count > 0 || ConnectionStringFields.Count > 0;

        public bool NeedsConfiguration => (ConfigFields.Count > 0 || ConnectionStringFields.Count > 0) && ExplicitIConfigurationName is null;
    }

    /// <summary>
    /// Reads the marked members of every partial part of <paramref name="type"/>. With <paramref name="diagnostics"/>
    /// null (a base class), nothing is reported.
    /// </summary>
    private static Members CollectMembers(INamedTypeSymbol type, List<DiagnosticInfo>? diagnostics, Extensibility extensibility, CancellationToken ct)
    {
        var result = new Members();
        var usedConfigKeys = new HashSet<string>();

        foreach (var member in type.GetMembers())
        {
            ct.ThrowIfCancellationRequested();

            switch (member)
            {
                case IFieldSymbol { IsImplicitlyDeclared: false } field:
                    CollectDataMember(result, field, field.Type, isAssignable: true, type.Name, diagnostics, extensibility, usedConfigKeys);
                    break;
                case IPropertySymbol { IsIndexer: false } property:
                    // A get-only (or init-only) property can be assigned in the constructor; one with a setter is not
                    // injected (INJECT008).
                    var isAssignable = property.SetMethod is null || property.SetMethod.IsInitOnly;
                    CollectDataMember(result, property, property.Type, isAssignable, type.Name, diagnostics, extensibility, usedConfigKeys);
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } method when method.HasAttribute(PostConstructAttributeName):
                    result.HasMarkers = true;
                    result.PostConstructMethods.Add(method);
                    break;
            }
        }

        result.ExplicitIConfigurationName = result.InjectFields
            .Where(f => IsIConfiguration(f.Type))
            .Select(f => f.Field.Name)
            .FirstOrDefault();

        return result;
    }

    private static void CollectDataMember(Members result, ISymbol member, ITypeSymbol memberType, bool isAssignable, string className,
        List<DiagnosticInfo>? diagnostics, Extensibility extensibility, HashSet<string> usedConfigKeys)
    {
        var injectAttr = member.FindAttribute(InjectAttributeName);
        var configAttr = member.FindAttribute(ConfigAttributeName);
        var connStrAttr = member.FindAttribute(ConnectionStringAttributeName);
        var optionsAttr = member.FindAttribute(OptionsAttributeName);
        if (injectAttr is null && configAttr is null && connStrAttr is null && optionsAttr is null) return;

        result.HasMarkers = true;
        var name = SymbolExtensions.EscapeIdentifier(member.Name);
        var location = member.Locations.FirstOrDefault();
        var isNullable = IsNullable(memberType);
        var hasInject = injectAttr is not null;
        var hasConfigMarker = configAttr is not null || connStrAttr is not null || optionsAttr is not null;

        void Report(DiagnosticDescriptor rule, params object?[] args) => diagnostics?.Add(DiagnosticInfo.Create(rule, location, args));

        // [Inject] together with a config marker is a conflict (CONFIG008, CONNSTR003, OPTIONS003, below): neither
        // binding is emitted, as for two config markers, so the member is not injected either.
        if (hasInject && !hasConfigMarker)
        {
            if (isAssignable)
            {
                result.InjectFields.Add((new Models.InjectField
                {
                    Type = memberType.ToDisplayString(ParameterTypeFormat),
                    Name = name,
                    IsNullable = isNullable,
                }, memberType));
            }
            else
            {
                Report(DiagnosticRules.InjectPropertyHasSetter, name);
            }
        }

        if (!hasConfigMarker) return;

        // Declared types keep the format the config emitters always used (no '?' on a reference type).
        var fqn = memberType.ToDisplayString(MatchTypeFormat);

        if (extensibility != Extensibility.Extensible)
        {
            // Any other reason is INJECT006, reported once on the type.
            if (extensibility == Extensibility.TargetNotPartial)
                Report(DiagnosticRules.ConfigNonPartialClass, className);
            return;
        }

        if (configAttr is not null)
        {
            if (hasInject) { Report(DiagnosticRules.ConfigConflictWithInject, name); return; }
            if (connStrAttr is not null) { Report(DiagnosticRules.ConfigConflictWithConnectionString, name); return; }
            if (optionsAttr is not null) { Report(DiagnosticRules.OptionsConflictWithConfig, name); return; }

            var configField = ExtractConfigField(configAttr, name, fqn, isNullable, memberType, Report, className, usedConfigKeys);
            if (configField is not null) result.ConfigFields.Add(configField);
        }
        else if (connStrAttr is not null)
        {
            if (hasInject) { Report(DiagnosticRules.ConnectionStringConflictWithInject, name); return; }
            if (optionsAttr is not null) { Report(DiagnosticRules.OptionsConflictWithConnectionString, name); return; }

            var connStrField = ExtractConnectionStringField(connStrAttr, name, isNullable, memberType, Report);
            if (connStrField is not null) result.ConnectionStringFields.Add(connStrField);
        }
        else if (optionsAttr is not null)
        {
            if (hasInject) { Report(DiagnosticRules.OptionsConflictWithInject, name); return; }

            var optionsField = ExtractOptionsField(name, fqn, memberType, Report);
            if (optionsField is not null) result.OptionsFields.Add((optionsField, memberType));
        }
    }

    private static bool IsNullable(ITypeSymbol type)
        => type.NullableAnnotation == NullableAnnotation.Annotated
        || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

    private static bool IsIConfiguration(ITypeSymbol type)
        => type is INamedTypeSymbol named && named.IsAttribute("Microsoft.Extensions.Configuration.IConfiguration");

    /// <summary>
    /// Whether the member's own declaration says its value is never null (#221): a reference type annotated as not
    /// nullable. <c>IDep?</c> is optional instead; nullable-oblivious code (<see cref="NullableAnnotation.None"/>) says
    /// nothing, so it gets no guard. A type parameter counts only with a <c>class</c> constraint that is not
    /// <c>class?</c>: an unconstrained or <c>notnull</c> <c>T</c> may be a nullable type argument or a value type.
    /// </summary>
    private static bool IsDeclaredNonNull(ITypeSymbol type)
    {
        if (!type.IsReferenceType || type.NullableAnnotation != NullableAnnotation.NotAnnotated)
            return false;

        return type is not ITypeParameterSymbol typeParameter
            || typeParameter.HasReferenceTypeConstraint && typeParameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.NotAnnotated;
    }

    #endregion

    #region Constructor parameters

    /// <summary>One constructor parameter during discovery. Never stored in a model: it holds a symbol.</summary>
    /// <param name="Type">As written in the constructor.</param>
    /// <param name="MatchType">As <see cref="SymbolExtensions.HasMatchingConstructor"/> compares it.</param>
    /// <param name="Stem">The member or parameter name a clash suffix is appended to (<c>dep</c> → <c>dep2</c>).</param>
    /// <param name="Symbol">The service type; null for the auto-injected IConfiguration.</param>
    private sealed class Parameter(string Type, string MatchType, string Stem, bool IsOptional, ITypeSymbol? Symbol)
    {
        public string Type { get; set; } = Type;
        public string MatchType { get; } = MatchType;
        public string Stem { get; } = Stem;
        public string Name { get; set; } = Stem;
        public bool IsOptional { get; set; } = IsOptional;
        public ITypeSymbol? Symbol { get; } = Symbol;
        public bool IsAnnotated => Symbol?.NullableAnnotation == NullableAnnotation.Annotated;

        /// <summary>
        /// Checked for null first thing in the constructor (#221): a member of this type's own is assigned from it and
        /// declares its value non-null. Never set for a parameter that is only forwarded to <c>base(...)</c>.
        /// </summary>
        public bool ThrowIfNull { get; set; }

        /// <summary>
        /// The same service: a dependency is identified by its type alone (#196), never by its name. Nullability is
        /// ignored, so <c>IDep?</c> and <c>IDep</c> are one service; <c>int?</c> is <c>Nullable&lt;int&gt;</c>, another type.
        /// </summary>
        public bool IsSameService(Parameter other)
            => Symbol is not null && other.Symbol is not null
                ? SymbolEqualityComparer.Default.Equals(Symbol.WithNullableAnnotation(NullableAnnotation.None), other.Symbol.WithNullableAnnotation(NullableAnnotation.None))
                // The auto-injected IConfiguration has no symbol at hand; its type name is unambiguous.
                : MatchType == other.MatchType;
    }

    /// <summary>The constructor computed for a type: see <see cref="ComputeParameters"/>.</summary>
    /// <param name="Parameters">In emitted order.</param>
    /// <param name="BaseParameters">The base constructor's parameters, in its order (the base's own names).</param>
    /// <param name="BaseArguments">For each base parameter, the name of the parameter passed to it.</param>
    /// <param name="Assignments">Each [Inject] and [Options] member, with the parameter it is assigned from.</param>
    private sealed class ComputedConstructor(
        List<Parameter> Parameters,
        List<Parameter> BaseParameters,
        List<string> BaseArguments,
        List<Models.MemberAssignment> Assignments)
    {
        public List<Parameter> Parameters { get; } = Parameters;
        public List<Parameter> BaseParameters { get; } = BaseParameters;
        public List<string> BaseArguments { get; } = BaseArguments;
        public List<Models.MemberAssignment> Assignments { get; } = Assignments;
    }

    /// <summary>
    /// The constructor generated for <paramref name="type"/>: one parameter per service type, wherever in the
    /// hierarchy the service is needed, and the <c>base(...)</c> arguments mapped to the base signature by type.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Parameters are collected in order (the auto-injected IConfiguration, the type's own [Inject] and [Options]
    /// members, then the base constructor's parameters) and merged by type. A merged parameter is required when any
    /// occurrence is, and keeps the name it first appeared with; a different service whose name is taken gets a
    /// numeric suffix. Optional parameters go last (CS1737).
    /// </para>
    /// <para>
    /// A base class in source gets its own generated constructor, which the compilation cannot see yet. Its
    /// parameters are therefore computed with this same method, so the derived class's <c>base(...)</c> call
    /// matches what the base class's constructor will be.
    /// </para>
    /// </remarks>
    private static ComputedConstructor ComputeParameters(INamedTypeSymbol type, Members members, int depth, CancellationToken ct)
    {
        var parameters = new List<Parameter>();

        Parameter Add(Parameter candidate)
        {
            if (parameters.FirstOrDefault(p => p.IsSameService(candidate)) is { } existing)
            {
                // Required wins: a non-null argument satisfies a nullable member as well.
                existing.IsOptional &= candidate.IsOptional;
                if (existing.IsAnnotated && !candidate.IsAnnotated)
                    existing.Type = candidate.Type;
                return existing;
            }

            var added = new Parameter(candidate.Type, candidate.MatchType, candidate.Stem, candidate.IsOptional, candidate.Symbol);
            for (var suffix = 2; parameters.Any(p => p.Name == added.Name); suffix++)
                added.Name = candidate.Stem + suffix;
            parameters.Add(added);
            return added;
        }

        if (members.NeedsConfiguration)
            Add(new Parameter(IConfigurationType, IConfigurationType, "__configuration", false, null));

        // A member that declares its value non-null guards the parameter it is assigned from; a parameter shared with
        // a nullable member is guarded too, because required wins (#221).
        var assignments = new List<Models.MemberAssignment>();
        foreach (var (field, fieldType) in members.InjectFields)
        {
            var parameter = Add(new Parameter(field.Type!, fieldType.ToDisplayString(MatchTypeFormat), field.Name!, field.IsNullable, fieldType));
            parameter.ThrowIfNull |= IsDeclaredNonNull(fieldType);
            assignments.Add(new Models.MemberAssignment { Member = field.Name!, Parameter = parameter.Name });
        }

        foreach (var (field, fieldType) in members.OptionsFields)
        {
            var parameter = Add(new Parameter(field.Type, fieldType.ToDisplayString(MatchTypeFormat), field.Name, false, fieldType));
            parameter.ThrowIfNull |= IsDeclaredNonNull(fieldType);
            assignments.Add(new Models.MemberAssignment { Member = field.Name, Parameter = parameter.Name });
        }

        // Add copies a base parameter without its ThrowIfNull: the base guards what it receives, not this type.
        var baseParameters = GetBaseParameters(type.BaseType, type.ContainingAssembly, depth + 1, ct);
        // Each base slot gets the parameter of its type, in the base constructor's order: never swapped.
        var baseArguments = baseParameters.Select(p => Add(p).Name).ToList();

        // Optional parameters last (CS1737); otherwise the declaration order stays.
        var ordered = parameters.Where(p => !p.IsOptional).Concat(parameters.Where(p => p.IsOptional)).ToList();
        return new ComputedConstructor(ordered, baseParameters, baseArguments, assignments);
    }

    /// <summary>The parameters of the constructor <paramref name="baseType"/> is constructed through.</summary>
    /// <param name="within">
    /// The assembly of the type calling <c>base(...)</c>. Every such type is in source (a generated forwarding
    /// constructor included), so it is always the compilation's assembly.
    /// </param>
    private static List<Parameter> GetBaseParameters(INamedTypeSymbol? baseType, IAssemblySymbol within, int depth, CancellationToken ct)
    {
        if (baseType is null || depth > 32
            || baseType.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType
            || baseType.TypeKind == TypeKind.Error)
            return [];

        // Only a base that passes the same gates as Discover gets a generated constructor. Any other base is called
        // through the constructor it really has: a non-partial base with [Inject] members gets INJECT006, not a
        // constructor, and calling the one it would have had breaks the derived class too.
        var generatesConstructor = baseType.DeclaringSyntaxReferences.Length > 0
            && GetUnsupportedReason(baseType, baseType.GetPathSpec(ct)) is null
            && !HasParameterList(baseType, ct);
        if (generatesConstructor)
        {
            // Every partial part counts, not just the first declaration (W4).
            var members = CollectMembers(baseType, diagnostics: null, Extensibility.Extensible, ct);
            if (members.HasGeneratedMembers)
                return ComputeParameters(baseType, members, depth, ct).Parameters;
        }

        // Parameterless constructors take part: a current one beats an obsolete parameterized one (#222).
        var constructor = baseType.InstanceConstructors
            .Where(c => IsCallableFrom(c, within))
            // A record's copy constructor is not a way to construct a derived instance.
            .Where(c => !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, baseType)))
            .OrderBy(ConstructorRank)
            .ThenByDescending(c => c.Parameters.Length)
            .FirstOrDefault();

        if (constructor is { Parameters.Length: > 0 })
        {
            return constructor.Parameters
                .Select(p => new Parameter(
                    p.Type.ToDisplayString(ParameterTypeFormat),
                    p.Type.ToDisplayString(MatchTypeFormat),
                    SymbolExtensions.EscapeIdentifier(p.Name),
                    // Optional only when the default is null/default, which is what the forwarded "= default" passes.
                    p.HasExplicitDefaultValue && p.ExplicitDefaultValue is null,
                    p.Type))
                .ToList();
        }

        // No constructor, or the best one is parameterless. A base in source without dependencies of its own gets a
        // constructor forwarding its own base's, which its symbol cannot show yet (its implicit or explicit
        // parameterless constructor is what wins here); any other base is called as base().
        return generatesConstructor ? GetBaseParameters(baseType.BaseType, within, depth + 1, ct) : [];
    }

    /// <summary>
    /// Whether a constructor of a base class can be called from a derived class in <paramref name="within"/>.
    /// <c>internal</c> and <c>private protected</c> need the base's assembly to be that one or to grant it access;
    /// calling one that does not is CS0122.
    /// </summary>
    private static bool IsCallableFrom(IMethodSymbol constructor, IAssemblySymbol within) => constructor.DeclaredAccessibility switch
    {
        Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
        Accessibility.Internal or Accessibility.ProtectedAndInternal =>
            SymbolEqualityComparer.Default.Equals(constructor.ContainingAssembly, within)
            || constructor.ContainingAssembly.GivesAccessTo(within),
        _ => false,
    };

    /// <summary>
    /// The order base constructors are tried in, lower first (#222). A callable constructor is never removed, only
    /// lowered, so a base whose constructors are all obsolete is still forwarded (a warning, as in hand-written code)
    /// rather than left with nothing to call.
    /// <list type="number">
    /// <item><c>[Obsolete(..., error: true)]</c> last: calling it does not compile (CS0619).</item>
    /// <item><c>[ActivatorUtilitiesConstructor]</c> first: the library's constructor for DI. Forwarding another one
    /// may need services DI cannot resolve, which fails at run time; a CS0618 warning is the cheaper failure.</item>
    /// <item><c>[Obsolete]</c> last among the rest (CS0618).</item>
    /// </list>
    /// The longest constructor wins within a rank; a tie keeps declaration order.
    /// </summary>
    private static int ConstructorRank(IMethodSymbol constructor)
    {
        var obsolete = constructor.FindAttribute(ObsoleteAttributeName);
        var isError = obsolete is { ConstructorArguments.Length: > 1 } && obsolete.ConstructorArguments[1].Value is true;
        var isMarkedForDI = constructor.HasAttribute(ActivatorUtilitiesConstructorAttributeName);

        return (isError ? 4 : 0) + (isMarkedForDI ? 0 : 2) + (obsolete is not null && !isError ? 1 : 0);
    }

    /// <summary>
    /// <c>public</c>, unless a parameter type is less accessible than the type itself: a public constructor
    /// taking an internal type is CS0051. Stays <c>public</c> otherwise, because the container only calls public
    /// constructors.
    /// </summary>
    private static string GetConstructorAccessibility(INamedTypeSymbol type, List<Parameter> parameters)
    {
        var typeAccessibility = EffectiveAccessibility(type);
        var parameterAccessibility = parameters
            .Where(p => p.Symbol is not null)
            .Aggregate(Accessibility.Public, (acc, p) => Min(acc, EffectiveAccessibility(p.Symbol!)));

        var least = Min(typeAccessibility, parameterAccessibility);
        if (least == typeAccessibility) return "public";

        // A struct cannot declare a protected member (CS0666), and a sealed class warns about one (CS0628).
        var noProtected = type.IsValueType || type.IsSealed;
        return least switch
        {
            Accessibility.Internal => "internal",
            Accessibility.Protected => noProtected ? "private" : "protected",
            Accessibility.ProtectedOrInternal => noProtected ? "internal" : "protected internal",
            Accessibility.ProtectedAndInternal => noProtected ? "private" : "private protected",
            Accessibility.Private => "private",
            _ => "public",
        };
    }

    private static Accessibility EffectiveAccessibility(ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return EffectiveAccessibility(array.ElementType);
            case IPointerTypeSymbol pointer:
                return EffectiveAccessibility(pointer.PointedAtType);
            case INamedTypeSymbol named:
                var result = Accessibility.Public;
                for (var current = named; current is not null; current = current.ContainingType)
                    result = Min(result, current.DeclaredAccessibility);
                foreach (var argument in named.TypeArguments)
                    result = Min(result, EffectiveAccessibility(argument));
                return result;
            default:
                // Type parameters, dynamic: no restriction of their own.
                return Accessibility.Public;
        }
    }

    /// <summary>The accessibility whose domain is the intersection of both.</summary>
    private static Accessibility Min(Accessibility a, Accessibility b)
    {
        if (a == Accessibility.NotApplicable) return b;
        if (b == Accessibility.NotApplicable) return a;
        if (a == b) return a;
        if (a == Accessibility.Public) return b;
        if (b == Accessibility.Public) return a;
        if (a == Accessibility.Private || b == Accessibility.Private) return Accessibility.Private;
        if (a == Accessibility.ProtectedOrInternal) return b;
        if (b == Accessibility.ProtectedOrInternal) return a;
        // Two different ones of Protected, Internal and ProtectedAndInternal.
        return Accessibility.ProtectedAndInternal;
    }

    #endregion

    private static string? GetPostConstructMethod(List<IMethodSymbol> methods, string className, bool hasDependencies, List<DiagnosticInfo> diagnostics)
    {
        var valid = new List<IMethodSymbol>();

        foreach (var method in methods)
        {
            var location = method.Locations.FirstOrDefault();

            if (method.IsStatic)
            {
                diagnostics.Add(DiagnosticInfo.Create(DiagnosticRules.PostConstructCannotBeStatic, location, method.Name));
                continue;
            }

            if (method.Parameters.Length > 0)
            {
                diagnostics.Add(DiagnosticInfo.Create(DiagnosticRules.PostConstructMustBeParameterless, location, method.Name));
                continue;
            }

            // A Task would be dropped by the constructor: fire-and-forget, and CS4014 in generated code (P5).
            if (!method.ReturnsVoid)
            {
                diagnostics.Add(DiagnosticInfo.Create(DiagnosticRules.PostConstructMustReturnVoid, location, method.Name,
                    method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                continue;
            }

            valid.Add(method);
        }

        if (valid.Count > 1)
        {
            foreach (var method in valid)
                diagnostics.Add(DiagnosticInfo.Create(DiagnosticRules.OnlyOnePostConstructAllowed, method.Locations.FirstOrDefault(), className));
            return null;
        }

        if (valid.Count == 1 && !hasDependencies)
            diagnostics.Add(DiagnosticInfo.Create(DiagnosticRules.PostConstructRequiresInject, valid[0].Locations.FirstOrDefault(), valid[0].Name, className));

        return valid.Count == 1 ? SymbolExtensions.EscapeIdentifier(valid[0].Name) : null;
    }

    #region Config members

    /// <summary>
    /// Extracts ConfigField from a [Config] attribute. Arguments are read from the bound attribute, so a
    /// <c>const</c>, a concatenation or a <c>nameof</c> key works (P3).
    /// </summary>
    private static ConfigField? ExtractConfigField(
        AttributeData configAttr,
        string fieldName,
        string fqn,
        bool isNullableFromType,
        ITypeSymbol typeSymbol,
        Action<DiagnosticDescriptor, object?[]> report,
        string className,
        HashSet<string> usedConfigKeys)
    {
        var key = configAttr.GetArgument<string?>("key", null);
        var hasDefaultValue = configAttr.TryGetArgument<object?>("DefaultValue", out var defaultValue);

        // Only constants belong in the model: a typeof or an array argument is not a default value we can emit.
        if (defaultValue is ISymbol or ImmutableArray<TypedConstant>)
            defaultValue = null;

        // Validate key
        if (string.IsNullOrWhiteSpace(key))
        {
            report(DiagnosticRules.ConfigEmptyKey, []);
            return null;
        }

        // Check for duplicate keys
        if (!usedConfigKeys.Add(key!))
            report(DiagnosticRules.ConfigDuplicateKey, [key, className]);

        // Determine type category
        var (typeCategory, isNullableFromClassify, isEnum, isComplexType, isCollection, elementType) = ClassifyType(typeSymbol);

        if (typeCategory == ConfigFieldTypeCategory.Unsupported)
        {
            report(DiagnosticRules.ConfigUnsupportedType, [fqn]);
            return null;
        }

        if (hasDefaultValue && configAttr.TryGetArgument<TypedConstant>("DefaultValue", out var defaultConstant)
            && !IsCompatibleDefault(defaultConstant, typeSymbol, typeCategory))
        {
            var defaultType = defaultConstant.IsNull ? "null" : defaultConstant.Type?.ToDisplayString() ?? "?";
            report(DiagnosticRules.ConfigDefaultValueTypeMismatch, [defaultType, typeSymbol.ToDisplayString()]);
            return null;
        }

        return new ConfigField
        {
            Key = key!,
            Type = fqn,
            Name = fieldName,
            DefaultValue = defaultValue,
            HasDefaultValue = hasDefaultValue,
            IsNullable = isNullableFromType || isNullableFromClassify,
            IsEnum = isEnum,
            IsComplexType = isComplexType,
            IsCollection = isCollection,
            ElementOrUnderlyingType = elementType,
            TypeCategory = typeCategory
        };
    }

    /// <summary>
    /// Extracts ConnectionStringField from a [ConnectionString] attribute.
    /// </summary>
    private static ConnectionStringField? ExtractConnectionStringField(
        AttributeData connStrAttr,
        string fieldName,
        bool isNullable,
        ITypeSymbol typeSymbol,
        Action<DiagnosticDescriptor, object?[]> report)
    {
        var name = connStrAttr.GetArgument<string?>("name", null);

        if (string.IsNullOrWhiteSpace(name))
        {
            report(DiagnosticRules.ConnectionStringEmptyName, []);
            return null;
        }

        if (typeSymbol.SpecialType != SpecialType.System_String)
        {
            report(DiagnosticRules.ConnectionStringInvalidType, [fieldName, typeSymbol.ToDisplayString()]);
            return null;
        }

        return new ConnectionStringField
        {
            Name = name!,
            FieldName = fieldName,
            IsNullable = isNullable
        };
    }

    /// <summary>
    /// Extracts OptionsField from an [Options] attribute.
    /// </summary>
    /// <remarks>
    /// The attribute's section is documentation only: the options are bound where they are registered
    /// (<c>services.AddOptions&lt;T&gt;().BindConfiguration("Section")</c>), so it is not read here.
    /// </remarks>
    private static OptionsField? ExtractOptionsField(
        string fieldName,
        string fqn,
        ITypeSymbol typeSymbol,
        Action<DiagnosticDescriptor, object?[]> report)
    {
        // Validate type is IOptions<T>, IOptionsSnapshot<T>, or IOptionsMonitor<T>
        if (typeSymbol is not INamedTypeSymbol namedType || !namedType.IsGenericType)
        {
            report(DiagnosticRules.OptionsInvalidType, [fieldName, fqn]);
            return null;
        }

        var typeName = namedType.OriginalDefinition.ToDisplayString();
        OptionsFieldKind kind;

        if (typeName == "Microsoft.Extensions.Options.IOptions<T>" ||
            typeName.EndsWith(".IOptions<T>") ||
            namedType.Name == "IOptions")
        {
            kind = OptionsFieldKind.Options;
        }
        else if (typeName == "Microsoft.Extensions.Options.IOptionsSnapshot<T>" ||
                 typeName.EndsWith(".IOptionsSnapshot<T>") ||
                 namedType.Name == "IOptionsSnapshot")
        {
            kind = OptionsFieldKind.OptionsSnapshot;
        }
        else if (typeName == "Microsoft.Extensions.Options.IOptionsMonitor<T>" ||
                 typeName.EndsWith(".IOptionsMonitor<T>") ||
                 namedType.Name == "IOptionsMonitor")
        {
            kind = OptionsFieldKind.OptionsMonitor;
        }
        else
        {
            report(DiagnosticRules.OptionsInvalidType, [fieldName, fqn]);
            return null;
        }

        return new OptionsField
        {
            Type = typeSymbol.ToDisplayString(ParameterTypeFormat),
            Name = fieldName,
            OptionsType = namedType.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            Kind = kind
        };
    }

    /// <summary>
    /// Whether the producer can emit <paramref name="constant"/> as the fallback of a field of
    /// <paramref name="fieldType"/>, so that it compiles and is the value written (CONFIG005).
    /// </summary>
    private static bool IsCompatibleDefault(TypedConstant constant, ITypeSymbol fieldType, ConfigFieldTypeCategory category)
    {
        // A typeof or an array is never emitted.
        if (constant.Kind is TypedConstantKind.Type or TypedConstantKind.Array or TypedConstantKind.Error) return false;

        var underlying = fieldType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : fieldType;

        // Null fits a Nullable<T>, and a reference type unless the nullable context says it is not nullable.
        if (constant.IsNull)
            return fieldType.IsValueType
                ? !SymbolEqualityComparer.Default.Equals(underlying, fieldType)
                : fieldType.NullableAnnotation != NullableAnnotation.NotAnnotated;

        var value = constant.Value;
        switch (category)
        {
            case ConfigFieldTypeCategory.String:
                return value is string;
            case ConfigFieldTypeCategory.Boolean:
                return value is bool;
            case ConfigFieldTypeCategory.Char:
                return value is char;
            case ConfigFieldTypeCategory.Uri:
                return value is string;
            case ConfigFieldTypeCategory.Enum:
                if (constant.Kind == TypedConstantKind.Enum)
                    return SymbolEqualityComparer.Default.Equals(constant.Type, underlying);
                if (value is string name)
                    return underlying.GetMembers(name).Any(m => m is IFieldSymbol { HasConstantValue: true });
                return IsIntegral(value);
            case ConfigFieldTypeCategory.Numeric:
                return constant.Kind == TypedConstantKind.Primitive && FitsNumeric(value!, underlying.SpecialType);
            default:
                // DateTime, TimeSpan, DateOnly, TimeOnly, Guid, POCOs and collections have no constant form.
                return false;
        }
    }

    private static bool IsIntegral(object? value)
        => value is sbyte or byte or short or ushort or int or uint or long or ulong;

    /// <summary>
    /// The producer writes the value as a literal (an integer without suffix, a float, double or decimal with its
    /// suffix, a char in quotes), so this is the C# rule for that literal: an integer converts when it fits, a char
    /// widens to ushort and up, a float to double; a floating-point or decimal literal never narrows to an integer.
    /// </summary>
    private static bool FitsNumeric(object value, SpecialType target)
    {
        if (value is char c)
            return target is SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32
                or SpecialType.System_Int64 or SpecialType.System_UInt64
                or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal;

        if (IsIntegral(value))
        {
            if (target is SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal) return true;

            // Every integral value fits in decimal, so compare there.
            var number = Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
            return target switch
            {
                SpecialType.System_SByte => number >= sbyte.MinValue && number <= sbyte.MaxValue,
                SpecialType.System_Byte => number >= byte.MinValue && number <= byte.MaxValue,
                SpecialType.System_Int16 => number >= short.MinValue && number <= short.MaxValue,
                SpecialType.System_UInt16 => number >= ushort.MinValue && number <= ushort.MaxValue,
                SpecialType.System_Int32 => number >= int.MinValue && number <= int.MaxValue,
                SpecialType.System_UInt32 => number >= uint.MinValue && number <= uint.MaxValue,
                SpecialType.System_Int64 => number >= long.MinValue && number <= long.MaxValue,
                SpecialType.System_UInt64 => number >= ulong.MinValue && number <= ulong.MaxValue,
                _ => false,
            };
        }

        return value switch
        {
            float => target is SpecialType.System_Single or SpecialType.System_Double,
            double => target is SpecialType.System_Double,
            _ => false,
        };
    }

    #endregion

    /// <summary>
    /// Classifies a type symbol into a ConfigFieldTypeCategory.
    /// </summary>
    private static (ConfigFieldTypeCategory Category, bool IsNullable, bool IsEnum, bool IsComplexType, bool IsCollection, string? ElementType) ClassifyType(ITypeSymbol? typeSymbol)
    {
        if (typeSymbol == null)
            return (ConfigFieldTypeCategory.Unsupported, false, false, false, false, null);

        var isNullable = false;
        var underlyingType = typeSymbol;

        // Handle nullable value types (Nullable<T>)
        if (typeSymbol is INamedTypeSymbol { IsGenericType: true } namedType &&
            namedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            isNullable = true;
            underlyingType = namedType.TypeArguments[0];
        }

        // Handle nullable reference types
        if (typeSymbol.NullableAnnotation == NullableAnnotation.Annotated)
        {
            isNullable = true;
        }

        // Check for string
        if (underlyingType.SpecialType == SpecialType.System_String)
            return (ConfigFieldTypeCategory.String, isNullable, false, false, false, null);

        // Check for bool
        if (underlyingType.SpecialType == SpecialType.System_Boolean)
            return (ConfigFieldTypeCategory.Boolean, isNullable, false, false, false, null);

        // Check for char
        if (underlyingType.SpecialType == SpecialType.System_Char)
            return (ConfigFieldTypeCategory.Char, isNullable, false, false, false, null);

        // Check for numeric types
        if (underlyingType.SpecialType is
            SpecialType.System_Byte or SpecialType.System_SByte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_Int64 or SpecialType.System_UInt64 or
            SpecialType.System_Single or SpecialType.System_Double or
            SpecialType.System_Decimal)
        {
            return (ConfigFieldTypeCategory.Numeric, isNullable, false, false, false, null);
        }

        // Check for enum
        if (underlyingType.TypeKind == TypeKind.Enum)
        {
            var enumFqn = underlyingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return (ConfigFieldTypeCategory.Enum, isNullable, true, false, false, enumFqn);
        }

        // Check for DateTime types
        // Without the annotation: the default format writes "System.Uri?" for a nullable reference type, which
        // matched nothing below, so a [Config] Uri? was bound as a complex type.
        var fullName = underlyingType.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
        if (fullName == "System.DateTime" || fullName == "global::System.DateTime")
            return (ConfigFieldTypeCategory.DateTime, isNullable, false, false, false, null);

        if (fullName == "System.DateTimeOffset" || fullName == "global::System.DateTimeOffset")
            return (ConfigFieldTypeCategory.DateTime, isNullable, false, false, false, null);

        if (fullName == "System.TimeSpan" || fullName == "global::System.TimeSpan")
            return (ConfigFieldTypeCategory.TimeSpan, isNullable, false, false, false, null);

        if (fullName == "System.DateOnly" || fullName == "global::System.DateOnly")
            return (ConfigFieldTypeCategory.DateOnly, isNullable, false, false, false, null);

        if (fullName == "System.TimeOnly" || fullName == "global::System.TimeOnly")
            return (ConfigFieldTypeCategory.TimeOnly, isNullable, false, false, false, null);

        if (fullName == "System.Guid" || fullName == "global::System.Guid")
            return (ConfigFieldTypeCategory.Guid, isNullable, false, false, false, null);

        if (fullName == "System.Uri" || fullName == "global::System.Uri")
            return (ConfigFieldTypeCategory.Uri, isNullable, false, false, false, null);

        // Check for arrays
        if (underlyingType is IArrayTypeSymbol arrayType)
        {
            var elementFqn = arrayType.ElementType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return (ConfigFieldTypeCategory.Collection, isNullable, false, false, true, elementFqn);
        }

        // Check for List<T>, IEnumerable<T>, IList<T>, ICollection<T>
        if (underlyingType is INamedTypeSymbol { IsGenericType: true } genericType)
        {
            var genericDef = genericType.OriginalDefinition.ToDisplayString();
            if (genericDef.StartsWith("System.Collections.Generic.List<") ||
                genericDef.StartsWith("System.Collections.Generic.IList<") ||
                genericDef.StartsWith("System.Collections.Generic.IEnumerable<") ||
                genericDef.StartsWith("System.Collections.Generic.ICollection<") ||
                genericType.Name == "List" || genericType.Name == "IList" ||
                genericType.Name == "IEnumerable" || genericType.Name == "ICollection")
            {
                var elementFqn = genericType.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return (ConfigFieldTypeCategory.Collection, isNullable, false, false, true, elementFqn);
            }
        }

        // Treat as complex type (POCO) - use GetSection().Get<T>()
        if (underlyingType.TypeKind == TypeKind.Class || underlyingType.TypeKind == TypeKind.Struct)
        {
            return (ConfigFieldTypeCategory.Complex, isNullable, false, true, false, null);
        }

        return (ConfigFieldTypeCategory.Unsupported, isNullable, false, false, false, null);
    }
}
