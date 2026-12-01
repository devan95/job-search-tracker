using JobSearchTracker.Api.Data;

namespace JobSearchTracker.Api.Sources;

/// <summary>
/// Stands in for an employer whose ATS has no adapter (no ATS configured, or lever, ashby, other before an adapter exists).
/// It never reads anything and always answers Unsupported, so a board test shows an honest outcome and never zero results.
/// </summary>
public sealed class UnsupportedSourceAdapter(string sourceType, string reason, string? nextStep = null) : ISourceAdapter
{
    public string SourceType => sourceType;

    public SourceCapabilities Capabilities { get; } = new(SourceMethods.CareerPage, SourcePagination.None, false);

    public Task<SourceFetchResult> FetchAsync(SourceRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(SourceFetchResult.Unsupported(reason, nextStep));
}
