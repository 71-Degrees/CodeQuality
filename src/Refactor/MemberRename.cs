/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeQuality.Refactor;

/// <summary>What to rename: a property (or positional record parameter) <see cref="Member"/> of <see cref="Type"/> to <see cref="NewName"/>, and the JSON name to keep, if any.</summary>
internal sealed record MemberRenameRequest(string Type, string Member, string NewName, string? JsonName);

/// <summary>One compiler error from the build, where the compiler says it is (1-based line and column; a Razor file's own line when the compiler maps it).</summary>
internal sealed record BuildError(string Rule, string File, int Line, int Column, string Message);

/// <summary>
/// The pure parts of <c>rename-member</c>. The declaration is renamed by syntax; every use is then renamed where the compiler points after the declaration
/// changed (the "does not contain a definition for" errors that name the type and the old member), so a use is found by the compiler's own binding, never by
/// matching text. Nothing here needs a semantic model, so the tool needs no MSBuild workspace package.
/// </summary>
internal static partial class MemberRename
{
    private const string JsonNamespace = "System.Text.Json.Serialization";

    [GeneratedRegex(@"^(?<file>[A-Za-z]:[^()]*?)\((?<line>\d+),(?<col>\d+)\): error (?<rule>CS\d+): (?<message>.*?) \[", RegexOptions.Multiline)]
    private static partial Regex ErrorPattern();

    /// <summary>The distinct compiler errors in build output (a project built twice prints each one twice).</summary>
    public static IReadOnlyList<BuildError> ParseErrors(string output) =>
        ErrorPattern().Matches(output)
            .Select(m => new BuildError(
                m.Groups["rule"].Value,
                m.Groups["file"].Value.Trim(),
                int.Parse(m.Groups["line"].Value, CultureInfo.InvariantCulture),
                int.Parse(m.Groups["col"].Value, CultureInfo.InvariantCulture),
                m.Groups["message"].Value))
            .Distinct()
            .ToList();

