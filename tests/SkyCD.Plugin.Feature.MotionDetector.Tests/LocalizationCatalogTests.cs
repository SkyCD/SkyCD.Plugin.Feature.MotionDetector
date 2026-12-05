using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SkyCD.Plugin.Feature.MotionDetector.Configuration;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using Xunit;
using YamlDotNet.Serialization;

namespace SkyCD.Plugin.Feature.MotionDetector.Tests;

public sealed class LocalizationCatalogTests
{
    [Fact]
    public void SupportedCulturesAreEnglishAndLithuanian()
    {
        Assert.Equivalent(new[] { "en", "lt" }, new MotionDetectorPlugin().GetSupportedCultures());
    }

    [Fact]
    public void CatalogServesOnlyTheRequestedLanguage()
    {
        var plugin = new MotionDetectorPlugin();

        Assert.Contains("Motion detector", plugin.GetCatalog("en"));
        Assert.DoesNotContain("Judesio detektorius", plugin.GetCatalog("en"));
        Assert.Contains("Judesio detektorius", plugin.GetCatalog("lt"));
    }

    [Fact]
    public void UnknownCultureReturnsNullSoTheHostFallsBackToEnglish()
    {
        Assert.Null(new MotionDetectorPlugin().GetCatalog("fr"));
    }

    [Fact]
    public void BlankCultureIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new MotionDetectorPlugin().GetCatalog(" "));
    }

    [Fact]
    public void CatalogsMatchTheEmbeddedDocuments()
    {
        var plugin = new MotionDetectorPlugin();
        var catalogs = plugin.GetTranslations();

        Assert.Equivalent(new[] { "en", "lt" }, catalogs.Keys);
        Assert.Equal(plugin.GetCatalog("en"), catalogs["en"]);
        Assert.Equal(plugin.GetCatalog("lt"), catalogs["lt"]);
    }

    [Fact]
    public void CatalogsParseToIdenticalFlatKeySets()
    {
        var plugin = new MotionDetectorPlugin();
        var english = Parse(plugin.GetCatalog("en")!);
        var lithuanian = Parse(plugin.GetCatalog("lt")!);

        Assert.Equivalent(english.Keys, lithuanian.Keys);
        Assert.All(english.Values, value => Assert.NotNull(value));
    }

    [Fact]
    public void EnglishCatalogCoversEveryStaticKey()
    {
        var english = Parse(new MotionDetectorPlugin().GetCatalog("en")!);
        const string scope = "plugins.SkyCD.Plugin.MotionDetector.";
        var fields = typeof(MotionDetectorKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);

        Assert.NotEmpty(fields);
        foreach (var key in fields)
        {
            Assert.StartsWith(scope, key);
            Assert.True(english.ContainsKey(key[scope.Length..]), $"Missing key: {key}");
        }
    }

    [Fact]
    public void EnglishCatalogCoversDetectorAndParameterKeyFamilies()
    {
        var english = Parse(new MotionDetectorPlugin().GetCatalog("en")!);

        Assert.Contains(english.Keys, key => key.StartsWith("ui.Detector.", StringComparison.Ordinal));
        Assert.Contains(english.Keys, key => key.StartsWith("ui.Parameter.", StringComparison.Ordinal));
        Assert.True(english.ContainsKey("ui.SourceKind.File"));
    }

    private static Dictionary<string, string?> Parse(string yaml) =>
        new DeserializerBuilder().WithDuplicateKeyChecking().Build()
            .Deserialize<Dictionary<string, string?>>(yaml);
}
