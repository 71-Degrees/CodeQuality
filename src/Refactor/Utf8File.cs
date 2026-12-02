/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */
using System.Text;

namespace CodeQuality.Refactor;

/// <summary>Reading and writing a source file as UTF-8 while keeping whether it starts with a byte-order mark, so a rewrite leaves the encoding as it was.</summary>
internal static class Utf8File
{
    private static readonly byte[] Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble();

    public static (string Text, bool HasBom) Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var hasBom = bytes.Take(Bom.Length).SequenceEqual(Bom);
        var start = hasBom ? Bom.Length : 0;
        return (Encoding.UTF8.GetString(bytes, start, bytes.Length - start), hasBom);
    }

    public static void Write(string path, string text, bool hasBom) => File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom));
}
