using Microsoft.EntityFrameworkCore;

namespace JobSearchTracker.Api.Data;

/// <summary>
/// EF Core context for the Phase 1 data model: candidates, employers, company lists, search profiles, the
/// two join tables, canonical jobs and their status history, applications and their audit trail, role lists with their
/// titles and aliases, location sets with their locations, the profile selections of both, and (Phase 2) source listings,
/// scan runs and per-source outcomes. See docs/data-model.md for the decisions behind it.
/// </summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Candidate> Candidates => Set<Candidate>();
    public DbSet<Employer> Employers => Set<Employer>();
    public DbSet<CompanyList> CompanyLists => Set<CompanyList>();
    public DbSet<CompanyListEmployer> CompanyListEmployers => Set<CompanyListEmployer>();
    public DbSet<SearchProfile> SearchProfiles => Set<SearchProfile>();
    public DbSet<SearchProfileCompanyList> SearchProfileCompanyLists => Set<SearchProfileCompanyList>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<JobStatusHistory> JobStatusHistories => Set<JobStatusHistory>();
    public DbSet<Application> Applications => Set<Application>();
    public DbSet<ApplicationAuditEntry> ApplicationAuditEntries => Set<ApplicationAuditEntry>();
    public DbSet<RoleList> RoleLists => Set<RoleList>();
    public DbSet<RoleListTitle> RoleListTitles => Set<RoleListTitle>();
    public DbSet<LocationSet> LocationSets => Set<LocationSet>();
    public DbSet<LocationSetLocation> LocationSetLocations => Set<LocationSetLocation>();
    public DbSet<SearchProfileRoleList> SearchProfileRoleLists => Set<SearchProfileRoleList>();
    public DbSet<SearchProfileLocationSet> SearchProfileLocationSets => Set<SearchProfileLocationSet>();
    public DbSet<SourceListing> SourceListings => Set<SourceListing>();
    public DbSet<ScanRun> ScanRuns => Set<ScanRun>();
    public DbSet<SourceOutcome> SourceOutcomes => Set<SourceOutcome>();

    private static string InList(IEnumerable<string> values) => string.Join(", ", values.Select(v => $"'{v}'"));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Candidate>(b =>
        {
            b.ToTable("candidates", t => t.HasCheckConstraint("CK_candidates_name_not_blank", "char_length(btrim(\"Name\")) > 0"));
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
        });

        modelBuilder.Entity<Employer>(b =>
        {
            b.ToTable("employers", t =>
            {
                t.HasCheckConstraint("CK_employers_name_not_blank", "char_length(btrim(\"Name\")) > 0");
                t.HasCheckConstraint("CK_employers_ats_type_values", "\"AtsType\" IS NULL OR \"AtsType\" IN ('greenhouse', 'lever', 'ashby', 'other')");
                t.HasCheckConstraint("CK_employers_board_id_needs_ats", "\"BoardId\" IS NULL OR \"AtsType\" IN ('greenhouse', 'lever', 'ashby')");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.NormalizedName).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.Website).HasMaxLength(EmployerLimits.Url);
            b.Property(x => x.CareerUrl).HasMaxLength(EmployerLimits.Url);
            b.Property(x => x.AtsType).HasMaxLength(EmployerLimits.AtsType);
            b.Property(x => x.BoardId).HasMaxLength(EmployerLimits.BoardId);
            b.HasIndex(x => x.NormalizedName).IsUnique();
        });

        modelBuilder.Entity<CompanyList>(b =>
        {
            b.ToTable("company_lists", t =>
            {
                t.HasCheckConstraint("CK_company_lists_name_not_blank", "char_length(btrim(\"Name\")) > 0");
                t.HasCheckConstraint("CK_company_lists_default_work_modes_range", $"\"DefaultWorkModes\" BETWEEN 0 AND {WorkModesLimits.AllModes}");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.NormalizedName).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.LocationLabel).HasMaxLength(CompanyList.LocationLabelMaxLength);
            b.HasIndex(x => x.NormalizedName).IsUnique();
        });

        modelBuilder.Entity<CompanyListEmployer>(b =>
        {
            b.ToTable("company_list_employers");
            b.HasKey(x => new { x.CompanyListId, x.EmployerId });
            b.HasOne(x => x.CompanyList).WithMany(x => x.Employers)
                .HasForeignKey(x => x.CompanyListId).OnDelete(DeleteBehavior.Cascade).IsRequired();
            b.HasOne(x => x.Employer).WithMany(x => x.CompanyLists)
                .HasForeignKey(x => x.EmployerId).OnDelete(DeleteBehavior.Restrict).IsRequired();
        });

        modelBuilder.Entity<SearchProfile>(b =>
        {
            b.ToTable("search_profiles", t =>
            {
                t.HasCheckConstraint("CK_search_profiles_name_not_blank", "char_length(btrim(\"Name\")) > 0");
                t.HasCheckConstraint("CK_search_profiles_profile_version_min", "\"ProfileVersion\" >= 1");
                t.HasCheckConstraint("CK_search_profiles_work_modes_range", $"\"WorkModes\" IS NULL OR \"WorkModes\" BETWEEN 0 AND {WorkModesLimits.AllModes}");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.NormalizedName).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.HasOne(x => x.Candidate).WithMany(x => x.SearchProfiles)
                .HasForeignKey(x => x.CandidateId).OnDelete(DeleteBehavior.Restrict).IsRequired();
            b.HasIndex(x => new { x.CandidateId, x.NormalizedName }).IsUnique();
        });

        modelBuilder.Entity<SearchProfileCompanyList>(b =>
        {
            b.ToTable("search_profile_company_lists");
            b.HasKey(x => new { x.SearchProfileId, x.CompanyListId });
            b.HasOne(x => x.SearchProfile).WithMany(x => x.CompanyLists)
                .HasForeignKey(x => x.SearchProfileId).OnDelete(DeleteBehavior.Cascade).IsRequired();
            b.HasOne(x => x.CompanyList).WithMany(x => x.SearchProfiles)
                .HasForeignKey(x => x.CompanyListId).OnDelete(DeleteBehavior.Restrict).IsRequired();
        });

        modelBuilder.Entity<Job>(b =>
        {
            b.ToTable("jobs", t =>
            {
                t.HasCheckConstraint("CK_jobs_title_not_blank", "char_length(btrim(\"Title\")) > 0");
                t.HasCheckConstraint("CK_jobs_status_values", $"\"Status\" IN ({InList(JobStatuses.All)})");
                t.HasCheckConstraint("CK_jobs_work_mode_values", $"\"WorkMode\" IS NULL OR \"WorkMode\" IN ({InList(JobWorkModes.All)})");
                t.HasCheckConstraint("CK_jobs_employment_type_values", $"\"EmploymentType\" IS NULL OR \"EmploymentType\" IN ({InList(JobEmploymentTypes.All)})");
                t.HasCheckConstraint("CK_jobs_experience_years_not_negative", "(\"ExperienceMinYears\" IS NULL OR \"ExperienceMinYears\" >= 0) AND (\"ExperienceMaxYears\" IS NULL OR \"ExperienceMaxYears\" >= 0)");
                t.HasCheckConstraint("CK_jobs_experience_min_not_above_max", "\"ExperienceMinYears\" IS NULL OR \"ExperienceMaxYears\" IS NULL OR \"ExperienceMinYears\" <= \"ExperienceMaxYears\"");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).IsRequired().HasMaxLength(JobLimits.Title);
            b.Property(x => x.NormalizedTitle).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.ApplyUrl).HasMaxLength(JobLimits.Url);
            b.Property(x => x.CanonicalUrl).HasMaxLength(JobLimits.Url);
            b.Property(x => x.Location).HasMaxLength(JobLimits.Location);
            b.Property(x => x.NormalizedLocation).HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.WorkMode).HasMaxLength(10);
            b.Property(x => x.EmploymentType).HasMaxLength(20);
            b.Property(x => x.Department).HasMaxLength(JobLimits.Department);
            b.Property(x => x.RequisitionId).HasMaxLength(JobLimits.RequisitionId);
            b.Property(x => x.NormalizedRequisitionId).HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.FoundOn).HasMaxLength(JobLimits.FoundOn);
            b.Property(x => x.CreatedVia).IsRequired().HasMaxLength(20);
            b.Property(x => x.Status).IsRequired().HasMaxLength(30);
            // PostgreSQL's xmin system column is the row version: two concurrent writes of the same job cannot both succeed.
            // It is a system column, so it adds no column and needs no migration.
            b.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid")
                .ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            b.HasOne(x => x.Employer).WithMany()
                .HasForeignKey(x => x.EmployerId).OnDelete(DeleteBehavior.Restrict).IsRequired();
            // Same employer + same requisition id is one job and cannot be overridden (OQ-P1.7).
            b.HasIndex(x => new { x.EmployerId, x.NormalizedRequisitionId }).IsUnique()
                .HasFilter("\"NormalizedRequisitionId\" IS NOT NULL");
            b.HasIndex(x => new { x.EmployerId, x.NormalizedTitle });
            b.HasIndex(x => x.CanonicalUrl);
        });

        modelBuilder.Entity<JobStatusHistory>(b =>
        {
            b.ToTable("job_status_history", t =>
            {
                t.HasCheckConstraint("CK_job_status_history_from_status_values", $"\"FromStatus\" IS NULL OR \"FromStatus\" IN ({InList(JobStatuses.All)})");
                t.HasCheckConstraint("CK_job_status_history_to_status_values", $"\"ToStatus\" IN ({InList(JobStatuses.All)})");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.FromStatus).HasMaxLength(30);
            b.Property(x => x.ToStatus).IsRequired().HasMaxLength(30);
            b.HasOne(x => x.Job).WithMany(x => x.StatusHistory)
                .HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade).IsRequired();
            b.HasIndex(x => new { x.JobId, x.ChangedAtUtc });
        });

        modelBuilder.Entity<Application>(b =>
        {
            b.ToTable("applications", t =>
            {
                t.HasCheckConstraint("CK_applications_status_values", $"\"Status\" IN ({InList(ApplicationStatuses.All)})");
                t.HasCheckConstraint("CK_applications_method_values", $"\"Method\" IS NULL OR \"Method\" IN ({InList(ApplicationMethods.All)})");
                // The applied fact is complete or absent: flag, method, time applied and time confirmed go together.
                t.HasCheckConstraint("CK_applications_applied_fact_complete",
                    "(\"IsApplied\" AND \"Method\" IS NOT NULL AND \"AppliedAtUtc\" IS NOT NULL AND \"AppliedConfirmedAtUtc\" IS NOT NULL) " +
                    "OR (NOT \"IsApplied\" AND \"Method\" IS NULL AND \"AppliedAtUtc\" IS NULL AND \"AppliedConfirmedAtUtc\" IS NULL)");
                // Saved and pending verification are never applied; applied, interview and offer always are.
                t.HasCheckConstraint("CK_applications_status_applied_consistent",
                    $"(\"Status\" NOT IN ({InList(ApplicationStatuses.RequireApplied)}) OR \"IsApplied\") " +
                    $"AND (\"Status\" NOT IN ({InList(ApplicationStatuses.RequireNotApplied)}) OR NOT \"IsApplied\")");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Status).IsRequired().HasMaxLength(30);
            b.Property(x => x.Method).HasMaxLength(20);
            // Same optimistic concurrency token as jobs: two concurrent changes to one application cannot both be saved.
            b.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid")
                .ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            // RESTRICT: a candidate or job that has an application cannot be hard-deleted (OQ-P1.6).
            b.HasOne(x => x.Candidate).WithMany()
                .HasForeignKey(x => x.CandidateId).OnDelete(DeleteBehavior.Restrict).IsRequired();
            b.HasOne(x => x.Job).WithMany()
                .HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict).IsRequired();
            // One application per candidate and canonical job, whatever source the job was discovered through.
            b.HasIndex(x => new { x.CandidateId, x.JobId }).IsUnique();
        });

        modelBuilder.Entity<ApplicationAuditEntry>(b =>
        {
            b.ToTable("application_audit", t =>
            {
                t.HasCheckConstraint("CK_application_audit_action_values", $"\"Action\" IN ({InList(ApplicationAuditActions.All)})");
                t.HasCheckConstraint("CK_application_audit_actor_values", $"\"Actor\" IN ({InList(ApplicationActors.All)})");
                t.HasCheckConstraint("CK_application_audit_new_status_values", $"\"NewStatus\" IN ({InList(ApplicationStatuses.All)})");
                t.HasCheckConstraint("CK_application_audit_old_status_values", $"\"OldStatus\" IS NULL OR \"OldStatus\" IN ({InList(ApplicationStatuses.All)})");
                t.HasCheckConstraint("CK_application_audit_reason_required",
                    $"\"Action\" NOT IN ({InList(ApplicationAuditActions.RequireReason)}) OR (\"Reason\" IS NOT NULL AND char_length(btrim(\"Reason\")) > 0)");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Action).IsRequired().HasMaxLength(20);
            b.Property(x => x.Actor).IsRequired().HasMaxLength(20);
            b.Property(x => x.OldStatus).HasMaxLength(30);
            b.Property(x => x.NewStatus).IsRequired().HasMaxLength(30);
            b.Property(x => x.Reason).HasMaxLength(ApplicationLimits.Reason);
            // Audit rows are append-only; a migration trigger rejects UPDATE and DELETE. RESTRICT keeps the trail with its application.
            b.HasOne(x => x.Application).WithMany(x => x.AuditEntries)
                .HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Restrict).IsRequired();
            b.HasIndex(x => new { x.ApplicationId, x.ChangedAtUtc });
        });

        modelBuilder.Entity<RoleList>(b =>
        {
            b.ToTable("role_lists", t => t.HasCheckConstraint("CK_role_lists_name_not_blank", "char_length(btrim(\"Name\")) > 0"));
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.NormalizedName).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.HasIndex(x => x.NormalizedName).IsUnique();
        });

        modelBuilder.Entity<RoleListTitle>(b =>
        {
            b.ToTable("role_list_titles", t =>
            {
                t.HasCheckConstraint("CK_role_list_titles_title_not_blank", "char_length(btrim(\"Title\")) > 0");
                t.HasCheckConstraint("CK_role_list_titles_not_own_primary", "\"PrimaryTitleId\" IS NULL OR \"PrimaryTitleId\" <> \"Id\"");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.NormalizedTitle).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.HasOne(x => x.RoleList).WithMany(x => x.Titles)
                .HasForeignKey(x => x.RoleListId).OnDelete(DeleteBehavior.Cascade).IsRequired();
            // An alias belongs to its primary title and goes with it.
            b.HasOne(x => x.PrimaryTitle).WithMany(x => x.Aliases)
                .HasForeignKey(x => x.PrimaryTitleId).OnDelete(DeleteBehavior.Cascade);
            // Titles and aliases share one namespace per list (OQ-P1.1).
            b.HasIndex(x => new { x.RoleListId, x.NormalizedTitle }).IsUnique();
        });

        modelBuilder.Entity<LocationSet>(b =>
        {
            b.ToTable("location_sets", t => t.HasCheckConstraint("CK_location_sets_name_not_blank", "char_length(btrim(\"Name\")) > 0"));
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.NormalizedName).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.HasIndex(x => x.NormalizedName).IsUnique();
        });

        modelBuilder.Entity<LocationSetLocation>(b =>
        {
            b.ToTable("location_set_locations", t =>
            {
                t.HasCheckConstraint("CK_location_set_locations_label_not_blank", "char_length(btrim(\"Label\")) > 0");
                t.HasCheckConstraint("CK_location_set_locations_scope_values", $"\"Scope\" IN ({InList(LocationScopes.All)})");
                t.HasCheckConstraint("CK_location_set_locations_country_code_format", "\"CountryCode\" IS NULL OR \"CountryCode\" ~ '^[A-Z]{2}$'");
                t.HasCheckConstraint("CK_location_set_locations_scope_country",
                    $"(\"Scope\" <> '{LocationScopes.RemoteCountry}' OR \"CountryCode\" IS NOT NULL) AND (\"Scope\" <> '{LocationScopes.RemoteWorldwide}' OR \"CountryCode\" IS NULL)");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Label).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.NormalizedLabel).IsRequired().HasMaxLength(NameNormalizer.MaxLength);
            b.Property(x => x.Scope).IsRequired().HasMaxLength(20);
            b.Property(x => x.CountryCode).HasMaxLength(LocationSetLocation.CountryCodeLength);
            b.HasOne(x => x.LocationSet).WithMany(x => x.Locations)
                .HasForeignKey(x => x.LocationSetId).OnDelete(DeleteBehavior.Cascade).IsRequired();
            // The same label and scope may repeat only with different countries (for example two cities of one name).
            // Two partial unique indexes, because a NULL country must also count as a value.
            b.HasIndex(x => new { x.LocationSetId, x.Scope, x.NormalizedLabel }, "IX_location_set_locations_unique_no_country")
                .IsUnique().HasFilter("\"CountryCode\" IS NULL");
            b.HasIndex(x => new { x.LocationSetId, x.Scope, x.NormalizedLabel, x.CountryCode }, "IX_location_set_locations_unique_with_country")
                .IsUnique().HasFilter("\"CountryCode\" IS NOT NULL");
        });

        modelBuilder.Entity<SearchProfileRoleList>(b =>
        {
            b.ToTable("search_profile_role_lists");
            b.HasKey(x => new { x.SearchProfileId, x.RoleListId });
            b.HasOne(x => x.SearchProfile).WithMany(x => x.RoleLists)
                .HasForeignKey(x => x.SearchProfileId).OnDelete(DeleteBehavior.Cascade).IsRequired();
            b.HasOne(x => x.RoleList).WithMany(x => x.SearchProfiles)
                .HasForeignKey(x => x.RoleListId).OnDelete(DeleteBehavior.Restrict).IsRequired();
        });

        modelBuilder.Entity<SearchProfileLocationSet>(b =>
        {
            b.ToTable("search_profile_location_sets");
            b.HasKey(x => new { x.SearchProfileId, x.LocationSetId });
            b.HasOne(x => x.SearchProfile).WithMany(x => x.LocationSets)
                .HasForeignKey(x => x.SearchProfileId).OnDelete(DeleteBehavior.Cascade).IsRequired();
            b.HasOne(x => x.LocationSet).WithMany(x => x.SearchProfiles)
                .HasForeignKey(x => x.LocationSetId).OnDelete(DeleteBehavior.Restrict).IsRequired();
        });

        modelBuilder.Entity<SourceListing>(b =>
        {
            b.ToTable("source_listings", t =>
            {
                t.HasCheckConstraint("CK_source_listings_source_type_not_blank", "char_length(btrim(\"SourceType\")) > 0");
                t.HasCheckConstraint("CK_source_listings_external_id_not_blank", "char_length(btrim(\"ExternalId\")) > 0");
                t.HasCheckConstraint("CK_source_listings_content_hash_format", "\"ContentHash\" ~ '^[0-9a-f]{64}$'");
                t.HasCheckConstraint("CK_source_listings_source_url_http", "\"SourceUrl\" IS NULL OR \"SourceUrl\" ~* '^https?://'");
                t.HasCheckConstraint("CK_source_listings_seen_order", "\"LastSeenAtUtc\" >= \"FirstSeenAtUtc\"");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.SourceType).IsRequired().HasMaxLength(SourceScanLimits.SourceType);
            b.Property(x => x.ExternalId).IsRequired().HasMaxLength(SourceScanLimits.ExternalId);
            b.Property(x => x.SourceUrl).HasMaxLength(SourceScanLimits.Url);
            b.Property(x => x.ContentHash).IsRequired().HasMaxLength(SourceScanLimits.ContentHash);
            // RESTRICT: a job that has a listing cannot be hard-deleted (OQ-P1.6), so no listing is ever orphaned.
            b.HasOne<Job>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict).IsRequired();
            // One listing per source type and external id, whichever job it belongs to.
            b.HasIndex(x => new { x.SourceType, x.ExternalId }).IsUnique();
        });

        modelBuilder.Entity<ScanRun>(b =>
        {
            b.ToTable("scan_runs", t =>
            {
                t.HasCheckConstraint("CK_scan_runs_trigger_values", $"\"Trigger\" IN ({InList(ScanTriggers.All)})");
                t.HasCheckConstraint("CK_scan_runs_outcome_values", $"\"Outcome\" IS NULL OR \"Outcome\" IN ({InList(ScanOutcomes.All)})");
                // A run is finished exactly when it has an overall outcome.
                t.HasCheckConstraint("CK_scan_runs_finished_with_outcome", "(\"FinishedAtUtc\" IS NULL) = (\"Outcome\" IS NULL)");
                t.HasCheckConstraint("CK_scan_runs_finished_not_before_started", "\"FinishedAtUtc\" IS NULL OR \"FinishedAtUtc\" >= \"StartedAtUtc\"");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Trigger).IsRequired().HasMaxLength(20);
            b.Property(x => x.Outcome).HasMaxLength(20);
            // SET NULL: deleting a profile keeps the scan history.
            b.HasOne<SearchProfile>().WithMany().HasForeignKey(x => x.SearchProfileId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<SourceOutcome>(b =>
        {
            b.ToTable("source_outcomes", t =>
            {
                t.HasCheckConstraint("CK_source_outcomes_source_type_not_blank", "char_length(btrim(\"SourceType\")) > 0");
                t.HasCheckConstraint("CK_source_outcomes_method_values", $"\"Method\" IN ({InList(SourceMethods.All)})");
                t.HasCheckConstraint("CK_source_outcomes_outcome_values", $"\"Outcome\" IN ({InList(ScanOutcomes.All)})");
                // Link-only and email-derived sources never searched live, so they can never be Success or Partial.
                t.HasCheckConstraint("CK_source_outcomes_restricted_method_not_searched",
                    $"\"Method\" NOT IN ({InList(SourceMethods.CannotSearchLive)}) OR \"Outcome\" NOT IN ('{ScanOutcomes.Success}', '{ScanOutcomes.Partial}')");
                // Only a Success or Partial outcome has listings.
                t.HasCheckConstraint("CK_source_outcomes_listings_only_when_read",
                    $"\"Outcome\" IN ('{ScanOutcomes.Success}', '{ScanOutcomes.Partial}') OR \"ListingsFound\" = 0");
                t.HasCheckConstraint("CK_source_outcomes_counts_valid", "\"ListingsFound\" >= 0 AND \"ListingsRejected\" >= 0 AND \"Attempts\" >= 1");
                t.HasCheckConstraint("CK_source_outcomes_finished_not_before_started", "\"FinishedAtUtc\" >= \"StartedAtUtc\"");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.SourceType).IsRequired().HasMaxLength(SourceScanLimits.SourceType);
            b.Property(x => x.Method).IsRequired().HasMaxLength(20);
            b.Property(x => x.Outcome).IsRequired().HasMaxLength(20);
            b.Property(x => x.ErrorText).HasMaxLength(SourceScanLimits.ErrorText);
            b.Property(x => x.RecommendedNextStep).HasMaxLength(SourceScanLimits.NextStep);
            // CASCADE: outcomes belong to their run and go with it.
            b.HasOne(x => x.ScanRun).WithMany(x => x.Outcomes)
                .HasForeignKey(x => x.ScanRunId).OnDelete(DeleteBehavior.Cascade).IsRequired();
            // SET NULL: deleting an employer keeps the outcome history.
            b.HasOne<Employer>().WithMany().HasForeignKey(x => x.EmployerId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}
