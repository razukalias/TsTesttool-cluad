using LoadTestingTool.Editing;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

public class InlineIfTests
{
    // the stand-in for reference resolution: the test gives the values a run would have
    private static string Expand(string cell, Dictionary<string, string>? values = null)
        => InlineIf.Expand(cell, c => values is null ? c : values.Aggregate(c, (text, pair) => text.Replace(pair.Key, pair.Value)));

    [Theory]
    [InlineData("<if(1 eq 1; yes; no)>", "yes")]
    [InlineData("<if(1 eq 2; yes; no)>", "no")]
    [InlineData("<if(1 eq 2; yes)>", "")]                                         // no else: nothing
    [InlineData("<if(1 eq 2; A; 2 eq 2; B; C)>", "B")]                            // else if
    [InlineData("<if(1 eq 2; A; 2 eq 3; B; C)>", "C")]                            // else
    [InlineData("<if(5 gt 3 and 2 lt 4; \"a;b\"; no)>", "a;b")]                   // and, and a value with a semicolon in quotes
    [InlineData("pre <if(1 eq 1; x; y)> post <if(1 eq 2; x; y)>", "pre x post y")]
    [InlineData("<if(1 eq 1; <if(2 eq 3; a; b)>; z)>", "b")]                      // nested
    [InlineData("plain text", "plain text")]
    public void The_first_true_condition_gives_its_value(string cell, string expected) => Assert.Equal(expected, Expand(cell));

    [Fact]
    public void Conditions_see_the_values_and_the_branches_that_are_not_chosen_are_never_read()
    {
        var values = new Dictionary<string, string> { ["<From_response_A.status_r>"] = "PAID" };
        Assert.Equal("200", Expand("<if(<From_response_A.status_r> eq PAID; 200; <From_response_A.status_r> eq NEW; 201; 400)>", values));
        // the unchosen branch holds a reference that would not resolve: it is left alone
        Assert.Equal("fine", Expand("<if(1 eq 1; fine; <From_response_Nope.x_r>)>"));
    }

    [Theory]
    [InlineData("prod", "https://live")]
    [InlineData("qa", "https://qa-host")]
    public void The_environment_and_variables_can_be_used_in_a_condition(string environment, string expected)
    {
        var context = new LoadTestingTool.Domain.ExecutionContext();
        context.Set("env", environment, LoadTestingTool.Domain.VariableScope.Iteration);
        Assert.Equal(expected, InlineIf.Expand("<if(_env_ eq prod; https://live; https://qa-host)>", c => context.Resolve(c)));
    }

    [Theory]
    [InlineData("<if(1 eq 1; x)")]
    [InlineData("<if(1 eq 1)>")]
    [InlineData("<if(1 foo 1; a; b)>")]
    public void A_broken_if_says_what_is_wrong(string cell) => Assert.Throws<InvalidDataException>(() => Expand(cell));

    [Fact]
    public void An_if_in_a_cell_is_one_part_with_its_references_inside_and_is_written_back_unchanged()
    {
        var cell = "id-<if(<From_request_kind_r> eq A; <From_response_S.id_r>; none)>-end";
        var parts = ValueParts.Parse(cell);
        Assert.Equal([ValuePartKind.Text, ValuePartKind.If, ValuePartKind.Text], parts.Select(p => p.Kind));
        Assert.Equal("<if(<From_request_kind_r> eq A; <From_response_S.id_r>; none)>", parts[1].Raw);
        Assert.Equal(cell, ValueParts.Format(parts));
        Assert.StartsWith("if ", parts[1].Label);
    }

    [Fact]
    public void Inline_or_and_are_written_and_a_value_holding_the_marker_falls_back_to_the_tag()
    {
        Assert.Equal("{or} 201", AssertionAlternatives.InlineText(true, "eq", "201", "eq"));
        Assert.Equal("{and} {contains}1", AssertionAlternatives.InlineText(false, "contains", "1", "eq"));
        Assert.Equal("{or} <From_response_B.y_r>", AssertionAlternatives.InlineText(true, "eq", "<From_response_B.y_r>", "eq"));
        Assert.Equal("<or: a {or} b>", AssertionAlternatives.InlineText(true, "eq", "a {or} b", "eq"));
        var (primary, extra) = AssertionAlternatives.Parse("200 " + AssertionAlternatives.InlineText(true, "eq", "201", "eq") + " " + AssertionAlternatives.InlineText(false, "gt", "5", "eq"), "eq");
        Assert.Equal("200", primary);
        Assert.Equal([(true, "eq", "201"), (false, "gt", "5")], extra.Select(a => (a.IsOr, a.Verb, a.Value)));
    }
}
