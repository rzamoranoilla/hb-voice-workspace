# HB Voice Workspace

<img src="Assets/logo.png" alt="HB Voice Workspace logo" width="96" align="right" />

A Windows desktop program that puts, side by side, the places where you work and the voice tools
you work with:

- **Workspaces** (left column): each one is a folder on your disk, opened as a set of PowerShell
  terminals, an SSH terminal, a Markdown editor, a LaTeX editor, a slide deck, a website or a 3D design.
- **The work area** (middle column): the terminals, or the editor with its file browser and live
  preview.
- **Transcriber and read-aloud** (right column): dictate into the microphone or play an audio
  file, and the text appears as it is spoken, recognised on your own computer; and have any text
  read out loud with the Windows voices.

Everything runs locally. No account, no server and no internet connection are needed after the
installation, except to connect to your own devices over SSH.

Powered by [Zamoilla](https://raul.zamoilla.cl).

---

## Install

1. Download **HB-Voice-Workspace-Setup-x.y.z.exe** from the
   [latest release](https://github.com/rzamoranoilla/hb-voice-workspace/releases/latest).
2. Run it. It installs for your own user, so no administrator password is asked.
3. If Windows SmartScreen shows "Windows protected your PC", click **More info** and then
   **Run anyway**. The installer is not signed with a paid certificate; that is all the warning
   means.

The installer carries the program itself (which already includes .NET, so nothing has to be
installed for it) and downloads what your computer is missing:

| Component | Needed for | What the installer does |
|---|---|---|
| Microsoft Edge WebView2 runtime | terminals and previews | Installed silently if it is missing (it is part of Windows 11 and of most Windows 10 machines). |
| Whisper speech model `base` (142 MB) | the transcriber | Downloaded if you leave the option ticked; otherwise the program downloads it the first time you dictate. |
| MiKTeX (LaTeX) | LaTeX workspaces only | Installed through `winget` if you leave the option ticked and no LaTeX is found. Untick it if you do not write LaTeX. |

Requirements: Windows 10 version 2004 or later, or Windows 11, 64-bit. About 450 MB of disk
space with the speech model, more with MiKTeX.

A portable zip (`HB-Voice-Workspace-x.y.z-win-x64.zip`) is published next to the installer for
machines where nothing may be installed: unzip it anywhere and run `HB.exe`. The WebView2 runtime
has to be present on such a machine.

To remove the program use *Settings > Apps* or the uninstaller in the Start menu. Your accounts,
settings and workspaces are kept (see [Where things are stored](#where-things-are-stored)).

## First start

A start-up screen shows what is being loaded (the browser engine, the voices, the audio
engine). Then the login window asks for a user. There are no users at first: type a name and a
password and press **Create new user**.

Users are local to the computer. Each user has their own list of workspaces, saved SSH
connections and preferences. The password also protects the SSH passwords you choose to save:
they are encrypted with a key derived from it, so nobody can read them without logging in as you.

## How the program works

### Workspaces

A workspace is a folder. Press **＋** to open one, choose a folder and a kind:

| Kind | What the middle column shows |
|---|---|
| **Default** | PowerShell tabs opened in the folder, and the transcriber on the right. |
| **SSH** | The same, plus a connection bar above the terminal to log in to another device over SSH. |
| **Markdown** | A Markdown editor with a file browser and a live preview, instead of terminals. |
| **LaTeX** | A LaTeX editor with a file browser and the compiled PDF, instead of terminals. |
| **Slides (Paper)** | An HTML slide deck designed in [Paper](https://paper.design) with Paper shaders: the editor, the running deck, a button to open the design in Paper and one to import its slides with Claude. |
| **Website** | The HTML, CSS and JavaScript of a website: the editor with a file browser and the site running under it or in its own window, reloaded after every change, at desktop, tablet or phone width. |
| **3D design (OpenSCAD)** | Parametric CAD models written in [OpenSCAD](https://openscad.org), for 3D printing: the editor with a file browser and the model turning in 3D under it or in its own window, rebuilt after every change; exports STL and 3MF, and runs the OpenGL programs written for the model. |

Clicking a workspace in the list only selects it. Nothing is loaded until you press **▶ Start**
(or the ▶ next to its name). **⏹** stops it again, closing its terminals and releasing its
preview; the files are untouched. This keeps the program light when you have many workspaces.
The **✕** closes the workspace, that is, removes it from the list; the folder stays on disk.

Press **Ctrl+F** while the workspace list has the focus to filter it by name.

### Terminals

The Default and SSH workspaces open PowerShell tabs in the workspace folder. **＋** adds a tab;
double-click or right-click a tab to rename it; the tab names are remembered per workspace.
Text selected with the mouse is copied to the clipboard at once, in the terminals and everywhere
else in the program.

In an SSH workspace the connection bar takes a host, port, user and password. **Connect** runs
`ssh` in the current tab. The user name may contain spaces, as Windows accounts often do; the
program quotes it for the shell. **Save** keeps the connection under a name, in the list of saved
connections that every SSH workspace shares; the password is stored encrypted, as explained
above. The Windows OpenSSH client (part of Windows) is what connects.

**Files (SFTP)…** opens a file transfer window for the same device: this computer on the left,
the device on the right, each with its folder path, parent and refresh buttons. Drag files or
folders from one side to the other to copy them (also from Explorer onto the device side), or
select them with Ctrl or Shift and use the → and ← buttons. Double-clicking a file copies it to
the other side; double-clicking a folder opens it. Right-click for new folder, rename and delete
(folders with everything in them). Whole folders are copied with their contents, a progress bar
shows the current file and the total, and Cancel stops the copy and removes the half-copied file.
The window connects with the host, port, user and password typed in the bar, trying the SSH keys
in your `.ssh` folder first. The first time you connect to a device the window shows its key
fingerprint and asks you to accept it; if the key changes later, it warns you. The device folder
you were in is remembered per workspace.

### Markdown and LaTeX editors

The middle column becomes a writing desk:

- **File browser** at the top: the files of the workspace folder. **New file…** creates one,
  **Open other…** opens a file outside the folder, **Refresh** reads the folder again. The
  browser can be collapsed to give the editor the whole height. Press **Ctrl+F** with the
  browser focused to filter files by name, through all subfolders.
- **Editor** in the middle. Changes are saved automatically shortly after you stop typing
  (Ctrl+S saves at once, and compiles a LaTeX document).
- **Any text file opens in it**, whatever the kind of workspace: Markdown notes (such as the
  `notes.md` of the Note button), LaTeX, HTML, CSS, scripts, JSON, CSV… The preview follows
  the file: a Markdown file is rendered as you type, a `.tex` file is compiled, an HTML page
  runs, in a LaTeX or Slides workspace as much as in a Markdown one. Only the buttons of the
  toolbar depend on the kind of workspace.
- **Preview** at the bottom, or in its own window with **Pop out** so it can live on another
  screen. The preview keeps your reading position when the document is rebuilt after a change.
- **Terminal** opens a PowerShell in the document folder, under the transcriber, for `git`,
  scripts or anything else.
- **Edits made by other programs** are picked up. Ask Claude Code in that terminal to change the
  open file, or edit it in any other editor: as soon as the file is written, a banner saying
  "Changes are being made to …" covers the editor and locks it. When the writes stop for a
  moment and a half, the editor shows the new content at the same place, unlocks, and the
  preview or PDF is rebuilt. Keystrokes typed in the last second before the outside change, not
  yet auto-saved, are dropped rather than written over it. Files created or deleted in the
  folder appear in the file browser by themselves, and a change to another part of the document
  (a chapter, the bibliography, an image) rebuilds the output.

**Markdown** is rendered as you type. Equations use MathJax: `$a^2 + b^2 = c^2$` inline and
`$$ … $$` on its own line for a display equation. Images use the usual syntax and can point to
files next to the document or anywhere on the disk:

```markdown
![Figure 1](figures/plot.png)
![A photo](../photos/my photo.jpg)
![Absolute path](C:/Users/me/Pictures/diagram.svg)
```

**LaTeX** is compiled to PDF after each change (and with **Compile**). The program uses the
first compiler it finds among `tectonic`, `latexmk` and `pdflatex`, so MiKTeX, TeX Live and
Tectonic all work; with MiKTeX, missing packages are installed on the fly. The auxiliary files
go to a `.latex-build` folder next to the document, and the finished PDF is also copied next to
the `.tex` file. Compilation errors appear between the editor and the preview. If a project has
several `.tex` files, the one you compile first is remembered as the main file of the workspace.

**Grammarly switch.** The header of the editor has a **Grammarly** switch. While it is off, the
editor is hidden from Grammarly for Windows and other writing assistants, so you can write
without suggestions. Turn it on when you want the text checked.

**Find.** **Ctrl+F** opens a find bar over the editor. Every match is highlighted in yellow and
the current one in orange; Enter or F3 goes to the next, Shift+Enter or Shift+F3 to the previous,
Esc closes the bar.

### Slides (Paper)

A Slides workspace is the same writing desk for an HTML presentation: the deck is designed in
[Paper](https://paper.design), brought into the folder as HTML, and refined in the editor or by
Claude in the terminal. The preview runs the deck itself, with its transitions and its live
shader backgrounds, and reloads it after every change, staying on the slide you were looking at.

- **New workspace.** A folder without an HTML page gets the deck files to start from: `index.html`
  with three sample slides, `deck.js` (the slideshow engine), `lens.js` (the glass-lens
  transition between slides), `paper-shaders.js` (the
  [Paper shaders](https://github.com/paper-design/shaders) library, bundled), and the DM Sans
  fonts. A folder that already has a deck, such as one made earlier with Claude, opens as it is.
- **Slides** are `<section class="slide">` elements inside `<div id="stage">`, at 1920×1080;
  `deck.js` scales the stage to any screen. Click, the arrow keys, PageUp/PageDown, Space, Home
  and End move between slides, F toggles full screen, and the slide number is kept in the URL.
- **Shader backgrounds** are elements with a `data-shader` attribute naming a shader of the
  library (`grainGradient`, `meshGradient`, `waves`, `voronoi`, …) and `data-shader-params`
  with the same parameters as the React components, as JSON; the top of `deck.js` shows an
  example. Only the slide on screen runs its shaders.
- **Paper ▾** holds everything about the design. *Link a Paper file…* takes the link of the
  file (Share › Copy link in Paper, or the address bar). *Open the design in Paper* opens it in
  the Paper app, or in the browser when the app is not installed. *Import the slides with
  Claude* opens the terminal under the transcriber and starts Claude Code with the instructions
  to read every artboard of the Paper file through Paper's MCP server and write it as a slide
  (Claude Code must be installed and connected to Paper's MCP server, which the Paper app
  sets up). Slides imported earlier are replaced by their new version, slides you wrote by hand
  are kept. *Copy the import instructions* gives you the same text to paste into Claude
  yourself. *Add the deck files to this folder* puts the runtime files into a folder that lacks
  them, without touching the files that are there.
- **PDF**, at the top right of the preview, saves the deck as a PDF beside it (named after the
  folder, or after the page when it is not index.html): one page per slide, each a photograph of
  the slide at the resolution of this screen, so shaders and transitions become still pictures.
  The PDF then opens in your PDF viewer.
- **Hide code** and **Hide preview** fold the editor or the running deck away so the other one
  gets the whole pane; the buttons turn into *Show code* and *Show preview*. The choice is kept
  per workspace.
- **Present ▶** runs the deck full screen with no window frame. With one screen it simply plays
  the slides there; Esc ends it. With a second screen (the projector) the deck goes there and the
  preview in HB turns into a presenter view: a small live copy of every slide, named after its
  Paper artboard, with the one on the projector outlined. Click any slide to jump to it with a
  single transition, in either direction. The presentation reloads with the deck when a file
  changes, so a last-minute fix in the editor shows at once.
- A deck is a plain folder: open `index.html` in any browser, or copy the folder to a USB stick,
  and it plays without the program.

### Website

A Website workspace is the same writing desk for a site: its HTML, CSS and JavaScript files in
the editor, and the site itself running in the preview under the code, or in its own window.
The preview reloads after every saved change (edits are saved by themselves after a moment, or
with Ctrl+S), so what you type in a stylesheet shows in the page as you go, also when Claude in
the terminal is the one writing the files.

- **New workspace.** A folder without an HTML page gets three starter files: `index.html` with a
  header, a hero, three cards and a footer; `styles.css` with the colours, type and spacing in
  CSS variables and a phone layout; and `script.js` for the menu on narrow screens. A folder that
  already has a site opens as it is, also one made by a generator that keeps its pages in a
  `public` or `src` folder.
- **Which page is shown.** The HTML file open in the editor; while a stylesheet or a script is
  being edited, the page shown last (or `index.html`). Its name sits at the left of the preview
  bar. Links inside the site work in the preview; links to the web open in the browser.
- **Width**, in the preview bar, shows the page at full width or as a laptop (1280), a tablet
  (820) or a phone (390) would, centred in the pane, so the responsive layout can be checked
  without leaving the editor. The choice is kept per workspace.
- **↻ Reload** loads the page again by hand, and **Browser ↗** opens the page in your default
  browser.
- **Site ▾** opens the page in the browser or the folder in Explorer, and *Add the starter files
  to this folder* puts the three files into a folder that lacks them, without touching the files
  that are there.
- **New file…** makes a page, a stylesheet or a script; a new page starts with the site's
  stylesheet and script linked when they exist beside it.
- **Hide code** and **Hide preview** work as in the Slides workspace, and **Pop out preview ⧉**
  moves the running site to its own window, to keep it on another screen while editing.
- **PowerShell** opens a terminal in the folder under the transcriber, for `npm`, a static-site
  generator or Claude Code. Changes inside `node_modules` are ignored by the preview.

### 3D design (OpenSCAD)

A 3D design workspace is the same writing desk for parts to print: cases, mounts, brackets,
devices. The model is written as code in [OpenSCAD](https://openscad.org) (`.scad` files, in
millimetres), and HB compiles it after every saved change and shows the result turning in 3D in
the preview under the code, or in its own window.

- **OpenSCAD** must be installed; HB looks for it on the PATH and in its usual folders. The
  nightly build is the one to install, for its fast Manifold engine:
  `winget install OpenSCAD.OpenSCAD.Nightly`. Without it the preview says so.
- **New workspace.** A folder without a model gets `main.scad`, a parametric case with a lid,
  screw posts and a connector cutout, and `view_opengl.py`, the OpenGL viewer described below.
  A folder that already has models opens as it is; the one shown is the `.scad` file open in the
  editor, or the model shown last while a script or a note is being edited (its name sits at the
  left of the preview bar).
- **The 3D view**: drag to turn the model, right-drag to pan, wheel to zoom. Buttons (and keys)
  for the isometric, top, front and right views, fit (F), wireframe (W), the edges between faces
  (E) and the millimetre grid (G). The size of the model and its number of triangles are shown at
  the top left; a small set of axes at the bottom left turns with the view. The camera stays
  where it was when the model is rebuilt after an edit.
- **Render** builds the model now (it is also rebuilt by itself after each change). Errors of
  OpenSCAD show under the editor with their line; warnings and `echo` output show there too,
  with the model. The compiled mesh is in a `.cad-build` folder beside the model.
- **Model ▾** exports the model as STL, 3MF, OBJ, OFF or CSG into the folder (STL or 3MF go to
  the slicer; Onshape imports both), saves a picture of the view as PNG, opens the model in the
  OpenSCAD application (customizer, console), opens the folder, or adds the starter files to a
  folder that lacks them.
- **STL and OBJ files** of the folder are shown in the 3D view when clicked in the file browser.
  Changes to meshes the model imports rebuild it.
- **Run ▾** runs a program of the folder with the compiled mesh as its argument, in the terminal
  under the transcriber: the file open in the editor (`.py`, `.ps1`, `.js`, `.exe`), or
  `view_opengl.py`. That script is a native OpenGL viewer (Python with pyglet and numpy, GLSL
  shaders with lighting and triplanar textures) meant as the starting point for rendering the
  model with the computer's OpenGL: lights, materials, textures (`--texture wood.png`),
  colours (`--color 4C8BF5`), a snapshot to PNG (`--snapshot out.png`). Ask Claude in that
  terminal to extend it. Its libraries are installed with the last item of the menu
  (`py -m pip install pyglet numpy`).
- **New file…** makes a model (a small parametric part), a Python script or a note.
- **Hide code**, **Hide preview** and **Pop out preview ⧉** work as in the Website workspace.

### Claude in the workspace: the HB rule, the `hb` command and the browser window

Claude Code started in a terminal of a workspace knows where it is. HB writes
`.claude/rules/hb-workspace.md` into every workspace folder (when the workspace is created or
started), a short rule that Claude Code loads in every session: what HB is, what kind of
workspace this is and how its preview behaves, where the dictations are saved, what the `hb`
command does, and how to act on websites. The file is HB's own and is written again when HB is
updated; keep your rules in `CLAUDE.md` or in other files of `.claude/rules/`. *Claude ▾ › Write
HB's rule for Claude again* restores it.

The terminals have an **`hb` command** that talks to the running HB:

| Command | What HB does |
|---|---|
| `hb open <url or file>` | Shows a web page, or a file of the folder (HTML, PDF, image, text, Markdown rendered), in **HB's browser window**, where you read and scroll it. |
| `hb say "<text>"` | Reads the text aloud with the selected voice. |
| `hb status` | Prints the workspace the terminal belongs to and HB's version. |
| `hb help` | Lists the commands. |

Ask Claude to search something and it can open the page it found with `hb open`, so the result is
on your screen instead of described. The browser window has an address bar, back, forward and
reload, keeps your logins between runs in HB's own browser profile, and saves downloads into the
workspace folder. *Open in browser ↗* sends the page to your default browser. It is a window for
looking: Claude cannot click or type in it.

To **act on a website** (log in, fill forms, click through a web app such as Onshape, export a
file), the rule points Claude to Claude Code's own Chrome integration: *Claude ▾ › Start Claude
with Chrome* runs `claude --chrome` in the terminal, and Claude then drives your Google Chrome
through the [Claude in Chrome](https://chromewebstore.google.com/detail/claude/fcoeoabgfenejglbffodgkkbkcdhcgfn)
extension (version 1.0.36 or later, signed in to the same Claude account; a Claude plan, not an
API key), in a tab group of the session, with the sites you are already signed into. There is no
second agent in the browser: the Claude in your terminal is the one acting, so what it learns
there stays in its conversation. The rule asks it to keep a record of its web work in
`hb-web-notes.md` in the folder, so a later session can go on from there, and *Claude ▾ › Continue
the last Claude conversation* runs `claude --continue --chrome` to reopen the previous one.

### Claude library: contexts and skills you keep

Claude Code reads its instructions from the folder it runs in: `CLAUDE.md` for the project's
context and boundaries, `.claude/rules/NAME.md` for extra rules, `.claude/skills/NAME/SKILL.md`
for skills, and `.claude/agents` and `.claude/commands` for agents and commands. The library
keeps the ones you want to reuse, with their versions, so a new project starts from them and the
improvements you make in one project are not lost.

- **The library is a folder** (`Documents\HB Claude Library` unless you choose another). Each
  item is a subfolder and each version of it a dated subfolder, with the files laid out as they
  go in a project. You can also add, rename or delete folders by hand; a README in the folder
  explains the layout.
- **New workspace** lists the library's items under *Claude context and skills to include*.
  Tick the ones you want, pick a version if not the latest, and their files are copied into the
  folder before the workspace opens.
- **Claude ▾**, at the top right of the terminal (and of the terminal under the transcriber in
  document workspaces), works in a workspace that is already open:
  *Add from the library…* copies more items into the folder, asking before replacing a file that
  differs. *Save to the library…* lists the Claude files of the folder, ticks the ones that changed
  since their library version, and saves each as a new version of its item, or as a new item under
  the name you type. *Open the library folder* and *Choose the library folder…* do what they say.
- HB remembers which item each file came from, so after you refine a skill or add boundaries to a
  CLAUDE.md with Claude, saving puts a new version next to the old ones instead of a copy.

### Transcriber

The right column transcribes speech with [Whisper](https://github.com/ggerganov/whisper.cpp),
running on your computer through Whisper.net. Nothing is sent anywhere.

- **🎤 Start dictation** listens to the microphone. The text appears while you speak and is
  committed sentence by sentence at the pauses.
- **📂 Transcribe an audio file…** plays a recording (mp3, wav, m4a, wma, flac, WhatsApp `.ogg`
  and anything else Windows can play) through the speakers and transcribes it as it plays.
- **Language**: pick the language spoken, or *Auto-detect*. **Model**: *Fast* (the 142 MB
  `base` model) or *More accurate* (the 466 MB `small` model, downloaded on first use).

Each dictation becomes an entry with its time and language. The entries are appended to a
Markdown file named after the workspace, in the workspace folder (`<workspace name>.md`), so they
are plain text you can open anywhere. Click an entry to copy it, or select part of its text.

**🎙 Note**, at the top of the work area (over the terminals, or in the editor's toolbar), dictates
a note about the folder itself: what it is for, the settings of an experiment, what not to forget.
The text appears in the transcriber while you speak; click the button again to stop, and the note
is appended with its time to `notes.md` in the workspace folder. A workspace does not have to be
started to take a note. Claude Code in the folder is told to read `notes.md` first, so a note is
also a way to brief it.

### Read aloud

Paste or type text in the **Read aloud** box, choose a voice and press **🔊 Read aloud**. The
voices are those installed in Windows (*Settings > Time & language > Speech* adds more
languages).

### Keyboard shortcuts

| Keys | Where | Action |
|---|---|---|
| Ctrl+F | workspace list | Filter the workspaces by name |
| Ctrl+F | file browser | Filter the files by name |
| Ctrl+F | editor | Find in the text (Enter/F3 next, Shift+F3 previous, Esc close) |
| Ctrl+S | editor | Save now (and compile LaTeX, or reload the deck) |
| ←, →, Space, Home, End, F | slide deck | Previous / next slide, first, last, full screen |
| Esc | presentation window | End the presentation |
| Claude ▾ | terminal header | Add contexts and skills from the library, or save the folder's to it |
| click a slide | presenter view (two screens) | Jump the projector to that slide |
| Ctrl+wheel, Ctrl+0, Ctrl+± | PDF preview | Zoom |
| Enter, Backspace, F5, F2, Del | SFTP window | Open / copy, parent folder, refresh, rename, delete |
| Enter / Esc | filter boxes | Open the first match / clear and close |

Text selected with the mouse anywhere in the program is copied to the clipboard.

## Where things are stored

| What | Where |
|---|---|
| Program files | `%LOCALAPPDATA%\Programs\HB Voice Workspace` |
| Users, settings, speech models, browser cache | `%LOCALAPPDATA%\HB` |
| Transcriptions | `<workspace folder>\<workspace name>.md` |
| LaTeX build files | `<document folder>\.latex-build` |
| Claude library (contexts and skills) | `Documents\HB Claude Library`, or the folder chosen with *Claude ▾ › Choose the library folder…* |

Set the environment variable `HB_DATA_DIR` to keep the data somewhere else (for instance on a
USB drive with the portable version).

## Troubleshooting

- **"The preview could not start" or an empty terminal.** The WebView2 runtime is missing or
  broken. Install it from
  [Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/) and start the program
  again.
- **"No LaTeX compiler was found".** Install [MiKTeX](https://miktex.org/) (or TeX Live) and
  restart the program so it sees the new `PATH`.
- **The transcriber says it is downloading the model.** The first dictation downloads the
  speech model (142 MB) if the installer did not; it happens once.
- **Nothing is transcribed.** Check that the microphone is allowed for desktop apps in
  *Settings > Privacy & security > Microphone*.
- **The program does not start after an update of Windows.** Run the installer again; it keeps
  your data.

## Build from source

Requirements: Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download) and, for the
installer, [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
git clone https://github.com/rzamoranoilla/hb-voice-workspace.git
cd hb-voice-workspace
dotnet build HB.csproj -c Release          # bin\Release\net10.0-windows10.0.19041.0\win-x64\HB.exe
```

To build the installer:

```powershell
dotnet publish HB.csproj -c Release -r win-x64 --self-contained -o publish\win-x64
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" /DAppVersion=1.0.0 installer\HB.iss
# -> dist\HB-Voice-Workspace-Setup-1.0.0.exe
```

### Releasing

Pushing a tag such as `v1.1.0` runs the [Release workflow](.github/workflows/release.yml) on
GitHub Actions, which publishes the app, builds the installer and the portable zip, and attaches
both to a GitHub release of that tag:

```powershell
git tag v1.1.0
git push origin v1.1.0
```

The version shown in the program comes from `<Version>` in `HB.csproj`; the workflow overrides it
with the tag's number.

## Project layout

| Folder / file | Contents |
|---|---|
| `App.xaml.cs`, `SplashWindow`, `LoginWindow`, `MainWindow` | Start-up, warm-up screen, accounts, the three-column window |
| `Models.cs`, `Accounts.cs` | Settings, workspaces, templates, local user accounts |
| `Terminal/` | ConPTY pseudo-console and the xterm.js terminal view (WebView2) |
| `Program.cs`, `Automation/` | Entry point; the `hb` command of the terminals (named-pipe client and server) |
| `Browser/` | HB's browser window (`hb open`) |
| `Claude/` | Claude library (contexts and skills with versions) and the HB rule written into every workspace |
| `Documents/` | Markdown/LaTeX/Slides/Website/3D design pane, preview, LaTeX compiler, slides, website and CAD projects, presentation window, find highlighter, Grammarly-aware editor |
| `Speech/` | Whisper transcriber, Ogg Opus reader, Windows text-to-speech, transcript file |
| `Sftp/` | SFTP window: session (SSH.NET), local and remote file sources, the two panes |
| `Assets/` | xterm.js, MathJax, pdf.js and the HTML pages they run in; logo and icon |
| `Assets/slides-template/` | The files a new slide deck starts from: `deck.js`, `lens.js`, the bundled Paper shaders, fonts, sample `index.html` |
| `Assets/website-template/` | The files a new website starts from: `index.html`, `styles.css`, `script.js` |
| `Assets/cad-template/` | The files a new 3D design starts from: `main.scad` (a parametric case), `view_opengl.py` (a native OpenGL viewer) |
| `Assets/cad-viewer.html`, `Assets/three/` | The 3D viewer of the preview and the three.js files it runs on |
| `tools/build-shaders.ps1` | Rebuilds `paper-shaders.js` from the npm package (needs Node.js) |
| `installer/HB.iss` | Inno Setup script of the installer |
| `.github/workflows/release.yml` | Builds and publishes a release from a version tag |

## Built with

[Whisper.net](https://github.com/sandrohanea/whisper.net) (speech recognition),
[SSH.NET](https://github.com/sshnet/SSH.NET) (SFTP),
[NAudio](https://github.com/naudio/NAudio) and [Concentus](https://github.com/lostromb/concentus)
(audio), [Markdig](https://github.com/xoofx/markdig) (Markdown),
[MathJax](https://www.mathjax.org/), [xterm.js](https://xtermjs.org/),
[pdf.js](https://mozilla.github.io/pdf.js/),
[Paper shaders](https://github.com/paper-design/shaders) (slide backgrounds; the decks are
designed in [Paper](https://paper.design)) and
[Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/).

© 2026 [Zamoilla](https://raul.zamoilla.cl)
