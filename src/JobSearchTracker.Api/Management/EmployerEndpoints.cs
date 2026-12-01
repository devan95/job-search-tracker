using JobSearchTracker.Api.Data;
using JobSearchTracker.Api.Sources;
using Microsoft.EntityFrameworkCore;

namespace JobSearchTracker.Api.Management;

/// <summary>
/// Canonical employers: a name plus optional website, career URL, ATS type and board id (S2.3), and the Greenhouse board test
/// and lazy description read (S2.4). Names are unique after normalization. <c>POST /employers</c> reports a
/// duplicate as 409; <c>POST /employers/resolve</c> is the find-or-create used when a name should simply map to the
/// canonical employer.
/// </summary>
public static class EmployerEndpoints
{
    public static RouteGroupBuilder MapEmployerEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/employers").WithTags("Employers");

        group.MapPost("/", CreateAsync);
        group.MapPost("/resolve", ResolveAsync);
        group.MapGet("/", ListAsync);
        group.MapGet("/lookup", LookupAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPut("/{id:guid}/source-settings", UpdateSourceSettingsAsync);
        group.MapPost("/{id:guid}/board-test", BoardTestAsync);
        group.MapGet("/{id:guid}/board-jobs/{externalId}/description", JobDescriptionAsync);
        group.MapDelete("/{id:guid}", DeleteAsync);

        return api;
    }

    private static async Task<IResult> CreateAsync(EmployerRequest? request, AppDbContext db, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        if (!Input.TryUniqueName(request?.Name, "name", errors, out var display, out var normalized))
        {
            return errors.ToResult();
        }

        var existing = await db.Employers.AsNoTracking().SingleOrDefaultAsync(e => e.NormalizedName == normalized, ct);
        if (existing is not null)
        {
            return Duplicate(existing);
        }

        var employer = new Employer(display);
        db.Employers.Add(employer);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            db.ChangeTracker.Clear();
            var winner = await db.Employers.AsNoTracking().SingleAsync(e => e.NormalizedName == normalized, ct);
            return Duplicate(winner);
        }

