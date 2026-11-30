/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeQuality.Refactor;

/// <summary>What to add: <c>Member = Value</c> to every creation of <c>TypeName</c> that does not already assign the member.</summary>
internal sealed record InitializerRequest(string TypeName, string Member, string Value);

/// <summary>What rewriting one file did: the new text, how many creations changed, how many already set the member, and the line numbers of target-typed <c>new()</c> left to a person.</summary>
internal sealed record InitializerRewrite(string Text, int Changed, int AlreadySet, IReadOnlyList<int> TargetTypedLines);

/// <summary>
/// Adds a member assignment to object creations of one type. It works on syntax alone: a creation matches when the rightmost name of its type is the requested name. Target-typed
/// <c>new()</c> cannot be resolved without a semantic model, so those are reported and never changed. Each edit is an insertion or the replacement of an empty initializer; the edits run from
/// the bottom of the file upwards, so each one still holds its place, and the rest of the text (line endings, comments, whitespace) is left as it was.
/// </summary>
internal static class InitializerRewriter
{
    private readonly record struct Edit(int Start, int Length, string Insert);

    /// <summary>Throws <see cref="InvalidDataException"/> when the source has a syntax error: a file that does not parse is never rewritten.</summary>
    public static InitializerRewrite Rewrite(string text, InitializerRequest request)
    {
        var tree = CSharpSyntaxTree.ParseText(text);
        RefuseSyntaxErrors(tree);
        var edits = new List<Edit>();
        var alreadySet = 0;
        var targetTyped = new List<int>();
        foreach (var creation in tree.GetRoot().DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
        {
            if (creation is ImplicitObjectCreationExpressionSyntax)
            {
                targetTyped.Add(SourceText.LineIndex(text, creation.SpanStart) + 1);
            }
            else if (creation is ObjectCreationExpressionSyntax typed && NameOf(typed.Type) == request.TypeName)
            {
                if (SetsMember(typed.Initializer, request.Member))
                {
                    alreadySet++;
                }
                else
                {
                    edits.Add(EditFor(text, typed, request));
                }
            }
        }

        return new InitializerRewrite(ApplyEdits(text, edits), edits.Count, alreadySet, targetTyped);
    }

    private static void RefuseSyntaxErrors(SyntaxTree tree)
    {
        var error = tree.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error is not null)
        {
            throw new InvalidDataException($"syntax error at line {error.Location.GetLineSpan().StartLinePosition.Line + 1}: {error.GetMessage()}");
        }
    }

    /// <summary>The rightmost name of the type: <c>Some.Namespace.Question</c> gives <c>Question</c>.</summary>
    private static string? NameOf(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
        IdentifierNameSyntax identifier => identifier.Identifier.Text,
        _ => null,
    };

    /// <summary>Only the top-level assignments of the initializer count: a member of a nested object does not set this one.</summary>
    private static bool SetsMember(InitializerExpressionSyntax? initializer, string member) =>
        initializer is not null
        && initializer.Expressions.OfType<AssignmentExpressionSyntax>()
            .Any(assignment => assignment.Left is IdentifierNameSyntax left && left.Identifier.Text == member);

    private static Edit EditFor(string text, ObjectCreationExpressionSyntax creation, InitializerRequest request)
    {
        var assignment = $"{request.Member} = {request.Value}";
        return creation.Initializer is null
            ? new Edit(creation.Span.End, 0, $" {{ {assignment} }}")
            : InitializerEdit(text, creation.Initializer, assignment);
    }

    private static Edit InitializerEdit(string text, InitializerExpressionSyntax initializer, string assignment)
    {
        if (initializer.Expressions.Count == 0)
        {
            return new Edit(initializer.SpanStart, initializer.Span.Length, $"{{ {assignment} }}");
        }

        var first = initializer.Expressions[0].SpanStart;
        var opening = SourceText.LineIndex(text, initializer.OpenBraceToken.SpanStart);
        return SourceText.LineIndex(text, first) == opening
            ? new Edit(first, 0, $"{assignment}, ")
            : NewLineBefore(text, first, assignment);
    }

    /// <summary>A line of its own, indented like the first existing entry, placed above it.</summary>
    private static Edit NewLineBefore(string text, int first, string assignment)
    {
        var lineStart = text.LastIndexOf('\n', first - 1) + 1;
        var indent = new string(text[lineStart..first].TakeWhile(char.IsWhiteSpace).ToArray());
        return new Edit(lineStart, 0, $"{indent}{assignment},{SourceText.NewLine(text)}");
    }

    private static string ApplyEdits(string text, IEnumerable<Edit> edits)
    {
        var result = text;
        foreach (var edit in edits.OrderByDescending(e => e.Start))
        {
            result = result[..edit.Start] + edit.Insert + result[(edit.Start + edit.Length)..];
        }

        return result;
    }
}
