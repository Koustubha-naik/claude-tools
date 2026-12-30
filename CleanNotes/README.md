# CleanNotes

A plugin and theme that turn [Obsidian](https://obsidian.md) into a clean editor where you see the result, not the Markdown code. Made for study and pentest notes on Windows and Linux.

![A note with the toolbar](images/note.png)

## What you get

- **Toolbar** above each note: headings, bold, lists, links, images, tables, code blocks, attach files, dark/light theme.
- **Copy and paste that keeps its structure**: tables, lists, code and terminal output.
- **Image editor**: click an image to crop, draw, add arrows, text and numbered steps, pixelate or black out. The original is never changed.
- **Lock button**: makes a note read-only.
- **Sorted attachments**: files go into Photos, Videos, Audio, Docs or Other, and the folder can be hidden.
- **Video, audio and PDF viewer** that remembers where you stopped.
- **Cards** for web links and attached files.
- **New machine**: a ready-made note for a target machine, with scans, a port table and privilege escalation checks.
- **Black Minimal theme**: pure black, or soft warm grey.

![The image editor](images/image-editor.png)

## Install

You need [Obsidian](https://obsidian.md/download) and [Git](https://git-scm.com/downloads).

### Windows

1. Open your vault (your notes folder) in Obsidian once, then close Obsidian.
2. Open PowerShell and get the files:

   ```powershell
   git clone https://github.com/Koustubha-naik/claude-tools.git
   cd claude-tools\CleanNotes
   ```

3. Install into your vault. Change the path to your own vault:

   ```powershell
   powershell -ExecutionPolicy Bypass -File install.ps1 "C:\Users\YOU\Documents\MyVault"
   ```

### Linux

1. Open your vault (your notes folder) in Obsidian once, then close Obsidian.
2. Open a terminal and get the files. On Kali, Ubuntu or Debian, `sudo apt install git` installs Git if you do not have it.

   ```bash
   git clone https://github.com/Koustubha-naik/claude-tools.git
   cd claude-tools/CleanNotes
   ```

3. Install into your vault. Change the path to your own vault, and do not use `sudo`:

   ```bash
   bash install.sh "$HOME/Documents/MyVault"
   ```

### Without Git

Choose **Code → Download ZIP** on the [repo page](https://github.com/Koustubha-naik/claude-tools), unzip it, open PowerShell or a terminal in the `CleanNotes` folder and do step 3.

## Turn it on

Open Obsidian, then **Settings**:

1. **Community plugins** → allow community plugins, then switch on **Minimal WYSIWYG**. If Obsidian asks whether you trust the author of the vault, choose **Trust author and enable plugins**.
2. **Appearance** → **Themes** → choose **Black Minimal**.
3. **Files and links** → **Default location for new attachments** → **In the folder specified below**, and enter `attachments`. Sorting needs this.
4. **Files and links** → turn on **Detect all file extensions**, so files like html and zip show in the list.

## How to use it

| To do this | Do this |
|---|---|
| Edit an image or its caption | Click the image |
| Add any file | Paperclip in the toolbar |
| Lock or unlock a note | Lock at the far right of the toolbar |
| Switch between dark and light | Moon or sun next to the lock |
| Paste raw text | Ctrl+Shift+V |
| Start a machine note | Server icon above the file list |
| Hide or show attachments | Eye icon above the file list |
| Sort old attachments | Right-click the attachments folder → **Sort attachments** |
| Open a Word, Excel or html file | Right-click it → **Open in default app** |

## Good to know

- Obsidian starts with no open tabs and all folders closed. Your notes are not affected.
- Clicking a file Obsidian cannot show opens your file manager at that file. Programs and scripts are never started.
- A web link alone on its line gets a preview, so that website is contacted once. IP addresses, unusual ports and lab names such as `.htb` are never contacted.
- Tested with Obsidian 1.16.2 on Windows 11. Not tested on Linux yet: please open an issue if something does not work there.
- It uses some internal parts of Obsidian, so a big update could break something.
- Back up your notes before trying any new plugin.

## Update

Windows:

```powershell
cd claude-tools
git pull
cd CleanNotes
powershell -ExecutionPolicy Bypass -File install.ps1 "C:\Users\YOU\Documents\MyVault"
```

Linux:

```bash
cd claude-tools
git pull
cd CleanNotes
bash install.sh "$HOME/Documents/MyVault"
```

Then restart Obsidian.

## Remove

Switch the plugin off and choose another theme in Settings. Then delete `plugins/minimal-wysiwyg` and `themes/Black Minimal` from the hidden `.obsidian` folder in your vault. Your notes stay as they are.