        return Results.Created($"/api/employers/{employer.Id}", EmployerResponse.From(employer));
    }

    private static async Task<IResult> ResolveAsync(EmployerRequest? request, AppDbContext db, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        if (!Input.TryUniqueName(request?.Name, "name", errors, out var display, out var normalized))
        {
            return errors.ToResult();
        }

        var (employer, created) = await EmployerResolver.FindOrCreateAsync(db, display, normalized, ct);
        return created
            ? Results.Created($"/api/employers/{employer.Id}", EmployerResponse.From(employer))
            : Results.Ok(EmployerResponse.From(employer));
    }

    /// <summary>Employers whose normalized name contains <c>q</c> (normalized the same way), ordered by name.</summary>
    private static async Task<IResult> ListAsync(AppDbContext db, string? q, int? skip, int? take, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        Input.TryPaging(skip, take, errors, out var skipValue, out var takeValue);

        string? needle = null;
        if (!string.IsNullOrWhiteSpace(q))
        {
            if (Input.TryUniqueName(q, "q", errors, out _, out var normalizedQuery))
            {
                needle = normalizedQuery;
            }
        }

        if (errors.Any)
        {
            return errors.ToResult();
        }

        var query = db.Employers.AsNoTracking();
        if (needle is not null)
        {
            query = query.Where(e => e.NormalizedName.Contains(needle));
        }

        var employers = await query
            .OrderBy(e => e.NormalizedName).ThenBy(e => e.Id)
            .Skip(skipValue).Take(takeValue)
            .ToListAsync(ct);
        return Results.Ok(employers.Select(EmployerResponse.From).ToList());
    }

    /// <summary>Exact canonical lookup: the employer whose normalized name equals the normalized <c>name</c>.</summary>
    private static async Task<IResult> LookupAsync(AppDbContext db, string? name, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        if (!Input.TryUniqueName(name, "name", errors, out _, out var normalized))
        {
            return errors.ToResult();
        }

        var employer = await db.Employers.AsNoTracking().SingleOrDefaultAsync(e => e.NormalizedName == normalized, ct);
        return employer is null
            ? ApiResults.NotFound("Employer not found", "No employer has this name after normalization.")
            : Results.Ok(EmployerResponse.From(employer));
    }

    private static async Task<IResult> GetAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        var employer = await db.Employers.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct);
        return employer is null ? ApiResults.NotFound("Employer", id) : Results.Ok(EmployerResponse.From(employer));
    }

    private static async Task<IResult> UpdateSourceSettingsAsync(Guid id, EmployerSourceSettingsRequest? request, AppDbContext db, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        if (!EmployerSourceInput.TryParse(request, errors, out var values))
        {
            return errors.ToResult();
        }

        var employer = await db.Employers.SingleOrDefaultAsync(e => e.Id == id, ct);
        if (employer is null)
        {
            return ApiResults.NotFound("Employer", id);
        }

        employer.SetSourceSettings(values.Website, values.CareerUrl, values.AtsType, values.BoardId);
        await db.SaveChangesAsync(ct);
        return Results.Ok(EmployerResponse.From(employer));
    }

    // Interactive test: a short timeout and one retry. The outcome is stored as a scan run (trigger boardTest) and nothing else:
    // no job or listing is created or changed (S2.8 imports).
    private static readonly SourceRunPolicy BoardTestPolicy = new(TimeSpan.FromSeconds(20), maxAttempts: 2);

    private const int BoardTestSampleSize = 10;

    private static async Task<IResult> BoardTestAsync(Guid id, AppDbContext db, SourceAdapterRegistry registry, SourceScanService scans, CancellationToken ct)
    {
        var employer = await db.Employers.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct);
        if (employer is null)
        {
            return ApiResults.NotFound("Employer", id);
        }

        var adapter = employer.AtsType is { } type ? registry.Find(type) : null;
        adapter ??= employer.AtsType is null
            ? new UnsupportedSourceAdapter(
                AtsTypes.Other,
                "No supported job board is configured for this employer.",
                "Open the career site and add jobs manually or by capture, or set a supported ATS in the employer settings.")
            : new UnsupportedSourceAdapter(
                employer.AtsType,
                $"Jobs on {employer.AtsType} boards cannot be read automatically yet.",
                "Open the career site and add jobs manually or by capture.");

        var run = await scans.RunAsync(
            null, ScanTriggers.BoardTest, [new SourceTask(adapter, new SourceRequest(employer.Id, employer.BoardId, employer.CareerUrl))], BoardTestPolicy, ct);
        var check = run.Sources[0];
        var read = ScanOutcomes.ReadListings(check.Outcome);
        var sample = check.Listings.Take(BoardTestSampleSize)
            .Select(l => new BoardTestListing(l.ExternalId, l.Title, l.Location, l.ApplyUrl, l.RequisitionId))
            .ToList();

        return Results.Ok(new BoardTestResponse(
            run.ScanRunId, check.Outcome, check.SourceType, check.Method, check.ErrorText, check.RecommendedNextStep,
            check.Attempts, read ? check.Listings.Count : null, check.ListingsRejected, sample));
    }

    /// <summary>Reads one job's description on demand (S2.4 D2). Nothing is stored; the text is sanitized and bounded.</summary>
    private static async Task<IResult> JobDescriptionAsync(Guid id, string externalId, AppDbContext db, GreenhouseSourceAdapter greenhouse, CancellationToken ct)
    {
        var errors = new ValidationErrors();
        if (externalId.Length is 0 or > 18 || !externalId.All(char.IsAsciiDigit))
        {
            errors.Add("externalId", "A Greenhouse job id is a number of at most 18 digits.");
            return errors.ToResult();
        }

        var employer = await db.Employers.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct);
        if (employer is null)
        {
            return ApiResults.NotFound("Employer", id);
        }

        if (employer.AtsType != AtsTypes.Greenhouse || employer.BoardId is null)
        {
            return ApiResults.Conflict(
                ApiResults.GreenhouseNotConfiguredCode,
                "Greenhouse is not configured",
                $"Employer {id} has no Greenhouse board. Set the ATS type and board id first.");
        }

        var result = await greenhouse.FetchDescriptionAsync(employer.BoardId, externalId, ct);
        return result.Status switch
        {
            DescriptionStatus.Found => Results.Ok(new JobDescriptionResponse(externalId, result.Description)),
            DescriptionStatus.NotFound => ApiResults.NotFound("Board job", result.Error ?? "The job is not on the board.", ApiResults.BoardJobNotFoundCode),
            _ => ApiResults.BadGateway(ApiResults.SourceUnavailableCode, "The job board could not be read", result.Error ?? "The description could not be read."),
        };
    }

    private static async Task<IResult> DeleteAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        var employer = await db.Employers.SingleOrDefaultAsync(e => e.Id == id, ct);
        if (employer is null)
        {
            return ApiResults.NotFound("Employer", id);
        }

        var listCount = await db.CompanyListEmployers.CountAsync(x => x.EmployerId == id, ct);
        if (listCount > 0)
        {
            return InUse(id, listCount);
        }

        var jobCount = await db.Jobs.CountAsync(x => x.EmployerId == id, ct);
        if (jobCount > 0)
        {
            return HasJobs(id, jobCount);
        }

        db.Employers.Remove(employer);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbErrors.IsForeignKeyViolation(ex))
        {
            // A list or a job was added after the counts above; report whichever blocks the delete now.
            db.ChangeTracker.Clear();
            var jobsNow = await db.Jobs.CountAsync(x => x.EmployerId == id, ct);
            return jobsNow > 0 ? HasJobs(id, jobsNow) : InUse(id, null);
        }

        return Results.NoContent();
    }

    private static IResult Duplicate(Employer existing) =>
        ApiResults.Conflict(
            ApiResults.DuplicateNameCode,
            "Employer name already exists",
            $"An employer named '{existing.Name}' already exists (names are compared after normalization).",
            new Dictionary<string, object?> { ["existingId"] = existing.Id });

    private static IResult HasJobs(Guid id, int jobCount) =>
        ApiResults.Conflict(
            ApiResults.EmployerHasJobsCode,
            "Employer has jobs",
            $"Employer {id} still has jobs. Delete or reassign those jobs first.",
            new Dictionary<string, object?> { ["jobCount"] = jobCount });

    private static IResult InUse(Guid id, int? listCount) =>
        ApiResults.Conflict(
            ApiResults.EmployerInListCode,
            "Employer is in a company list",
            $"Employer {id} is still a member of at least one company list. Remove it from those lists first.",
            listCount is null ? null : new Dictionary<string, object?> { ["companyListCount"] = listCount });
}
