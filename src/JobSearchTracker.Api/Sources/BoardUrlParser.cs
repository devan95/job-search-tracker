using System.Text.RegularExpressions;
using JobSearchTracker.Api.Data;
using Microsoft.AspNetCore.WebUtilities;

namespace JobSearchTracker.Api.Sources;

/// <summary>An ATS type and board id read from a known board URL.</summary>
public sealed record ParsedBoardUrl(string AtsType, string BoardId);

/// <summary>
/// Reads a board URL of a known ATS (S2.3 D2). Only the exact public hosts and path shapes below are recognised. Any other URL
/// returns null: it stays a manual / Unsupported career URL, and support is never inferred from a host name guess.
/// <list type="bullet">
/// <item>Greenhouse: <c>boards.greenhouse.io/{board}</c>, <c>job-boards.greenhouse.io/{board}</c>, and the embed form
/// <c>boards.greenhouse.io/embed/job_board?for={board}</c> (also <c>job_app</c>).</item>
/// <item>Lever: <c>jobs.lever.co/{site}</c>.</item>
/// <item>Ashby: <c>jobs.ashbyhq.com/{board}</c>.</item>
/// </list>
/// </summary>
public static partial class BoardUrlParser
{
    private static readonly string[] GreenhouseHosts = ["boards.greenhouse.io", "job-boards.greenhouse.io"];
    private const string LeverHost = "jobs.lever.co";
    private const string AshbyHost = "jobs.ashbyhq.com";

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex BoardIdPattern();

    /// <summary>A board id is a short token of letters, digits, dot, underscore and hyphen. It is placed in a URL path, so nothing else is allowed.</summary>
    public static bool IsValidBoardId(string? boardId) => boardId is not null && BoardIdPattern().IsMatch(boardId);

    /// <summary>True for an absolute http or https URL without embedded credentials.</summary>
    public static bool TryGetWebUri(string? url, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (parsed.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(parsed.UserInfo) || string.IsNullOrEmpty(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static ParsedBoardUrl? TryParse(string? url)
    {
        if (!TryGetWebUri(url, out var uri))
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => Uri.UnescapeDataString(segment))
            .ToArray();

        if (GreenhouseHosts.Contains(host))
        {
            return ParseGreenhouse(uri, segments);
        }

        if (host == LeverHost)
        {
            return segments.Length >= 1 && IsValidBoardId(segments[0]) ? new ParsedBoardUrl(AtsTypes.Lever, segments[0]) : null;
        }

        if (host == AshbyHost)
        {
            return segments.Length >= 1 && IsValidBoardId(segments[0]) ? new ParsedBoardUrl(AtsTypes.Ashby, segments[0]) : null;
        }

        return null;
    }

    private static ParsedBoardUrl? ParseGreenhouse(Uri uri, string[] segments)
    {
        if (segments.Length == 0)
        {
            return null;
        }

        if (string.Equals(segments[0], "embed", StringComparison.OrdinalIgnoreCase))
        {
            if (segments.Length != 2 || (segments[1] is not ("job_board" or "job_app")))
            {
                return null;
            }

            var query = QueryHelpers.ParseQuery(uri.Query);
            var board = query.TryGetValue("for", out var values) && values.Count == 1 ? values[0] : null;
            return IsValidBoardId(board) ? new ParsedBoardUrl(AtsTypes.Greenhouse, board!) : null;
        }

        return IsValidBoardId(segments[0]) ? new ParsedBoardUrl(AtsTypes.Greenhouse, segments[0]) : null;
    }
}
