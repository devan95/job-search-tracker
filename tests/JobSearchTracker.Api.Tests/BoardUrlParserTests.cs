using JobSearchTracker.Api.Data;
using JobSearchTracker.Api.Sources;

namespace JobSearchTracker.Api.Tests;

/// <summary>S2.3 D2: only known board URL formats are parsed; everything else stays manual / Unsupported.</summary>
public class BoardUrlParserTests
{
    [Theory]
    [InlineData("https://job-boards.greenhouse.io/ocrolusinc", "greenhouse", "ocrolusinc")]
    [InlineData("https://boards.greenhouse.io/justanswer", "greenhouse", "justanswer")]
    [InlineData("https://boards.greenhouse.io/capco/jobs/4567890", "greenhouse", "capco")]
    [InlineData("  https://JOB-BOARDS.greenhouse.io/onestudyteam/  ", "greenhouse", "onestudyteam")]
    [InlineData("https://boards.greenhouse.io/embed/job_board?for=toast", "greenhouse", "toast")]
    [InlineData("https://boards.greenhouse.io/embed/job_app?for=toast&token=123", "greenhouse", "toast")]
    [InlineData("https://jobs.lever.co/gohighlevel", "lever", "gohighlevel")]
    [InlineData("https://jobs.lever.co/drivetrain/0a1b2c3d-0000-0000-0000-000000000000", "lever", "drivetrain")]
    [InlineData("https://jobs.ashbyhq.com/acme-co", "ashby", "acme-co")]
    public void A_known_board_url_gives_the_ats_type_and_board_id(string url, string ats, string board)
    {
        var parsed = BoardUrlParser.TryParse(url);

        Assert.NotNull(parsed);
        Assert.Equal(ats, parsed.AtsType);
        Assert.Equal(board, parsed.BoardId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("ftp://boards.greenhouse.io/acme")]
    [InlineData("https://user:pass@boards.greenhouse.io/acme")]
    [InlineData("https://boards.greenhouse.io/")]
    [InlineData("https://boards.greenhouse.io/embed/job_board")]
    [InlineData("https://boards.greenhouse.io/embed/job_board?for=")]
    [InlineData("https://boards.greenhouse.io/embed/job_board?for=a&for=b")]
    [InlineData("https://boards.greenhouse.io/embed/other?for=acme")]
    [InlineData("https://boards.greenhouse.io/embed")]
    [InlineData("https://jobs.lever.co/")]
    [InlineData("https://jobs.ashbyhq.com")]
    [InlineData("https://boards.greenhouse.io/bad%20id")]
    [InlineData("https://boards.greenhouse.io/-leading-hyphen")]
    public void Invalid_urls_and_malformed_known_urls_are_not_parsed(string? url)
    {
        Assert.Null(BoardUrlParser.TryParse(url));
    }

    [Theory]
    [InlineData("https://www.petpooja.com/careers")]
    [InlineData("https://careers.rtcamp.com")]
    [InlineData("https://ats.rippling.com/asite")]
    [InlineData("https://acme.greenhouse.io/careers")] // a look-alike host is never guessed
    [InlineData("https://greenhouse.io/acme")]
    [InlineData("https://boards.greenhouse.io.evil.example/acme")]
    [InlineData("https://example.com/boards.greenhouse.io/acme")]
    [InlineData("https://lever.co/acme")]
    [InlineData("https://jobs.lever.co.example/acme")]
    public void Unknown_formats_and_look_alike_hosts_stay_unsupported(string url)
    {
        Assert.Null(BoardUrlParser.TryParse(url));
    }

    [Theory]
    [InlineData("toast", true)]
    [InlineData("ocrolusinc", true)]
    [InlineData("A1", true)]
    [InlineData("a.b_c-d", true)]
    [InlineData("", false)]
    [InlineData("-a", false)]
    [InlineData("a b", false)]
    [InlineData("a/b", false)]
    [InlineData("a?b=c", false)]
    [InlineData("é", false)]
    public void Board_ids_are_short_url_safe_tokens(string boardId, bool valid)
    {
        Assert.Equal(valid, BoardUrlParser.IsValidBoardId(boardId));
    }

    [Fact]
    public void A_board_id_longer_than_one_hundred_characters_is_not_valid()
    {
        Assert.True(BoardUrlParser.IsValidBoardId(new string('a', 100)));
        Assert.False(BoardUrlParser.IsValidBoardId(new string('a', 101)));
    }

    [Fact]
    public void Ats_types_are_the_four_approved_values()
    {
        Assert.Equal(new[] { "greenhouse", "lever", "ashby", "other" }, AtsTypes.All.ToArray());
        Assert.DoesNotContain(AtsTypes.Other, AtsTypes.WithBoard);
    }
}
