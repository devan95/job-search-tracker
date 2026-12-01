using System.Net;
using System.Text;
using JobSearchTracker.Api.Data;
using JobSearchTracker.Api.Sources;

namespace JobSearchTracker.Api.Tests;

/// <summary>
/// S2.4: the Greenhouse adapter against deterministic synthetic payloads. No network, no credentials and no real provider
/// sample (the provider-terms review is still open, so every payload here is invented).
/// </summary>
public class GreenhouseSourceAdapterTests
{
    private static GreenhouseSourceAdapter AdapterFor(StubHandler handler) => new(new StubHttpClientFactory(handler));

    private static Task<SourceFetchResult> FetchAsync(StubHandler handler, string? board = "acme", CancellationToken ct = default) =>
        AdapterFor(handler).FetchAsync(new SourceRequest(Guid.NewGuid(), board), ct);

    private const string TwoJobs = """
        {
          "jobs": [
            { "id": 1001, "internal_job_id": 9, "title": "Business Analyst", "requisition_id": "REQ-1",
              "absolute_url": "https://boards.greenhouse.io/acme/jobs/1001", "updated_at": "2026-11-20T10:00:00-05:00",
              "first_published": "2026-11-01T08:30:00Z", "location": { "name": "Vadodara, India" } },
            { "id": 1002, "title": "Data Engineer", "absolute_url": "https://boards.greenhouse.io/acme/jobs/1002", "location": { "name": "Remote" } }
          ],
          "meta": { "total": 2 }
        }
        """;

    [Fact]
    public void It_declares_a_live_api_source_without_credentials()
    {
        var adapter = AdapterFor(StubHandler.Json("{}"));

        Assert.Equal("greenhouse", adapter.SourceType);
        Assert.Equal(SourceMethods.Api, adapter.Capabilities.Method);
        Assert.True(adapter.Capabilities.CanSearchLive);
        Assert.False(adapter.Capabilities.RequiresCredentials);
    }

