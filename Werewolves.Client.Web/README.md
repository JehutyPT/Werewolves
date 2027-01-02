# Private Moderator preview on Android

The phone runs the shared Moderator screens, Core and the simulation worker. A Raspberry Pi can serve the static files. Only the first download and update checks need connectivity. Use one dedicated HTTPS origin per installation, serving the app at the site root. See [initial Pi setup](../deploy/README.md) and [automatic updates and feature selection](../deploy/updates.md).

On a dual installation, **Lobisomem** on port 8443 follows main. **Testes Lobisomem** on 8444 shows an amber wolf and a **Testes** label beside the revision. Install each separately. Each keeps its own offline files and saves. Selecting a different feature replaces the build on 8444 and shares that test installation's saves with the previous feature. Use fictional player names there.

## Install and play

1. Connect the phone to ZeroTier. In a regular Chrome tab open the private HTTPS address. Check the certificate before proceeding. A ZeroTier connection by itself does not make an HTTP address a secure origin.
2. On **Início**, wait for **Pronto para jogar sem ligação**. Choose **Instalar aplicação** when offered, or use Chrome's **Add to Home screen → Install**. The browser and Android control the exact action and whether it is available. You can also use the ordinary tab.
3. Close the original tab before opening the installed app. One ordinary window owns the save at a time. If another window has it, close that window and choose **Tentar novamente**.
4. Choose **Nova sessão de jogo**. Enter players in seating order, drag the grips or tap the arrows, and choose the roles. Tap an underlined role name to read its rules. Finish any required setup, then choose **Preparar apresentação** or **Iniciar sem apresentação**. A complete supported setup starts Safety Screening on the phone. If the check is pending when you try to start, wait for the result and tap again.
5. For updates, reconnect to ZeroTier and choose **Procurar atualizações** on **Início**. Check **Versão** to identify the running revision. Close other game windows and rehearsals before choosing **Atualizar agora**. This reloads the Landing screen. A complete pending release can also activate naturally after all windows close. An incomplete download leaves the previous offline build available. Keep the current window open during play.

## Brief the table

**Preparar apresentação** shows how many new topics the current deck suggests. Expand **Regras básicas** to choose individual topics. Search for any other card to add it, including a role you want to mention as a possibility. Only the checklist identifies the cards in the deck. Check the next topic on each slide, open special cases as needed, and use **Enciclopédia** during play. Follow related links one at a time or dismiss the sheet to return directly to the current slide or game.

When a game starts, its suggested topics count as covered even if you skipped them. A briefing also remembers extra topics you kept. You can select any topic again. Seat changes keep this history, and a recent setup brings back its own snapshot. Hold **Começar nova mesa** on the roster to reset suggestions while keeping the names, deck and saved setups.

## Rehearse without touching a game

Expand **Ensaiar uma situação** on **Início** or bookmark the exact query at the same origin. The **Ensaio** banner distinguishes a rehearsal. Each open starts fresh with fictional players. Its save, recent setups and terminal cache stay in memory. Choose **Sair do ensaio** to return to ordinary play.

| Address | Starting point |
| --- | --- |
| `/?qa=lobby` | Five editable players, one Werewolf and four Villagers |
| `/?qa=dashboard` | The first Night announcement |
| `/?qa=victim` | Two Werewolves identified, three eligible victims |
| `/?qa=victory` | A finished game with a Werewolf victory |

Unknown, repeated or additional query parameters open ordinary play. Leave real player names and decisions out of URLs.

## Recovery and limits

