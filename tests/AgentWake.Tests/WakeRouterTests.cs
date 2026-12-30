using AgentWake.Core.Configuration;
using AgentWake.Core.Wake;

namespace AgentWake.Tests;

public class WakeRouterTests
{
    private static List<RouteConfig> Routes() =>
    [
        new()
        {
            Id = "dots",
            Culture = "ja-JP",
            Phrases = [new PhraseConfig { Text = "ハロードット" }],
        },
        new()
        {
            Id = "muse",
            Culture = "ja-JP",
            Phrases = [new PhraseConfig { Text = "ハローミューズ" }],
        },
    ];

    [Fact]
    public void RoutesMatchingPhrase()
    {
        var router = new WakeRouter(Routes());
        var resolution = router.Resolve(
            [new PhraseMatch("ハロードット", "ja-JP", 0.9)],
            0,
            0.1);

        Assert.Equal("dots", resolution.Route?.Id);
        Assert.False(resolution.Ambiguous);
    }

    [Fact]
    public void NormalizesWidthAndCase()
    {
        var router = new WakeRouter(Routes());
        var resolution = router.Resolve(
            [new PhraseMatch("ＨＡＬＯ　ＤＯＴ", "ja-JP", 0.9)],
            0,
            0.1);

        Assert.Null(resolution.Route);
        Assert.False(resolution.Ambiguous);
    }

    [Fact]
    public void MatchesSpacedJapaneseOutput()
    {
        var router = new WakeRouter(Routes());
        var resolution = router.Resolve(
            [new PhraseMatch("ハ ロ ー ド ッ ト", "ja-JP", 0.9)],
            0,
            0.1);

        Assert.Equal("dots", resolution.Route?.Id);
    }

    [Fact]
    public void LatinPhrasesKeepWordBoundaries()
    {
        Assert.Equal("hey dot", RecognitionText.ComparisonKey(" Hey   Dot "));
        Assert.NotEqual(RecognitionText.ComparisonKey("heydot"), RecognitionText.ComparisonKey("hey dot"));
        Assert.Equal("ハロードット", RecognitionText.ComparisonKey("ハ ロ ー ド ッ ト"));
    }

    [Fact]
    public void LowScoreIsIgnored()
    {
        var router = new WakeRouter(Routes());
        var resolution = router.Resolve(
            [new PhraseMatch("ハロードット", "ja-JP", 0.2)],
            0.5,
            0.1);

        Assert.Null(resolution.Route);
        Assert.Equal(0.2, resolution.Confidence);
    }

    [Fact]
    public void CloseScoresAreAmbiguous()
    {
        var router = new WakeRouter(Routes());
        var resolution = router.Resolve(
            [
                new PhraseMatch("ハロードット", "ja-JP", 0.80),
                new PhraseMatch("ハローミューズ", "ja-JP", 0.75),
            ],
            0,
            0.1);

        Assert.Null(resolution.Route);
        Assert.True(resolution.Ambiguous);
        Assert.Equal(2, resolution.CandidateRoutes.Count);
    }

    [Fact]
    public void WrongCultureDoesNotMatch()
    {
        var router = new WakeRouter(Routes());
        var resolution = router.Resolve(
            [new PhraseMatch("ハロードット", "en-US", 0.9)],
            0,
            0.1);

        Assert.Null(resolution.Route);
    }

    [Fact]
    public void DuplicateRouteConfigIsRejectedByValidator()
    {
        var config = ConfigStore.CreateDefault();
        config.Routes.Add(new RouteConfig
        {
            Id = "Dots",
            Culture = "ja-JP",
            Phrases = [new PhraseConfig { Text = "ハロードット2" }],
            Target = new TargetConfig { Type = "app", Value = KnownTargets.DotsAppUserModelId },
        });

        var errors = ConfigValidator.Validate(config);
        Assert.Contains(errors, error => error.Contains("重複", StringComparison.Ordinal));
    }
}
