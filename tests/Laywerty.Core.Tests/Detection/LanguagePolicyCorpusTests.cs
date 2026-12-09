using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Tests.Dictionaries;
using Xunit.Abstractions;

namespace Laywerty.Core.Tests.Detection;

/// <summary>Исправлены синтетические метки намерений для измерения изменений политики языка.</summary>
public class LanguagePolicyCorpusTests(ITestOutputHelper output)
{
    private static readonly string[] ProseGroups =
        ["prose", "prose-diagnostic", "short", "collision", "typo", "punctuation"];

    private static readonly string[] SentinelIds =
    [
        "lp-0562", "lp-0580", "lp-1628", "lp-1875", "lp-1876", "lp-1905", "lp-1906", "lp-1907",
        "lp-1908", "lp-2211", "lp-2212", "lp-2481", "lp-2482", "lp-2499", "lp-2500", "lp-2671",
        "lp-2672", "lp-2679", "lp-2680", "lp-3159", "lp-3275", "lp-3277"
    ];

    [Fact]
    public void CorpusMatchesFrozenManifest()
    {
        const string expectedHash = "423E7B27CAB9B8D9EE1018ED685FD241B96E2F5EA2ACE8689A23FF2ECEAEC5B0";
        string actualHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(CorpusPath)));
        Assert.Equal(expectedHash, actualHash);
        var cases = LoadCases();
        Assert.Equal(4199, cases.Length);
        Assert.Equal(3161, cases.Count(c => c.Split == "development"));
        Assert.Equal(1038, cases.Count(c => c.Split == "held-out"));
        Assert.Equal(SentinelIds, cases.Where(c => c.Sentinel).Select(c => c.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void CorpusHasUniqueIdsAndValidExplicitReadings()
    {
        var cases = LoadCases();
        Assert.Equal(cases.Length, cases.Select(c => c.Id).Distinct().Count());
        foreach (var c in cases)
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Id));
            Assert.False(string.IsNullOrWhiteSpace(c.Group));
            Assert.False(string.IsNullOrWhiteSpace(c.Family));
            Assert.Contains(c.Split, new[] { "development", "held-out" });
            Assert.Contains(c.CurrentLanguage, new[] { "en", "ru" });
            Assert.Contains(c.AlternativeLanguage, new[] { "en", "ru" });
            Assert.NotEqual(c.CurrentLanguage, c.AlternativeLanguage);
            if (c.PreviousLanguage != null)
                Assert.Contains(c.PreviousLanguage, new[] { "en", "ru" });
            Assert.False(string.IsNullOrWhiteSpace(c.Current));
            Assert.False(string.IsNullOrWhiteSpace(c.Alternative));
            Assert.False(string.IsNullOrWhiteSpace(c.Expected));

            var mapped = DetectionFixtures.FromQwerty(c.Keys, ParseLanguage(c.CurrentLanguage));
            Assert.Equal(mapped.Current.Text, c.Current);
            Assert.Equal(mapped.Alternative.Text, c.Alternative);
            Assert.Equal(c.ExpectedSwitch ? c.AlternativeLanguage : c.CurrentLanguage, c.ExpectedLanguage);
            if (c.LiteralTail != null)
            {
                Assert.Equal("punctuation", c.Group);
                Assert.EndsWith(c.LiteralTail, c.Current);
                Assert.All(c.LiteralTail, ch => Assert.True(char.IsPunctuation(ch)));
                Assert.Equal(c.Alternative[..^c.LiteralTail.Length], c.PeeledAlternative);
            }
            else
            {
                Assert.Null(c.PeeledAlternative);
            }

            string intended = c.ExpectedSwitch
                ? c.PeeledAlternative == null ? c.Alternative : c.PeeledAlternative + c.LiteralTail
                : c.Current;
            Assert.Equal(intended, c.Expected);
            if (c.IsPrefix)
            {
                Assert.NotNull(c.FullIntended);
                Assert.InRange(c.Keys.Length, 4, c.FullIntended.Length - 1);
                Assert.StartsWith(c.Expected, c.FullIntended);
            }
            else
            {
                Assert.Null(c.FullIntended);
            }
            if (c.Sentinel)
                Assert.Equal("development", c.Split);
        }
    }

    [Fact]
    public void CorpusRetainsCoverageAndDisjointFamilyPartitions()
    {
        var cases = LoadCases();
        var boundary = cases.Where(c => !c.IsPrefix).ToArray();
        var code = boundary.Where(c => !c.IsProse).ToArray();
        var prose = boundary.Where(c => c.IsProse).ToArray();
        Assert.All(code, c => Assert.False(c.ExpectedSwitch));
        Assert.True(code.Select(c => (c.CurrentLanguage, c.Current)).Distinct().Count() >= 500);
        Assert.True(prose.Length >= 500);
        foreach (string split in new[] { "development", "held-out" })
        {
            var distinctCode = code.Where(c => c.Split == split)
                .Select(c => (c.ExpectedLanguage, c.Expected)).Distinct().ToArray();
            foreach (string language in new[] { "en", "ru" })
            {
                int uniqueCode = distinctCode.Count(c => c.ExpectedLanguage == language);
                Assert.True(uniqueCode * 3 >= distinctCode.Length,
                    $"{split} {language}: {uniqueCode} of {distinctCode.Length} distinct correct code tokens");
                int native = prose.Count(c => c.Split == split && c.ExpectedLanguage == language && !c.ExpectedSwitch);
                int wrong = prose.Count(c => c.Split == split && c.ExpectedLanguage == language && c.ExpectedSwitch);
                Assert.True(native >= 50, $"{split} {language}: {native} native prose cases");
                Assert.Equal(native, wrong);
                Assert.Contains(cases, c => c.Split == split && c.Group == "prefix-prose" &&
                    c.ExpectedLanguage == language && c.ExpectedSwitch);
                Assert.Contains(cases, c => c.Split == split && c.Group == "prefix-prose" &&
                    c.ExpectedLanguage == language && !c.ExpectedSwitch);
                Assert.Contains(prose, c => c.Split == split && c.Group == "punctuation" &&
                    c.ExpectedLanguage == language && c.ExpectedSwitch && c.Expected != c.Alternative);
                Assert.Contains(prose, c => c.Split == split && c.Group == "punctuation" &&
                    c.ExpectedLanguage == language && !c.ExpectedSwitch);
            }
        }
        Assert.InRange(Math.Abs(prose.Count(c => c.ExpectedLanguage == "en") -
            prose.Count(c => c.ExpectedLanguage == "ru")), 0, 20);

        foreach (string group in new[] { "csharp", "python", "javascript", "json", "xml", "sql", "cli",
                     "identifiers", "urls", "abbreviations", "russian-code", "russian-comment", "collision",
                     "short", "typo", "punctuation", "prefix-code", "prefix-prose" })
            Assert.Contains(cases, c => c.Group == group);

        // Семьи включают ручные инфлексии, варианты падежа/опечатки/знаков препинания и связанные физические
        // чтения (включая столкновения).
        foreach (var family in cases.GroupBy(c => c.Family, StringComparer.Ordinal))
            Assert.Single(family.Select(c => c.Split).Distinct());
        foreach (var keys in cases.GroupBy(c => c.Keys, StringComparer.OrdinalIgnoreCase))
            Assert.Single(keys.Select(c => c.Split).Distinct());
        foreach (var intended in cases.GroupBy(c =>
                     (c.ExpectedLanguage, (c.FullIntended ?? c.Expected).ToLowerInvariant())))
            Assert.Single(intended.Select(c => c.Split).Distinct());

        // Предыдущий диагностический образец имел 123 токена и 127 правильных префиксов в каждом из трёх
        // контекстов, а также 30 завершённых слов с неправильной раскладкой.
        foreach (var context in new[] { ((string?)null, false), ("en", false), ("en", true) })
        {
            Assert.Equal(123, cases.Count(c => c.Diagnostic && c.Group == "code-diagnostic" &&
                (c.PreviousLanguage, c.Terminal) == context));
            Assert.Equal(127, cases.Count(c => c.Diagnostic && c.Group == "prefix-code" &&
                (c.PreviousLanguage, c.Terminal) == context));
        }
        Assert.Equal(15, prose.Count(c => c.Diagnostic && c.ExpectedSwitch && c.ExpectedLanguage == "en"));
        Assert.Equal(15, prose.Count(c => c.Diagnostic && c.ExpectedSwitch && c.ExpectedLanguage == "ru"));
    }

    // Именованные лексические группы не зависят от поля Family. В дополнение к примерам обзора эти включают
    // орфографию, инфлексии, аббревиатуры, пунктуацию и варианты идентификаторов, наблюдаемые в корпусе.
    [Theory]
    [InlineData("en", "\"items\"|<item/>|\"minItems\"|\"maxItems\"|\"uniqueItems\"")]
    [InlineData("en", "dancer|dance")]
    [InlineData("en", "bool|Boolean")]
    [InlineData("en", "asc|ascending")]
    [InlineData("en", "desc|descending")]
    [InlineData("en", "null|notnull|\"nullable\"|nullif")]
    [InlineData("en", "byte|bytes|sbyte|bytearray")]
    [InlineData("en", "int|integer|xs:integer|BigInt|uint")]
    [InlineData("en", "select|selectmany|querySelector")]
    [InlineData("en", "string|str|StringBuilder|xs:string|substring")]
    [InlineData("en", "min|\"minimum\"|minOccurs|\"exclusiveMinimum\"")]
    [InlineData("en", "max|\"maximum\"|maxOccurs")]
    [InlineData("en", "where|where.exe")]
    [InlineData("en", "xmlns|xmlns:xsi")]
    [InlineData("en", "schema|\"$schema\"|xsd:schema|schemaLocation")]
    [InlineData("en", "namespace|targetNamespace")]
    [InlineData("en", "task|TaskCompletionSource|tasklist")]
    [InlineData("en", "token|CancellationToken")]
    [InlineData("en", "save|savepoint")]
    [InlineData("en", "uniq|unique|\"uniqueItems\"")]
    [InlineData("en", "configureAwait|configuration|confguration|--config|config.json")]
    [InlineData("en", "property|\"properties\"|\"additionalProperties\"|\"patternProperties\"")]
    [InlineData("en", "\"pattern\"|\"patternProperties\"")]
    [InlineData("en", "simple|simpleType")]
    [InlineData("en", "singer|song")]
    [InlineData("en", "bake|baker")]
    [InlineData("en", "read|reader|readonly|ReadOnlySpan")]
    [InlineData("en", "write|writer")]
    [InlineData("en", "example.com|https://example.com|https://example.com/docs")]
    [InlineData("en", "hello|helo|Hello,")]
    [InlineData("en", "friend|freind|Friend.")]
    [InlineData("en", "delete|del")]
    [InlineData("en", "id|uid|identity|getUserId|document.getElementById")]
    [InlineData("en", "dict|ToDictionary|ConcurrentDictionary")]
    [InlineData("en", "fn|function")]
    [InlineData("en", "fmt|format|\"format\"")]
    [InlineData("ru", "закрывать|закрыть")]
    [InlineData("ru", "сохранять|сохранить")]
    [InlineData("ru", "получать|получить")]
    [InlineData("ru", "открывать|открыть")]
    [InlineData("ru", "писать|писатель|письмо|запись")]
    [InlineData("ru", "читать|читатель|чтение|прочитать")]
    [InlineData("ru", "ответа|отвечать")]
    [InlineData("ru", "певец|песня")]
    [InlineData("ru", "отправить|отправлять")]
    [InlineData("ru", "выбрать|выбирать")]
    [InlineData("ru", "менять|изменения|заменить")]
    [InlineData("ru", "дождаться|ждать")]
    [InlineData("ru", "счётчик|пересчитать")]
    [InlineData("ru", "словарь|Слово!")]
    [InlineData("ru", "строка|строку|номерСтроки")]
    [InlineData("ru", "учитель|учительь|учиться|ученик")]
    [InlineData("ru", "привет|превет|Привет,")]
    [InlineData("ru", "сегодня|сегодя|севодня|Сегодня,")]
    [InlineData("ru", "друг|другг|Друг.")]
    [InlineData("ru", "закрыть|закрываем|закрывать")]
    [InlineData("ru", "сохранить|сохранять|сохраняем|хранилище")]
    [InlineData("ru", "получить|получать|получаем")]
    [InlineData("ru", "платёж|доплата|предоплата|оплачиваем|оплаченные|суммаПлатежа")]
    [InlineData("ru", "длительность|длину|удлинитель|продлеваем")]
    [InlineData("ru", "свободные|освобождаем")]
    [InlineData("ru", "старый|устаревшие")]
    [InlineData("ru", "сворачиваем|разворачиваем")]
    [InlineData("ru", "блокируем|разблокируем|заблокированные")]
    [InlineData("ru", "склад|код_склада")]
    [InlineData("ru", "бронь|датаБрони")]
    public void IndependentlySpecifiedLexicalFamiliesRemainTogether(string language, string variantList)
    {
        var cases = LoadCases();
        var variants = variantList.Split('|');
        var related = variants.SelectMany(variant =>
        {
            var matches = cases.Where(c => c.ExpectedLanguage == language &&
                string.Equals(c.FullIntended ?? c.Expected, variant, StringComparison.OrdinalIgnoreCase)).ToArray();
            Assert.True(matches.Length > 0, $"Missing explicit {language} family variant '{variant}'.");
            return matches;
        }).ToArray();
        Assert.Single(related.Select(c => c.Family).Distinct());
        Assert.Single(related.Select(c => c.Split).Distinct());
    }

    [Fact]
    public void HeAndRuCollisionPreservesBothIntentLabelsInOnePartition()
    {
        var cases = LoadCases().Where(c => c.Group == "short" && c.Keys == "he").ToArray();
        Assert.Equal(4, cases.Length);
        Assert.Single(cases.Select(c => c.Family).Distinct());
        Assert.Single(cases.Select(c => c.Split).Distinct());
        foreach (var c in cases)
        {
            Assert.Equal(c.CurrentLanguage == "en" ? "he" : "ру", c.Current);
            Assert.Equal(c.AlternativeLanguage == "en" ? "he" : "ру", c.Alternative);
        }
        Assert.Equal(
            new[] { ("en", false), ("en", true), ("ru", false), ("ru", true) },
            cases.Select(c => (c.ExpectedLanguage, c.ExpectedSwitch))
                .OrderBy(pair => pair.ExpectedLanguage, StringComparer.Ordinal).ThenBy(pair => pair.ExpectedSwitch));
    }

    [Theory]
    [InlineData(true, true, "ru", "привет", "true-correction")]
    [InlineData(true, false, "en", "ghbdtn", "miss")]
    [InlineData(false, true, "ru", "привет", "false-correction")]
    [InlineData(false, false, "en", "ghbdtn", "correct-abstention")]
    [InlineData(true, true, "ru", "Привет", "wrong-replacement")]
    [InlineData(true, true, "en", "привет", "wrong-replacement")]
    [InlineData(false, false, "en", "other", "wrong-replacement")]
    [InlineData(false, false, "ru", "ghbdtn", "wrong-replacement")]
    public void EvaluatorDistinguishesDecisionsAndExactOutput(bool expectedSwitch, bool actualSwitch,
        string actualLanguage, string actualText, string expectedOutcome)
    {
        string expectedLanguage = expectedSwitch ? "ru" : "en";
        string expectedText = expectedSwitch ? "привет" : "ghbdtn";
        var actual = new DetectionResult(actualSwitch, ParseLanguage(actualLanguage), actualText);
        Assert.Equal(expectedOutcome, Classify(expectedSwitch, ParseLanguage(expectedLanguage), expectedText, actual));
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void KnownCorrectSentinelsMatchExactDecisions()
    {
        var detector = new LanguageDetector(DetectionFixtures.PinnedDictionary.Value);
        var instant = new InstantCorrectionAnalyzer(DetectionFixtures.PinnedDictionary.Value);
        var sentinels = LoadCases().Where(c => c.Sentinel).ToArray();
        Assert.Equal(SentinelIds, sentinels.Select(c => c.Id).Order(StringComparer.Ordinal));
        foreach (var c in sentinels)
        {
            var actual = Evaluate(c, c.ToRequest(), detector, instant);
            Assert.True(c.ExpectedSwitch == actual.ShouldSwitch &&
                ParseLanguage(c.ExpectedLanguage) == actual.TargetLanguage && c.Expected == actual.Replacement,
                $"{c.Id}: expected ({c.ExpectedSwitch}, {c.ExpectedLanguage}, '{c.Expected}'), got {actual}");
        }
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void CorpusDecisionsAreRepeatableAndReportedByPartition()
    {
        var detector = new LanguageDetector(DetectionFixtures.PinnedDictionary.Value);
        var instant = new InstantCorrectionAnalyzer(DetectionFixtures.PinnedDictionary.Value);
        var rows = LoadCases().Select(c =>
        {
            var request = c.ToRequest();
            var first = Evaluate(c, request, detector, instant);
            var second = Evaluate(c, request, detector, instant);
            Assert.Equal(first, second);
            return new Measurement(c, first, Classify(c.ExpectedSwitch, ParseLanguage(c.ExpectedLanguage), c.Expected, first));
        }).ToArray();

        output.WriteLine("Partition | Scope | N | True corrections | False corrections | Misses | Correct abstentions | Wrong replacements");
        foreach (string split in new[] { "all", "development", "held-out" })
        {
            var subset = rows.Where(r => split == "all" || r.Case.Split == split).ToArray();
            var boundary = subset.Where(r => !r.Case.IsPrefix).ToArray();
            var prefix = subset.Where(r => r.Case.IsPrefix).ToArray();
            WriteCounts(split, "boundary", boundary);
            WriteCounts(split, "EN->RU", boundary.Where(r => r.Case.CurrentLanguage == "en"));
            WriteCounts(split, "RU->EN", boundary.Where(r => r.Case.CurrentLanguage == "ru"));
            WriteCounts(split, "code", boundary.Where(r => !r.Case.IsProse));
            WriteCounts(split, "prose (including typo, short, collision and punctuation)", boundary.Where(r => r.Case.IsProse));
            WriteCounts(split, "prefix", prefix);
            WriteCounts(split, "prefix EN->RU", prefix.Where(r => r.Case.CurrentLanguage == "en"));
            WriteCounts(split, "prefix RU->EN", prefix.Where(r => r.Case.CurrentLanguage == "ru"));
            foreach (var group in subset.GroupBy(r => r.Case.Group).OrderBy(g => g.Key, StringComparer.Ordinal))
                WriteCounts(split, group.Key, group);
        }

        foreach (var context in rows.Where(r => r.Case.Diagnostic && !r.Case.IsProse)
                     .GroupBy(r => (r.Case.Group, r.Case.PreviousLanguage, r.Case.Terminal)))
            WriteCounts("diagnostic", $"{context.Key.Group}, previous={context.Key.PreviousLanguage ?? "none"}, terminal={context.Key.Terminal}", context);
        foreach (var group in rows.Where(r => r.Case.Diagnostic && r.Case.IsProse && r.Case.ExpectedSwitch)
                     .GroupBy(r => r.Case.ExpectedLanguage))
            WriteCounts("diagnostic", $"wrong layout -> {group.Key}", group);

        foreach (var row in rows.Where(r => r.Outcome is not ("true-correction" or "correct-abstention")))
            output.WriteLine($"{row.Case.Id} [{row.Case.Split}/{row.Case.Group}] {row.Outcome}: " +
                $"'{row.Case.Current}' -> expected '{row.Case.Expected}' ({row.Case.ExpectedLanguage}, {row.Case.ExpectedSwitch}), " +
                $"actual '{row.Actual.Replacement}' ({row.Actual.TargetLanguage}, {row.Actual.ShouldSwitch}).");
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void TechnicalVocabularyComparisonByPartition()
    {
        var detector = new LanguageDetector(DetectionFixtures.PinnedDictionary.Value);
        var instant = new InstantCorrectionAnalyzer(DetectionFixtures.PinnedDictionary.Value);
        var vocabulary = TechnicalVocabularyTests.LoadSupplement();
        var empty = TechnicalVocabulary.Load(new StringReader(""), new StringReader(""), new StringReader(""));
        var comparisons = LoadCases().Select(c =>
        {
            var request = c.ToRequest();
            var disabled = Evaluate(c, request, detector, instant);
            Assert.Equal(disabled, Evaluate(c, request with { TechnicalVocabulary = empty }, detector, instant));
            var enabled = Evaluate(c, request with { TechnicalVocabulary = vocabulary }, detector, instant);
            if (c.IsPrefix)
                Assert.Equal(disabled, enabled);
            foreach (var mode in new[] { CorrectionMode.ManualOnly, CorrectionMode.Conservative, CorrectionMode.Contextual })
            {
                var selected = request with
                {
                    Mode = mode,
                    Region = c.IsProse || c.Group == "prefix-prose" ? TextRegion.Prose : TextRegion.Code
                };
                var without = Evaluate(c, selected, detector, instant);
                var with = Evaluate(c, selected with { TechnicalVocabulary = vocabulary }, detector, instant);
                Assert.False(!c.ExpectedSwitch && !disabled.ShouldSwitch && without.ShouldSwitch,
                    $"{c.Id} {c.Split} {c.CurrentLanguage} {mode}: new false correction versus disabled Inherit.");
                Assert.False(!c.ExpectedSwitch && !enabled.ShouldSwitch && with.ShouldSwitch,
                    $"{c.Id} {c.Split} {c.CurrentLanguage} {mode}: new false correction versus enabled Inherit.");
                Assert.False(!c.ExpectedSwitch && !without.ShouldSwitch && with.ShouldSwitch,
                    $"{c.Id} {c.Split} {c.CurrentLanguage} {mode}: new false correction with vocabulary enabled.");
            }
            string Outcome(DetectionResult result) =>
                Classify(c.ExpectedSwitch, ParseLanguage(c.ExpectedLanguage), c.Expected, result);
            return (Case: c, Disabled: new Measurement(c, disabled, Outcome(disabled)),
                Enabled: new Measurement(c, enabled, Outcome(enabled)));
        }).ToArray();

        output.WriteLine("Partition | Scope | N | True corrections | False corrections | Misses | Correct abstentions | Wrong replacements");
        foreach (string split in new[] { "all", "development", "held-out" })
        {
            var subset = comparisons.Where(row => split == "all" || row.Case.Split == split).ToArray();
            foreach (bool enabled in new[] { false, true })
            {
                var rows = subset.Select(row => enabled ? row.Enabled : row.Disabled).ToArray();
                var boundary = rows.Where(row => !row.Case.IsPrefix).ToArray();
                string mode = enabled ? "enabled" : "disabled";
                WriteCounts(split, $"{mode} boundary", boundary);
                WriteCounts(split, $"{mode} EN->RU", boundary.Where(row => row.Case.CurrentLanguage == "en"));
                WriteCounts(split, $"{mode} RU->EN", boundary.Where(row => row.Case.CurrentLanguage == "ru"));
                WriteCounts(split, $"{mode} prose", boundary.Where(row => row.Case.IsProse));
                WriteCounts(split, $"{mode} code", boundary.Where(row => !row.Case.IsProse));
                WriteCounts(split, $"{mode} protected code", boundary.Where(row => !row.Case.IsProse &&
                    (vocabulary.IsProtected(row.Case.Current) ||
                     vocabulary.IsProtected(LanguageDetector.Core(row.Case.Current) ?? ""))));
                WriteCounts(split, $"{mode} identifiers", boundary.Where(row => row.Case.Group == "identifiers"));
                WriteCounts(split, $"{mode} prefix", rows.Where(row => row.Case.IsPrefix));
                foreach (var group in rows.GroupBy(row => (row.Case.Group, row.Case.CurrentLanguage))
                             .OrderBy(group => group.Key.Group, StringComparer.Ordinal)
                             .ThenBy(group => group.Key.CurrentLanguage, StringComparer.Ordinal))
                    WriteCounts(split, $"{mode} group {group.Key.Group} {group.Key.CurrentLanguage}", group);
                foreach (var context in rows.GroupBy(row => (row.Case.IsPrefix, row.Case.CurrentLanguage,
                                 row.Case.PreviousLanguage, row.Case.Terminal))
                             .OrderBy(group => group.Key.IsPrefix)
                             .ThenBy(group => group.Key.CurrentLanguage, StringComparer.Ordinal)
                             .ThenBy(group => group.Key.PreviousLanguage, StringComparer.Ordinal)
                             .ThenBy(group => group.Key.Terminal))
                    WriteCounts(split, $"{mode} context {(context.Key.IsPrefix ? "prefix" : "boundary")} " +
                        $"{context.Key.CurrentLanguage} previous={context.Key.PreviousLanguage ?? "none"} terminal={context.Key.Terminal}",
                        context);
            }
        }

        var changes = comparisons.Where(row => row.Disabled.Actual != row.Enabled.Actual).ToArray();
        foreach (var row in changes)
            output.WriteLine($"{row.Case.Id} [{row.Case.Split}/{row.Case.Group}] '{row.Case.Current}' / '{row.Case.Alternative}': " +
                $"{row.Disabled.Outcome} -> {row.Enabled.Outcome}; expected '{row.Case.Expected}', " +
                $"disabled '{row.Disabled.Actual.Replacement}', enabled '{row.Enabled.Actual.Replacement}'; " +
                $"context {row.Disabled.Actual.ContextLanguage} -> {row.Enabled.Actual.ContextLanguage}.");

        // Никакая отдельная запись ни в одной из партиций или направлений не может получить ложное
        // исправление.
        Assert.DoesNotContain(changes, row =>
            row.Disabled.Outcome != "false-correction" && row.Enabled.Outcome == "false-correction");
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void ProtectedCodeCorpusRemainsUnchangedInExplicitModes()
    {
        var detector = new LanguageDetector(DetectionFixtures.PinnedDictionary.Value);
        var vocabulary = TechnicalVocabularyTests.LoadSupplement();
        var rows = LoadCases().Where(c => c.Split == "held-out" && !c.IsPrefix && !c.IsProse).ToArray();
        Assert.Equal(404, rows.Length);
        var distinctTokens = rows.Select(c => (c.CurrentLanguage, c.Current)).Distinct().ToArray();
        Assert.Equal(342, distinctTokens.Length);
        Assert.Equal(199, distinctTokens.Count(token => token.CurrentLanguage == "en"));
        Assert.Equal(143, distinctTokens.Count(token => token.CurrentLanguage == "ru"));
        Assert.DoesNotContain(rows, c => vocabulary.IsProtected(c.Current) ||
            vocabulary.IsProtected(LanguageDetector.Core(c.Current) ?? ""));
        foreach (var row in rows)
        {
            foreach (var mode in new[] { CorrectionMode.ManualOnly, CorrectionMode.Conservative, CorrectionMode.Contextual })
            {
                var request = row.ToRequest() with { Mode = mode, Region = TextRegion.Code, TechnicalVocabulary = vocabulary };
                DetectionFixtures.Expect(detector, request, false, row.Current);
            }
        }
    }

    [DirectionalThresholdExperimentFact("development")]
    [Trait("Category", "ThresholdExperiment")]
    public void DirectionalThresholdDevelopmentSearch()
    {
        var detector = new LanguageDetector(DetectionFixtures.PinnedDictionary.Value);
        var instant = new InstantCorrectionAnalyzer(DetectionFixtures.PinnedDictionary.Value);
        var development = LoadCases().Where(c => c.Split == "development").ToArray();
        foreach (var source in new[] { Language.English, Language.Russian })
        {
            var target = source == Language.English ? Language.Russian : Language.English;
            foreach (bool prefix in new[] { false, true })
            {
                var cases = development.Where(c => c.IsPrefix == prefix && ParseLanguage(c.CurrentLanguage) == source).ToArray();
                var legacy = new DetectionThresholds(source, target);
                var baseline = MeasureThresholds(cases, null, detector, instant);
                Assert.Equal(baseline, MeasureThresholds(cases, legacy, detector, instant));
                var grid = prefix
                    ? from floor in new[] { 25, 30, 35, 40 }
                      from margin in new[] { 20, 25, 30, 35 }
                      from minimum in new[] { 4, 5 }
                      select new DetectionThresholds(source, target, instantFloor: floor, instantMargin: margin, minimumInstantLength: minimum)
                    : from collision in new[] { 5, 10, 15 }
                      from incumbent in new[] { 15, 20, 25, 30 }
                      from minimum in new[] { 4, 5 }
                      select new DetectionThresholds(source, target, collision, incumbent, minimum);
                string scope = $"{source}->{target} {(prefix ? "instant" : "boundary")}";
                var eligible = new List<(DetectionThresholds Definition, int Misses, int Distance)>();
                foreach (var definition in grid)
                {
                    var rows = MeasureThresholds(cases, definition, detector, instant);
                    bool admissible = IsAdmissible(baseline, rows);
                    int misses = rows.Count(row => row.Outcome == "miss");
                    int distance = prefix
                        ? Math.Abs(definition.InstantFloor - legacy.InstantFloor) +
                          Math.Abs(definition.InstantMargin - legacy.InstantMargin) +
                          Math.Abs(definition.MinimumInstantLength - legacy.MinimumInstantLength)
                        : Math.Abs(definition.CollisionGap - legacy.CollisionGap) +
                          Math.Abs(definition.IncumbentGap - legacy.IncumbentGap) +
                          Math.Abs(definition.MinimumBoundaryLength - legacy.MinimumBoundaryLength);
                    WriteCounts("development", $"{scope} {Describe(definition, prefix)} eligible={admissible}", rows);
                    if (admissible)
                        eligible.Add((definition, misses, distance));
                }
                // Сетка перечисляет кортежи в порядке возрастания; порядок LINQ стабилен.
                var selected = eligible.OrderBy(entry => entry.Misses).ThenBy(entry => entry.Distance).First();
                output.WriteLine($"SELECTED {scope}: {Describe(selected.Definition, prefix)}; misses={selected.Misses}");
            }
        }
    }

    private static bool IsAdmissible(Measurement[] baseline, Measurement[] candidate) =>
        baseline.Zip(candidate).All(pair =>
            (pair.Second.Outcome != "false-correction" || pair.First.Outcome == "false-correction") &&
            (pair.Second.Outcome != "wrong-replacement" || pair.First.Outcome == "wrong-replacement") &&
            (pair.First.Outcome != "true-correction" || pair.Second.Outcome == "true-correction"));

    private static string Describe(DetectionThresholds definition, bool prefix) =>
        prefix
            ? $"({definition.InstantFloor},{definition.InstantMargin},{definition.MinimumInstantLength})"
            : $"({definition.CollisionGap},{definition.IncumbentGap},{definition.MinimumBoundaryLength})";

    private static Measurement[] MeasureThresholds(CorpusCase[] cases, DetectionThresholds? thresholds,
        LanguageDetector detector, InstantCorrectionAnalyzer instant) =>
        cases.Select(c =>
        {
            var result = Evaluate(c, c.ToRequest() with { Thresholds = thresholds }, detector, instant);
            return new Measurement(c, result, Classify(c.ExpectedSwitch, ParseLanguage(c.ExpectedLanguage), c.Expected, result));
        }).ToArray();

    [DirectionalThresholdExperimentFact("held-out")]
    [Trait("Category", "ThresholdExperiment")]
    public void DirectionalThresholdSelectedHeldOutComparison()
    {
        // Заморожено после поиска только для разработки, до оценки любых кандидатов из резерва. Обе стороны
        // выбрали устаревший кортеж.
        var selected = new Dictionary<Language, DetectionThresholds>
        {
            [Language.English] = new(Language.English, Language.Russian, 10, 25, 4, 35, 30, 4, 20),
            [Language.Russian] = new(Language.Russian, Language.English, 10, 25, 4, 35, 30, 4, 20)
        };
        var detector = new LanguageDetector(DetectionFixtures.PinnedDictionary.Value);
        var instant = new InstantCorrectionAnalyzer(DetectionFixtures.PinnedDictionary.Value);
        var cases = LoadCases().Where(c => c.Split == "held-out").ToArray();
        var baseline = MeasureThresholds(cases, null, detector, instant);
        var candidate = cases.Select(c =>
        {
            var result = Evaluate(c, c.ToRequest() with { Thresholds = selected[ParseLanguage(c.CurrentLanguage)] }, detector, instant);
            return new Measurement(c, result, Classify(c.ExpectedSwitch, ParseLanguage(c.ExpectedLanguage), c.Expected, result));
        }).ToArray();
        Assert.Equal(baseline, candidate);
        foreach (var (label, rows) in new[] { ("legacy", baseline), ("selected", candidate) })
        {
            WriteCounts("held-out", $"{label} all", rows);
            foreach (bool prefix in new[] { false, true })
            {
                string scope = prefix ? "instant" : "boundary";
                var subset = rows.Where(row => row.Case.IsPrefix == prefix).ToArray();
                WriteCounts("held-out", $"{label} {scope}", subset);
                WriteCounts("held-out", $"{label} {scope} EN->RU", subset.Where(row => row.Case.CurrentLanguage == "en"));
                WriteCounts("held-out", $"{label} {scope} RU->EN", subset.Where(row => row.Case.CurrentLanguage == "ru"));
                WriteCounts("held-out", $"{label} {scope} prose", subset.Where(row =>
                    row.Case.IsProse || row.Case.Group == "prefix-prose"));
                WriteCounts("held-out", $"{label} {scope} code", subset.Where(row =>
                    !row.Case.IsProse && row.Case.Group != "prefix-prose"));
            }
        }
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void WarmedDecisionLatencyIsReportedSeparatelyForBoundaryAndPrefix()
    {
        var detector = new LanguageDetector(DetectionFixtures.PinnedDictionary.Value);
        var instant = new InstantCorrectionAnalyzer(DetectionFixtures.PinnedDictionary.Value);
        var cases = LoadCases();
        Measure("boundary", cases.Where(c => !c.IsPrefix).Select(c => c.ToRequest()).ToArray(), detector.Detect);
        Measure("prefix", cases.Where(c => c.IsPrefix).Select(c => c.ToRequest()).ToArray(), instant.Evaluate);
        var vocabulary = TechnicalVocabularyTests.LoadSupplement();
        Measure("boundary with vocabulary", cases.Where(c => !c.IsPrefix)
            .Select(c => c.ToRequest() with { TechnicalVocabulary = vocabulary }).ToArray(), detector.Detect);
        Measure("prefix with vocabulary", cases.Where(c => c.IsPrefix)
            .Select(c => c.ToRequest() with { TechnicalVocabulary = vocabulary }).ToArray(), instant.Evaluate);
    }

    private void Measure(string name, DetectionRequest[] requests, Func<DetectionRequest, DetectionResult> evaluate)
    {
        const int warmup = 10;
        const int repetitions = 20;
        for (int i = 0; i < warmup; i++)
            foreach (var request in requests)
                evaluate(request);

        var durations = new long[requests.Length * repetitions];
        int index = 0;
        for (int i = 0; i < repetitions; i++)
        {
            foreach (var request in requests)
            {
                long start = Stopwatch.GetTimestamp();
                evaluate(request);
                durations[index++] = Stopwatch.GetTimestamp() - start;
            }
        }
        Array.Sort(durations);
        double ToMicroseconds(double ticks) => ticks * 1_000_000 / Stopwatch.Frequency;
        double median = ToMicroseconds((durations[(durations.Length - 1) / 2] + durations[durations.Length / 2]) / 2.0);
        double p95 = ToMicroseconds(durations[(int)Math.Ceiling(durations.Length * 0.95) - 1]);
        output.WriteLine(FormattableString.Invariant(
            $"{name}: {durations.Length} decisions; median {median:F3} us; p95 {p95:F3} us (after {warmup} warmup sweeps)."));
    }

    private void WriteCounts(string split, string scope, IEnumerable<Measurement> measurements)
    {
        var rows = measurements.ToArray();
        int Count(string outcome) => rows.Count(r => r.Outcome == outcome);
        int tc = Count("true-correction");
        int fc = Count("false-correction");
        int misses = Count("miss");
        int ca = Count("correct-abstention");
        int wr = Count("wrong-replacement");
        Assert.Equal(rows.Length, tc + fc + misses + ca + wr);
        output.WriteLine($"{split} | {scope} | {rows.Length} | {tc} | {fc} | {misses} | {ca} | {wr}");
    }

    private static string Classify(bool expectedSwitch, Language expectedLanguage, string expectedText, DetectionResult actual)
    {
        // Категории взаимно исключают друг друга. Ошибка принятия решения по направлению переключения имеет
        // приоритет; в противном случае должно совпадать точное текстовое содержание и язык.
        if (expectedSwitch != actual.ShouldSwitch)
            return actual.ShouldSwitch ? "false-correction" : "miss";
        if (expectedLanguage != actual.TargetLanguage || expectedText != actual.Replacement)
            return "wrong-replacement";
        return actual.ShouldSwitch ? "true-correction" : "correct-abstention";
    }

    private static DetectionResult Evaluate(CorpusCase c, DetectionRequest request,
        LanguageDetector detector, InstantCorrectionAnalyzer instant) =>
        c.IsPrefix ? instant.Evaluate(request) : detector.Detect(request);

    private static string CorpusPath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "language-policy-cases.json");

    private static CorpusCase[] LoadCases() =>
        JsonSerializer.Deserialize<CorpusCase[]>(
            File.ReadAllText(CorpusPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    private static Language ParseLanguage(string language) => language switch
    {
        "en" => Language.English,
        "ru" => Language.Russian,
        _ => throw new ArgumentException($"Unknown fixture language: {language}")
    };

    private sealed record Measurement(CorpusCase Case, DetectionResult Actual, string Outcome);

    private sealed record CorpusCase(string Id, string Group, string Family, string Split, string Keys,
        string Current, string CurrentLanguage, string Alternative, string AlternativeLanguage,
        string? PreviousLanguage, bool Terminal, string Expected, string ExpectedLanguage, bool ExpectedSwitch,
        string? FullIntended = null, bool Diagnostic = false, string? LiteralTail = null,
        string? PeeledAlternative = null, bool Sentinel = false)
    {
        public bool IsPrefix => Group.StartsWith("prefix-", StringComparison.Ordinal);
        public bool IsProse => ProseGroups.Contains(Group, StringComparer.Ordinal);

        public DetectionRequest ToRequest() =>
            new(new LayoutCandidate(Current, ParseLanguage(CurrentLanguage)),
                new LayoutCandidate(Alternative, ParseLanguage(AlternativeLanguage))
                {
                    TextWithoutTrailingKeys = PeeledAlternative
                },
                PreviousLanguage == null ? null : ParseLanguage(PreviousLanguage), Terminal)
            {
                BufferedKeyCount = IsPrefix ? Keys.Length : null
            };
    }
}

public sealed class DirectionalThresholdExperimentFactAttribute : FactAttribute
{
    public DirectionalThresholdExperimentFactAttribute(string partition)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PinnedCorpusTests.ResourceDirectoryVariable)) ||
            Environment.GetEnvironmentVariable("LAYWERTY_DIRECTIONAL_THRESHOLD_EXPERIMENT") != partition)
            Skip = $"Explicitly select the pinned {partition} threshold experiment.";
    }
}
