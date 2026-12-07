using System.Diagnostics;
using System.Text.Json;
using Laywerty.Core.Detection;
using Laywerty.Core.Tests.Dictionaries;
using Xunit.Abstractions;

namespace Laywerty.Core.Tests.Detection;

public class GoldenDecisionsTests(ITestOutputHelper output)
{
    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void GoldenDecisionsMatchUpstream()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "golden_decisions.json");
        var vectors = JsonSerializer.Deserialize<GoldenVector[]>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.InRange(vectors.Length, 30, 60);

        var detector = new LanguageDetector(DetectionFixtures.PinnedDictionary.Value);
        var inputs = vectors.Select(vector =>
            DetectionFixtures.FromQwerty(vector.Typed, ParseLanguage(vector.Layout),
                vector.Context == "none" ? null : ParseLanguage(vector.Context))).ToArray();

        var mismatches = new List<string>();
        int falseCorrections = 0, missedCorrections = 0;
        for (int i = 0; i < vectors.Length; i++)
        {
            var vector = vectors[i];
            DetectionResult result = detector.Detect(inputs[i]);
            string actual = result.ShouldSwitch ? $"switchTo:{Code(result.TargetLanguage)}" : "noSwitch";
            if (actual != vector.Expect)
            {
                mismatches.Add($"{vector.Typed} [{vector.Layout}, {vector.Context}]: expected {vector.Expect}, got {actual}");
                if (result.ShouldSwitch) falseCorrections++;
                else missedCorrections++;
            }
            else
            {
                LayoutCandidate expected = result.ShouldSwitch ? inputs[i].Alternative : inputs[i].Current;
                Assert.Equal(expected.Text, result.Replacement);
                Assert.Equal(expected.Language, result.TargetLanguage);
            }
        }
        output.WriteLine($"{vectors.Length} vectors; false corrections: {falseCorrections}; missed corrections: {missedCorrections}.");
        Assert.Empty(mismatches);

        // Взвешенное измерение исключает отображение тестовых данных и построение словаря.
        foreach (var input in inputs)
            detector.Detect(input);
        const int repetitions = 1000;
        var stopwatch = Stopwatch.StartNew();
        for (int iteration = 0; iteration < repetitions; iteration++)
            foreach (var input in inputs)
                detector.Detect(input);
        stopwatch.Stop();
        output.WriteLine($"Warmed {repetitions * inputs.Length} decisions: {stopwatch.Elapsed.TotalMilliseconds:F1} ms, " +
            $"{stopwatch.Elapsed.TotalMicroseconds / (repetitions * inputs.Length):F2} us/decision.");
    }

    private static Language ParseLanguage(string code) => code switch
    {
        "en" => Language.English,
        "ru" => Language.Russian,
        _ => throw new ArgumentException($"Unknown fixture language: {code}")
    };

    private static string Code(Language language) => language == Language.English ? "en" : "ru";

    private sealed record GoldenVector(string Typed, string Layout, string Context, string Expect);
}
