using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Immutable;
using System.Composition;

namespace MintPlayer.SourceGenerators.Diagnostics;

/// <summary>
/// REGISTER011: makes a <c>[RegisterFactory]</c> return its class instead of the service type, so it can serve a
/// <c>TryAddEnumerable</c> registration (#225, D14). A body that returns a value typed as the service type is left as
/// it is: the compiler then reports CS0266 there, which is the user's to resolve.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RegisterFactoryReturnTypeCodeFixProvider)), Shared]
public class RegisterFactoryReturnTypeCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["REGISTER011"];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var diagnostic = context.Diagnostics.First();

        // The diagnostic sits on the factory's return type.
        var method = root?.FindNode(diagnostic.Location.SourceSpan).AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (root is null || method?.Parent is not TypeDeclarationSyntax declaration)
            return;

        // Factories are not supported on generic classes, so the class's own name is the type to return.
        var className = declaration.Identifier.ValueText;
        context.RegisterCodeFix(
            CodeAction.Create(
                title: $"Return '{className}'",
                createChangedDocument: ct =>
                {
                    var returnType = SyntaxFactory.IdentifierName(declaration.Identifier.WithoutTrivia()).WithTriviaFrom(method.ReturnType);
                    return Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(method.ReturnType, returnType)));
                },
                equivalenceKey: "ReturnTheClass"),
            diagnostic);
    }
}
