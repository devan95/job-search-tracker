using System.Net;
using System.Text;
using System.Text.Json;
using JobSearchTracker.Api.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace JobSearchTracker.Api.Tests;

/// <summary>
/// S2.3 + S2.4 over HTTP against a real migrated database: employer source settings, the Greenhouse board test and the lazy
/// description. The Greenhouse HTTP calls are answered by a stub; no test uses the network.
/// </summary>
public class EmployerSourceSettingsApiTests : ApiTestBase
{
    private Func<HttpRequestMessage, Task<HttpResponseMessage>> _respond = _ => throw new InvalidOperationException("No HTTP call was expected.");
    private int _httpCalls;

    protected override void ConfigureHostServices(IServiceCollection services)
    {
        var handler = new StubHandler((request, _) =>
        {
            Interlocked.Increment(ref _httpCalls);
            return _respond(request);
        });
        services.AddHttpClient(GreenhouseSourceAdapter.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
    }

    private static Task<HttpResponseMessage> Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private const string TwoJobs = """
        { "jobs": [
            { "id": 1001, "title": "Business Analyst", "requisition_id": "REQ-1", "absolute_url": "https://boards.greenhouse.io/acme/jobs/1001", "location": { "name": "Vadodara" } },
            { "id": 1002, "title": "Data Engineer", "absolute_url": "https://boards.greenhouse.io/acme/jobs/1002" } ],
          "meta": { "total": 2 } }
        """;

    private static string? Str(JsonElement body, string name) =>
        body.GetProperty(name).ValueKind == JsonValueKind.Null ? null : body.GetProperty(name).GetString();

    private async Task<Guid> NewEmployerAsync() => await CreateEmployerAsync("Acme");

    private async Task<Reply> SetAsync(Guid id, object body) => await PutAsync($"/api/employers/{id}/source-settings", body);

    private async Task<int> CountRowsAsync(string table)
    {
        await using var connection = new Npgsql.NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand($"SELECT count(*)::int FROM {table}", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private async Task<List<string?[]>> QueryRowsAsync(string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string?[]>();
        while (await reader.ReadAsync())
        {
            rows.Add(Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        }

        return rows;
    }

    // ----- S2.3 settings -----

    [Fact]
    public async Task A_new_employer_has_no_source_settings()
    {
        var reply = await PostAsync("/api/employers", new { name = "Acme" });

        Assert.Null(Str(reply.Body, "website"));
        Assert.Null(Str(reply.Body, "careerUrl"));
        Assert.Null(Str(reply.Body, "atsType"));
        Assert.Null(Str(reply.Body, "boardId"));
    }

    [Fact]
    public async Task A_greenhouse_board_url_as_career_url_sets_the_ats_type_and_board_id()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { website = "https://acme.example", careerUrl = "https://job-boards.greenhouse.io/acme" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("https://acme.example", Str(reply.Body, "website"));
        Assert.Equal("https://job-boards.greenhouse.io/acme", Str(reply.Body, "careerUrl"));
        Assert.Equal("greenhouse", Str(reply.Body, "atsType"));
        Assert.Equal("acme", Str(reply.Body, "boardId"));
        var again = await GetAsync($"/api/employers/{id}");
        Assert.Equal("greenhouse", Str(again.Body, "atsType"));
        Assert.Equal("acme", Str(again.Body, "boardId"));
    }

    [Fact]
    public async Task The_embedded_greenhouse_form_and_lever_and_ashby_urls_are_recognised()
    {
        var id = await NewEmployerAsync();

        var embed = await SetAsync(id, new { careerUrl = "https://boards.greenhouse.io/embed/job_board?for=toast" });
        var lever = await SetAsync(id, new { careerUrl = "https://jobs.lever.co/gohighlevel" });
        var ashby = await SetAsync(id, new { careerUrl = "https://jobs.ashbyhq.com/acme-co" });

        Assert.Equal(("greenhouse", "toast"), (Str(embed.Body, "atsType"), Str(embed.Body, "boardId")));
        Assert.Equal(("lever", "gohighlevel"), (Str(lever.Body, "atsType"), Str(lever.Body, "boardId")));
        Assert.Equal(("ashby", "acme-co"), (Str(ashby.Body, "atsType"), Str(ashby.Body, "boardId")));
    }

    [Fact]
    public async Task An_employer_with_only_its_own_career_site_keeps_the_url_and_has_no_ats()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { website = "https://www.petpooja.com", careerUrl = "https://www.petpooja.com/careers" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("https://www.petpooja.com/careers", Str(reply.Body, "careerUrl"));
        Assert.Null(Str(reply.Body, "atsType"));
        Assert.Null(Str(reply.Body, "boardId"));
    }

    [Fact]
    public async Task A_look_alike_host_is_never_guessed_to_be_greenhouse()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { careerUrl = "https://acme.greenhouse.io/careers" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Null(Str(reply.Body, "atsType"));
    }

    [Fact]
    public async Task Explicit_ats_type_and_board_id_are_accepted_and_the_type_is_case_insensitive()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { atsType = "  Greenhouse ", boardId = " ocrolusinc ", careerUrl = "https://ocrolus.com/careers" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("greenhouse", Str(reply.Body, "atsType"));
        Assert.Equal("ocrolusinc", Str(reply.Body, "boardId"));
        Assert.Equal("https://ocrolus.com/careers", Str(reply.Body, "careerUrl"));
    }

    [Fact]
    public async Task The_ats_type_alone_takes_its_board_id_from_a_matching_career_url()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { atsType = "greenhouse", careerUrl = "https://boards.greenhouse.io/capco" });

        Assert.Equal("capco", Str(reply.Body, "boardId"));
    }

    [Fact]
    public async Task The_ats_type_other_is_allowed_without_a_board_id()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { atsType = "other", careerUrl = "https://ats.rippling.com/asite" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("other", Str(reply.Body, "atsType"));
        Assert.Null(Str(reply.Body, "boardId"));
    }

    [Fact]
    public async Task Put_replaces_all_four_fields_so_an_empty_body_clears_them()
    {
        var id = await NewEmployerAsync();
        await SetAsync(id, new { website = "https://acme.example", careerUrl = "https://boards.greenhouse.io/acme" });

        var reply = await SetAsync(id, new { });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Null(Str(reply.Body, "website"));
        Assert.Null(Str(reply.Body, "careerUrl"));
        Assert.Null(Str(reply.Body, "atsType"));
        Assert.Null(Str(reply.Body, "boardId"));
    }

    [Fact]
    public async Task Blank_strings_clear_a_field_like_null()
    {
        var id = await NewEmployerAsync();
        await SetAsync(id, new { website = "https://acme.example" });

        var reply = await SetAsync(id, new { website = "   ", careerUrl = "", atsType = " ", boardId = "" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Null(Str(reply.Body, "website"));
    }

    [Fact]
    public async Task Settings_show_in_the_list_and_the_lookup_and_the_name_is_unchanged()
    {
        var id = await NewEmployerAsync();
        await SetAsync(id, new { careerUrl = "https://boards.greenhouse.io/acme" });

        var list = await GetAsync("/api/employers");
        var lookup = await GetAsync("/api/employers/lookup?name=acme");

        Assert.Equal("greenhouse", Str(list[0], "atsType"));
        Assert.Equal("acme", Str(lookup.Body, "boardId"));
        Assert.Equal("Acme", Str(lookup.Body, "name"));
    }

    [Theory]
    [InlineData("website", "ftp://acme.example")]
    [InlineData("website", "acme.example")]
    [InlineData("website", "https://user:secret@acme.example")]
    [InlineData("website", "javascript:alert(1)")]
    [InlineData("careerUrl", "not a url")]
    [InlineData("careerUrl", "https://user:secret@acme.example/jobs")]
    public async Task A_url_must_be_http_or_https_without_credentials(string field, string value)
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new Dictionary<string, string?> { [field] = value });

        AssertInvalid(reply, field);
    }

    [Fact]
    public async Task A_url_longer_than_two_thousand_characters_is_rejected()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { website = "https://acme.example/" + new string('a', 2000) });

        AssertInvalid(reply, "website");
    }

