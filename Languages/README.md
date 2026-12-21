# Add a language / Добавить язык

## Русский

1. В мастере или настройках нажмите **Папка языков**. Панель откроет Languages рядом с EXE и создаст template.json, если его нет.
2. Скопируйте template.json, например в de.json. Можно начать с короткого примера ниже. Сохраните файл в UTF-8. Имя файла без расширения — код языка, например de, pt-BR или zh-Hant. Коды ru и en зарезервированы. Файл template.json не участвует в списке.
3. В name укажите название языка на нём самом. В strings слева оставьте русские ключи точно как в шаблоне, справа замените английский текст. Можно удалить ненужные строки или оставить значения пустыми. Для них панель использует английский.
4. Нажмите **Обновить языки** и выберите язык. После каждой правки можно перечитать файлы без перезапуска. Выбор сохраняется в desktop.json. При переносе на другой компьютер скопируйте свой JSON отдельно.
5. Если перевод не появился, проверьте сообщение под списком. Не повторяйте ключи. Для кавычек внутри строк используйте \", для переноса строки — \n. В фильтрах выбора файлов не меняйте разделители | и маски наподобие *.exe. Для проверки файла можно использовать локальный редактор JSON.

## Example / Пример · de.json

```json
{
  "name": "Deutsch",
  "strings": {
    "Настройки": "Einstellungen",
    "Обзор": "Übersicht",
    "Галерея": "Galerie",
    "Обновить языки": "Sprachen neu laden"
  }
}
```

## English

1. Open **Settings → Language folder**. Copy template.json to a new UTF-8 JSON file such as de.json or pt-BR.json. The file name is the language code. The built-in codes ru and en are reserved.
2. Set name to the native language name. Keep the Russian keys unchanged and translate the English values in strings. A partial file like the example above works. Empty or missing entries fall back to English.
3. Click **Reload languages**, then select the language. Reload after editing. If a pack is temporarily unavailable, the panel uses English until the pack returns or you choose another language. Copy your language file separately when moving a profile.
4. Keep file filters and wildcard patterns intact. Use unique keys, double quotes and valid JSON without comments or trailing commas. Refresh your translation against the current template after an upgrade.

## Format

Use a two- or three-letter language code followed by up to three optional hyphenated segments of 2–8 letters or digits. Maximum size per file is 2 MiB. Only regular JSON files are supported. The counter shows entries different from English, not a quality score. Unknown keys are ignored and counted. Keep a backup before updating the application. Only use translations you trust, especially for confirmations about data and processes.
