/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */
using CodeQuality.Refactor;

namespace Refactor.Tests;

/// <summary>rename-member's pure parts: the declaration, which compiler errors are uses, and the fix at the compiler's position.</summary>
public sealed class MemberRenameTests
{
    private static readonly MemberRenameRequest Request = new("Album", "Id", "AlbumId", "Id");

    [Fact]
    public void AProperty_IsRenamed_AndKeepsItsJsonName()
    {
        const string text = "namespace N;\n\npublic sealed record Album\n{\n    /// <summary>The id.</summary>\n    public string Id { get; init; } = \"x\";\n}\n";

        var renamed = MemberRename.RenameDeclaration(text, Request)!;

        Assert.Contains("using System.Text.Json.Serialization;", renamed, StringComparison.Ordinal);
        Assert.Contains("    /// <summary>The id.</summary>\n    [JsonPropertyName(\"Id\")]\n    public string AlbumId { get; init; }", renamed, StringComparison.Ordinal);
    }

    [Fact]
    public void ARecordParameter_IsRenamed_WithAPropertyTargetedJsonName()
    {
        const string text = "namespace N;\npublic sealed record Album(string Id, string Title);\n";

        var renamed = MemberRename.RenameDeclaration(text, Request)!;

        Assert.Contains("record Album([property: JsonPropertyName(\"Id\")] string AlbumId, string Title)", renamed, StringComparison.Ordinal);
    }

    [Fact]
    public void AnotherTypesId_IsNotTouched() =>
        Assert.Null(MemberRename.RenameDeclaration("namespace N;\npublic sealed record Shop(string Id);\n", Request));

    [Theory]
    [InlineData("CS1061", "'Album' does not contain a definition for 'Id' and no accessible extension method 'Id' accepting a first argument of type 'Album' could be found", true)]
    [InlineData("CS1061", "'CrateDigger.Core.Crates.Album' does not contain a definition for 'Id' and no accessible extension method", true)]
    [InlineData("CS0117", "'Album' does not contain a definition for 'Id'", true)]
    [InlineData("CS1739", "The best overload for 'Album' does not have a parameter named 'Id'", true)]
    [InlineData("CS1061", "'Shop' does not contain a definition for 'Id'", false)]
    [InlineData("CS1061", "'Album' does not contain a definition for 'Identity'", false)]
    [InlineData("CS0246", "The type or namespace name 'Album' could not be found", false)]
    [InlineData("CS1061", "'(string AlbumId, string CatalogId)' does not contain a definition for 'Id' and no accessible extension method", true)]
    [InlineData("CS1061", "'(string Id2, string CatalogId)' does not contain a definition for 'Id'", false)]
    public void OnlyUsesOfTheRenamedMember_AreTheCommandsErrors(string rule, string message, bool expected) =>
        Assert.Equal(expected, MemberRename.Concerns(new BuildError(rule, "C:\\x\\A.cs", 1, 1, message), Request, new HashSet<string>()));

    [Fact]
    public void AnUnqualifiedUse_CountsOnlyInTheTypesOwnFile()
    {
        var error = new BuildError("CS0103", "C:\\x\\Album.cs", 1, 1, "The name 'Id' does not exist in the current context");

        Assert.True(MemberRename.Concerns(error, Request, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "C:\\x\\Album.cs" }));
        Assert.False(MemberRename.Concerns(error, Request, new HashSet<string>()));
    }

    [Fact]
    public void AUse_IsRenamedAtTheCompilersPosition()
    {
        const string text = "class C { string F(Album a) => a.Id + a.Identity; }";

        Assert.Equal("class C { string F(Album a) => a.AlbumId + a.Identity; }", MemberRename.FixAt(text, 1, 34, Request, isCSharp: true));
    }

    [Fact]
    public void ANullConditionalUse_ReportedAtItsDot_IsRenamed() =>
        Assert.Equal("var id = a?.AlbumId;", MemberRename.FixAt("var id = a?.Id;", 1, 12, Request, isCSharp: true));

    [Fact]
    public void APositionThatIsNotTheOldName_IsLeftForAPerson() =>
        Assert.Null(MemberRename.FixAt("class C { string F(Album a) => a.Identity; }", 1, 34, Request, isCSharp: true));

    [Fact]
    public void AnAnonymousObjectMember_KeepsItsName_SoNoJsonAnswerChanges()
    {
        const string text = "class C { object F(Album a) => new { a.Id, a.Title }; }";

        Assert.Equal("class C { object F(Album a) => new { Id = a.AlbumId, a.Title }; }", MemberRename.FixAt(text, 1, 40, Request, isCSharp: true));
    }

    [Fact]
    public void ANameOfUse_IsSpotted() => Assert.True(MemberRename.IsNameOf("var key = nameof(Album.Id);", 1, 24));
}