    [Fact]
    public async Task An_unknown_ats_type_is_rejected_with_the_allowed_values()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { atsType = "workday", boardId = "acme" });

        AssertInvalid(reply, "atsType");
        Assert.Contains("greenhouse", reply.Body.GetProperty("errors").GetProperty("atsType")[0].GetString());
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("a/b")]
    [InlineData("-a")]
    [InlineData("a?x=1")]
    public async Task A_board_id_must_be_a_short_url_safe_token(string boardId)
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { atsType = "greenhouse", boardId });

        AssertInvalid(reply, "boardId");
    }

    [Fact]
    public async Task A_board_id_without_an_ats_type_is_rejected()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { boardId = "acme" });

        AssertInvalid(reply, "atsType");
    }

    [Fact]
    public async Task The_ats_type_other_cannot_have_a_board_id()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { atsType = "other", boardId = "acme" });

        AssertInvalid(reply, "boardId");
    }

    [Theory]
    [InlineData("greenhouse")]
    [InlineData("lever")]
    [InlineData("ashby")]
    public async Task A_board_ats_type_needs_a_board_id_given_or_read_from_the_career_url(string atsType)
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { atsType, careerUrl = "https://acme.example/careers" });

        AssertInvalid(reply, "boardId");
    }

    [Fact]
    public async Task A_career_url_of_another_ats_than_the_chosen_one_is_rejected()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { atsType = "greenhouse", careerUrl = "https://jobs.lever.co/acme" });

        AssertInvalid(reply, "careerUrl");
    }

    [Fact]
    public async Task A_board_id_that_contradicts_the_board_in_the_career_url_is_rejected()
    {
        var id = await NewEmployerAsync();

        var reply = await SetAsync(id, new { atsType = "greenhouse", boardId = "other", careerUrl = "https://boards.greenhouse.io/acme" });

        AssertInvalid(reply, "boardId");
    }

    [Fact]
    public async Task A_rejected_update_changes_nothing()
    {
        var id = await NewEmployerAsync();
        await SetAsync(id, new { careerUrl = "https://boards.greenhouse.io/acme" });

        await SetAsync(id, new { atsType = "workday" });

        var current = await GetAsync($"/api/employers/{id}");
        Assert.Equal("acme", Str(current.Body, "boardId"));
    }

    [Fact]
    public async Task Update_of_an_unknown_employer_is_404_and_a_missing_body_is_400()
    {
        var missing = await SetAsync(Guid.NewGuid(), new { website = "https://acme.example" });
        var id = await NewEmployerAsync();
        var noBody = await SendRawJsonAsync(HttpMethod.Put, $"/api/employers/{id}/source-settings", "null");

        AssertProblem(missing, HttpStatusCode.NotFound, "not_found");
        AssertInvalid(noBody, "body");
    }

    // ----- S2.4 board test -----

    private async Task<Guid> GreenhouseEmployerAsync(string board = "acme")
    {
        var id = await NewEmployerAsync();
        var reply = await SetAsync(id, new { atsType = "greenhouse", boardId = board });
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return id;
    }

    [Fact]
    public async Task A_board_test_reads_the_board_and_reports_a_truthful_success()
    {
        var id = await GreenhouseEmployerAsync();
        _respond = _ => Json(TwoJobs);

        var reply = await PostAsync($"/api/employers/{id}/board-test");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("success", reply.Str("outcome"));
        Assert.Equal("greenhouse", reply.Str("sourceType"));
        Assert.Equal("api", reply.Str("method"));
        Assert.Equal(2, reply.Body.GetProperty("listingCount").GetInt32());
        Assert.Equal(1, reply.Body.GetProperty("attempts").GetInt32());
        var sample = reply.Body.GetProperty("sample");
        Assert.Equal(2, sample.GetArrayLength());
        Assert.Equal("1001", sample[0].GetProperty("externalId").GetString());
        Assert.Equal("REQ-1", sample[0].GetProperty("requisitionId").GetString());
        Assert.Equal(1, _httpCalls);
    }

    [Fact]
    public async Task A_board_test_persists_only_a_scan_run_and_an_outcome_and_changes_no_job()
    {
        var id = await GreenhouseEmployerAsync();
        _respond = _ => Json(TwoJobs);

        var reply = await PostAsync($"/api/employers/{id}/board-test");

        Assert.Equal(1, await CountRowsAsync("scan_runs"));
        Assert.Equal(1, await CountRowsAsync("source_outcomes"));
        Assert.Equal(0, await CountRowsAsync("jobs"));
        Assert.Equal(0, await CountRowsAsync("source_listings"));
        var rows = await QueryRowsAsync(
            "SELECT r.\"Id\", r.\"Trigger\", r.\"Outcome\", o.\"EmployerId\", o.\"ListingsFound\", o.\"Outcome\", o.\"SourceType\" " +
            "FROM scan_runs r JOIN source_outcomes o ON o.\"ScanRunId\" = r.\"Id\"");
        var row = Assert.Single(rows);
        Assert.Equal(reply.Body.GetProperty("scanRunId").GetGuid().ToString(), row[0]);
        Assert.Equal("boardTest", row[1]);
        Assert.Equal("success", row[2]);
        Assert.Equal(id.ToString(), row[3]);
        Assert.Equal("2", row[4]);
        Assert.Equal("success", row[5]);
        Assert.Equal("greenhouse", row[6]);
    }

    [Fact]
    public async Task Testing_the_same_board_again_is_idempotent_for_jobs_and_listings()
    {
        var id = await GreenhouseEmployerAsync();
        _respond = _ => Json(TwoJobs);

        var first = await PostAsync($"/api/employers/{id}/board-test");
        var second = await PostAsync($"/api/employers/{id}/board-test");

        Assert.Equal(first.Body.GetProperty("sample").ToString(), second.Body.GetProperty("sample").ToString());
        Assert.NotEqual(first.Body.GetProperty("scanRunId").GetGuid(), second.Body.GetProperty("scanRunId").GetGuid());
        Assert.Equal(2, await CountRowsAsync("scan_runs"));
        Assert.Equal(0, await CountRowsAsync("jobs"));
        Assert.Equal(0, await CountRowsAsync("source_listings"));
    }

    [Fact]
    public async Task An_empty_board_is_a_success_with_a_listing_count_of_zero()
    {
        var id = await GreenhouseEmployerAsync();
        _respond = _ => Json("""{ "jobs": [], "meta": { "total": 0 } }""");

        var reply = await PostAsync($"/api/employers/{id}/board-test");

        Assert.Equal("success", reply.Str("outcome"));
        Assert.Equal(0, reply.Body.GetProperty("listingCount").GetInt32());
        Assert.Equal(0, reply.Body.GetProperty("sample").GetArrayLength());
    }

    [Fact]
    public async Task An_unknown_board_is_failed_with_no_listing_count()
    {
        var id = await GreenhouseEmployerAsync("nosuchboard");
        _respond = _ => Json("""{ "status": 404, "error": "Job not found" }""", HttpStatusCode.NotFound);

        var reply = await PostAsync($"/api/employers/{id}/board-test");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("failed", reply.Str("outcome"));
        Assert.Equal(JsonValueKind.Null, reply.Body.GetProperty("listingCount").ValueKind);
        Assert.Contains("404", reply.Str("errorText"));
        Assert.Equal(1, reply.Body.GetProperty("attempts").GetInt32());
        Assert.Equal(1, _httpCalls);
    }

    [Fact]
    public async Task A_malformed_payload_is_failed_and_never_zero_results()
    {
        var id = await GreenhouseEmployerAsync();
        _respond = _ => Json("<html>maintenance</html>");

        var reply = await PostAsync($"/api/employers/{id}/board-test");

        Assert.Equal("failed", reply.Str("outcome"));
        Assert.Equal(JsonValueKind.Null, reply.Body.GetProperty("listingCount").ValueKind);
    }

    [Fact]
    public async Task A_server_error_is_retried_once_and_then_reported_as_failed()
    {
        var id = await GreenhouseEmployerAsync();
        _respond = _ => Json("{}", HttpStatusCode.ServiceUnavailable);

        var reply = await PostAsync($"/api/employers/{id}/board-test");

        Assert.Equal("failed", reply.Str("outcome"));
        Assert.Equal(2, reply.Body.GetProperty("attempts").GetInt32());
        Assert.Equal(2, _httpCalls);
    }

    [Fact]
    public async Task An_employer_without_an_ats_is_unsupported_not_zero_results_and_nothing_is_fetched()
    {
        var id = await NewEmployerAsync();
        await SetAsync(id, new { careerUrl = "https://www.petpooja.com/careers" });

        var reply = await PostAsync($"/api/employers/{id}/board-test");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("unsupported", reply.Str("outcome"));
        Assert.Equal("careerPage", reply.Str("method"));
        Assert.Equal(JsonValueKind.Null, reply.Body.GetProperty("listingCount").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(reply.Str("recommendedNextStep")));
        Assert.Equal(0, _httpCalls);
    }

    [Theory]
    [InlineData("lever")]
    [InlineData("ashby")]
    public async Task An_ats_without_an_adapter_yet_is_unsupported(string atsType)
    {
        var id = await NewEmployerAsync();
        await SetAsync(id, new { atsType, boardId = "acme" });

        var reply = await PostAsync($"/api/employers/{id}/board-test");

        Assert.Equal("unsupported", reply.Str("outcome"));
        Assert.Equal(atsType, reply.Str("sourceType"));
        Assert.Equal(JsonValueKind.Null, reply.Body.GetProperty("listingCount").ValueKind);
        Assert.Equal(0, _httpCalls);
    }

    [Fact]
    public async Task A_board_test_for_an_unknown_employer_is_404()
    {
        var reply = await PostAsync($"/api/employers/{Guid.NewGuid()}/board-test");

        AssertProblem(reply, HttpStatusCode.NotFound, "not_found");
    }

    // ----- S2.4 lazy description -----

    [Fact]
    public async Task A_description_is_fetched_on_demand_for_one_job_as_plain_text()
    {
        var id = await GreenhouseEmployerAsync();
        Uri? requested = null;
        _respond = request =>
        {
            requested = request.RequestUri;
            return Json("""{ "id": 1001, "content": "&lt;p&gt;Write &amp;amp; review requirements.&lt;/p&gt;" }""");
        };

        var reply = await GetAsync($"/api/employers/{id}/board-jobs/1001/description");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("1001", reply.Str("externalId"));
        Assert.Equal("Write & review requirements.", reply.Str("description"));
        Assert.Equal("https://boards-api.greenhouse.io/v1/boards/acme/jobs/1001", requested!.ToString());
    }

    [Fact]
    public async Task The_board_test_never_fetches_descriptions()
    {
        var id = await GreenhouseEmployerAsync();
        _respond = _ => Json(TwoJobs);

        await PostAsync($"/api/employers/{id}/board-test");

        Assert.Equal(1, _httpCalls); // one list request; no per-job request
    }

    [Fact]
    public async Task A_description_for_an_employer_without_a_greenhouse_board_is_409()
    {
        var id = await NewEmployerAsync();

        var reply = await GetAsync($"/api/employers/{id}/board-jobs/1001/description");

        AssertProblem(reply, HttpStatusCode.Conflict, "greenhouse_not_configured");
        Assert.Equal(0, _httpCalls);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("12a")]
    [InlineData("1234567890123456789")]
    public async Task A_description_request_with_a_bad_job_id_is_400_and_makes_no_call(string externalId)
    {
        var id = await GreenhouseEmployerAsync();

        var reply = await GetAsync($"/api/employers/{id}/board-jobs/{externalId}/description");

        AssertInvalid(reply, "externalId");
        Assert.Equal(0, _httpCalls);
    }

    [Fact]
    public async Task A_description_for_a_job_that_is_not_on_the_board_is_404_and_a_provider_error_is_502()
    {
        var id = await GreenhouseEmployerAsync();

        _respond = _ => Json("{}", HttpStatusCode.NotFound);
        var missing = await GetAsync($"/api/employers/{id}/board-jobs/1/description");
        _respond = _ => Json("{}", HttpStatusCode.InternalServerError);
        var broken = await GetAsync($"/api/employers/{id}/board-jobs/1/description");

        AssertProblem(missing, HttpStatusCode.NotFound, "board_job_not_found");
        AssertProblem(broken, HttpStatusCode.BadGateway, "source_unavailable");
    }

    [Fact]
    public async Task A_description_for_an_unknown_employer_is_404()
    {
        var reply = await GetAsync($"/api/employers/{Guid.NewGuid()}/board-jobs/1/description");

        AssertProblem(reply, HttpStatusCode.NotFound, "not_found");
    }
}