    [Fact]
    public async Task A_board_maps_to_listings_with_external_and_requisition_ids()
    {
        var handler = StubHandler.Json(TwoJobs);

        var result = await FetchAsync(handler);

        Assert.Equal(ScanOutcomes.Success, result.Outcome);
        Assert.Equal(2, result.Listings.Count);
        var first = result.Listings[0];
        Assert.Equal("1001", first.ExternalId);
        Assert.Equal("REQ-1", first.RequisitionId);
        Assert.Equal("Business Analyst", first.Title);
        Assert.Equal("Vadodara, India", first.Location);
        Assert.Equal("https://boards.greenhouse.io/acme/jobs/1001", first.SourceUrl);
        Assert.Equal(first.SourceUrl, first.ApplyUrl);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 15, 0, 0, TimeSpan.Zero), first.UpdatedAtUtc);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 8, 30, 0, TimeSpan.Zero), first.PostedAtUtc);
        Assert.Null(first.Description); // descriptions are read lazily, never in the list request
        Assert.Null(first.WorkMode); // nothing is guessed from the location text
        Assert.Null(result.Listings[1].RequisitionId);
        Assert.Equal(0, result.ListingsRejected);
    }

    [Fact]
    public async Task The_list_request_goes_to_the_public_board_api_without_content_and_without_credentials()
    {
        var handler = StubHandler.Json(TwoJobs);

        await FetchAsync(handler, "acme");

        var uri = Assert.Single(handler.Requests);
        Assert.Equal("https://boards-api.greenhouse.io/v1/boards/acme/jobs", uri.ToString());
    }

    [Fact]
    public async Task An_empty_board_is_a_real_success_with_no_listings()
    {
        var result = await FetchAsync(StubHandler.Json("""{ "jobs": [], "meta": { "total": 0 } }"""));

        Assert.Equal(ScanOutcomes.Success, result.Outcome);
        Assert.Empty(result.Listings);
    }

    [Fact]
    public async Task Invalid_jobs_are_counted_and_duplicates_are_read_once()
    {
        const string body = """
            { "jobs": [
                { "id": 1, "title": "Good", "absolute_url": "https://boards.greenhouse.io/acme/jobs/1" },
                { "id": 1, "title": "Same id again" },
                { "title": "No id" },
                { "id": 3, "title": "   " },
                { "id": "text", "title": "Id is text" },
                { "id": -5, "title": "Negative id" },
                "not an object"
            ] }
            """;

        var result = await FetchAsync(StubHandler.Json(body));

        Assert.Equal(ScanOutcomes.Success, result.Outcome);
        Assert.Equal("1", Assert.Single(result.Listings).ExternalId);
        Assert.Equal(6, result.ListingsRejected);
    }

    [Fact]
    public async Task A_board_where_no_job_is_usable_is_failed_not_empty()
    {
        var result = await FetchAsync(StubHandler.Json("""{ "jobs": [ { "title": "No id" }, { "id": 2 } ] }"""));

        Assert.Equal(ScanOutcomes.Failed, result.Outcome);
        Assert.Empty(result.Listings);
        Assert.False(result.Retryable);
    }

    [Fact]
    public async Task Unsafe_urls_are_dropped_and_long_text_is_bounded()
    {
        var longTitle = new string('T', JobLimits.Title + 50);
        var body = $$"""
            { "jobs": [ { "id": 7, "title": "{{longTitle}}", "absolute_url": "javascript:alert(1)", "requisition_id": "{{new string('R', JobLimits.RequisitionId + 1)}}" } ] }
            """;

        var result = await FetchAsync(StubHandler.Json(body));

        var listing = Assert.Single(result.Listings);
        Assert.Equal(JobLimits.Title, listing.Title.Length);
        Assert.Null(listing.SourceUrl);
        Assert.Null(listing.ApplyUrl);
        Assert.Null(listing.RequisitionId);
    }

    [Fact]
    public async Task A_board_that_reports_more_jobs_than_it_returned_is_partial_and_retryable()
    {
        var result = await FetchAsync(StubHandler.Json("""{ "jobs": [ { "id": 1, "title": "One" } ], "meta": { "total": 3 } }"""));

        Assert.Equal(ScanOutcomes.Partial, result.Outcome);
        Assert.Single(result.Listings);
        Assert.True(result.Retryable);
        Assert.Contains("3", result.ErrorText);
    }

    [Fact]
    public async Task A_board_with_more_than_the_job_limit_is_partial()
    {
        var jobs = string.Join(",", Enumerable.Range(1, GreenhouseSourceAdapter.MaxJobs + 1).Select(i => $$"""{ "id": {{i}}, "title": "Job {{i}}" }"""));

        var result = await FetchAsync(StubHandler.Json($$"""{ "jobs": [ {{jobs}} ] }"""));

        Assert.Equal(ScanOutcomes.Partial, result.Outcome);
        Assert.Equal(GreenhouseSourceAdapter.MaxJobs, result.Listings.Count);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("[1, 2, 3]")]
    [InlineData("""{ "jobs": "none" }""")]
    [InlineData("""{ "other": [] }""")]
    [InlineData("null")]
    public async Task A_malformed_payload_is_failed_and_never_an_empty_success(string body)
    {
        var result = await FetchAsync(StubHandler.Json(body));

        Assert.Equal(ScanOutcomes.Failed, result.Outcome);
        Assert.Empty(result.Listings);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorText));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    public async Task An_http_error_is_failed_and_only_429_and_5xx_are_retryable(HttpStatusCode status, bool retryable)
    {
        var result = await FetchAsync(StubHandler.Status(status));

        Assert.Equal(ScanOutcomes.Failed, result.Outcome);
        Assert.Empty(result.Listings);
        Assert.Equal(retryable, result.Retryable);
        Assert.Contains(((int)status).ToString(), result.ErrorText);
    }

    [Fact]
    public async Task A_network_error_is_failed_and_retryable_without_leaking_the_exception_text()
    {
        var result = await FetchAsync(StubHandler.Throws(new HttpRequestException("connection refused to secret-host token=abc123")));

        Assert.Equal(ScanOutcomes.Failed, result.Outcome);
        Assert.True(result.Retryable);
        Assert.DoesNotContain("abc123", result.ErrorText);
        Assert.DoesNotContain("secret-host", result.ErrorText);
    }

    [Fact]
    public async Task A_client_side_timeout_is_failed_and_retryable()
    {
        var result = await FetchAsync(StubHandler.Throws(new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout")));

        Assert.Equal(ScanOutcomes.Failed, result.Outcome);
        Assert.True(result.Retryable);
        Assert.Contains("in time", result.ErrorText);
    }

    [Fact]
    public async Task A_stop_request_from_the_caller_is_not_swallowed()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FetchAsync(StubHandler.Hangs(), "acme", cts.Token));
    }

    [Fact]
    public async Task An_oversized_payload_is_failed_and_not_parsed()
    {
        var result = await FetchAsync(StubHandler.Oversized(GreenhouseSourceAdapter.MaxPayloadBytes + 1));

        Assert.Equal(ScanOutcomes.Failed, result.Outcome);
        Assert.Empty(result.Listings);
        Assert.Contains("limit", result.ErrorText);
    }

    [Fact]
    public async Task A_payload_exactly_at_the_limit_is_still_read()
    {
        var padding = new string(' ', GreenhouseSourceAdapter.MaxPayloadBytes - """{ "jobs": [] }""".Length);
        var handler = StubHandler.Json("""{ "jobs": [] }""" + padding);

        var result = await FetchAsync(handler);

        Assert.Equal(ScanOutcomes.Success, result.Outcome);
    }

    [Fact]
    public async Task A_declared_content_length_over_the_limit_is_failed_without_reading_the_body()
    {
        var handler = new StubHandler((_, _) =>
        {
            var content = new StringContent("{}", Encoding.UTF8, "application/json");
            content.Headers.ContentLength = GreenhouseSourceAdapter.MaxPayloadBytes + 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });

        var result = await FetchAsync(handler);

        Assert.Equal(ScanOutcomes.Failed, result.Outcome);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_missing_board_id_is_not_checked_and_makes_no_request(string? board)
    {
        var handler = StubHandler.Json(TwoJobs);

        var result = await FetchAsync(handler, board);

        Assert.Equal(ScanOutcomes.NotChecked, result.Outcome);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData("../admin")]
    [InlineData("a b")]
    [InlineData("a/b")]
    [InlineData("a?x=1")]
    public async Task An_invalid_board_id_is_unsupported_and_makes_no_request(string board)
    {
        var handler = StubHandler.Json(TwoJobs);

        var result = await FetchAsync(handler, board);

        Assert.Equal(ScanOutcomes.Unsupported, result.Outcome);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Reading_the_same_board_twice_gives_the_same_listings()
    {
        var handler = StubHandler.Json(TwoJobs);

        var first = await FetchAsync(handler);
        var second = await FetchAsync(handler);

        Assert.Equal(first.Listings.Select(l => l.ExternalId), second.Listings.Select(l => l.ExternalId));
        Assert.Equal(first.Listings, second.Listings);
    }

    // Lazy descriptions (S2.4 D2).

    [Fact]
    public async Task A_description_is_read_per_job_and_turned_into_plain_text()
    {
        const string body = """
            { "id": 1001, "title": "Business Analyst",
              "content": "&lt;p&gt;Own the &lt;strong&gt;requirements&lt;/strong&gt; &amp;amp; documentation.&lt;/p&gt;&lt;ul&gt;&lt;li&gt;SQL&lt;/li&gt;&lt;li&gt;Excel&lt;/li&gt;&lt;/ul&gt;&lt;script&gt;alert(1)&lt;/script&gt;" }
            """;
        var handler = StubHandler.Json(body);

        var result = await AdapterFor(handler).FetchDescriptionAsync("acme", "1001", CancellationToken.None);

        Assert.Equal(DescriptionStatus.Found, result.Status);
        Assert.Contains("Own the requirements & documentation.", result.Description);
        Assert.Contains("SQL", result.Description);
        Assert.DoesNotContain("<", result.Description);
        Assert.DoesNotContain("alert", result.Description);
        Assert.Equal("https://boards-api.greenhouse.io/v1/boards/acme/jobs/1001", Assert.Single(handler.Requests).ToString());
    }

    [Fact]
    public async Task A_description_is_bounded_to_the_job_description_limit()
    {
        var body = $$"""{ "id": 5, "content": "{{new string('x', JobLimits.Description + 500)}}" }""";

        var result = await AdapterFor(StubHandler.Json(body)).FetchDescriptionAsync("acme", "5", CancellationToken.None);

        Assert.Equal(JobLimits.Description, result.Description!.Length);
    }

    [Fact]
    public async Task A_job_without_content_has_no_description_but_is_found()
    {
        var result = await AdapterFor(StubHandler.Json("""{ "id": 5 }""")).FetchDescriptionAsync("acme", "5", CancellationToken.None);

        Assert.Equal(DescriptionStatus.Found, result.Status);
        Assert.Null(result.Description);
    }

    [Fact]
    public async Task A_missing_job_is_not_found_and_other_errors_are_failed()
    {
        var notFound = await AdapterFor(StubHandler.Status(HttpStatusCode.NotFound)).FetchDescriptionAsync("acme", "5", CancellationToken.None);
        var broken = await AdapterFor(StubHandler.Status(HttpStatusCode.InternalServerError)).FetchDescriptionAsync("acme", "5", CancellationToken.None);
        var malformed = await AdapterFor(StubHandler.Json("nope")).FetchDescriptionAsync("acme", "5", CancellationToken.None);

        Assert.Equal(DescriptionStatus.NotFound, notFound.Status);
        Assert.Equal(DescriptionStatus.Failed, broken.Status);
        Assert.Equal(DescriptionStatus.Failed, malformed.Status);
    }

    [Theory]
    [InlineData("acme", "")]
    [InlineData("acme", "12a")]
    [InlineData("acme", "1234567890123456789")]
    [InlineData("../x", "1")]
    public async Task Invalid_ids_never_reach_the_network(string board, string externalId)
    {
        var handler = StubHandler.Json("{}");

        var result = await AdapterFor(handler).FetchDescriptionAsync(board, externalId, CancellationToken.None);

        Assert.Equal(DescriptionStatus.Failed, result.Status);
        Assert.Equal(0, handler.Calls);
    }
}
