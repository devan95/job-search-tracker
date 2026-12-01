using Npgsql;

namespace JobSearchTracker.Api.Tests;

/// <summary>S2.3: the employer source columns and their check constraints, asserted against the real PostgreSQL schema.</summary>
public class EmployerSourceDataModelTests : DatabaseTestBase
{
    private Task InsertAsync(string? atsType, string? boardId, string? website = null, string? careerUrl = null)
    {
        static string Sql(string? value) => value is null ? "NULL" : $"'{value.Replace("'", "''")}'";
        return Db.ExecuteAsync(
            "INSERT INTO employers (\"Id\", \"Name\", \"NormalizedName\", \"Website\", \"CareerUrl\", \"AtsType\", \"BoardId\") " +
            $"VALUES (gen_random_uuid(), 'Acme', 'acme', {Sql(website)}, {Sql(careerUrl)}, {Sql(atsType)}, {Sql(boardId)})");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("other", null)]
    [InlineData("greenhouse", "acme")]
    [InlineData("lever", "acme")]
    [InlineData("ashby", "acme")]
    [InlineData("greenhouse", null)]
    public async Task Valid_combinations_are_stored(string? atsType, string? boardId)
    {
        await InsertAsync(atsType, boardId, "https://acme.example", "https://acme.example/careers");

        Assert.Equal(1, (await Db.QueryAsync("SELECT count(*)::int FROM employers", r => r.GetInt32(0))).Single());
    }

    [Theory]
    [InlineData("workday", null)]
    [InlineData("Greenhouse", null)]
    [InlineData("", null)]
    public async Task An_unknown_ats_type_is_rejected_by_the_database(string atsType, string? boardId)
    {
        var state = await SqlStateOfAsync(() => InsertAsync(atsType, boardId));

        Assert.Equal(CheckViolation, state);
    }

    [Theory]
    [InlineData(null, "acme")]
    [InlineData("other", "acme")]
    public async Task A_board_id_without_an_ats_that_has_boards_is_rejected_by_the_database(string? atsType, string boardId)
    {
        var state = await SqlStateOfAsync(() => InsertAsync(atsType, boardId));

        Assert.Equal(CheckViolation, state);
    }

    [Fact]
    public async Task The_new_columns_are_bounded_to_the_model_lengths()
    {
        var state = await SqlStateOfAsync(() => InsertAsync("greenhouse", new string('a', 201)));
        var urlState = await SqlStateOfAsync(() => InsertAsync(null, null, website: "https://x.example/" + new string('a', 2000)));

        Assert.Equal(PostgresErrorCodes.StringDataRightTruncation, state);
        Assert.Equal(PostgresErrorCodes.StringDataRightTruncation, urlState);
    }

    [Fact]
    public async Task Existing_employers_keep_working_with_all_four_fields_null()
    {
        await Db.ExecuteAsync("INSERT INTO employers (\"Id\", \"Name\", \"NormalizedName\") VALUES (gen_random_uuid(), 'Old', 'old')");

        var row = (await Db.QueryAsync(
            "SELECT \"Website\" IS NULL AND \"CareerUrl\" IS NULL AND \"AtsType\" IS NULL AND \"BoardId\" IS NULL FROM employers",
            r => r.GetBoolean(0))).Single();

        Assert.True(row);
    }
}
