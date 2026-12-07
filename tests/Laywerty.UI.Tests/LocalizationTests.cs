using System.Collections;
using System.Globalization;
using Laywerty.Resources;
using Laywerty.Services;
using Laywerty.ViewModels;
using Laywerty.Core.Settings;

namespace Laywerty.UI.Tests;

public class LocalizationTests
{
    [Fact]
    public void EnglishAndRussianResourceSetsHaveIdenticalNonemptyKeys()
    {
        var english = new UiStrings(CultureInfo.GetCultureInfo("en"));
        var russian = new UiStrings(CultureInfo.GetCultureInfo("ru"));
        var englishKeys = UiStrings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!
            .Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        var russianKeys = UiStrings.ResourceManager.GetResourceSet(CultureInfo.GetCultureInfo("ru"), true, false)!
            .Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        Assert.Equal(englishKeys.Keys.Order(), russianKeys.Keys.Order());
        Assert.All(englishKeys, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value)));
        Assert.All(russianKeys, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value)));
        foreach (string key in new[] { "SettingsTitle", "AutoSwitch",
                     "InstantCorrection", "LearningTitle", "PersonalWords", "VocabularyManualSource",
                     "VocabularyAutomaticSource", "GameDenials",
                     "BackupImportWarning", "UpdatesUnavailable", "BackgroundInputUnavailable",
                     "BackgroundInputAvailable", "RuntimeInactive", "ElevatedHostTitle", "ElevatedHostWarning",
                     "SaveFailed", "InvalidLayout", "AutoStart", "UpdatesAutoCheck", "UpdatesAutoInstall",
                     "Theme", "Sound", "WordExceptions" })
        {
            Assert.Contains(key, englishKeys.Keys);
            Assert.NotEqual(english.Get(key), russian.Get(key));
        }
        foreach (SettingToggle toggle in Enum.GetValues<SettingToggle>())
            Assert.Contains(toggle.ToString(), englishKeys.Keys);
        foreach (BackupIdentifierKind kind in Enum.GetValues<BackupIdentifierKind>())
            Assert.Contains($"BackupIdentifier{kind}", englishKeys.Keys);
        foreach (LayoutAvailability availability in Enum.GetValues<LayoutAvailability>())
            Assert.Contains($"Layout{availability}", englishKeys.Keys);
        foreach (ThemePreference theme in Enum.GetValues<ThemePreference>())
            Assert.Contains($"Theme{theme}", englishKeys.Keys);
    }

    [Fact]
    public void TypoCorrectionStringsAreLocalized()
    {
        var english = new UiStrings(CultureInfo.GetCultureInfo("en"));
        var russian = new UiStrings(CultureInfo.GetCultureInfo("ru"));
        Assert.Equal("Typo correction", english.Get("TypoCorrection"));
        Assert.Equal("Исправление опечаток", russian.Get("TypoCorrection"));
        Assert.Equal("Correct obvious typos after a space", english.Get("TypoCorrectionDescription"));
        Assert.Equal("Исправлять очевидные опечатки после пробела", russian.Get("TypoCorrectionDescription"));
        Assert.NotEqual(english.Get("TypoCorrectionUnavailableEnglish"), russian.Get("TypoCorrectionUnavailableEnglish"));
        Assert.NotEqual(english.Get("TypoCorrectionUnavailableRussian"), russian.Get("TypoCorrectionUnavailableRussian"));
    }

    [Fact]
    public async Task RussianModelStatusUsesRussianResourcesAndSanitizesSaveErrors()
    {
        using var fixture = new SettingsFixture(culture: "ru-RU");
        await fixture.Model.RefreshAsync();
        fixture.RejectSave = true;
        Assert.False(await fixture.Model.SetToggleAsync(SettingToggle.SmartCase, true));
        Assert.Equal("Изменения могли примениться в этом сеансе, но сохранить их не удалось. Повторите сохранение.",
            fixture.Model.Message);
        Assert.DoesNotContain("private", fixture.Model.Message);
        Assert.False(await fixture.Model.SetGameDeniedAsync("private\nid", true));
        Assert.Equal("Введите допустимый идентификатор приложения.", fixture.Model.Message);
    }

}
