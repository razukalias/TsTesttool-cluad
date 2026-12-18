using System.Net.Http.Headers;
using System.Text;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

public class ResponseTextTests
{
    [Fact]
    public async Task An_answer_with_an_unknown_character_set_is_still_read_as_text()
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes("Klart: åäö"));
        content.Headers.TryAddWithoutValidation("Content-Type", "text/html; charset=utf-8-nonsense");
        await Assert.ThrowsAsync<InvalidOperationException>(() => content.ReadAsStringAsync());   // what .NET does by itself
        Assert.Equal("Klart: åäö", await ResponseText.ReadAsync(content, CancellationToken.None));
    }

    [Fact]
    public void A_known_character_set_is_used_and_a_damaged_one_falls_back_to_utf8()
    {
        var latin1 = Encoding.Latin1.GetBytes("åäö");
        Assert.Equal("åäö", ResponseText.Decode(latin1, "iso-8859-1"));
        Assert.Equal("åäö", ResponseText.Decode(Encoding.UTF8.GetBytes("åäö"), "\"nonsense, utf-8\""));
    }
}
