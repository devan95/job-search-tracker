using JobSearchTracker.Api.Data;
using JobSearchTracker.Api.Sources;

namespace JobSearchTracker.Api.Management;

/// <summary>The four validated employer source fields (S2.3 D1).</summary>
internal sealed record EmployerSourceValues(string? Website, string? CareerUrl, string? AtsType, string? BoardId);

/// <summary>
/// Validation and the known-board-URL rule (S2.3 D2) for the employer source settings. A career URL that is not a known board
/// format is kept as plain text and sets no ATS type: such an employer stays manual / Unsupported.
/// </summary>
internal static class EmployerSourceInput
{
    /// <summary>Expects a fresh <paramref name="errors"/> collection (any error in it makes this return false).</summary>
    public static bool TryParse(EmployerSourceSettingsRequest? request, ValidationErrors errors, out EmployerSourceValues values)
    {
        values = new EmployerSourceValues(null, null, null, null);
        if (request is null)
        {
            errors.Add("body", "A request body is required.");
            return false;
        }

        var website = Url(request.Website, "website", errors);
        var careerUrl = Url(request.CareerUrl, "careerUrl", errors);
        var atsType = AtsType(request.AtsType, errors);
        var boardId = BoardId(request.BoardId, errors);
        if (errors.Any)
        {
            return false;
        }

        var parsed = careerUrl is null ? null : BoardUrlParser.TryParse(careerUrl);

        if (atsType is null && boardId is null)
        {
            // Nothing explicit: read a known board URL, otherwise leave the employer without an ATS.
            if (parsed is not null)
            {
                atsType = parsed.AtsType;
                boardId = parsed.BoardId;
            }
        }
        else if (atsType is null)
        {
            errors.Add("atsType", "An ATS type is required when a board id is given.");
        }
        else if (atsType == AtsTypes.Other)
        {
            if (boardId is not null)
            {
                errors.Add("boardId", "The ATS type 'other' has no board id.");
            }
        }
        else
        {
            if (parsed is not null && parsed.AtsType != atsType)
            {
                errors.Add("careerUrl", $"The career URL is a {parsed.AtsType} board, but the ATS type is {atsType}.");
            }
            else if (boardId is null && parsed is not null)
            {
                boardId = parsed.BoardId;
            }
            else if (boardId is null)
            {
                errors.Add("boardId", $"A board id is required for {atsType}. Give it directly or use a {atsType} board URL as the career URL.");
            }
            else if (parsed is not null && !string.Equals(parsed.BoardId, boardId, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("boardId", "The board id does not match the board in the career URL.");
            }
        }

        if (errors.Any)
        {
            return false;
        }

        values = new EmployerSourceValues(website, careerUrl, atsType, boardId);
        return true;
    }

    private static string? Url(string? value, string field, ValidationErrors errors)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > EmployerLimits.Url)
        {
            errors.Add(field, $"A URL must be at most {EmployerLimits.Url} characters.");
            return null;
        }

        if (!BoardUrlParser.TryGetWebUri(trimmed, out _))
        {
            errors.Add(field, "Enter an http or https URL without a user name or password.");
            return null;
        }

        return trimmed;
    }

    private static string? AtsType(string? value, ValidationErrors errors)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        var match = AtsTypes.All.FirstOrDefault(t => string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            errors.Add("atsType", $"Unknown ATS type '{trimmed}'. Allowed values: {string.Join(", ", AtsTypes.All)}.");
        }

        return match;
    }

    private static string? BoardId(string? value, ValidationErrors errors)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > EmployerLimits.BoardId || !BoardUrlParser.IsValidBoardId(trimmed))
        {
            errors.Add("boardId", "A board id may contain only letters, digits, dot, underscore and hyphen, and must start with a letter or digit.");
            return null;
        }

        return trimmed;
    }
}
