using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Stryker.Abstractions;
using Stryker.Abstractions.Options;
using Stryker.Abstractions.ProjectComponents;

namespace Stryker.Core.MutantFilters;

/// <summary>
/// Checks if the mutants are part of ignored method calls.
/// </summary>
/// <seealso cref="IMutantFilter" />
public sealed class IgnoredMethodMutantFilter : IMutantFilter
{
    public MutantFilter Type => MutantFilter.IgnoreMethod;

    public string DisplayName => "method filter";

    private readonly SyntaxTriviaRemover _triviaRemover = new();

        public IEnumerable<IMutant> FilterMutants(IEnumerable<IMutant> mutants, IReadOnlyFileLeaf file, IStrykerOptions options) =>
            options.IgnoredMethods.Any() ?
                    mutants.Where(m => !IsPartOfIgnoredMethodCall(m.Mutation.OriginalNode, m.Mutation.OriginalNode, options)) :
                    mutants;

    private bool IsPartOfIgnoredMethodCall(SyntaxNode syntaxNode, SyntaxNode mutated, IStrykerOptions options, bool canGoUp = true) => syntaxNode switch
    {
        // Check if the current node is an invocation. This will also ignore invokable properties like `Func<bool> MyProp { get;}`
        // follow the invocation chain to see if it ends with a filtered one
        InvocationExpressionSyntax invocation => (MatchesAnIgnoredMethod(
                                                      _triviaRemover.Visit(invocation.Expression).ToString(),
                                                      options)
                                                  && !IsOutsideConfigureAwaitArguments(invocation, mutated))
                                                 || (invocation.Parent is MemberAccessExpressionSyntax &&
                                                     invocation.Parent.Parent is InvocationExpressionSyntax &&
                                                     IsPartOfIgnoredMethodCall(invocation.Parent.Parent, mutated, options,
                                                         false)) || (canGoUp &&
                                                                     IsPartOfIgnoredMethodCall(invocation.Parent,
                                                                         mutated, options)),

        // Check if the current node is an object creation syntax (constructor invocation).
        ObjectCreationExpressionSyntax creation => MatchesAnIgnoredMethod(
            _triviaRemover.Visit(creation.Type) + ".ctor", options),

        ImplicitObjectCreationExpressionSyntax creation => creation.FirstAncestorOrSelf<VariableDeclarationSyntax>() != null
            && MatchesAnIgnoredMethod(
                        _triviaRemover.Visit(creation.FirstAncestorOrSelf<VariableDeclarationSyntax>().Type) + ".ctor", options),

        ConditionalAccessExpressionSyntax conditional => IsPartOfIgnoredMethodCall(conditional.WhenNotNull, mutated, options,
            false),

        ConditionalExpressionSyntax conditionalExpression =>
            (IsPartOfIgnoredMethodCall(conditionalExpression.WhenTrue, mutated, options, false) &&
             IsPartOfIgnoredMethodCall(conditionalExpression.WhenFalse, mutated, options, false))
            || (canGoUp && IsPartOfIgnoredMethodCall(conditionalExpression.Parent, mutated, options)),

        ExpressionStatementSyntax expressionStatement => IsPartOfIgnoredMethodCall(expressionStatement.Expression,
            mutated, options, false),

        AssignmentExpressionSyntax assignmentExpression => IsPartOfIgnoredMethodCall(assignmentExpression.Right,
            mutated, options, false),

        AwaitExpressionSyntax awaitExpression => IsPartOfIgnoredMethodCall(awaitExpression.Expression, mutated, options,
            false),

        LocalDeclarationStatementSyntax localDeclaration => localDeclaration.Declaration.Variables.All(v =>
            IsPartOfIgnoredMethodCall(v.Initializer?.Value, mutated, options, false)),

        BlockSyntax { Statements.Count: > 0 } block => block.Statements.All(s =>
            IsPartOfIgnoredMethodCall(s, mutated, options, false)),

        ConstructorInitializerSyntax constructorInitializer => MatchesAnIgnoredMethod(
            _triviaRemover.Visit(constructorInitializer) + ".ctor", options),

        MemberDeclarationSyntax => false,

        // Traverse the tree upwards.
        { Parent: not null } => canGoUp && IsPartOfIgnoredMethodCall(syntaxNode.Parent, mutated, options),
        _ => false,
    };

    private static bool MatchesAnIgnoredMethod(string expressionString, IStrykerOptions options) => options.IgnoredMethods.Any(r => r.IsMatch(expressionString));

    /// <summary>
    /// ConfigureAwait's argument only picks the context the code resumes on, so ignoring it
    /// should drop that argument's mutants alone. The task it is called on, the awaited call
    /// and its arguments, is the code under test, and so is the statement as a whole: those
    /// stay, unlike other ignored methods, whose whole call chain is ignored.
    /// </summary>
    private static bool IsOutsideConfigureAwaitArguments(InvocationExpressionSyntax invocation, SyntaxNode mutated) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" } => true,
            MemberBindingExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" } => true,
            _ => false,
        } && !invocation.ArgumentList.Span.Contains(mutated.Span);

    /// <summary>
    /// Removes comments, whitespace, and other junk from a syntax tree.
    /// </summary>
    private sealed class SyntaxTriviaRemover : CSharpSyntaxRewriter
    {
        public override SyntaxTrivia VisitTrivia(SyntaxTrivia trivia) => default;
    }
}
