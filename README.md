# PC-Control (Linux)

[English](#english) | [Русский](#русский)

Windows: [`windows`](../../tree/windows)

## English

**Unofficial project, not affiliated with or endorsed by Anthropic.**

An extension for Claude Desktop: Claude sees the screen and controls the mouse and keyboard from an
ordinary chat. For Debian 12+, Ubuntu 22.04+ and systems based on them. No API key needed.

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
2. Install the system packages:

   ```bash
   sudo apt install python3-gi gir1.2-gtk-3.0 gir1.2-gstreamer-1.0 gstreamer1.0-plugins-base gstreamer1.0-plugins-good gstreamer1.0-pipewire libxkbcommon0 xdotool zenity
   ```

3. Open `pc-control-linux.mcpb` with Claude Desktop and click Install.

## Use

Ask in an ordinary chat, for example: "look at the screen and open the sound settings".
The first time, a permission request appears. On GNOME, turn on "Allow Remote Interaction" and
click "Share".

## How to stop it

- Wayland (GNOME): click the orange screen sharing icon in the top bar.
- X11: move the mouse to the top left corner of the screen.
- Anywhere: close Claude.

## Limits

- The GNOME overview shows all windows that are not minimised, even covered ones, so screenshots
  taken there do too.
- Typing text replaces the contents of the clipboard.
- On Wayland, permission is asked again after the scale or resolution of the screen changes.
- On Debian 12 and Ubuntu 22.04 with Wayland, only characters of the current keyboard layout can be
  typed: programs have no access to the clipboard there. X11 sessions have no such limit.
- Wayland works where there is a RemoteDesktop portal (GNOME, KDE Plasma). Sway and similar
  environments usually have none.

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
Для Debian 12+, Ubuntu 22.04+ и систем на их базе. API-ключ не нужен.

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
2. Поставить системные пакеты:

   ```bash
   sudo apt install python3-gi gir1.2-gtk-3.0 gir1.2-gstreamer-1.0 gstreamer1.0-plugins-base gstreamer1.0-plugins-good gstreamer1.0-pipewire libxkbcommon0 xdotool zenity
   ```

3. Открыть `pc-control-linux.mcpb` через Claude Desktop и нажать «Установить».

## Использование

Попросить в обычном чате, например: «посмотри на экран и открой настройки звука».
При первом обращении появится запрос доступа. На GNOME нужно включить
«Разрешить удалённое взаимодействие» и нажать «Дать доступ».

## Как остановить

- Wayland (GNOME): нажать оранжевый значок показа экрана в верхней панели.
- X11: увести мышку в левый верхний угол экрана.
- Везде: закрыть Claude.

## Ограничения

- В обзоре GNOME видны все несвёрнутые окна, даже перекрытые другими, и на скриншотах тоже.
- Ввод текста заменяет содержимое буфера обмена.
- На Wayland после смены масштаба или разрешения экрана доступ запрашивается заново.
- На Debian 12 и Ubuntu 22.04 с Wayland вводятся только символы текущей раскладки:
  в этих версиях программам недоступен буфер обмена. В сеансе X11 ограничения нет.
- Wayland поддерживается там, где есть портал RemoteDesktop (GNOME, KDE Plasma).
  В Sway и похожих средах его обычно нет.

## Сборка

```bash
python3 build.py
```

## Лицензия

[GPL-3.0](LICENSE). Программа предоставляется без каких-либо гарантий.
