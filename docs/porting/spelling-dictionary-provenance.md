# Ресурсы исправления опечаток

Проверка происхождения выполнена 6 декабря 2026 года. Все файлы в `Resources/Spelling/` сохранены в исходном виде, без преобразования кодировок и окончаний строк. Они используются только для одноязычного исправления опечаток и не заменяют зафиксированные словари определения раскладки.

## Словари Hunspell

Источник: [LibreOffice Dictionaries, ревизия `79195b017e6d70151337856c59e7d13d311d6630`](https://github.com/LibreOffice/dictionaries/tree/79195b017e6d70151337856c59e7d13d311d6630).

- `ru_RU/ru_RU.dic` и `ru_RU/ru_RU.aff`: Alexander I. Lebedev, разрешение на распространение на условиях, близких к BSD-3-Clause, с дополнительным требованием явно маркировать модифицированные версии; изменения Laszlo Nemeth указаны в оригинальном `README_ru_RU.txt` (`hunspell-ru-license.txt`).
- `en/en_US.dic`, `en/en_US.aff`: SCOWL и производные от Ispell, с оригинальными уведомлениями правообладателей из `README_en_US.txt` (`hunspell-en-us-license.txt`).
- `en/en_GB.dic`, `en/en_GB.aff`: британский словарь и правила аффиксов, распространяемые под LGPL согласно `README_en_GB.txt` (`hunspell-en-gb-license.txt`). В истории словаря указан LGPL 3.0, а блок правил фонетики Björn Jacke в `en_GB.aff` имеет явную лицензию LGPL 2.1. Сохранены оригинальные исходные словарные файлы, уведомления и тексты LGPL 2.1, LGPL 3.0 и GPL 3.0 (на которую ссылается LGPL 3.0). Laywerty не изменяет эти словари; они являются отдельно заменяемыми файлами данных, а не частью сборки приложения.

## Частотные словари

Источник: [SymSpell.FrequencyDictionary, ревизия `91fe939e9c1259813ee817e95239629c5badf8ec`](https://github.com/wolfgarbe/SymSpell/tree/91fe939e9c1259813ee817e95239629c5badf8ec/SymSpell.FrequencyDictionary), файлы `ru-100k.txt` и `en-80k.txt`, Wolf Garbe и соавторы. [Описание](https://github.com/wolfgarbe/SymSpell/blob/91fe939e9c1259813ee817e95239629c5badf8ec/SymSpell.FrequencyDictionary/README.md) и [скрипт подготовки](https://github.com/wolfgarbe/SymSpell/blob/91fe939e9c1259813ee817e95239629c5badf8ec/SymSpell.FrequencyDictionary/script.py) указывают на пересечение Google Books Ngrams версии 20120701 с перечнями слов Hunspell из проекта [wooorm/dictionaries](https://github.com/wooorm/dictionaries). Точная ревизия исходных перечней слов в описании частотных файлов не указана.

Частоты получены из [Google Books Ngram Dataset](https://books.google.com/ngrams/datasets), Google Books, лицензия [CC BY 3.0 Unported](https://creativecommons.org/licenses/by/3.0/). Ngram-данные агрегированы авторами частотных списков и ограничены словарными словами. Laywerty не изменяет эти опубликованные результаты. Условия русских и английских словарей wooorm сохраняют исходные лицензии Hunspell (соответственно BSD-3-Clause и MIT/BSD); приложены уведомления оригинальных словарей. Текст CC BY 3.0 сохранён в `CC-BY-3.0.txt`.

## Библиотеки

- [`SymSpell` 6.7.3](https://www.nuget.org/packages/SymSpell/6.7.3): MIT, Wolf Garbe, [исходный код версии](https://github.com/wolfgarbe/SymSpell/tree/2ac2df1d01c99711162c4c38a191e522ed4b29c7), `symspell-license.txt`. Сопутствующие contentFiles пакета не используются.
- [`WeCantSpell.Hunspell` 7.0.1](https://www.nuget.org/packages/WeCantSpell.Hunspell/7.0.1): трилицензия MPL 1.1 / GPL 2.0 или новее / LGPL 2.1 или новее. Для неизменённой библиотеки используется MPL 1.1; исходный код именно распространяемой версии доступен по [ревизии `ab5709d95b2d23541984d22baa0ab2d1e783582f`](https://github.com/aarondandy/WeCantSpell.Hunspell/tree/ab5709d95b2d23541984d22baa0ab2d1e783582f). Оригинальный лицензионный файл из NuGet и текст MPL 1.1 включены как `wecantspell-license.txt` и `MPL-1.1.txt`.

Тексты MPL 1.1, CC BY 3.0, LGPL 2.1, LGPL 3.0 и GPL 3.0 получены из [SPDX License List](https://github.com/spdx/license-list-data/tree/main/text). Лицензии словарных данных не заменяются лицензией MIT приложения.

## Контрольные суммы исходных файлов (SHA-256)

| Файл | Байт | SHA-256 |
| --- | ---: | --- |
| `ru_RU.dic` | 3473191 | `F6047416A0204ADBECF3A451B874EC8A97EE37E2CBC714466EF04D8DBCC0D6FC` |
| `ru_RU.aff` | 71236 | `38CE7D4AF78E211E9BAFE4BF7E3D6A2C420591136CB738EC6648F8FDF6524CD7` |
| `en_US.dic` | 551762 | `F0B1A234BD178BDD01875B2A392A9647F888B8FE879F79C52AAE62C2759B3647` |
| `en_US.aff` | 3205 | `E746C882DD6F303C2C46E7452804B9201115A6942CFEB15F18F8EDF774D2E24E` |
| `en_GB.dic` | 1230571 | `04E90F34F5263BF26780E9C4A442E9AD16584E227AF49DDD1B3B21B01DF5B29C` |
| `en_GB.aff` | 44158 | `0FD6ED120EF28957847D98BA5149B117E27116CF81B5AA36208453F6755A36FD` |
| `ru-100k.txt` | 2524277 | `2028262759546FDC346386369A59541D0464F48634C3103FF3F36D01518EFCC6` |
| `en-80k.txt` | 1282042 | `F84BFAE717FF3A4A3B90C824ED06EA08E4B2ED2746F7BBA63D4E52F2C8BF85C3` |
| `hunspell-ru-license.txt` | 1886 | `262AF2F6AD70A61E5EE1332FF44FA8EE50EDCA819CF33207D8AD6BA6A0C9BE52` |
| `hunspell-en-us-license.txt` | 15732 | `168B4C01CB841F766A72F310B065C04D09CFF46376C37A81D799593CE751C371` |
| `hunspell-en-gb-license.txt` | 10644 | `18B5833DE60A52FFCB6E5B6B5048BB5A5D910ACFECD5B096985B77058223880C` |
| `symspell-license.txt` | 1066 | `858E5C7E7A38824F33CF466719509884F2EE5E35992DBFCE377FEC0656545814` |
| `wecantspell-license.txt` | 2060 | `F25E0F8A8B9D551C3D5EAD234EFB2C89E2F24A0943C4E919173C89E7D4BE9A23` |
| `MPL-1.1.txt` | — | `6214F8B1300BB9F37B16EBC146F8F61AF0187E0025042FF95C8B3030744A8795` |
| `CC-BY-3.0.txt` | — | `E6BC9E9C474700B708F568BAC9E5A8A9BCB2B1DAD53442F5BA449FCB848B8E76` |
| `LGPL-2.1.txt` | 26001 | `5749785C8BDEFAFCB5D798270ED0A967036FE2CA63DCEDADE1627565DFEF81D2` |
| `LGPL-3.0.txt` | 42098 | `996AF0513DF21F7496288951C41428A03C174E9E4A9D63665C57D670F845CCB1` |
| `GPL-3.0.txt` | 34674 | `FB981668C18A279E285FC4D83FBA1E836CC84DD4DAA73C9697D3CFD2D8ACA6E0` |
