using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Microsoft.Playwright;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A file field that takes several files (&lt;input type=file multiple&gt;): the recorder lets the person choose several, records them as one upload, and the script sets them all.</summary>
public class MultiUploadTests
{
    private static readonly RecordedLocator Field = new("label", "Attachments", "", []);
    private static bool HasChrome => File.Exists("/opt/google/chrome/chrome");

    [Fact]
    public void Several_files_are_one_line_with_a_list_and_one_file_stays_as_before()
    {
        var several = new RecordedAction("upload", Field, @"C:\files\a.pdf|C:\files\b.png");
        Assert.Contains(@"SetInputFilesAsync(new[] { ""C:\\files\\a.pdf"", ""C:\\files\\b.png"" })", BrowserCode.Line(several));
        Assert.StartsWith("Upload the files 'a.pdf', 'b.png'", several.Describe());
        Assert.StartsWith("Upload the file ", new RecordedAction("upload", Field, @"C:\files\a.pdf").Describe());
        Assert.Contains(@"SetInputFilesAsync(""C:\\files\\a.pdf"")", BrowserCode.Line(new RecordedAction("upload", Field, @"C:\files\a.pdf")));
        Assert.Contains("Files(Runtime.Text(\"files\"))", BrowserCode.Line(new RecordedAction("upload", Field, "", Column: "files")));   // a data cell can hold several: a.pdf|b.png
    }

    [Fact]
    public void Files_splits_a_cell_and_finds_short_paths_in_the_workspace()
    {
        var root = Directory.CreateTempSubdirectory("multi").FullName;
        File.WriteAllText(Path.Combine(root, "a.txt"), "a");
        var globals = new BrowserGlobals { Runtime = null!, page = null!, context = null!, browser = null!, BaselineFolder = Path.Combine(root, "Baselines") };
        Assert.Equal([Path.Combine(root, "a.txt"), "/elsewhere/b.txt"], globals.Files(" a.txt | /elsewhere/b.txt\n"));
        Assert.Empty(globals.Files(""));
    }

    [Fact]
    public async Task The_recorder_takes_several_files_for_a_multiple_field_and_the_script_sets_them_again()
    {
        if (!HasChrome) return;
        var dir = Directory.CreateTempSubdirectory("multi").FullName;
        var a = Path.Combine(dir, "a.txt"); var b = Path.Combine(dir, "b.txt");
        File.WriteAllText(a, "a"); File.WriteAllText(b, "b");
        using var pw = await Playwright.CreateAsync();
        await using var browser = await pw.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-sandbox"] });
        var context = await browser.NewContextAsync();
        var asked = new List<bool>();
        await using var recorder = new BrowserRecorder { AskFile = several => { asked.Add(several); return Task.FromResult<IReadOnlyList<string>?>([a, b]); } };
        var actions = new List<RecordedAction>();
        recorder.Recorded += x => { lock (actions) actions.Add(x); };
        await recorder.AttachAsync(context);
        var page = await context.NewPageAsync();
        const string html = "<div style='height:160px'></div><label for=f>Attachments</label><input id=f type=file multiple><br><br><label for=g>Photo</label><input id=g type=file><p id=n></p>"
            + "<script>for (const id of ['f','g']) document.getElementById(id).addEventListener('change', e => document.getElementById('n').textContent += id + ':' + e.target.files.length + ' ');</script>";
        await page.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString(html));
        await page.WaitForFunctionAsync("() => !!window.__tstHook");
        await page.ClickAsync("#f");
        try { await page.WaitForFunctionAsync("() => document.getElementById('n').textContent.includes('f:')", null, new() { Timeout = 8000 }); }
        catch (TimeoutException) { Assert.Fail($"asked={asked.Count} actions={string.Join(",", actions.Select(x => x.Kind))} n={await page.InnerTextAsync("#n")}"); }
        await page.ClickAsync("#g");
        await page.WaitForFunctionAsync("() => document.getElementById('n').textContent.includes('g:')");
        Assert.Equal([true, false], asked);   // the box allows several only for the multiple field
        Assert.Equal("f:2 g:1 ", await page.InnerTextAsync("#n") + " ");
        var uploads = await WaitFor(actions, 2);
        Assert.Equal($"{a}|{b}", uploads[0].Value);
        Assert.Equal(a, uploads[1].Value);   // one file for a single field

        // the recorded line sets both files again
        var line = BrowserCode.Line(uploads[0]);
        Assert.Contains("new[] {", line);
        var replay = await browser.NewPageAsync();
        await replay.GotoAsync("data:text/html;charset=utf-8," + Uri.EscapeDataString(html));
        await replay.Locator("#f").SetInputFilesAsync(BrowserCode.FilesIn(uploads[0].Value));
        Assert.Equal("f:2", (await replay.InnerTextAsync("#n")).Trim());
    }

    private static async Task<List<RecordedAction>> WaitFor(List<RecordedAction> actions, int count)
    {
        for (var i = 0; i < 50; i++)
        {
            lock (actions) { var found = actions.Where(x => x.Kind == "upload").ToList(); if (found.Count >= count) return found; }
            await Task.Delay(100);
        }
        lock (actions) return actions.Where(x => x.Kind == "upload").ToList();
    }
}
