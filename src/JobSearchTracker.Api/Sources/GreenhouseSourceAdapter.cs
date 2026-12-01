using System.Globalization;
using System.Net;
using System.Text.Json;
using JobSearchTracker.Api.Data;

namespace JobSearchTracker.Api.Sources;

/// <summary>How a lazy description fetch ended.</summary>
public enum DescriptionStatus
{
    Found,
    NotFound,
    Failed,
}

/// <summary>The sanitized description of one job, or why it could not be read.</summary>
public sealed record JobDescriptionResult(DescriptionStatus Status, string? Description, string? Error)
{
    public static JobDescriptionResult Found(string? description) => new(DescriptionStatus.Found, description, null);
    public static JobDescriptionResult NotFound(string error) => new(DescriptionStatus.NotFound, null, error);
    public static JobDescriptionResult Failed(string error) => new(DescriptionStatus.Failed, null, error);
}

/// <summary>
/// Reads a company's public Greenhouse job board (S2.4): <c>GET https://boards-api.greenhouse.io/v1/boards/{board}/jobs</c>.
/// No credentials are needed. The list request never fetches job content; a description is read lazily, one job at a time
/// (<see cref="FetchDescriptionAsync"/>). Honest outcomes: an empty board is Success with no listings, and an unreachable board,
/// a bad status, a malformed or oversized payload or a timeout is Failed (or Partial when some jobs were read), never zero results.
/// </summary>
public sealed class GreenhouseSourceAdapter(IHttpClientFactory httpClientFactory) : ISourceAdapter
{
    public const string HttpClientName = "greenhouse";
    public const string ApiBaseAddress = "https://boards-api.greenhouse.io/";

    /// <summary>The most response bytes read from one request. A larger payload is a Failed outcome.</summary>
    public const int MaxPayloadBytes = 5 * 1024 * 1024;

    /// <summary>The most jobs read from one board. A board with more is a Partial outcome.</summary>
    public const int MaxJobs = 5000;

    private const int MaxBoardIdLength = EmployerLimits.BoardId;

    public string SourceType => SourceTypes.Greenhouse;

    public SourceCapabilities Capabilities { get; } = new(SourceMethods.Api, SourcePagination.None, false);

    public async Task<SourceFetchResult> FetchAsync(SourceRequest request, CancellationToken cancellationToken)
    {
        var board = request.BoardId?.Trim();
        if (string.IsNullOrEmpty(board))
        {
            return SourceFetchResult.NotChecked("No Greenhouse board id is set for this employer.", "Set the board id (or a Greenhouse board URL as the career URL) in the employer settings.");
        }

        if (board.Length > MaxBoardIdLength || !BoardUrlParser.IsValidBoardId(board))
        {
            return SourceFetchResult.Unsupported("The board id is not a valid Greenhouse board name.", "Check the board id in the employer settings.");
        }

        var read = await GetBytesAsync($"v1/boards/{Uri.EscapeDataString(board)}/jobs", cancellationToken);
        if (read.Failure is not null)
        {
            return read.Failure;
        }

        return Parse(read.Body!);
    }

