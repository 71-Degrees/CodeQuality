/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

namespace CodeQuality.Common;

/// <summary>
/// Where a site keeps its static pages (plain HTML files with a TypeScript script each, no Blazor) and how the feature map finds their addresses. Every setting but
/// <see cref="Folder"/> has a default; an app without this section has no static pages and the map reads Razor only.
/// </summary>
public sealed class StaticPageSettings
{
    /// <summary>The client folder, relative to the root (for example <c>src/Site/client</c>). Pages, shared scripts, the layout and the script tests sit under it.</summary>
    public string Folder { get; init; } = string.Empty;

    /// <summary>The folder of page files (<c>&lt;page&gt;.html</c> with <c>&lt;page&gt;.ts</c> beside it), under <see cref="Folder"/>.</summary>
    public string Pages { get; init; } = "pages";

    /// <summary>The folder of script tests (<c>*.test.ts</c>), under <see cref="Folder"/>. Its files are not pages and not part of the markup.</summary>
    public string Tests { get; init; } = "tests";

    /// <summary>The files every page is drawn inside (the header and the menu), relative to <see cref="Folder"/>. Their links are on every page.</summary>
    public string[] Layout { get; init; } = [];

    /// <summary>What goes before the address a mapping names, by the name of the method that maps it (<c>"MapStaffPage": "/shops/{shopId}/"</c>).</summary>
    public Dictionary<string, string> Prefixes { get; init; } = new(StringComparer.Ordinal);

    /// <summary>The address of a page by its name, for a page whose mapping the code does not show plainly. Used only when the page has no other address.</summary>
    public Dictionary<string, string> Addresses { get; init; } = new(StringComparer.Ordinal);

    /// <summary>The C# test classes that run the script tests, selected whenever anything under <see cref="Folder"/> changes.</summary>
    public string[] RunBy { get; init; } = [];
}
