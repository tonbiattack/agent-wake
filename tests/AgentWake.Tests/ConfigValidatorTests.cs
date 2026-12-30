using AgentWake.Core.Configuration;

namespace AgentWake.Tests;

public class ConfigValidatorTests
{
    [Fact]
    public void DefaultConfigIsValid()
    {
        Assert.Empty(ConfigValidator.Validate(ConfigStore.CreateDefault()));
    }

    [Fact]
    public void DuplicatePhraseAcrossRoutesIsRejected()
    {
        var config = ConfigStore.CreateDefault();
        config.Routes[1].Phrases[0].Text = "ハロードット";

        var errors = ConfigValidator.Validate(config);
        Assert.Contains(errors, error => error.Contains("重複", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("file:///c:/windows/cmd.exe")]
    [InlineData("https://user:password@example.com/")]
    [InlineData("not a url")]
    [InlineData("javascript:alert(1)")]
    public void InvalidUrlTargetIsRejected(string url)
    {
        var config = ConfigStore.CreateDefault();
        config.Routes[0].Target = new TargetConfig { Type = "url", Value = url };
        Assert.NotEmpty(ConfigValidator.Validate(config));
    }

    [Fact]
    public void AppTargetRequiresExePathOrUserModelId()
    {
        var config = ConfigStore.CreateDefault();
        config.Routes[0].Target = new TargetConfig { Type = "app", Value = "calc.exe" };
        Assert.NotEmpty(ConfigValidator.Validate(config));

        config.Routes[0].Target = new TargetConfig { Type = "app", Value = @"C:\Windows\System32\calc.exe" };
        Assert.Empty(ConfigValidator.Validate(config));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(600_001)]
    public void CooldownOutOfRangeIsRejected(int cooldown)
    {
        var config = ConfigStore.CreateDefault();
        config.Listening.CooldownMs = cooldown;
        Assert.NotEmpty(ConfigValidator.Validate(config));
    }

    [Fact]
    public void InvalidVoiceModeIsRejected()
    {
        var config = ConfigStore.CreateDefault();
        config.Routes[0].Voice.Mode = "send";
        Assert.NotEmpty(ConfigValidator.Validate(config));
    }

    [Fact]
    public void MissingRoutesIsRejected()
    {
        var config = ConfigStore.CreateDefault();
        config.Routes.Clear();
        Assert.NotEmpty(ConfigValidator.Validate(config));
    }

    [Fact]
    public void ConfigStoreRoundTrips()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "test-data-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "config.json");
        try
        {
            var config = ConfigStore.CreateDefault();
            config.Listening.ConfidenceThreshold = 0.7;
            ConfigStore.Save(path, config);
            var loaded = ConfigStore.Load(path);
            Assert.Equal(0.7, loaded.Listening.ConfidenceThreshold, 6);
            Assert.Equal(2, loaded.Routes.Count);
            Assert.Equal("ハロードット", loaded.Routes[0].Phrases[0].Text);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
