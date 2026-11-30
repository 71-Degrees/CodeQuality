/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using System.Text.RegularExpressions;

namespace CodeQuality.Refactor;

/// <summary>
/// Finds object creations of a type inside the <c>@code { }</c> blocks of a Razor file. Razor is not parsed by the C# parser, so these are only reported, never rewritten. Brace matching
/// does not read string literals, so a brace inside a string in a block can end it early.
/// </summary>
internal static partial class RazorCodeBlocks
{
    [GeneratedRegex(@"@code\s*\{")]
    private static partial Regex CodeBlockStart();

    /// <summary>The 1-based line of each <c>new TypeName</c> (array creations excluded) that sits inside a code block.</summary>
    public static IReadOnlyList<int> CreationLines(string text, string typeName)
    {
        var creation = new Regex($@"\bnew\s+(?:[A-Za-z_]\w*\s*\.\s*)*{Regex.Escape(typeName)}\b(?!\s*\[)");
        var lines = new List<int>();
        foreach (var (start, end) in CodeBlocks(text))
        {
            foreach (Match match in creation.Matches(text[start..end]))
            {
                lines.Add(SourceText.LineIndex(text, start + match.Index) + 1);
            }
        }

        return lines;
    }

    /// <summary>The span of each code block's content, from just after its opening brace to its matching closing brace.</summary>
    private static IEnumerable<(int Start, int End)> CodeBlocks(string text)
    {
        foreach (Match start in CodeBlockStart().Matches(text))
        {
            var open = start.Index + start.Length;
            yield return (open, MatchingBrace(text, open - 1));
        }
    }

    /// <summary>The offset of the brace that closes the one at <paramref name="open"/>, or the end of the text when it never closes.</summary>
    private static int MatchingBrace(string text, int open)
    {
        var depth = 0;
        for (var index = open; index < text.Length; index++)
        {
            depth += text[index] switch
            {
                '{' => 1,
                '}' => -1,
                _ => 0,
            };
            if (depth == 0)
            {
                return index;
            }
        }

        return text.Length;
    }
}
