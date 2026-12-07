using System.Diagnostics;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;
using Xunit.Abstractions;

namespace Laywerty.Core.Tests.Personalization;

public sealed class TypoCorrectionCorpusTests(ITestOutputHelper output)
{
    // Отдельные наборы придуманных примеров; каждый элемент — исходное слово и ожидаемое исправление.
    // Отсутствие второго слова означает, что исходное слово нужно сохранить.
    private const string Development = """
        ru првиет привет
        ru пожалуста пожалуйста
        ru севодня сегодня
        ru сибасо спасибо
        ru хоршо хорошо
        ru мшина машина
        ru разговро разговор
        ru помщь помощь
        ru завтраа завтра
        ru рбота работа
        ru вопрос
        ru берегу
        ru Ёлка
        ru Яндекс
        ru Достоевский
        ru автобусы
        ru алгебра
        ru файл123
        ru прvет
        ru КОМ
        en recieve receive
        en teh the
        en freind friend
        en wrting writing
        en adress address
        en diffrent different
        en becuase because
        en imporant important
        en langauge language
        en tomorow tomorrow
        en colour
        en travelled
        en Alice
        en Python
        en async
        en git
        en file.txt
        en userId
        en API
        en a@b.ru
        """;

    private const string Holdout = """
        ru вреям время
        ru недлея неделя
        ru человке человек
        ru встрчеа встреча
        ru здраствуйте здравствуйте
        ru интрес интерес
        ru учитлеь учитель
        ru сообщние сообщение
        ru докумнет документ
        ru компютер компьютер
        ru прграмма программа
        ru систмеа система
        ru проверкаа проверка
        ru источнки источник
        ru спосбо способ
        ru опечаткаа опечатка
        ru клавиатруа клавиатура
        ru словраь словарь
        ru полчается получается
        ru правлиьно правильно
        ru расписание
        ru прочитать
        ru напечатала
        ru Лев
        ru Чехов
        ru Мариуполь
        ru Екатерина
        ru Сидоров
        ru Всеволод
        ru Севастополь
        ru квантование
        ru рефакторинг
        ru буферизация
        ru ёжик
        ru осел
        ru вьюга
        ru ура
        ru НИИ
        ru путь/файл
        ru тест42
        en seperate separate
        en goverment government
        en enviroment environment
        en succesful successful
        en develper developer
        en communcation communication
        en programing programming
        en questoin, question,
        en thier their
        en wierd weird
        en beleive believe
        en acheive achieve
        en lisetn listen
        en answre, answer,
        en libary library
        en mesure measure
        en maintian maintain
        en experince experience
        en resutl result
        en compuer computer
        en neighbor
        en neighbour
        en organizers
        en organising
        en phenomenal
        en exquisite
        en Elizabeth
        en Michael
        en Sydney
        en Edinburgh
        en OpenAI
        en username
        en Kubernetes
        en Docker
        en nameof
        en typeof
        en git
        en HTML
        en foo_bar
        en https://example.com
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MeasuresCorrectionQualityAndLatency(bool holdout)
    {
        var dictionaryDirectory = Environment.GetEnvironmentVariable("LAYWERTY_DICTIONARY_DIRECTORY");
        using TextReader english = dictionaryDirectory is null
            ? new StringReader("") : File.OpenText(Path.Combine(dictionaryDirectory, "en_US.txt"));
        using TextReader russian = dictionaryDirectory is null
            ? new StringReader("") : File.OpenText(Path.Combine(dictionaryDirectory, "ru_RU.txt"));
        var dictionary = WordDictionary.Load(english, russian);
        long memoryBefore = GC.GetTotalMemory(forceFullCollection: true);
        var load = Stopwatch.StartNew();
        var corrector = new TypoCorrector(
            HunspellSymSpellLexicon.Load(Path.Combine(AppContext.BaseDirectory, "Spelling")), dictionary);
        load.Stop();
        long memoryAfter = GC.GetTotalMemory(forceFullCollection: true);
        Assert.True(corrector.IsAvailable(Language.English));
        Assert.True(corrector.IsAvailable(Language.Russian));
        var exceptions = new ExceptionsService(new SwitcherSettings());
        var cases = (holdout ? Holdout : Development).Split('\n')
            .Select(line => line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(parts => (Language: parts[0] == "ru" ? Language.Russian : Language.English,
                Word: parts[1], Expected: parts.Length == 3 ? parts[2] : null)).ToArray();

        int correct = 0, replacements = 0, falsePositives = 0;
        foreach (var item in cases)
        {
            string? result = corrector.Correct(item.Word, item.Language, exceptions, false);
            if (result is null)
                continue;
            replacements++;
            if (result == item.Expected)
                correct++;
            else
            {
                if (item.Expected is null)
                    falsePositives++;
                output.WriteLine($"Unexpected: {item.Word} -> {result}; expected {item.Expected ?? "(unchanged)"}");
            }
        }

        var timings = new List<double>();
        for (int repeat = 0; repeat < 20; repeat++)
        {
            foreach (var item in cases)
            {
                long start = Stopwatch.GetTimestamp();
                corrector.Correct(item.Word, item.Language, exceptions, false);
                timings.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
        }
        timings.Sort();
        int typos = cases.Count(item => item.Expected is not null);
        double precision = replacements == 0 ? 0 : (double)correct / replacements;
        output.WriteLine($"Corpus: {(holdout ? "holdout" : "development")}; base dictionaries: {dictionaryDirectory is not null}");
        output.WriteLine($"Cases: {cases.Length}; typos: {typos}; correct: {correct}; replacements: {replacements}; false positives: {falsePositives}");
        output.WriteLine($"Precision: {precision:P2}; recall: {(double)correct / typos:P2}");
        output.WriteLine($"Load: {load.Elapsed.TotalMilliseconds:F1} ms; managed memory: {(memoryAfter - memoryBefore) / 1048576.0:F1} MiB");
        output.WriteLine($"p50: {timings[timings.Count / 2]:F4} ms; p95: {timings[(int)Math.Ceiling(timings.Count * 0.95) - 1]:F4} ms");
        Assert.True(precision >= 0.99);
        Assert.Equal(0, falsePositives);
    }
}
