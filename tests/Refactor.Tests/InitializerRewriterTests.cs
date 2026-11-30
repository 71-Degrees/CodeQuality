/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using System.IO;
using CodeQuality.Refactor;

namespace CodeQuality.Refactor.Tests;

public sealed class InitializerRewriterTests
{
    private static readonly InitializerRequest Question = new("Question", "QuestionId", "QuestionId.New()");

    [Fact]
    public void A_multi_line_initializer_gets_the_new_assignment_on_its_own_line_above_the_first_entry()
    {
        var source = "var q = new Question\n{\n    Text = \"a\",\n};";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal("var q = new Question\n{\n    QuestionId = QuestionId.New(),\n    Text = \"a\",\n};", result.Text);
        Assert.Equal(1, result.Changed);
    }

    [Fact]
    public void A_multi_line_initializer_keeps_crlf_line_endings()
    {
        var source = "var q = new Question\r\n{\r\n    Text = \"a\",\r\n};";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal("var q = new Question\r\n{\r\n    QuestionId = QuestionId.New(),\r\n    Text = \"a\",\r\n};", result.Text);
    }

    [Fact]
    public void A_single_line_initializer_gets_the_assignment_inline_as_the_first_entry()
    {
        var source = "var q = new Question { Text = \"a\" };";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal("var q = new Question { QuestionId = QuestionId.New(), Text = \"a\" };", result.Text);
    }

    [Fact]
    public void An_empty_initializer_is_filled_with_the_assignment()
    {
        var source = "var q = new Question { };";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal("var q = new Question { QuestionId = QuestionId.New() };", result.Text);
    }

    [Fact]
    public void A_creation_without_an_initializer_gets_one()
    {
        var source = "var q = new Question();";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal("var q = new Question() { QuestionId = QuestionId.New() };", result.Text);
        Assert.Equal(1, result.Changed);
    }

    [Fact]
    public void A_creation_that_already_sets_the_member_is_left_alone()
    {
        var source = "var q = new Question { QuestionId = id, Text = \"a\" };";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal(source, result.Text);
        Assert.Equal(0, result.Changed);
        Assert.Equal(1, result.AlreadySet);
    }

    [Fact]
    public void Setting_the_member_on_a_nested_object_does_not_count_as_setting_it()
    {
        var source = "var q = new Question { Options = new Option { QuestionId = id } };";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal(1, result.Changed);
        Assert.Equal("var q = new Question { QuestionId = QuestionId.New(), Options = new Option { QuestionId = id } };", result.Text);
    }

    [Fact]
    public void A_target_typed_new_is_reported_by_line_and_not_changed()
    {
        var source = "Question a = new();\nvar b = 1;\nQuestion c = new() { Text = \"x\" };";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal(source, result.Text);
        Assert.Equal(0, result.Changed);
        Assert.Equal(new[] { 1, 3 }, result.TargetTypedLines);
    }

    [Fact]
    public void A_qualified_type_name_matches_on_its_rightmost_name()
    {
        var source = "var q = new Some.Namespace.Question { Text = \"a\" };";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal("var q = new Some.Namespace.Question { QuestionId = QuestionId.New(), Text = \"a\" };", result.Text);
    }

    [Fact]
    public void Another_type_with_a_similar_name_is_not_touched()
    {
        var source = "var q = new QuestionSet { Text = \"a\" };";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal(source, result.Text);
        Assert.Equal(0, result.Changed);
    }

    [Fact]
    public void Nested_creations_inside_a_collection_inside_another_initializer_are_each_handled_once()
    {
        var source = "var quiz = new Quiz { Questions = new List<Question> { new Question { Text = \"a\" }, new Question() } };";

        var result = InitializerRewriter.Rewrite(source, Question);

        Assert.Equal(2, result.Changed);
        Assert.Equal(
            "var quiz = new Quiz { Questions = new List<Question> { new Question { QuestionId = QuestionId.New(), Text = \"a\" }, new Question() { QuestionId = QuestionId.New() } } };",
            result.Text);
    }

    [Fact]
    public void A_source_with_a_syntax_error_is_refused()
    {
        var source = "var q = new Question { Text = ;";

        Assert.Throws<InvalidDataException>(() => InitializerRewriter.Rewrite(source, Question));
    }

    [Fact]
    public void Razor_creations_are_found_only_inside_code_blocks()
    {
        var razor = "@page \"/x\"\n@code {\n    var q = new Question { Text = \"a\" };\n}\n<p>new Question</p>\n";

        var lines = RazorCodeBlocks.CreationLines(razor, "Question");

        Assert.Equal(new[] { 3 }, lines);
    }
}