- Recovery, recent setups and terminal screening records use separate local storage keys in this browser profile and origin. They do not sync with MAUI, another browser, another port or the Pi. Protect access to the phone. Site data includes private game information and is readable by someone with access to this profile.
- Reopening offers **Continuar sessão de jogo** for a saved game. Check the last confirmed point with the table. Names added before Role Lock-In and the roster carried over from a previous game may exist only in memory. Editing a staged setup can invalidate the saved version. Finish preparing the game before updating or opening a rehearsal. A tentative choice or an unfinished hold can also disappear.
- An initial save failure blocks start. A write failure after a confirmed response leaves its effect in memory. Retry saving before closing the app. A failed recent-setup write never rolls back the game.
- Browser eviction, clearing site data or removing the app and its data can destroy the only save. Use test sessions for preview builds. Check offline startup before relying on it. If offline assets are missing, reconnect and reopen the same URL. Avoid clearing storage to fix an update.
- A dedicated module Web Worker runs the existing Safety Screening capability with the full run count. Only simulation facts and compact results cross the worker boundary. Supported setups can take tens of seconds or more. Keep the app in the foreground. An obsolete request is canceled. A failure or a 120-second deadline returns unavailable evidence. A successful pass lasts only for this session. Only exact current Already-Decided or Degenerate records can be reused.
- Browser policy may require a gesture for audio. Missing clips leave the game playable. Hiding the page pauses audio and releases the screen wake lock. Returning can resume the active loop. Screen wake and vibration depend on permission, hardware and power policy.

## Publish from the repository root

Use the [repository SDK](../docs/agents/dotnet.md). A clean standalone publish needs no MAUI install on the phone or Pi. Keep partial trimming, the shared trimming descriptor and reflection-based JSON metadata for recovery.

```sh
dotnet --version
output="$(mktemp -d)"
dotnet publish Werewolves.Client.Web/Werewolves.Client.Web.csproj -c Release \
  -p:PreviewRevision="$(git rev-parse --short=12 HEAD)" -o "$output/app"
python3 -m http.server 8123 --bind 127.0.0.1 --directory "$output/app/wwwroot"
```

Open `http://127.0.0.1:8123/` on the same machine. Browsers allow a secure context on loopback. Serve only the published `wwwroot` directory. The development service worker intentionally does not cache a development build. Use a fresh output directory for each publish. Omit the revision property for an uncommitted build to display `local`.

Add `-p:PreviewChannel=feature` to publish the test identity. Builds are silent by default. To include [local recordings](../Werewolves.Client/docs/audio-recordings.md) add `-p:PreviewAudioDirectory="$PWD/Werewolves.Client/Resources/Raw/Audio"` to the publish command. Only `night.wav`, `wolf-howl.mp3` and `bear-growl.mp3` are eligible. Keep these private builds off shared artifact services. The unattended updater adds existing clips on the Pi.

## Check a published build

In a second terminal at the repository root, run the opt-in Playwright test against the loopback server. The first run may require installing Chromium.

```sh
dotnet build Werewolves.Client.BrowserQa.Tests
pwsh Werewolves.Client.BrowserQa.Tests/bin/Debug/net10.0/playwright.ps1 install chromium
WEREWOLVES_WEB_PREVIEW_URL=http://127.0.0.1:8123/ \
  dotnet test Werewolves.Client.BrowserQa.Tests --no-build --filter FullyQualifiedName~PublishedWebPreviewTests
```

To test an interrupted update, concurrent windows and offline recovery, publish twice with different revision labels. Set these paths to the two absolute published directories. The test serves them on its own temporary loopback port.

```sh
WEREWOLVES_WEB_PREVIEW_FIRST=/absolute/path/first/wwwroot \
WEREWOLVES_WEB_PREVIEW_SECOND=/absolute/path/second/wwwroot \
  dotnet test Werewolves.Client.BrowserQa.Tests --no-build --filter FullyQualifiedName~PublishedUpdateTests
```

On an Android device, check installation and the correct revision. Disconnect from the network and reopen from the launcher. Try a five-player game with one Werewolf, reorder the roster, cancel a hold by sliding off and confirm with a full hold. Reopen at victim selection, visit a rehearsal, then resume and confirm a legal victim. Check the next instruction, a recent setup and the unchanged seat order. Test mute, manual effects, screen wake and background/foreground transitions with the phone's actual settings. Reconnect and verify an update between games. Desktop emulation cannot establish physical audio, haptic feel, power behavior or the phone's network route.
