using System.Text.Json;
using LoadTestingTool.MockServer;
using Xunit;

namespace WorkbookEditTests;

/// <summary>A mock server saved as a settings file plus a routes folder (payload files in a folder per path segment) and read back.</summary>
public class RoutesFolderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "routes-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    private static string Key(MockRoute r, int n) => r.Method.ToUpperInvariant() + " " + MockRouteFolder.Normalize(r.Path) + " #" + n;
    private static Dictionary<string, MockRoute> ByKey(IEnumerable<MockRoute> routes)
    {
        var counts = new Dictionary<string, int>(); var map = new Dictionary<string, MockRoute>();
        foreach (var r in routes) { var basis = r.Method.ToUpperInvariant() + " " + MockRouteFolder.Normalize(r.Path); counts[basis] = counts.GetValueOrDefault(basis) + 1; map[Key(r, counts[basis])] = r; }
        return map;
    }
    private static string Same(MockRoute r) => JsonSerializer.Serialize(r);

    [Fact]
    public void A_server_with_a_site_and_an_api_is_saved_as_files_and_read_back_the_same()
    {
        var config = new MockServerConfig { Name = "All", Port = 8123, BasePath = "/api/v1" };
        config.Routes.AddRange(MockTestSite.Routes());
        config.Routes.AddRange(MockFramesetSite.Routes());
        config.Routes.Add(new MockRoute { Name = "orders: list", Method = "GET", Path = "/orders", Response = new MockResponse { Body = "[{\"id\":1}]" } });
        config.Routes.Add(new MockRoute { Name = "orders: get one", Method = "GET", Path = "/orders/{id}", Response = new MockResponse { Body = "{\"id\":\"{{path.id}}\"}", Headers = [new MockHeader { Name = "X-A", Value = "1" }], DelayMs = 20 } });
        config.Routes.Add(new MockRoute { Name = "orders: get 404", Method = "GET", Path = "/orders/{id}", Conditions = [new MockCondition { Source = "path", Name = "id", Op = "equals", Value = "0" }], Response = new MockResponse { Status = 404, Body = "{}" } });
        config.Routes.Add(new MockRoute { Name = "soap", Method = "POST", Path = "/Orders.svc", Response = new MockResponse { ContentType = "application/soap+xml", Body = "<a/>" }, Sequence = [new MockResponse { Status = 500, Body = "x" }], FailurePercent = 5, Enabled = false });
        config.Routes.Add(new MockRoute { Method = "ANY", Path = "/files/**", Response = new MockResponse { Body = "rest" } });
        config.Routes.Add(new MockRoute { Method = "GET", Path = "/", Response = new MockResponse { ContentType = "text/html", Body = "<h1>root</h1>" } });
        var file = Path.Combine(_folder, "mockserver.json");
        config.Save(file);

        var settings = File.ReadAllText(file);
        Assert.DoesNotContain("Routes", settings);   // the settings only
        Assert.Contains("8123", settings);
        var routesFolder = Path.Combine(_folder, "routes");
        Assert.Equal("[{\"id\":1}]", File.ReadAllText(Path.Combine(routesFolder, "orders", "GET.json")));
        Assert.True(File.Exists(Path.Combine(routesFolder, "orders", "{id}", "GET.json")));
        Assert.True(File.Exists(Path.Combine(routesFolder, "orders", "{id}", "GET~2.json")));
        Assert.True(File.Exists(Path.Combine(routesFolder, "framesite", "top", "GET.html")));
        Assert.True(File.Exists(Path.Combine(routesFolder, "framesite", "card", "header", "GET.html")));
        Assert.True(File.Exists(Path.Combine(routesFolder, "files", "_rest", "ANY.json")));
        Assert.True(File.Exists(Path.Combine(routesFolder, "Orders.svc", "POST.route.json")));
        Assert.False(File.Exists(Path.Combine(routesFolder, "orders", "GET.route.json")) && !File.ReadAllText(Path.Combine(routesFolder, "orders", "GET.route.json")).Contains("name"));   // a route.json only holds what the names cannot say
        Assert.Contains("<h1>root</h1>", File.ReadAllText(Path.Combine(routesFolder, "GET.html")));

        var loaded = MockServerConfig.Load(file);
        Assert.Equal("All", loaded.Name); Assert.Equal(8123, loaded.Port); Assert.Equal("/api/v1", loaded.BasePath);
        var before = ByKey(config.Routes); var after = ByKey(loaded.Routes);
        Assert.Equal(before.Keys.OrderBy(k => k), after.Keys.OrderBy(k => k));
        foreach (var (key, route) in before) Assert.True(Same(route) == Same(after[key]), key + "\n" + Same(route) + "\n" + Same(after[key]));
    }

    [Fact]
    public void Routes_that_are_taken_away_lose_their_files_and_other_files_stay()
    {
        var config = new MockServerConfig { Name = "S" };
        config.Routes.Add(new MockRoute { Method = "GET", Path = "/a/b", Response = new MockResponse { Body = "{}" } });
        config.Routes.Add(new MockRoute { Method = "GET", Path = "/c", Response = new MockResponse { Body = "{}" } });
        var file = Path.Combine(_folder, "mockserver.json");
        config.Save(file);
        File.WriteAllText(Path.Combine(_folder, "routes", "a", "notes.md"), "mine");
        config.Routes.RemoveAt(1);
        config.Routes[0].Response.ContentType = "text/html"; config.Routes[0].Response.Body = "<p/>";
        config.Save(file);
        Assert.False(Directory.Exists(Path.Combine(_folder, "routes", "c")));   // the empty folder goes too
        Assert.False(File.Exists(Path.Combine(_folder, "routes", "a", "b", "GET.json")));
        Assert.True(File.Exists(Path.Combine(_folder, "routes", "a", "b", "GET.html")));
        Assert.True(File.Exists(Path.Combine(_folder, "routes", "a", "notes.md")));
        Assert.Single(MockServerConfig.Load(file).Routes);
    }

    [Fact]
    public void A_person_can_write_the_files_by_hand_and_the_most_specific_route_comes_first()
    {
        var routes = Path.Combine(_folder, "routes");
        Directory.CreateDirectory(Path.Combine(routes, "api", "orders", "_id")); Directory.CreateDirectory(Path.Combine(routes, "api", "orders", "new")); Directory.CreateDirectory(Path.Combine(routes, "api", "_rest"));
        File.WriteAllText(Path.Combine(routes, "api", "orders", "_id", "GET.json"), "{\"one\":true}");
        File.WriteAllText(Path.Combine(routes, "api", "orders", "new", "POST.xml"), "<new/>");
        File.WriteAllText(Path.Combine(routes, "api", "_rest", "ANY.txt"), "else");
        File.WriteAllText(Path.Combine(routes, "api", "orders", "README.md"), "not a route");
        File.WriteAllText(Path.Combine(routes, "api", "orders", "new", "POST.route.json"), "{\"name\":\"create\",\"response\":{\"status\":201,\"headers\":[{\"name\":\"Location\",\"value\":\"/x\"}]}}");
        var read = MockRouteFolder.Read(routes);
        Assert.Equal(["/api/orders/new", "/api/orders/{id}", "/api/**"], read.Select(r => r.Path));
        Assert.Equal("create", read[0].Name); Assert.Equal(201, read[0].Response.Status); Assert.Equal("text/xml; charset=utf-8", read[0].Response.ContentType); Assert.Equal("Location", read[0].Response.Headers[0].Name);
        Assert.Equal("GET", read[1].Method); Assert.Equal("application/json", read[1].Response.ContentType);
        Assert.Equal("ANY", read[2].Method);
    }

    [Fact]
    public void The_order_of_routes_with_the_same_path_is_kept()
    {
        var config = new MockServerConfig { Name = "S" };
        config.Routes.Add(new MockRoute { Name = "second", Method = "ANY", Path = "/x", Response = new MockResponse { Body = "2" } });
        config.Routes.Add(new MockRoute { Name = "first", Method = "GET", Path = "/x", Response = new MockResponse { Body = "1" } });
        var file = Path.Combine(_folder, "mockserver.json");
        config.Save(file);
        Assert.Equal(["second", "first"], MockServerConfig.Load(file).Routes.Select(r => r.Name));   // ANY was put first by hand: _order.json says so
    }

    [Fact]
    public void A_server_file_that_is_not_called_mockserver_has_its_own_routes_folder()
    {
        Assert.EndsWith(Path.Combine("x", "routes"), MockRouteFolder.FolderFor(Path.Combine("x", "MockServer.json")));
        Assert.EndsWith(Path.Combine("x", "Shop.routes"), MockRouteFolder.FolderFor(Path.Combine("x", "Shop.json")));
    }

    [Fact]
    public async Task The_watcher_reports_a_changed_payload_file_but_not_what_the_program_writes_itself()
    {
        var routes = Path.Combine(_folder, "routes"); Directory.CreateDirectory(Path.Combine(routes, "a"));
        File.WriteAllText(Path.Combine(routes, "a", "GET.json"), "1");
        var count = 0;
        using var watcher = new MockRoutesWatcher(routes, () => Interlocked.Increment(ref count), 150);
        File.WriteAllText(Path.Combine(routes, "a", "GET.json"), "2");
        for (var i = 0; i < 50 && count == 0; i++) await Task.Delay(100);
        Assert.True(count >= 1);
        var seen = count;
        watcher.IgnoreFor(TimeSpan.FromSeconds(2));
        File.WriteAllText(Path.Combine(routes, "a", "GET.json"), "3");
        await Task.Delay(900);
        Assert.Equal(seen, count);
    }

    [Fact]
    public async Task The_ready_made_frameset_server_folder_is_served_from_its_files()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LoadTestingTool.sln"))) dir = dir.Parent;
        var config = MockServerConfig.Load(Path.Combine(dir!.FullName, "samples", "mock-servers", "Frameset site", "mockserver.json"));
        config.Port = MockServerHost.FreePort();
        using var host = new MockServerHost(config);
        host.Start();
        using var http = new HttpClient();
        var frameset = await http.GetStringAsync($"http://127.0.0.1:{config.Port}/framesite");
        Assert.Contains("<frameset", frameset);
        Assert.Contains("TOP_FRAME", frameset);
        var card = await http.GetAsync($"http://127.0.0.1:{config.Port}/framesite/card/header?id=7");
        Assert.Equal(System.Net.HttpStatusCode.OK, card.StatusCode);
        Assert.StartsWith("text/html", card.Content.Headers.ContentType!.ToString());
        Assert.Contains("Card header", await card.Content.ReadAsStringAsync());
    }
}
