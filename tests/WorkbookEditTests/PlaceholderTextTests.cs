using LoadTestingTool.Editing;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>Names like _ctl00_main_ in the ids and attributes of a real web page are text, not variables.</summary>
public class PlaceholderTextTests
{
    [Theory]
    [InlineData("await page.Locator(\"#_ctl00_main_\").ClickAsync();")]
    [InlineData("await page.Locator(\"[id='_ngcontent_abc_']\").FillAsync(\"x\");")]
    [InlineData("var a = @\"#_x_\"; var b = $\"#_y_{1}\"; var c = '_'; // _comment_ here\nvar d = 1; /* _block_ */")]
    public void A_name_inside_text_or_a_comment_is_left_alone(string code)
    {
        Assert.Equal(code, CSharpScriptStepExecutor.ExpandRuntimePlaceholders(code));
        Assert.Equal(code, ScriptTemplates.ExpandPlaceholders(code));
        Assert.Empty(ScriptTemplates.ParametersUsed(code));
    }

    [Fact]
    public void A_name_that_is_code_or_a_whole_string_is_a_variable()
    {
        var code = "var user = \"_user_\";\nawait page.Locator(\"#_ctl00_main_\").FillAsync(_password_);";
        var expanded = CSharpScriptStepExecutor.ExpandRuntimePlaceholders(code);
        Assert.Contains("var user = (Runtime.Get(\"user\")?.ToString() ?? \"_user_\");", expanded);   // no value: the text stays
        Assert.Contains("\"#_ctl00_main_\"", expanded);
        Assert.Contains("FillAsync(Runtime.Get(\"password\"))", expanded);
        Assert.Equal(["user", "password"], ScriptTemplates.ParametersUsed(code));
    }

    [Fact]
    public void A_script_template_keeps_a_name_that_is_no_column_but_a_request_must_have_its_variables()
    {
        var variables = new Dictionary<string, string> { ["user"] = "anna" };
        var code = "var user = \"_user_\";\nawait page.Locator(\"#_ctl00_main_\").ClickAsync();";
        Assert.Equal("var user = \"anna\";\nawait page.Locator(\"#_ctl00_main_\").ClickAsync();", TemplateRenderer.Render(code, "text/plain", variables, ignoreUnknown: true));
        Assert.Throws<InvalidDataException>(() => TemplateRenderer.Render(code, "text/plain", variables));   // an HTTP body: a missing variable is a mistake worth reporting
    }
}
