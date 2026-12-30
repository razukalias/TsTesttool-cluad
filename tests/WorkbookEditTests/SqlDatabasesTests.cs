using System.Text.Json;
using LoadTestingTool.Domain;
using LoadTestingTool.Execution;
using Xunit;

namespace WorkbookEditTests;

/// <summary>The SQL step on PostgreSQL and MySQL. They need a server: OTE_TEST_POSTGRES and OTE_TEST_MYSQL hold its connection string; without it these tests do nothing.</summary>
public class SqlDatabasesTests
{
    private static async Task<StepResult> Run(string provider, string connection, string sql, object? parameters = null, string type = "Text")
        => await new SqlStepExecutor(new FeatureConfig()).ExecuteAsync(new StepExecutionRequest { Step = new RequestStep { StepName = "Db", StepType = StepType.Sql, StepConfig = JsonSerializer.Serialize(new { Provider = provider, ConnectionString = connection, CommandType = type, Parameters = parameters ?? new { } }) }, Context = new LoadTestingTool.Domain.ExecutionContext(), WorkspaceRoot = Path.GetTempPath(), TemplateText = sql, CancellationToken = CancellationToken.None });
    private static JsonElement Json(StepResult r) { Assert.True(r.Succeeded, r.ErrorMessage); return JsonDocument.Parse(r.ResponseText).RootElement; }

    [Fact]
    public async Task PostgreSql_takes_text_for_every_type_and_gives_its_own_types_as_json()
    {
        if (Environment.GetEnvironmentVariable("OTE_TEST_POSTGRES") is not { Length: > 0 } db) return;
        Json(await Run("PostgreSQL", db, "drop table if exists ote_orders; create table ote_orders (id int primary key, total numeric(10,2), day date, open bool, ref uuid, tags text[], extra jsonb, span interval, at timestamptz, ip inet); "
            + "create or replace procedure ote_close(p_id int) language sql as $$ update ote_orders set open = false where id = p_id $$; create or replace function ote_add(a int, b int) returns int language sql as $$ select a + b $$;"));
        var added = Json(await Run("postgres", db, "insert into ote_orders values (@id, @total, @day, @open, @ref, array['a','b'], '{\"k\":1}', '1 day 02:00', now(), '10.0.0.1')", new { id = "17", total = "12.50", day = "2026-12-30", open = "true", @ref = "7b1c0f3e-0000-4000-8000-000000000001" }));
        Assert.Equal(1, added.GetProperty("rowsAffected").GetInt32());
        var row = Json(await Run("PostgreSQL", db, "select * from ote_orders where id = @id and total > @min", new Dictionary<string, object> { ["@id"] = "17", ["min"] = 5 }))[0];
        Assert.Equal(12.50m, row.GetProperty("total").GetDecimal()); Assert.StartsWith("2026-12-30", row.GetProperty("day").GetString()); Assert.True(row.GetProperty("open").GetBoolean());
        Assert.Equal("b", row.GetProperty("tags")[1].GetString()); Assert.Contains("\"k\"", row.GetProperty("extra").GetString()); Assert.Contains("10.0.0.1", row.GetProperty("ip").GetString());
        Json(await Run("PostgreSQL", db, "ote_close", new { p_id = 17 }, "StoredProcedure"));
        Assert.False(Json(await Run("PostgreSQL", db, "select open from ote_orders"))[0].GetProperty("open").GetBoolean());
        Assert.Equal(5, Json(await Run("PostgreSQL", db, "select ote_add(@a::int, @b::int) as sum", new { a = "2", b = "3" }))[0].GetProperty("sum").GetInt32());
        Assert.Equal(JsonValueKind.Null, Json(await Run("PostgreSQL", db, "select @x::text as x", new { x = (string?)null }))[0].GetProperty("x").ValueKind);
        Assert.Equal(1, Json(await Run("PostgreSQL", db, "delete from ote_orders")).GetProperty("rowsAffected").GetInt32());
        Assert.Contains("nope", (await Run("PostgreSQL", db, "select * from nope")).ErrorMessage);
    }

    [Fact]
    public async Task MySql_works_the_same_way()
    {
        if (Environment.GetEnvironmentVariable("OTE_TEST_MYSQL") is not { Length: > 0 } db) return;
        Json(await Run("MySQL", db, "drop table if exists ote_orders; create table ote_orders (id int primary key, total decimal(10,2), day date, open bool, name varchar(50))"));
        Assert.Equal(1, Json(await Run("mariadb", db, "insert into ote_orders values (@id, @total, @day, 1, @name)", new { id = "17", total = "12.50", day = "2026-12-30", name = "Åsa; 'x'" })).GetProperty("rowsAffected").GetInt32());
        var row = Json(await Run("MySQL", db, "select * from ote_orders where id = @id", new { id = "17" }))[0];
        Assert.Equal(12.50m, row.GetProperty("total").GetDecimal()); Assert.StartsWith("2026-12-30", row.GetProperty("day").GetString()); Assert.Equal("Åsa; 'x'", row.GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("select 1 from dual;", "select 1 from dual")]
    [InlineData("select case when 1=1 then 2 end from dual ;\n/\n", "select case when 1=1 then 2 end from dual")]
    [InlineData("select case when 1=1 then 2 end;", "select case when 1=1 then 2 end")]
    [InlineData("begin\n close_order(:id);\nend;\n/", "begin\n close_order(:id);\nend;")]
    [InlineData("-- why\ndeclare x int; begin null; end;", "-- why\ndeclare x int; begin null; end;")]
    public void Oracle_gets_one_statement_without_its_end_mark(string sql, string expected) => Assert.Equal(expected, SqlProviders.OracleText(sql));

    [Fact]
    public async Task Oracle_parameters_are_matched_by_name_and_an_unknown_database_is_named()
    {
        using var connection = SqlProviders.Create(new SqlConnectionProfile { Provider = "Oracle" }, "Data Source=127.0.0.1:1/X;User Id=a;Password=\"b;c\"", ".");
        using var command = connection.CreateCommand();
        command.CommandText = "select * from orders where id = :id;";
        SqlProviders.AddParameter(command, "oracle", ":id", "17"); SqlProviders.Prepare(command);
        Assert.Equal("id", command.Parameters[0].ParameterName); Assert.EndsWith(":id", command.CommandText); Assert.True(((Oracle.ManagedDataAccess.Client.OracleCommand)command).BindByName);
        var unreachable = await Run("Oracle", "Data Source=127.0.0.1:1/X;User Id=a;Password=b;Connection Timeout=5", "select 1 from dual");
        Assert.Contains("ORA-", unreachable.ErrorMessage);
        Assert.Contains("PostgreSQL, Oracle, MySQL", (await Run("db2", "x", "select 1")).ErrorMessage);
    }
}
