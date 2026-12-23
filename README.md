# FreeFall

Control your Windows PC by voice or text, from Claude Code. FreeFall adds a button above the prompt. Press it, say or type what you want, and Claude does it in your real apps while you watch. Anything risky stops first and tells you what will happen and what could go wrong.

![The bar, showing a reply and something it is waiting for](docs/bar.png)

## Install

You need 64-bit Windows 10 (2004 or later) or 11, and [Claude Code](https://claude.com/claude-code), signed in. In Claude Code, type:

```
/plugin install freefall --marketplace maxtaylor230911-bot/FreeFall
```

Press the **FreeFall** button above the prompt. The first time, it offers to download the app (about 80 MB) from this repository's releases. The app is not code-signed.

## Use it

| To | Do this |
| --- | --- |
| Open it | Press the button, type `/freefall`, or press Ctrl+Shift+Space anywhere |
| Start at once | `/freefall rename the screenshots on my desktop by date` |
| Talk | Click the microphone. Speak, pause, and it starts. Or hold a key to talk |
| Change your mind | Say or type something new. It changes course without starting over |
| Stop | Say "stop", press Esc twice, or press Stop |
| Take over | Use the mouse or keyboard. It pauses until you finish |

Some things to ask for:

- "Fill this form in from the email that's open."
- "Show me where to turn on dark mode in this app." It draws on the screen instead of clicking.
- "When the export finishes, move the file to my Work folder." It waits on your PC without using your Claude allowance.
- "This test is failing, get Claude Code to fix it." It writes the prompt into your terminal, for you to read and send.

## Before anything risky

![The approval card, asking before a folder is deleted](docs/approval.png)

FreeFall asks before paying, sending, publishing, deleting, installing, signing out, agreeing to terms, changing system settings, going online from a command, or running any command that does more than read. The card says what will happen, what could happen, and the exact action.

- The checks are ordinary code in the app, not a request to the model. Claude can add a warning but can't remove one.
- Only a click can allow something. A voice in the room can refuse, never approve.
- Payments, deletions, installs and commands are asked about every time.
- Files it overwrites are backed up for 14 days, and every action is written to a log on your PC.
- It never types passwords. Password managers are hidden from it, and you can hide any other app.

You can also have it ask before every change.

## What it can't do

- It works from the list of controls in a window, plus pictures when needed, after each action. It does not watch continuous video, so games and fast animation are out of reach.
- Windows keeps it out of apps running as administrator, the lock screen and permission (UAC) prompts.
- Speech is acted on a phrase at a time, about a second after you pause.
- The risk checks know English button names. In other languages, choose "Ask before every change".
- No check catches everything. Watch it when the work matters.

## Privacy

Speech is turned into text on your PC with [Whisper](https://github.com/ggerganov/whisper.cpp). The first use downloads a 60 MB model. Audio is never saved or sent.

While it works on a request, the text and controls of the window in use, the titles of open windows, and pictures when needed go to Claude through your own Claude Code login. Nothing is sent while it is idle, listening or waiting. FreeFall has no server and no analytics.

It uses the same allowance as Claude Code. Haiku, Sonnet and Opus can be chosen in Settings.

## Build it yourself

With the .NET 10 SDK:

```
powershell -ExecutionPolicy Bypass -File build.ps1
powershell -ExecutionPolicy Bypass -File install.ps1 -From dist\app
```

`test.ps1` builds and runs the tests. The ones that operate a real app do so on a hidden Windows desktop, so nothing appears on your screen and your mouse is left alone. Tests that use Claude run only with `FREEFALL_CLAUDE_TESTS=1`. `claude plugin test .` tests the terminal button.

To remove the app, run `install.ps1 -Uninstall`, then `/plugin uninstall freefall`.

## Credits

The idea comes from Skydive in OpenAI's Codex app. FreeFall is an independent project, not connected with OpenAI or Anthropic. It uses [Whisper.net](https://github.com/sandrohanea/whisper.net) and [NAudio](https://github.com/naudio/NAudio). MIT licence.
