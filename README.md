<h1 align="center"><img src="docs/ruun-panel-banner.png" width="100%" alt="Ruun Panel"></h1>

<p align="center">
  <strong>Запуск, контроль и отладка полного стека локального ИИ</strong><br>
  Start, monitor and troubleshoot your entire local AI stack.
</p>

<p align="center">
  <a href="#русский"><img src="docs/buttons/ru.svg" alt="Русский" width="128"></a>
  <a href="#english"><img src="docs/buttons/en.svg" alt="English" width="128"></a>
</p>

<p align="center">
  <a href="https://github.com/azimoert/RuunPanel/releases/download/v1.0.1.43/RuunPanel-1.0.1.43-win-x64.zip"><img src="docs/buttons/download.svg" alt="Скачать / Download Ruun Panel 1.0.1.43 for Windows x64" width="288"></a>
</p>

<p align="center">
  <a href="https://github.com/azimoert/RuunPanel/releases/latest">v1.0.1.43</a> &nbsp; · &nbsp;
  <a href="https://github.com/azimoert/RuunPanel/releases/download/v1.0.1.43/RuunPanel-1.0.1.43.sha256">SHA-256</a> &nbsp; · &nbsp;
  <a href="https://dotnet.microsoft.com/en-us/download/dotnet/10.0">.NET 10 Desktop Runtime</a> &nbsp; · &nbsp;
  <a href="LICENSE">MIT</a>
</p>

## Русский

Ruun Panel управляет полным стеком локального ИИ на Windows. Выберите LLM и движок для её запуска, подключите чат-оболочку, генераторы изображений и видео, поиск и другие службы. Запускайте и останавливайте стек по общему плану с учётом зависимостей. Если что-то пошло не так, проверьте состояние, порты и логи отдельных компонентов и перезапустите нужный модуль. Уже установленные программы можно подключить через мастер первого запуска.

<img src="docs/screenshots/overview-ru.png" alt="Обзор Ruun Panel — активный профиль, загрузка компьютера и управление службами LibreChat" width="100%">

*Обзор, мониторинг и поиск в версии 1.0. Значения нагрузки и состояния служб на снимках демонстрационные.*

### Первый запуск

