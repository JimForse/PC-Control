# PC-Control (Windows)

[English](#english) | [Русский](#русский)

Linux: [`linux`](../../tree/linux)

## English

**Unofficial project, not affiliated with or endorsed by Anthropic.**

An extension for Claude Desktop: Claude sees the screen and controls the mouse and keyboard from an
ordinary chat. One file for Windows 10 (version 1903 and newer) and Windows 11. No API key needed.

Tested on Windows 10 22H2. Not tested yet on Windows 11.

## Risks: read before installing

- **No sandbox.** Claude clicks and types in your real programs, with your rights. It makes mistakes.
- **Prompt injection.** Text on the screen (a web page, a letter, a chat) can try to give Claude
  orders. Claude is told to ignore them, but nothing guarantees it.
- **Privacy.** Screenshots go to Anthropic as part of your chat. Close everything you do not want to
  show. Do not use it with banking, medical or government services, and do not let it type passwords.
- **Stay nearby** and watch what it does. Do not permanently allow the `control` tool unless you
  accept actions without confirmation.
- You are responsible for what Claude does on your account. Do not use the extension to automate
  Claude itself, for example to send it messages or get around limits.

## Installation

1. Install Claude Desktop and sign in to your account.
2. Open `pc-control-windows.mcpb` with Claude Desktop and click Install.

Nothing else has to be installed.

## Use

Ask in an ordinary chat, for example: "look at the screen and open the sound settings".
The first time, a window asks for permission. It is valid until Claude is closed.

## How to stop it

Move the mouse to the top left corner of the screen or close Claude.

## Limits

- Long text and text of several lines is pasted through the clipboard and replaces its contents.
- Windows does not allow control of programs running as administrator (for example Task Manager) or
  of UAC prompts. You have to do these steps yourself.
- If a security policy of Windows limits PowerShell, the extension does not start and says so.

## How it works

`server/index.js` takes the requests of Claude and starts Windows PowerShell, which compiles
`server/PcControl.cs`. PowerShell and the compiler are part of Windows, so the extension contains no
executable files and all of its code can be read.

It needs Windows PowerShell 5.1. All versions of Windows 10 have it, and Windows 11 up to and
including 26H2; Microsoft [plans to remove it](https://support.microsoft.com/en-us/help/5137172) from later versions.

## Building

```bash
python3 build.py
```

## License

[GPL-3.0](LICENSE). The program comes without any warranty.

---

## Русский

**Неофициальный проект, не связан с Anthropic и не одобрен ею.**

Расширение для Claude Desktop: Claude видит экран и управляет мышкой и клавиатурой из обычного чата.
Один файл для Windows 10 (версия 1903 и новее) и Windows 11. API-ключ не нужен.

Проверено на Windows 10 22H2. На Windows 11 пока не проверено.

## Риски: прочитать до установки

- **Изоляции нет.** Claude нажимает и печатает в настоящих программах с вашими правами. Он ошибается.
- **Чужие команды.** Текст на экране (сайт, письмо, чат) может попытаться дать Claude указания.
  Ему сказано их не выполнять, но гарантии нет.
- **Личные данные.** Скриншоты отправляются в Anthropic как часть чата. Закройте то, что не хотите
  показывать. Не используйте с банками, медициной и госуслугами и не доверяйте ввод паролей.
- **Будьте рядом** и следите за действиями. Не включайте постоянное разрешение для инструмента
  `control`, если не готовы к действиям без подтверждения.
- За действия Claude отвечает владелец аккаунта. Не автоматизируйте расширением сам Claude,
  например отправку ему сообщений или обход лимитов.

## Установка

1. Установить Claude Desktop и войти в свой аккаунт.
2. Открыть `pc-control-windows.mcpb` через Claude Desktop и нажать «Установить».

Больше ничего ставить не нужно.

## Использование

Попросить в обычном чате, например: «посмотри на экран и открой настройки звука».
При первом обращении появится окно с вопросом. Разрешение действует до закрытия Claude.

## Как остановить

Увести мышку в левый верхний угол экрана или закрыть Claude.

## Ограничения

- Длинный текст и текст из нескольких строк вставляется через буфер обмена
  и заменяет его содержимое.
- Windows не даёт управлять окнами программ, запущенных от имени администратора
  (например, диспетчером задач), и запросами UAC. Эти шаги придётся делать самому.
- Если политика безопасности Windows ограничивает PowerShell, расширение не запустится
  и скажет об этом.

## Как устроено

`server/index.js` принимает запросы Claude и запускает Windows PowerShell, а тот компилирует
`server/PcControl.cs`. PowerShell и компилятор входят в Windows, поэтому своих
исполняемых файлов в расширении нет, и весь код можно прочитать.

Нужен именно Windows PowerShell 5.1. Он есть во всех Windows 10 и в Windows 11 до 26H2
включительно; из будущих версий Microsoft [собирается его убрать](https://support.microsoft.com/en-us/help/5137172).

## Сборка

```bash
python3 build.py
```

## Лицензия

[GPL-3.0](LICENSE). Программа предоставляется без каких-либо гарантий.
