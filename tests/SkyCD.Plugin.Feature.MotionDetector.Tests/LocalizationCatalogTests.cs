using SkyCD.SDK.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SkyCD.Plugin.Feature.MotionDetector.Configuration;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Localization;
using Xunit;
using YamlDotNet.Serialization;

namespace SkyCD.Plugin.Feature.MotionDetector.Tests;

public sealed class LocalizationCatalogTests
{
    [Fact]
    public void SupportedCulturesAreEnglishAndLithuanian()
    {
        Assert.Equivalent(new[] { "en", "lt" }, RegisteredCatalog().GetSupportedCultures());
    }

    [Fact]
    public void CatalogServesOnlyTheRequestedLanguage()
    {
        var catalogs = RegisteredCatalog();

        Assert.Contains("Motion detector", catalogs.GetCatalog("en"));
        Assert.DoesNotContain("Judesio detektorius", catalogs.GetCatalog("en"));
        Assert.Contains("Judesio detektorius", catalogs.GetCatalog("lt"));
    }

    [Fact]
    public void UnknownCultureReturnsNullSoTheHostFallsBackToEnglish()
    {
        Assert.Null(RegisteredCatalog().GetCatalog("fr"));
    }

    [Fact]
    public void BlankCultureIsRejected()
    {
        Assert.Throws<ArgumentException>(() => RegisteredCatalog().GetCatalog(" "));
    }

    [Fact]
    public void CatalogsParseToIdenticalFlatKeySets()
    {
        var catalogs = RegisteredCatalog();
        var english = Parse(catalogs.GetCatalog("en")!);
        var lithuanian = Parse(catalogs.GetCatalog("lt")!);

        Assert.Equivalent(english.Keys, lithuanian.Keys);
        Assert.All(english.Values, value => Assert.NotNull(value));
    }

    [Fact]
    public void EnglishCatalogCoversEveryStaticKey()
    {
        var english = Parse(RegisteredCatalog().GetCatalog("en")!);
        Assert.Equal("plugins.feature.motiondetector", MotionDetectorKeys.Namespace);
        var fields = typeof(MotionDetectorKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);

        Assert.NotEmpty(fields);
        foreach (var key in fields)
        {
            Assert.DoesNotContain(MotionDetectorKeys.Namespace, key);
            Assert.True(english.ContainsKey(key), $"Missing key: {key}");
        }
    }

    [Fact]
    public void EnglishCatalogCoversDetectorAndParameterKeyFamilies()
    {
        var english = Parse(RegisteredCatalog().GetCatalog("en")!);

        Assert.Contains(english.Keys, key => key.StartsWith("window.motion.detector.", StringComparison.Ordinal));
        Assert.Contains(english.Keys, key => key.StartsWith("window.options.parameter.", StringComparison.Ordinal));
        Assert.True(english.ContainsKey("window.general.source_kind.file"));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("lt")]
    public void EveryDetectorAndParameterKeyResolvesToTranslatedText(string culture)
    {
        var catalog = Parse(RegisteredCatalog().GetCatalog(culture)!);

        foreach (var spec in DetectorCatalog.Specs)
        {
            AssertResolves(catalog, MotionDetectorKeys.DetectorName(spec.Id), culture, spec.Id);
            AssertResolves(catalog, MotionDetectorKeys.DetectorDescription(spec.Id), culture, spec.Id);
            foreach (var parameter in spec.Parameters)
            {
                AssertResolves(catalog, MotionDetectorKeys.ParameterName(parameter.Key), culture,
                    $"{spec.Id}/{parameter.Key}");
            }
        }
    }

    private static void AssertResolves(Dictionary<string, string?> catalog, string key, string culture, string owner)
    {
        Assert.True(catalog.ContainsKey(key), $"Missing {culture} key: {key} (used by {owner})");
        Assert.False(string.IsNullOrWhiteSpace(catalog[key]), $"Empty {culture} value: {key} (used by {owner})");
    }

    internal static EmbeddedTranslationCatalog RegisteredCatalog()
    {
        var registry = new RecordingRegistry();
        _ = new MotionDetectorPlugin(translations: registry);
        return Assert.IsType<EmbeddedTranslationCatalog>(registry.Registered);
    }

    private sealed class RecordingRegistry : ITranslationService
    {
        public EmbeddedTranslationCatalog? Registered { get; private set; }

        public void RegisterCatalog(EmbeddedTranslationCatalog catalog) => Registered = catalog;

        public System.Collections.Generic.IReadOnlyList<SkyCD.SDK.Capabilities.AutoTranslation.ConfiguredAutomaticTranslator>
            ConfiguredAutomaticTranslators => [];

        public System.Threading.Tasks.Task<string> DoAutomaticTranslatationAsync(string serviceId, string text,
            string? langFrom, string langTo, System.Threading.CancellationToken cancellationToken = default)
            => throw new System.NotSupportedException();
    }

    internal static Dictionary<string, string?> ParseCatalog(string yaml) => Parse(yaml);

    private static Dictionary<string, string?> Parse(string yaml)
    {
        var parsed = new DeserializerBuilder().WithDuplicateKeyChecking().Build()
            .Deserialize<Dictionary<string, object?>>(yaml);
        var flat = new Dictionary<string, string?>(StringComparer.Ordinal);
        Flatten(parsed, null, flat);
        return flat;
    }

    private static void Flatten(IDictionary<string, object?> node, string? prefix, Dictionary<string, string?> flat)
    {
        foreach (var pair in node)
        {
            var key = prefix is null ? pair.Key : prefix + "." + pair.Key;
            if (pair.Value is IDictionary<object, object> children)
            {
                var nested = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var child in children)
                {
                    nested.Add((string)child.Key, child.Value);
                }

                Flatten(nested, key, flat);
            }
            else
            {
                flat[key] = pair.Value?.ToString();
            }
        }
    }
}