    /// <summary>Reads one job's description on demand and returns sanitized plain text. Nothing is stored here.</summary>
    public async Task<JobDescriptionResult> FetchDescriptionAsync(string boardId, string externalId, CancellationToken cancellationToken)
    {
        if (!BoardUrlParser.IsValidBoardId(boardId) || externalId.Length is 0 or > 18 || !externalId.All(char.IsAsciiDigit))
        {
            return JobDescriptionResult.Failed("The board id or the job id is not valid.");
        }

        var read = await GetBytesAsync($"v1/boards/{Uri.EscapeDataString(boardId)}/jobs/{externalId}", cancellationToken);
        if (read.Failure is not null)
        {
            return read.NotFound
                ? JobDescriptionResult.NotFound("Greenhouse has no job with this id on the board.")
                : JobDescriptionResult.Failed(read.Failure.ErrorText ?? "The description could not be read.");
        }

        try
        {
            using var doc = JsonDocument.Parse(read.Body!);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return JobDescriptionResult.Failed("Greenhouse returned an unexpected response.");
            }

            var content = doc.RootElement.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            return JobDescriptionResult.Found(DescriptionText.FromHtml(content, JobLimits.Description));
        }
        catch (JsonException)
        {
            return JobDescriptionResult.Failed("Greenhouse returned a response that is not valid JSON.");
        }
    }

    private sealed record ReadResult(byte[]? Body, SourceFetchResult? Failure, bool NotFound = false);

    private async Task<ReadResult> GetBytesAsync(string relativePath, CancellationToken ct)
    {
        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(new Uri(new Uri(ApiBaseAddress), relativePath), HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                return new ReadResult(null, FailureFor(response.StatusCode), response.StatusCode == HttpStatusCode.NotFound);
            }

            if (response.Content.Headers.ContentLength > MaxPayloadBytes)
            {
                return new ReadResult(null, TooLarge());
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int count;
            while ((count = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + count > MaxPayloadBytes)
                {
                    return new ReadResult(null, TooLarge());
                }

                await buffer.WriteAsync(chunk.AsMemory(0, count), ct);
            }

            return new ReadResult(buffer.ToArray(), null);
        }
        catch (HttpRequestException)
        {
            return new ReadResult(null, SourceFetchResult.Failed("Greenhouse could not be reached.", "Check the network connection and try again.", retryable: true));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ReadResult(null, SourceFetchResult.Failed("Greenhouse did not answer in time.", "Try again later.", retryable: true));
        }
    }

    private static SourceFetchResult TooLarge() =>
        SourceFetchResult.Failed($"The Greenhouse response is larger than the {MaxPayloadBytes / (1024 * 1024)} MB limit.", "Nothing was read. Report this board if it keeps happening.");

    private static SourceFetchResult FailureFor(HttpStatusCode status)
    {
        var code = (int)status;
        return status switch
        {
            HttpStatusCode.NotFound => SourceFetchResult.Failed("Greenhouse has no board with this id (HTTP 404).", "Check the board id in the employer settings."),
            HttpStatusCode.TooManyRequests => SourceFetchResult.Failed("Greenhouse asked to slow down (HTTP 429).", "Try again later.", retryable: true),
            >= HttpStatusCode.InternalServerError => SourceFetchResult.Failed($"Greenhouse had a server problem (HTTP {code}).", "Try again later.", retryable: true),
            _ => SourceFetchResult.Failed($"Greenhouse refused the request (HTTP {code}).", "Check the board id in the employer settings."),
        };
    }

    private static SourceFetchResult Parse(byte[] body)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return SourceFetchResult.Failed("Greenhouse returned a response that is not valid JSON.", "Try again later. Report the board if it keeps happening.");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("jobs", out var jobs) || jobs.ValueKind != JsonValueKind.Array)
            {
                return SourceFetchResult.Failed("Greenhouse returned a response without a job list.", "Try again later. Report the board if it keeps happening.");
            }

            var total = jobs.GetArrayLength();
            var listings = new List<SourceListingData>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var rejected = 0;
            var read = 0;
            foreach (var job in jobs.EnumerateArray())
            {
                if (read >= MaxJobs)
                {
                    break;
                }

                read++;
                var listing = MapJob(job);
                if (listing is null || !seen.Add(listing.ExternalId))
                {
                    rejected++;
                    continue;
                }

                listings.Add(listing);
            }

            if (total > 0 && listings.Count == 0)
            {
                return SourceFetchResult.Failed($"None of the {total} jobs in the response had a usable id and title.", "Report the board if it keeps happening.");
            }

            if (total > MaxJobs)
            {
                return SourceFetchResult.Partial(listings, $"The board has {total} jobs; only the first {MaxJobs} were read.", rejected: rejected);
            }

            var reported = ReportedTotal(root);
            if (reported is { } n && n > total)
            {
                return SourceFetchResult.Partial(listings, $"Greenhouse reported {n} jobs but returned {total}.", "Try again later.", retryable: true, rejected: rejected);
            }

            // An empty list is a real "no jobs" answer here, and only here.
            return SourceFetchResult.Success(listings, rejected);
        }
    }

    private static int? ReportedTotal(JsonElement root) =>
        root.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object
        && meta.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var n)
            ? n
            : null;

    private static SourceListingData? MapJob(JsonElement job)
    {
        if (job.ValueKind != JsonValueKind.Object
            || !job.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.Number
            || !idElement.TryGetInt64(out var id) || id <= 0)
        {
            return null;
        }

        var title = Text(job, "title", JobLimits.Title);
        if (title is null)
        {
            return null;
        }

        var absoluteUrl = Text(job, "absolute_url", JobLimits.Url);
        var url = absoluteUrl is not null && BoardUrlParser.TryGetWebUri(absoluteUrl, out _) ? absoluteUrl : null;

        string? location = null;
        if (job.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Object)
        {
            location = Text(loc, "name", JobLimits.Location);
        }

        var requisition = Text(job, "requisition_id", int.MaxValue);
        if (requisition is { Length: > JobLimits.RequisitionId })
        {
            requisition = null;
        }

        return new SourceListingData(
            ExternalId: id.ToString(CultureInfo.InvariantCulture),
            Title: title,
            SourceUrl: url,
            ApplyUrl: url,
            Location: location,
            RequisitionId: requisition,
            PostedAtUtc: Time(job, "first_published"),
            UpdatedAtUtc: Time(job, "updated_at"));
    }

    private static string? Text(JsonElement element, string name, int maxLength)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString()?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return text.Length <= maxLength ? text : text[..maxLength];
    }

    private static DateTimeOffset? Time(JsonElement element, string name)
    {
        var text = Text(element, name, 64);
        return text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.ToUniversalTime()
            : null;
    }
}