1. Скачайте [архив для Windows x64](https://github.com/azimoert/RuunPanel/releases/download/v1.0.1.43/RuunPanel-1.0.1.43-win-x64.zip). Распакуйте **весь архив** в отдельную папку с правом записи. Оставьте папки `app`, `docs` и `Languages` рядом с EXE, а файл `ruun.portable` внутри `app`.
2. Если среда ещё не установлена, выберите на [странице Microsoft](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) **.NET Desktop Runtime 10 → Windows → x64**. Для запуска панели SDK не нужен.
3. Откройте **`AIControlPanel.exe`**. В мастере отметьте найденные компоненты или нажмите **«Указать путь…»**. Можно нажать **«Пропустить»** и вернуться через **Настройки → Настроить профиль**.
4. Откройте **Диагностику** и проверьте пути. Для чата выберите движок, совместимую модель и оболочку. Для генерации укажите ComfyUI и файл рабочего процесса в формате API.

> Панель работает без установщика. Модели и сторонние программы скачиваются отдельно. Для знакомства с интерфейсом их устанавливать не обязательно.

### Возможности

| Задача | Что можно сделать |
| --- | --- |
| Запустить чат | Выбрать [KoboldCpp](https://github.com/LostRuins/koboldcpp/releases), [Ollama](https://ollama.com/) или [LM Studio](https://lmstudio.ai/). Настроить профили для LibreChat, AnythingLLM и Open WebUI. |
| Управлять службами | Объединить зависимости оболочки, проверить план запуска и управлять группой одной кнопкой. Для контейнеров нужен Docker с Compose. |
| Подобрать модель | Просмотреть каталог, выбрать GGUF и оценить запас видеопамяти. Для генерации проверить модели и LoRA. |
| Создать изображение или видео | Настроить параметры [ComfyUI](https://github.com/Comfy-Org/ComfyUI), поставить задания в очередь, открыть результат в галерее и изменить запрос перед повтором. |
| Найти причину сбоя | Сопоставить графики CPU, GPU и памяти с уведомлениями и отфильтровать сообщения консоли. |
| Перенести настройки | Экспортировать конфигурацию, проверить пути на новом ПК и восстановить профиль. Пользовательские переводы копируются отдельно. |

<table>
  <tr><td width="50%"><img src="docs/screenshots/monitor-ru.png" alt="Мониторинг загрузки, памяти, температуры и питания"></td><td width="50%"><img src="docs/screenshots/search-ru.png" alt="Поиск по разделам, профилям и командам"></td></tr>
  <tr><td><b>Мониторинг</b> · графики текущего сеанса</td><td><b>Поиск</b> · нажмите <kbd>Ctrl</kbd> + <kbd>K</kbd></td></tr>
</table>

**Под рукой** &nbsp; <kbd>Ctrl</kbd> + <kbd>J</kbd> уведомления · <kbd>Ctrl</kbd> + <kbd>L</kbd> консоль · <kbd>F1</kbd> справка

[История версий](VERSIONS.md) · [Свой перевод](Languages/README.md) · [Руководство](#руководство--reference)

---

## English

Ruun Panel manages your full local AI stack on Windows. Choose an LLM and its inference engine, connect a chat frontend, image and video generators, search and other services. Start and stop the stack with a shared plan that accounts for dependencies. To troubleshoot a single component, check its status, ports and logs, then restart just that module. The setup wizard can connect tools you already have installed.

<img src="docs/screenshots/overview-en.png" alt="Ruun Panel overview showing the active profile, resource usage and LibreChat service controls" width="100%">

*Screenshots show the 1.0 interface with sample resource usage and service states.*

### Quick start

1. Download the [Windows x64 ZIP](https://github.com/azimoert/RuunPanel/releases/download/v1.0.1.43/RuunPanel-1.0.1.43-win-x64.zip). Extract **the entire archive** to a new writable folder. Keep `app`, `docs` and `Languages` beside the executable and leave `ruun.portable` inside `app`.
2. If needed, choose **.NET Desktop Runtime 10 → Windows → x64** on the [Microsoft download page](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). You can run the app without the SDK.
3. Run **`AIControlPanel.exe`**. The first screen defaults to Russian. Select **EN · English** under **Язык / Language**. You can also press <kbd>Ctrl</kbd> + <kbd>K</kbd>, search for `Language` and press Enter.
4. Select detected tools or choose **Specify path…**. To explore first, choose **Skip** and return through **Settings → Set up profile**. Open **Diagnostics** to check your paths before starting services.

> Ruun Panel is portable. AI engines, chat frontends, models and workflows are separate downloads. You can explore the interface without installing them.

### What you can do

| Task | How Ruun Panel helps |
| --- | --- |
| Start a chat | Choose [KoboldCpp](https://github.com/LostRuins/koboldcpp/releases), [Ollama](https://ollama.com/) or [LM Studio](https://lmstudio.ai/). Set up profiles for LibreChat, AnythingLLM and Open WebUI. |
| Manage services | Group frontend dependencies, review the startup plan and control the group together. Container profiles require Docker with Compose. |
| Choose a model | Browse the catalog, select a GGUF file and estimate VRAM headroom. Check generation models and LoRAs for compatibility. |
| Generate images and videos | Connect [ComfyUI](https://github.com/Comfy-Org/ComfyUI) and an API-format workflow. Adjust parameters, queue jobs and edit a prompt before repeating a gallery result. |
| Investigate a failure | Compare CPU, GPU and memory charts with notifications. Filter the console to find relevant messages. |
| Move a profile | Export settings, check paths on the new PC and restore the profile. Copy custom language packs separately. |

<table>
  <tr><td width="50%"><img src="docs/screenshots/monitor-en.png" alt="Resource usage, temperature and power charts"></td><td width="50%"><img src="docs/screenshots/search-en.png" alt="Search across pages, profiles and commands"></td></tr>
  <tr><td><b>Monitoring</b> · current session</td><td><b>Search</b> · press <kbd>Ctrl</kbd> + <kbd>K</kbd></td></tr>
</table>

**Shortcuts** &nbsp; <kbd>Ctrl</kbd> + <kbd>J</kbd> notifications · <kbd>Ctrl</kbd> + <kbd>L</kbd> console · <kbd>F1</kbd> help

[Release history](CHANGELOG.md) · [Add a language](Languages/README.md) · [Report an issue](https://github.com/azimoert/RuunPanel/issues)

## Руководство / Reference

<details>
<summary><b>Build from source · Сборка из исходников</b></summary>

On Windows x64, install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and PowerShell 7.4+. Run these commands from the repository root. The offline suite also requires Python 3.10+ and an interactive desktop.

Для сборки нужны .NET 10 SDK и PowerShell 7.4+. Запускайте команды из корня проекта. Для автономных тестов нужны Python 3.10+ и интерактивный рабочий стол Windows.

```powershell
dotnet publish AIControlPanel.csproj -c Release -r win-x64 --self-contained false -o publish-portable
python -B ./tests/Offline.py publish-portable
```

Version checks and maintenance use Python 3.12+ from PATH or `tools/python/python.exe`. To upgrade, use a fresh folder and keep the previous version and its data for rollback. Hold Shift while starting the app for recovery mode.

</details>

<details>
<summary><b>Подробное руководство · Portable setup, recovery and development notes</b></summary>


### Проверка перед переносом

1. Сравните результат Get-FileHash в PowerShell с соответствующей строкой файла .sha256 из доверенного источника. Пример команды для архива Windows

~~~powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\RuunPanel-1.0.1.43-win-x64.zip
~~~

2. Откройте AIControlPanel.exe в новой папке. Проверьте мастер, пропуск настройки, F1 и версию 1.0.1.43. Для автономной проверки запуск моделей и установка компонентов не нужны.
3. Проверьте выбор RU и EN после перезапуска, [добавление языка](Languages/README.md), масштаб интерфейса и длинные подписи. Запишите выпуск Windows, версию среды и масштаб экрана.
4. На тестовой копии проверьте экспорт настроек и восстановление. Для проверки аварийного входа удерживайте Shift при запуске. Перед переносом основной конфигурации проверьте пути. Для переезда перенесите свои переводы отдельно.

### English

Extract the Windows x64 ZIP to a writable folder and run AIControlPanel.exe. Install the [.NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) if required. Choose **EN · English** in the first-run wizard or press **Ctrl+K**, type **Language**, press Enter and choose English. Press F1 for help. External AI tools and models are separate downloads.

The app remembers your choice in desktop.json. English is built in and works offline. Your prompts, paths and external process logs stay in their original language. Native Windows dialogs can use the Windows display language.

To [add your own language](Languages/README.md), copy Languages/template.json to a new file, set the native language name and translate the values. Click **Reload languages**. No rebuild or network connection is required. Only install packs from authors you trust.

### Язык интерфейса

В мастере первого запуска и в «Настройках» доступен список «Язык / Language». Можно найти Language через Ctrl+K. Смена языка применяется сразу и сохраняется отдельно от рабочих путей. Новый профиль и прежний профиль без сохранённого выбора открываются на русском. Модель и сеть для переключения не нужны. [Свой перевод](Languages/README.md) можно добавить без пересборки. В настройках нажмите «Папка языков», скопируйте template.json, например в de.json, и отредактируйте копию. Нажмите «Обновить языки» и выберите язык. Сохраняйте свои пакеты при обновлении или переносе на другой компьютер. Используйте доверенные переводы, поскольку они меняют и тексты подтверждений.

Разработчикам панели следует добавлять новые подписи и записи VERSIONS.md в English.tsv и запускать tests/Language.ps1 и tests/LanguagePacks.ps1 после сборки.

### О программе

Нажмите F1 для справки. В разделе «О программе» доступны ссылки на проекты, [история версий](VERSIONS.md) и лицензия. Ctrl+F переводит фокус в поиск по текущей вкладке. Справка и журнал встроены в сборку. Внешние ссылки открываются в браузере по нажатию.

Автор оригинала — [azimoert](https://github.com/azimoert). Код Ruun Panel распространяется по [лицензии MIT](LICENSE). Разрешено личное и коммерческое использование. Сохраняйте уведомление об авторских правах и текст разрешения во всех копиях или существенных частях программы. При публикации производной версии прошу указать автора оригинала и ссылку на его профиль в описании проекта. Это добровольная просьба. Сторонние программы, модели и workflow имеют собственные лицензии.

### Быстрый старт

1. Распакуйте весь архив RuunPanel-win-x64 в отдельную локальную папку с правом записи. Сохраните рядом с EXE папки app, docs и Languages. Не переносите файл app/ruun.portable в корень. Установщик самой панели не нужен.
2. Если Windows сообщает об отсутствии среды выполнения, установите [Microsoft .NET 10 Desktop Runtime для Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). На странице выберите **.NET Desktop Runtime**. SDK нужен только разработчикам.
3. Откройте AIControlPanel.exe. Пройдите настройку профиля или нажмите «Пропустить». Позже мастер можно открыть через «Настройки» → «Настроить профиль». Относительные пути в этом разделе считаются от каталога EXE. В «Диагностике» запустите проверку.
4. Выберите движок и оболочку. Проверьте отдельный компонент перед запуском всего стека. Ctrl+K открывает поиск, Ctrl+L показывает консоль.

В архив не входят сторонние программы, модели, серверы, workflow и проекты Compose. Без них доступна сама панель. Отсутствие необязательного компонента может отображаться в диагностике. Функции внешних программ зависят от их версий, оборудования и настройки.

### Настройка профиля

1. **Поиск компонентов.** Мастер проверяет текущие пути, стандартные каталоги и PATH без запуска найденных файлов. Через «Искать в папке…» можно проверить папку конкретной программы или моделей. Для прямого выбора нажмите «Указать путь…» рядом с компонентом. Кнопка доступна даже при пустом результате поиска. Отметьте только нужные пути. Выбор из списка отмечает строку. Наличие файла ещё не гарантирует совместимость.
2. **Инструменты.** Если ничего скачивать не нужно, на первом шаге нажмите «Без загрузок → Проверить пути». Если чего-то не хватает, нажмите «К загрузкам». Для загрузки выберите инструмент и нажмите «Проверить версию». Панель запросит сведения об официальном релизе GitHub. Сверьте сборку, объём и адрес, нажмите «Скачать…» и подтвердите. Для каждого дополнительного файла повторите выбор. Пакеты не запускаются автоматически.
3. **Проверка.** Проверьте подставленные значения, при необходимости измените их вручную и нажмите «Сохранить». Для выхода без изменения путей нажмите «Отменить». Уже скачанные файлы останутся на диске.

**Если часть окружения уже настроена.** Укажите EXE для KoboldCpp, Docker CLI или Python ComfyUI, файл GGUF либо папку проекта. Для переносимого ComfyUI можно выбрать папку, содержащую ComfyUI/main.py. Отдельно отметьте Python той же установки. Для LibreChat панель ожидает docker-compose.yml и docker-compose.override.yml, для OmniRoute нужен compose.yaml. Остальные пути можно не отмечать.

Для Ollama, LM Studio, AnythingLLM и Open WebUI выберите пункт в списке «Другие движки и оболочки» и нажмите «Указать путь…». Выбранный файл откроется для проверки в редакторе профиля. Нажмите «Сохранить», чтобы сохранить путь без переключения активного профиля. Вернитесь в «Настройки», чтобы продолжить мастер. Для Open WebUI проверьте также каталог данных. Если есть несохранённые правки в соответствующем редакторе, сначала завершите их.

| Цель | Что выбрать |
|---|---|
| Чат с GGUF | [KoboldCpp](https://github.com/LostRuins/koboldcpp/releases) · после загрузки EXE подтвердите подстановку. Отдельно подготовьте совместимую модель и выберите её в «Моделях». |
| Чат с Ollama | [Ollama для Windows x64](https://github.com/ollama/ollama/releases) · распакуйте ZIP, в «Движках» укажите ollama.exe. |
| Генерация | [ComfyUI](https://github.com/Comfy-Org/ComfyUI/releases) · выберите вариант для NVIDIA, AMD или Intel. Распакуйте 7z, нажмите «Назад», выберите папку с ComfyUI и python_embeded. Отметьте оба пути. Модели и workflow подготовьте отдельно. |

Доступность вариантов зависит от последнего стабильного релиза. Загрузки проверяются по размеру и SHA-256 из метаданных GitHub. Если контрольной суммы нет или файл уже существует, запись блокируется. Хеш подтверждает совпадение с файлом релиза. Пользуйтесь только доверенными проектами. Для Git и Python обслуживания поиск носит справочный характер. Сохранение отдельного профиля в редакторе независимо от сохранения рабочих путей.

### Зависимости по функциям

| Функция | Что подготовить |
|---|---|
| Локальная LLM | [KoboldCpp](https://github.com/LostRuins/koboldcpp/releases), [Ollama](https://ollama.com/download/windows) или [LM Studio](https://lmstudio.ai/download) и совместимая модель |
| Оболочки | [LibreChat](https://www.librechat.ai/docs/local/docker), [AnythingLLM](https://anythingllm.com/download) или [Open WebUI](https://docs.openwebui.com/) |
| Контейнеры | [Docker Desktop с Compose](https://docs.docker.com/desktop/setup/install/windows-install/). Управление штатной группой LibreChat рассчитано на конкретные имена служб и два файла Compose. Для других сборок настройте собственный профиль |
| Генерация | [ComfyUI](https://github.com/Comfy-Org/ComfyUI), Python его окружения, модели и workflow в формате API. По умолчанию используется порт 8188 |
| Автоматизация | [n8n](https://docs.n8n.io/hosting/installation/docker/) и свой Compose-проект |
| Проверка версий и обслуживание | [Python 3.12+](https://www.python.org/downloads/windows/) с python.exe в PATH или tools/python/python.exe внутри папки панели. Установка ComfyUI через менеджер дополнительно использует py -3.13, [Git](https://git-scm.com/downloads/win) и pip. Для обновления окружения используется [uv](https://docs.astral.sh/uv/getting-started/installation/) |

### Структура портативной копии

| Путь от AIControlPanel.exe | Содержимое |
|---|---|
| app/ | Библиотеки .NET, параметры запуска среды, maintenance.py и маркер ruun.portable |
| docs/ | Руководство, лицензия и журналы версий |
| Languages/ | Шаблон, инструкция и пользовательские переводы |
| config/ | Настройки, профили, параметры запуска и вида, соседние файлы .bak |
| logs/sessions/ | Журналы сеансов панели и политика хранения |
| reports/ | Предлагаемая папка для экспорта отчётов диагностики |
| history/ | История генерации по каталогам ComfyUI. Сами результаты находятся в output/ruun выбранного ComfyUI |
| backups/ | Копии компонентов и снимки настроек в panel/ |
| cache/ | Последняя проверка версий |
| downloads/ | Пакеты мастера по проектам и версиям. Каталог появляется при загрузке |
| AI/ | Необязательные локальные движки, модели и оболочки. Примеры путей — AI/Engine/KoboldCpp/koboldcpp.exe и AI/Models/LLM/ |
| integrations/ | Дополнительные проекты n8n, omniroute, local-stt и comfyui-mcp с workflow. Подготавливаются отдельно |
| tools/python/ | Необязательная среда Python для обслуживания |

Первые шесть каталогов создаются при запуске. Если каталог программы недоступен для записи, панель сообщает о переходе в %LOCALAPPDATA%\RuunPanel\Data. В таком режиме перенос одного EXE или его папки не переносит данные.

### Галерея и повтор

Галерея открывается сеткой. Снимите отметку «Сетка миниатюр», чтобы видеть список с фрагментами запросов. Выберите результат для просмотра. Кнопка «Повторить…» сохраняет исходные параметры. Для разовой правки выберите «Изменить…», отредактируйте запрос и доступные поля, затем нажмите «Повторить…». Подтвердите отправку в очередь только после проверки. «Отмена» закрывает редактор без отправки.

Правки не меняют сохранённый профиль и исходное задание. Они не записываются в черновик генератора. Для повтора нужен распознанный локальный workflow с доступными зависимостями. Файлы без подходящих метаданных доступны для просмотра.

В генераторе и редакторе повтора включите «Сохранять пропорции» рядом с парой размеров. Панель запомнит текущее соотношение на время правки. Например, если уменьшить ширину 1280 × 720 до 640, при шаге 8 получится 640 × 360. При необходимости вторая сторона округляется до ближайшего разрешённого шага. Если workflow вычисляет размеры самостоятельно, флажка может не быть.

### Уведомления и быстрые действия

Откройте «Уведомления» на главной, через меню или Ctrl+J. Ctrl+F переводит фокус в поиск, Esc закрывает центр. Фильтры помогают найти новые события, проблемы или результаты. Нажмите «Причина» для перехода к операции или «Результат» для просмотра файла в галерее. Если файл перемещён, откроется запись задания.

Панель помнит до 100 событий текущего сеанса. Просмотр списка сохраняет отметки новых событий. Переход отмечает карточку прочитанной. Общая отметка действует и на скрытые фильтром события. Очистка прочитанных сохраняет файлы и журнал.

В мониторинге нажмите звёздочку, чтобы закрепить график сверху. Выбор сохраняется в desktop.json. В очереди можно сверить время создания, запуска и завершения операции. Перед применением задачи проверьте список изменений.

### План стека

«Запустить стек» и «Остановить стек» сначала открывают проверку в том же окне. До подтверждения можно нажать Esc. Если кнопки выполнения нет, прочитайте список препятствий или сообщение об отсутствии действий.

При запуске проверьте список зависимостей. Весь стек включает OmniRoute с Redis, ComfyUI, активный LLM-движок и выбранную оболочку. Для запуска одной оболочки с её зависимостями используйте действие в строке оболочки. Отдельные n8n и STT при остановке стека сохраняют состояние.

При остановке проверьте связи профилей и число заданий ComfyUI, которые могут прерваться. Дождитесь окончания активной очереди панели или отмените задания вручную. Очередь на паузе не возобновляется. После подтверждения план проверяется повторно. При ошибке откройте «Очередь», выберите операцию стека и сверьте выполненные шаги. После исправления причины откройте новый план. Уже выполненные действия автоматически не откатываются.

### Черновик и очередь

В разделе «Генерация» нажмите «Сохранить копию». После подтверждения панель запишет текст, ссылку на исходник и ожидающие задания открытым текстом в `history/<ключ ComfyUI>/draft/generation.json`. Для каждого каталога ComfyUI хранится одна копия. Повторное сохранение заменяет её. Изменения после сохранения и уже выполняемое задание в копию не входят. Изображения и workflow остаются на своих местах.

После перезапуска нажмите «Восстановить». В разделе «Очередь» проверьте запросы, снимите лишние задания и только затем нажмите «Продолжить очередь». Задание удаляется из копии перед отправкой или при снятии. Если связь оборвалась, проверьте ComfyUI и историю перед ручным повтором. «Удалить копию» оставляет данные в текущем окне. Не передавайте папку history другим пользователям.

### Перенос конфигурации

В разделе **Обновления → Перенос и восстановление** нажмите **Экспорт**. Отметьте нужные файлы или выберите все. Раскройте «Содержимое» для проверки. Сохраните новый файл `.ruunconfig`. Существующие пакеты не перезаписываются. Используются настройки с диска, поэтому сначала сохраните правки.

На втором ПК нажмите **Импорт**, откройте файл, проверьте содержимое и отметьте разделы для замены. При переносе задач рекомендуется также перенести связанные профили движков, оболочек, генерации и выбор моделей. Перед подтверждением дождитесь завершения операций и очереди. Если прежние настройки есть, панель автоматически создаст снимок в `backups/panel`. После записи панель закроется. Откройте её снова и проверьте внешние пути, подключения и диагностику.

Пакет содержит до девяти разделов настроек. Он не включает сами программы, модели, workflow, базы, историю, журнал и черновики генерации. Внутренние ссылки на каталоги Ruun, AI и integrations адаптируются к месту назначения. Адреса внешних программ сохраняются. Установите недостающие зависимости отдельно.

**Пакет не зашифрован.** В нём могут быть личные пути, названия, параметры и адреса. Не публикуйте его. Открывайте только свои доверенные копии. SHA-256 помогает обнаружить повреждение, но не подтверждает авторство файла. Используйте ту же или более новую версию панели.

### Аварийное восстановление

Закройте все экземпляры панели, включая трей. Удерживайте **Shift** при запуске EXE или выполните из папки программы в PowerShell

```powershell
.\AIControlPanel.exe --recover
```

Откроется окно восстановления без обычной панели и мониторинга. Оно также появляется после прерванной записи. Ничего не применяется автоматически.

- **Проверить и исправить** предлагает заменить только повреждённые или утраченные файлы с доступной .bak. Для повреждённого файла без рабочей копии предлагаются стандартные значения.
- **Открыть копию** позволяет вернуться к выбранным разделам проверенного локального снимка. Разделы, которых в копии нет, останутся на месте.
- **Стандартные настройки** сбрасывает только выбранные разделы. Исправные .bak сохраняются. Для нового ПК доступен импорт своего пакета.
- **Прерванная запись** показывает незавершённый план. Выберите нужные файлы для завершения или откройте прежний снимок. **Отложить план** сохраняет его как .skipped без возврата уже записанных изменений.

Для диагностики с отдельными стандартными настройками запустите `.\AIControlPanel.exe --safe`. При каждом таком запуске создаётся новый каталог RuunSafe-* в TEMP, он остаётся на диске. Приложения и службы компьютера общие. Для восстановления обычной конфигурации закройте временный профиль и используйте --recover.

### Перенос и обновление

Закройте панель и дождитесь завершения её фоновых процессов. Скопируйте папку целиком. В сохранённых конфигурациях пути внутри пакета используют префикс @ruun/ и разворачиваются относительно текущего EXE. Пути к внешним программам остаются абсолютными. Проверьте их после переноса. Содержимое сторонних workflow, окружений Python, старых архивов отката, Docker и системной записи автозапуска не переписывается. Отключите автозапуск перед переносом и включите его снова при необходимости.

Перед обновлением сделайте копию данных. Заменяйте только файлы программы из чистого архива. Снимок настроек не включает модели, базы или переписки. Не публикуйте рабочую папку. Логи, отчёты, история, резервные копии и настройки могут содержать личные данные.

### Сборка из исходников

На Windows установите [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). В корне исходников выполните в PowerShell 7

~~~powershell
dotnet publish AIControlPanel.csproj -c Release -r win-x64 --self-contained false -o publish-portable
pwsh -NoProfile -File ./Pack-Portable.ps1 -Build publish-portable
pwsh -NoProfile -File ./Test-Release.ps1
~~~

Для упаковки используйте PowerShell 7.4 или новее. Проверка сверяет состав, общие файлы, языковой шаблон и контрольные суммы. Изменение встроенной истории, лицензии, словаря или maintenance.py требует повторной сборки.

Архивы в dist/ создаются по списку разрешённых файлов. В старом дереве разработки AI/CODEX/control-panel запуск без маркера сохраняет прежнюю схему каталогов. Для проверки переносимости используйте распакованный архив.


### Проверки из исходников

Для автономных тестов нужны Windows x64, интерактивный рабочий стол, PowerShell 7.4+ и Python 3.10+ без сторонних библиотек. После сборки выполните в корне исходников

~~~powershell
python -B ./tests/Offline.py publish-portable
~~~

Первый аргумент указывает папку публикации. Для выборочного запуска добавьте имена сценариев без расширений, например `Focus Gallery GenerationModels`. Код возврата 0 означает, что все выбранные сценарии прошли. Тест Focus ненадолго создаёт прозрачное окно WPF и проверяет ввод на RU и EN. Во время проверки не переключайте фокус.

Каждый сценарий получает отдельный временный каталог. Набор из 37 проверок использует локальные тестовые данные без скачивания, запуска моделей, Docker или ComfyUI. Заголовки GGUF и Safetensors, графы, однопиксельные PNG и контейнеры MP4 с метаданными служат для проверки разбора и редактирования. Воспроизведение видео и реальная генерация требуют отдельной приёмки.

Для интеграционной проверки на настроенном стенде есть явный режим `-Installed` в сценариях Addons, EngineProfiles, Gallery, Generation, GenerationModels, GenerationParameters, Inspection, Models, Operations и ShellProfiles. Например, `pwsh -NoProfile -STA -File ./tests/Models.ps1 -Build publish-portable -Installed`. Этот режим ожидает реальные компоненты, модели, workflow или контрольные результаты стенда. Для чистой установки используйте Offline.py.

### Длительная проверка

Закройте панель и выполните `pwsh -NoProfile -STA -File ./Test-Stability.ps1 -Build publish-portable -Minutes 30`. Оставьте открытым главный экран тестовой копии. Скрипт проверяет отклик и снимает показатели процесса каждые 10 секунд, затем закрывает тестовое окно. Временная папка RuunSoak-* с отчётом samples.csv остаётся для анализа. Рост памяти оценивайте по динамике после прогрева. Успешное завершение само по себе не исключает утечку.

### Offline verification

Run `python -B ./tests/Offline.py publish-portable` from the source directory on an interactive Windows desktop with Python 3.10+ and PowerShell 7.4+. Each scenario uses a fresh temporary copy and synthetic assets where needed. No installed AI tools are required. For a separate dashboard soak test, close the panel and run `pwsh -NoProfile -STA -File ./Test-Stability.ps1 -Build publish-portable -Minutes 30`. Leave the dashboard visible. The test retains its temporary directory and samples.csv.

Для разработки используйте отдельную копию. При публикации исходников проверьте содержимое архива, права на материалы и наличие LICENSE.

### Source file guide

C# files contain the window logic, models and services. XAML defines the visual tree and shared styles. PowerShell builds and checks the packages. Python handles maintenance and its offline tests.

- English.tsv pairs Russian interface strings with English translations. Languages/template.json provides the same keys for custom translations. Keep both formats free of inline comments.
- VERSIONS.md supplies the in-app timeline. LICENSE contains the MIT terms. Both are embedded at build time.
- Assets contains the application icon and artwork. The app/ruun.portable marker in the Windows ZIP identifies a portable installation.

</details>

---

<p align="center">
  <a href="https://github.com/azimoert">azimoert</a> &nbsp; · &nbsp; <a href="LICENSE">MIT License</a> &nbsp; · &nbsp; <a href="https://github.com/azimoert/RuunPanel/issues">Issues / Сообщить о проблеме</a>
</p>
