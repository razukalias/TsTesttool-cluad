using System.Text.Json;
using LoadTestingTool.Execution.Agents;
using Xunit;

namespace WorkbookEditTests;

public class AgentTests
{
    private static readonly string[] Rows = ["1", "2", "3"];

    [Theory]
    [InlineData("items", false)]
    [InlineData("rows", false)]
    [InlineData("iterations", false)]
    [InlineData("items", true)]
    public void The_parts_together_are_every_row_and_iteration_once(string by, bool sequential)
    {
        var all = new List<(string, int)>();
        for (var k = 0; k < 4; k++) all.AddRange(new RowShare(k, 4, by).Filter(Rows, 5, sequential));
        Assert.Equal(15, all.Count);
        Assert.Equal(15, all.Distinct().Count());
    }

    [Fact]
    public void Sequential_runs_keep_the_iterations_of_a_row_together_and_by_iterations_gives_each_part_its_own_iterations()
    {
        var part = new RowShare(1, 2, "items").Filter(Rows, 3, sequential: true);
        Assert.All(part, u => Assert.Equal("2", u.Item1));
        Assert.Equal([1, 2, 3], part.Select(u => u.Item2));
        var iterations = new RowShare(0, 2, "iterations").Filter(Rows, 4, sequential: false);
        Assert.Equal([1, 3], iterations.Select(u => u.Item2).Distinct().Order());
    }

    [Theory]
    [InlineData("4/4")] [InlineData("x")] [InlineData("1/0")]
    public void A_wrong_part_is_refused(string text) => Assert.Throws<ArgumentException>(() => RowShare.Parse(text, "items"));

    [Fact]
    public void The_agents_get_the_run_choices_but_not_the_paths_and_ids_of_this_pc()
    {
        var kept = LoadTestingTool.Program.PassThroughForAgents(["--config", "c.json", "--instance", "A", "--testcases", "1,2", "--environments", "local", "--results", "R", "--run-id", "x", "--rerun", "--set", "TOKEN=1", "--ui-launch-id", "u"]);
        Assert.Equal(["--testcases", "1,2", "--environments", "local", "--rerun", "--set", "TOKEN=1"], kept);
    }

    [Fact]
    public void Only_agents_that_spoke_lately_are_online_and_a_job_is_taken_once()
    {
        var root = Path.Combine(Path.GetTempPath(), "share-" + Guid.NewGuid().ToString("N"));
        try
        {
            var share = new AgentShare(root);
            AgentShare.WriteWhole(share.AgentFile("VM1"), JsonSerializer.Serialize(new AgentStatus { Name = "VM1", Version = AgentShare.Version, LastSeen = DateTimeOffset.UtcNow }, AgentShare.Json));
            AgentShare.WriteWhole(share.AgentFile("VM2"), JsonSerializer.Serialize(new AgentStatus { Name = "VM2", Version = AgentShare.Version, LastSeen = DateTimeOffset.UtcNow.AddMinutes(-5) }, AgentShare.Json));
            Assert.Equal(["VM1"], share.Agents().Select(a => a.Name));
            Assert.Equal(2, share.Agents(all: true).Count);
            var claim = Path.Combine(root, "part-000.taken");
            using (new FileStream(claim, FileMode.CreateNew)) { }
            Assert.Throws<IOException>(() => new FileStream(claim, FileMode.CreateNew));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
