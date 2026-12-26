---
title: 'Editor'
description: 'The Editor app from the official catalog: edit text, configuration and code files, write Markdown with a preview and change binary files byte by byte.'
status: ready
audience: user
sidebar:
  order: 25
---

The **Editor** opens and changes text files right in the browser: notes, configuration files, Markdown and code, and binary files byte by byte. It is made by the Pithyx project but does not come with the box; an administrator installs it from the official catalog in the [Store](/docs/apps/store/).

## Opening and saving

- Double-click a text, Markdown, configuration or code file in [Files](/docs/apps/files/). Without the Editor these files open in the Viewer, which only shows them.
- **New** makes an empty file, **Open** picks one from your folders, and files dropped onto the window from your computer open too.
- **Save** writes the file back, and **Save as** makes a copy where you choose. A file you may only read can be saved as a copy.
- Several files open as tabs in one window, and every window stands on its own. An unsaved file asks before it closes, and unsaved text is still there after a reload of the page.

After a reload the Editor asks you to open its files again: its access to them ends with the window. It only ever sees the files you give it, and it sends nothing out of the box.

## Writing

- **Colors** follow the language of the file; change it in the status bar if the Editor guessed wrong.
- **Mistakes** are marked in the text for JSON, YAML, TOML, XML, HTML, CSS, JavaScript, TypeScript, Python and SQL. That helps before you restart a service with a broken configuration file.
- **Format document** tidies up JSON, YAML, Markdown, CSS, HTML, JavaScript and TypeScript.
- **Markdown** has three views: **Edit**, **Split** with the preview beside the text, and **Preview**.
- Line endings and encoding stay as they were unless you change them in the status bar.

## Hex editor

A file that is not text opens in the hex editor, and **Hex editor** in the toolbar opens any other file in it. It shows the bytes as numbers and as text, overwrites or inserts, jumps to an offset and shows the value at the cursor as a number.

## Limits

Files can have up to 64 MB. Text has to be in UTF-8; other files open in the hex editor.

## Keyboard shortcuts

| Keys                           | Action                           |
| ------------------------------ | -------------------------------- |
| **Ctrl+S**                     | Save                             |
| **Ctrl+Shift+S**               | Save as                          |
| **Ctrl+O**                     | Open                             |
| **Alt+N**                      | New file                         |
| **Alt+W**                      | Close the tab                    |
| **Alt+Page Up**, **Page Down** | Previous or next tab             |
| **Ctrl+F**                     | Find and replace                 |
| **Ctrl+Alt+G**                 | Go to line                       |
| **Shift+Alt+F**                | Format document                  |
| **Insert** (hex editor)        | Switch between overwrite, insert |