    /// <summary>
    /// True when the error is a use of the renamed member: "'T' does not contain a definition for 'M'" (CS1061, CS0117), "the best overload for 'T' does not have
    /// a parameter named 'M'" (CS1739, a named argument to a record), or, inside the type's own file, "the name 'M' does not exist" (CS0103, an unqualified use).
    /// </summary>
    public static bool Concerns(BuildError error, MemberRenameRequest request, IReadOnlySet<string> declaringFiles)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(declaringFiles);
        var type = @"'(?:[\w.]+\.)?" + Regex.Escape(request.Type) + @"\??'";
        var member = "'" + Regex.Escape(request.Member) + "'";
        return error.Rule switch
        {
            "CS1061" or "CS0117" => Regex.IsMatch(error.Message, "^" + type + " does not contain a definition for " + member) || IsInferredTupleUse(error.Message, request, member),
            "CS1739" => Regex.IsMatch(error.Message, "for " + type + " does not have a parameter named " + member),
            "CS0103" => error.Message.StartsWith("The name " + member + " does not exist", StringComparison.Ordinal) && declaringFiles.Contains(Path.GetFullPath(error.File)),
            _ => false,
        };
    }

    /// <summary>
    /// The text with the declaration renamed (and the JSON name kept when asked); null when this text does not declare the member on the type. A property gets
    /// <c>[JsonPropertyName("old")]</c>; a positional record parameter gets <c>[property: JsonPropertyName("old")]</c>.
    /// </summary>
    public static string? RenameDeclaration(string text, MemberRenameRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var root = SourceText.Parse(text);
        var type = root.DescendantNodes().OfType<TypeDeclarationSyntax>().FirstOrDefault(t => t.Identifier.Text == request.Type);
        if (type is null)
        {
            return null;
        }

        var property = type.Members.OfType<PropertyDeclarationSyntax>().FirstOrDefault(p => p.Identifier.Text == request.Member);
        if (property is not null)
        {
            var renamed = Replace(text, property.Identifier.SpanStart, request.Member.Length, request.NewName);
            return request.JsonName is null ? renamed : KeepJsonName(renamed, property.SpanStart, Attribute(request.JsonName, "") + SourceText.NewLine(text) + Indent(text, property.SpanStart));
        }

        var parameter = type.ParameterList?.Parameters.FirstOrDefault(p => p.Identifier.Text == request.Member);
        if (parameter is null)
        {
            return null;
        }

        var renamedParameter = Replace(text, parameter.Identifier.SpanStart, request.Member.Length, request.NewName);
        return request.JsonName is null ? renamedParameter : KeepJsonName(renamedParameter, parameter.SpanStart, Attribute(request.JsonName, "property: ") + " ");
    }

    /// <summary>
    /// The text with the member renamed at the compiler's position; null when the text there is not the old name (the caller lists it for a person). A use that
    /// names an anonymous object's property (<c>new { album.Id }</c>) keeps that property's name (<c>new { Id = album.AlbumId }</c>), so no JSON answer changes.
    /// </summary>
    public static string? FixAt(string text, int line, int column, MemberRenameRequest request, bool isCSharp)
    {
        ArgumentNullException.ThrowIfNull(request);
        var offset = SourceText.Offset(text, line, column);
        // A null-conditional use (a?.Id) is reported at the dot of ".Id", not at the name.
        if (offset < text.Length && text[offset] == '.')
        {
            offset++;
        }

        if (!IsWordAt(text, offset, request.Member))
        {
            return null;
        }

        var renamed = Replace(text, offset, request.Member.Length, request.NewName);
        return isCSharp && AnonymousMemberStart(text, offset) is { } start ? renamed.Insert(start, request.Member + " = ") : renamed;
    }

    /// <summary>The positions where <c>nameof(T.M)</c>-style uses now give the new name: a string a stored key or a log may have relied on, so they are listed.</summary>
    public static bool IsNameOf(string text, int line, int column)
    {
        var offset = SourceText.Offset(text, line, column);
        var lineStart = text.LastIndexOf('\n', Math.Max(0, offset - 1)) + 1;
        return text.AsSpan(lineStart, offset - lineStart).Contains("nameof(", StringComparison.Ordinal);
    }

    // A tuple built from the renamed member ((a.Id, a.Title)) took its element name from it, so after the rename its element is the new name and a later use
    // of the old element name fails on the tuple type: that use follows the rename as well.
    private static bool IsInferredTupleUse(string message, MemberRenameRequest request, string member) =>
        Regex.IsMatch(message, @"^'\([^']*\b" + Regex.Escape(request.NewName) + @"\b[^']*\)' does not contain a definition for " + member);

    private static string KeepJsonName(string text, int at, string attribute) => Usings.Ensure(text.Insert(at, attribute), JsonNamespace);

    private static string Attribute(string jsonName, string target) => "[" + target + "JsonPropertyName(\"" + jsonName + "\")]";

    private static string Indent(string text, int offset)
    {
        var lineStart = text.LastIndexOf('\n', Math.Max(0, offset - 1)) + 1;
        return text[lineStart..offset];
    }

    private static string Replace(string text, int offset, int length, string replacement) => text[..offset] + replacement + text[(offset + length)..];

    private static bool IsWordAt(string text, int offset, string word) =>
        offset >= 0 && offset + word.Length <= text.Length
        && string.CompareOrdinal(text, offset, word, 0, word.Length) == 0
        && (offset == 0 || !IsIdentifierChar(text[offset - 1]))
        && (offset + word.Length == text.Length || !IsIdentifierChar(text[offset + word.Length]));

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    // An anonymous object member with no name of its own (new { album.Id }) takes its name from the member; the rename must not change it.
    private static int? AnonymousMemberStart(string text, int offset)
    {
        var token = CSharpSyntaxTree.ParseText(text).GetRoot().FindToken(offset);
        var declarator = token.Parent?.AncestorsAndSelf().OfType<AnonymousObjectMemberDeclaratorSyntax>().FirstOrDefault();
        return declarator is { NameEquals: null } && declarator.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier == token ? declarator.SpanStart : null;
    }
}
