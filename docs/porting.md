# Porting the Mac app

[Servera for Mac](https://github.com/servera-build/ios) is the reference: where this page is silent, do what it does.
Paths like `Servera/…`, `Shared/…` and `Mac/…` are in that repository, `docs/…` in
[servera-build/servera](https://github.com/servera-build/servera) unless a link says otherwise. No Mac at hand? The
dashboard of any installation has the same pages, look and words, and
[this picture](https://github.com/servera-build/servera/blob/main/docs/images/map-dark.png) shows a project in it. The
App Store's pictures in the Mac app's repository are of an older design: do not build from them.

This page is about the app. Running Servera on the PC itself is a separate piece of work:
[This PC as a server](this-pc.md).

## What to build it with

**WinUI 3 with C#**: the [Windows App SDK](https://learn.microsoft.com/windows/apps/windows-app-sdk/) on .NET 10, for
x64 and ARM64, packaged as MSIX, for Windows 11 (`TargetPlatformMinVersion` 10.0.22000.0). The Mac app is a native one that wears the dashboard's look, and this one should be
too: text, screen readers, touch, scaling and the window's own controls come with it.

| For | Suggested |
|---|---|
| The title bar | The SDK's `TitleBar`, with the content extended into it. It holds our bar and nothing else (`Servera/Frame/Bar.cs`) |
| The project's map, charts, log lines | [Win2D](https://learn.microsoft.com/windows/apps/develop/win2d/). The map is here (`Servera/Map/`) and moves smoothly with 50 services |
| The terminal and the code editors | [xterm.js](https://github.com/xtermjs/xterm.js) and [CodeMirror](https://codemirror.net) in WebView2, as the dashboard uses them |
| The tray | `Shell_NotifyIcon`, or [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon). WinUI has none of its own |
| Device tokens | DPAPI for the current user, one entry for each installation |

**Do not put the dashboard in a web view.** A browser can already do that (**Install this site as an app**), and what
the app is for would be missing.

Other ways that were looked at:

- **Compose Multiplatform.** The [Android app](https://github.com/servera-build/android)'s `:core` is plain Kotlin, and a
  good part of its pages could be shared once they are split from Android. On Windows, though, screen readers need Java
  Access Bridge, which is off by default, and the title bar, notifications and the terminal need other libraries.
- **Avalonia.** The second choice, should the map not move well enough in WinUI.

Would you rather build it with something else, or do you already have something? Say so in an issue before you go on.

Whatever it is built with, keep the rules (requests, models, words, packing a folder) in a project of their own
without a window, such as `Servera.Core`, so that they can be tested. The Kotlin
[`:core`](https://github.com/servera-build/android/tree/main/core/src) is a readable example of what belongs there, and
its tests can be carried over.

The solution is `Servera.slnx` at the top of the repository, with the platforms `x64` and `ARM64` (`dotnet new sln` adds
neither) and three projects: `Servera` (the windows and the package), `Servera.Core` and `Servera.Core.Tests`. Beside them is
the helper of [This PC as a server](this-pc.md), `Servera.Host`, with its tests. CI builds that file for x64 with `dotnet build`
and `dotnet test`, without Visual Studio, and the app for ARM64 too. **Under another name it builds nothing, and is green all
the same.** Link the files of `shared/` into the projects rather than copying them.

The app is not a package yet: it runs from where it is built, with nothing to install but .NET 10.

```
dotnet build Servera.slnx -p:Platform=x64
Servera\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\Servera.exe -dark
```

## Signing in

One window with the address, email and password (`Mac/Entrance/MacSignIn.swift`). Everything is under `{url}/api/v1`:

1. `POST /auth/login` with `{"email", "password"}`. The answer is the person and a session cookie, or
   `{"challenge", "twoStep": true}`: then `POST /auth/login/two-step` with `{"challenge", "code"}`. A recovery code
   counts as well.
2. `POST /account/devices/pairing` with that session answers with a `link`:

   ```
   servera://pair?url=https%3A%2F%2Fservera.example.com&id=<installation id>&code=<code>
   ```

   Of this one take the `id` and the `code`. Its `url` is what the installation calls itself, which may lead nowhere from
   this PC: ask, and keep, the address the person typed.
3. `POST /devices/pair` with `{"code", "name", "model"}`: the PC's name, and what it is (`Windows PC`), as the dashboard
   lists it. The answer is `{"token", "deviceId", "installationId", "version"}`. Refuse it when `installationId` is not
   the `id` of the link.
4. `POST /auth/logout` ends the session. The password and the cookie are never stored.

The same link can come from the dashboard (**Settings → You → Connect iPhone or Mac → Copy Link**), for people who sign
in with a passkey or a provider. That one is followed to its `url`: show the address and ask before connecting. The code
works once, for two minutes.

**Sign Out** is `DELETE /account/devices/{deviceId}`, so keep the `deviceId`. A token that is only deleted on the PC still
works.

An app can be paired with several installations and switches between them. The **id** tells them apart, not the address,
which can change. A `401` means that the token was revoked or has expired: ask to sign in again. An address without a
scheme gets `https`; plain `http` only for `localhost`, `*.localhost`, `127.0.0.1` and `*.test`.

## The API

- Everything is under `/api/v1`, with `Authorization: Bearer <token>`. The token goes to the installation's own address
  and nowhere else, not to a picture or a link that an answer names. Each installation describes its own version in
  `/api/v1/openapi.json`; the newest is
  [docs/api/openapi.json](https://github.com/servera-build/servera/blob/main/docs/api/openapi.json).
- An error is `{"error": "…", "code": "…"}`, `code` only sometimes. Show `error` in its own words, with a
  capital first letter: it is written for the person. An answer without one, such as a proxy's 502, needs
  a sentence of yours (`APIError` in `Servera/API/APIClient.swift`).
- **Installations are older and newer than the app.** In answers, ignore fields you do not know and do
  without those that are missing. In requests it is the other way round: a field the installation does not
  know is refused with `422`, so send only what is needed.
- One press sends one request: a double click must not deploy twice (`Servera/API/OnePress.swift`).
- `403` with the code `confirm_identity`: the setting asks for the password first. Send
  `{"password", "code"}` to `POST /me/confirm`, `code` when the account has two-step sign-in, then ask
  again: it counts for ten minutes. A `409` means that the account has no password, and that this can only
  be done in the dashboard (`Servera/Pages/Settings/Proof.swift`,
  [ADR 0079](https://github.com/servera-build/servera/blob/main/docs/adr/0079-paired-apps-confirm-the-password.md)).
- A service's settings are stored whole. `GET /services/{id}/config` answers with the header
  `X-Servera-Settings`; send it back with the `PUT`. A `412` means that somebody else saved in between: read
  again and make the same change to that. Change the JSON as it came, never a model of your own: a field
  that is missing from the `PUT` is lost (`changeConfig` in `Servera/API/APIClient.swift`).

### What is not in the OpenAPI document

| Path | What it is |
|---|---|
| `GET /changes` | Server-sent events: what changed, as ids |
| `GET /deployments/{id}/logs` | Server-sent events: a deploy's lines and state |
| `GET /services/{id}/logs?environment=<id>&tail=200` | Server-sent events: a service's lines as they are written |
| `GET /services/{id}/exec?environment=<id>&mode=shell&tty=1&cols=<n>&rows=<n>` | A WebSocket: the terminal (`Servera/Pages/Service/TerminalConnection.swift`) |

**Changes.** Each `change` is `{"project", "kind", "action", "target"}`. `project` and `target` may be
missing: then it concerns the whole installation. Load what it touches again, and everything on screen after each
connection, since nothing that was missed is sent later. Keep a slow poll beside it, and the normal one where
there is no stream (`Servera/Model/LiveChanges.swift`). A comment comes every 15 seconds; two missed mean that
the connection is gone, which is also what waking from sleep looks like.

**A deploy.** `logs` is an array of `{"seq", "ts", "stream", "level", "line"}`, `deployment` the deployment as it is
now, and `end` says that it is over. Every connection starts from the first line: after a reconnect, skip the
`seq` you already have (`Servera/Pages/Service/DeploymentPage.swift`).

**A service's lines.** The app's log pages do without this stream: they page through `GET /projects/{id}/logs`, which has a
cursor and a search (`Servera/Pages/Logs/LogFeed.swift`). That is here, without a window: `Servera.Core/Log/LogSource.cs` asks,
`LogFeed.cs` keeps what was read, further back and as it is written, and `LogQuery.cs` knows the words of a search.

**A service's requests.** `GET /services/{id}/http-logs?environment=<id>&limit=<n>&since=<time>` has the newest first and only the last
few thousand, which is all the edges remember. New ones are asked for every three seconds, with a few seconds of what is known
(`RequestFeed.cs`). The edge gives a request no number: `EdgeRequest.cs` makes its key as the dashboard does, so that an address with
`target=http&request=<key>` opens the same one everywhere.

## The window

- **One bar over one page, no sidebar.** On the left the mark and the path (project / environment / service), in the
  middle the places of what is open, on the right Search, +, how everything is, and the person. The bar is the title
  bar: the window is dragged by it, and Windows keeps its three buttons at its right end. The Mac's numbers for the left
  end leave room for the Mac's buttons, so do not take those (`Servera/Frame/Bar.swift`, `WideFrame.swift`).
- **Sizes.** The bar is 56 high, as the dashboard's. Below 1100 it says less: an arrow for the names above the open one, a dot
  with a count for how everything is ([The bar](https://github.com/servera-build/ios/blob/main/docs/design.md#the-bar)).
- **It fits where Windows snaps it.** Half of a laptop's screen is 640 wide at 150% (1920 × 1080), and
  [Microsoft asks](https://learn.microsoft.com/windows/apps/desktop/modernize/ui/apply-snap-layout-menu) for a window that
  goes down to 500. So the smallest is 500 × 330. Below 900 the places leave the title bar and stand in a line of their own
  under it, in the middle; the path, Search, +, the state and the person stay. At 900 the six words of a function just fit
  beside its name, and it is the same for every page, so the bar keeps its height from one to the next: half of a 1920 screen
  has one line at 100% (960) and two at 125% (768). The environments are in the project's menu then, and the one that is not
  the usual one stands under its name. A page asks `BarRoom.Depth` where it begins, and has a measure of its own for what
  stands side by side in it, 700 (`PageRoom.Wide`). The phone's layout, with its pill at the foot, is not for a PC.
- **Coming closer.** A project's card grows into its map, a service's card into its page, and back. With animations
  turned off in Windows, pages only change over
  ([design.md](https://github.com/servera-build/ios/blob/main/docs/design.md)). Both are here
  (`Servera/Frame/Approach.cs`): a page with cards that others grow out of is an `ICards`. The map draws its cards, so over each
  lies a button that nobody sees (`Servera/Map/MapKeys.cs`), for the keys and for a screen reader: Tab as they are read, the
  arrows by where they stand, Enter opens.
- **A service's page** (`Servera/Pages/ServicePage.cs`) is made of parts, a `ServicePart` each, that ask for what they show.
  Overview, Deployments and Logs are here; the other words lead to an `EmptyPage` until their pages are.
- **A log** (`Servera/Log/LogView.cs`) is drawn with Win2D: only the lines in sight, so thousands of them scroll like ten. Where each
  one stands, what is marked and what is copied are rules without a window (`Servera.Core/Log/LogLayout.cs`). A page that shows one calls
  `Close` when it is left: the canvas and whoever listens to it hold each other, and would never be let go. A canvas never lets go of the
  panel it stood in either, so it stands there alone. The lines of a service and of a project are one page
  (`Servera/Pages/LogsPage.cs`), and what a service is asked another (`RequestsPage.cs`). What both have, the search, the open one at
  the side and what is said when there is nothing, is `LinesPage.cs`.
- **Several windows**, and any project or service in one of its own. Each comes back where it was. After the last one is
  closed the app stays in the tray.
- **Links.** Register `servera:`. The app runs once: a second start hands its link to the first. Every place has an address:

  ```
  servera://open?installation=<id>&project=<id>&environment=<id>&service=<id>&tab=deployments&deployment=<id>
  ```

  Everything after `installation` is optional. A place without a name here is `at=` with its path in the
  dashboard, such as `at=/settings/backups` (`Servera/Model/Destination.swift`).

**Keys.** Windows has no menu bar for them, so **Keyboard Shortcuts** in the person's menu lists them all:

| On the Mac | On Windows | Does |
|---|---|---|
| ⌘K | Ctrl+K | Search |
| ⌘N, ⇧⌘N | Ctrl+N, Ctrl+Shift+N | Add, New Project |
| ⌘1–9, or the digit alone | Ctrl+1–9, or the digit alone | The places in the bar |
| Esc, ⌘↑ | Esc, Alt+Up | One step back |
| ⌘[ and ⌘] | Alt+Left and Alt+Right, and the mouse's buttons | Back and forward |
| ⇧⌘R | F5, Ctrl+R | Refresh |
| ⌘R | Ctrl+Shift+R | Redeploy. Not Ctrl+R, which refreshes everywhere on Windows: a redeploy does not ask first |
| ⇧↩ | Shift+Enter | Deploy the changes |
| / | / | Search this page |
| ⌘ and the wheel, ⌘+, ⌘−, ⌘0 | Ctrl and the wheel, Ctrl++, Ctrl+−, Ctrl+0 | Zoom the map |
| ⌘, | Ctrl+, | Settings |

A key alone does nothing while someone types or a dialog is open. In the terminal, Ctrl+C belongs to the shell.

**What people are used to on Windows**, where it differs from the Mac. It decides over the Mac app:

| | On Windows |
|---|---|
| Right click | What has a menu opens it with a right click, with Shift+F10 and with the menu key, at the pointer or at what is chosen. Nothing is only there: the same is in the page |
| Dialogs | The button that does it stands on the left, Cancel at the right end ([Dialogs](https://learn.microsoft.com/windows/apps/design/controls/dialogs-and-flyouts/dialogs)): the Mac has them the other way round. Enter does it, Esc cancels. What deletes something does not answer to Enter |
| More keys | Ctrl+F searches this page too, beside `/`. Ctrl+W closes the window, F11 fills the screen |
| Back | No arrow of its own in the bar while there is room for the names: the mark and the path lead back, and Alt+Left and the mouse's button |
| Menus | They stay where they fit on the screen, and lie over the window's edge when they must |
| The window | Comes back with its place, size and whether it filled the screen, on a screen that is still there (`Servera/Frame/WindowKeeper.cs`) |
| Contrast themes | The one place where our colours give way: text, grounds, edges and the focus take the system's `SystemColor…`, and what is chosen is not told by a shade alone. To be done before the first release |
| Text size | The page grows with it; the bar, as high as it is, only up to 1.3 |

## Dropping a folder

A folder, a `.zip`, a `.tar.gz` or a page dropped on the window goes online: as a new project, onto the project's card
it is dropped on, or into the project that is open. The installation reads it and says what it becomes
([Drop a folder](https://github.com/servera-build/servera/blob/main/docs/guides/drop-a-folder.md)):

1. `GET /plans`: `405` means that the installation plans folders, `404` that it is older. Leave the drop out there; the
   Mac's own older planner (`Mac/Model/Drop/`) is not needed.
2. Pack a gzipped tar, without what `shared/leave.json`, `.gitignore` and `.serveraignore` leave out. Of a `.env` a copy goes
   along that has its names and not its values, so that the installation knows what the app needs. A `.zip` or `.tar.gz` is
   sent as it is.
3. `POST /plans?name=<folder>`, with the project and environment where there are, and the archive as the body.
4. Show what it becomes, and ask for the variables whose `from` is `person` and that are not `optional`. One with `own` has
   its value in the folder's own `.env`: take it from there. When the answer has `update`, the folder is a new version of
   something: ask only for what `update.ask` names.
5. `POST /plans/{id}/apply` with `projectId`, `environmentId`, `answers`, and in `without` what was left empty; `"update": true`
   for a new version. **Name the project again here: without `projectId` a new one is made.** Then open the new service's
   deployments. `Servera/Model/Folder/FolderAnswers.swift` has all of it.

> **What stays behind is a promise to the person.** Private keys, files with tokens and the values in a `.env` must not leave the
> PC; the values an app needs are sent only when the person presses Deploy. Pass every case in `shared/vectors.json` before the first folder is sent.

`Servera/Model/Folder/` does it in Swift,
[`FolderRules.kt`](https://github.com/servera-build/android/blob/main/core/src/main/kotlin/build/servera/core/folder/FolderRules.kt)
in Kotlin, and `Servera.Core/Folder/` here: `PackedFolder.Pack` makes the archive of step 2. On Windows: names in the tar
have forward slashes, and a link or junction that leads out of the folder stays behind. Git there usually takes upper and
lower case for the same, so a line of `.gitignore` keeps a file back in either; `!` takes back only what is written the same.

## The tray and notifications

- **The tray icon** is the mark, with a dot when something needs someone. A click opens a small panel: how each
  installation is, up to five things that need someone, what is deploying, then Open Servera, Settings and Quit
  (`Mac/Views/MacStatusMenu.swift`).
- **What feeds it:** `GET /projects` and `GET /needs` of each installation every 20 seconds, sooner when `/changes` says
  something (`Mac/Model/LiveNotifier.swift`).
- **Toasts** come from the same place: a deploy that is live, failed or held back, a service that is down, an agent's
  question. A click opens the place. This works while the app runs, and needs nothing from us.

> **Notifications while the app is closed** need the Windows push service in our
> [relay](https://github.com/servera-build/push), which speaks only to Apple today. That is the project's part. Leave the
> switch for it out; nothing else depends on it.

## How it looks and what it says

- [experience.md](https://github.com/servera-build/servera/blob/main/docs/design/experience.md) says what each
  screen is for and which words it uses.
  [design.md](https://github.com/servera-build/ios/blob/main/docs/design.md) says how the apps are built from it.
- The app wears the dashboard's look, not Fluent's: its colours, shapes and layouts, in light and dark, from
  `shared/design-tokens.json`. What belongs to the system stays Windows': the window's buttons and snapping, file
  dialogs, text size, high contrast, how text is selected and pasted.
- A colour can depend on what it lies on. `onPane` is for a pane, the grey box; `onOver` for everything that floats: dialogs,
  menus of our own, notes, the tray's panel; `onOverPane` for a pane inside one of those.
- The typeface is Inter, shipped with the app (`Servera/Look/Text.cs`), and Consolas for code, as on the dashboard. Sizes are
  in the tokens; how much closer large text stands is in `Servera/Design/Type.swift`.
- Words for states, and how times, sizes and counts are written, come from `shared/words.json`. It carries
  cases to test yours against, as the other apps do.
- Icons are [Lucide](https://lucide.dev). The logos of databases, Docker and nginx come with the app, from the dashboard's
  [`web/src/assets/logos`](https://github.com/servera-build/servera/tree/main/web/src/assets/logos) with their licences;
  `web/src/components/ServiceIcon.tsx` says which service has which. A template's mark comes from the installation,
  `GET /api/v1/stacks/<key>/icon.svg`. The demo has none of those: show the plain icon there.
- Less is better: a screen that explains itself needs no sentence about it.
- The moving ink of the first screen and of a dropped folder is drawn by Metal shaders. A still picture and a plain
  highlight are fine to begin with.

## Without a server

**Try the Demo** opens a sample installation that is answered from `shared/demo.json`. Do it in the layer that sends requests,
and every page can be built and tested with nothing installed
([demo.md](https://github.com/servera-build/ios/blob/main/docs/demo.md)). `Servera/Model/Demo.swift` and Android's
[`Demo.kt`](https://github.com/servera-build/android/blob/main/core/src/main/kotlin/build/servera/core/Demo.kt) are short, so
carry one over whole. What is easy to miss:

- A key is the method, the path and the sorted query (`GET /api/v1/projects?`, with the `?` even when nothing follows). Compare
  without regard to capitals: many ids in the keys have them, those in the answers do not.
- A query that is not there gets the closest answer of its path.
- An answer with `stream` stays open after its last line. If it ends, the app connects again and again.
- Every time moves forward by as long as `recordedAt` is ago.

What would change something is refused, so signing in, deploys and drops need
[an installation](https://github.com/servera-build/servera/blob/main/docs/guides/installation.md): a small server, or a
virtual machine.

A debug build should take arguments that open any place (`-demo`, `-at "/projects/storefront?service=api&tab=logs"`,
`-dark`), as the other apps do. They make pictures for a pull request quick. Here already: `-at` with any place of the demo,
`-dark` and `-light`, and for the map `-services 50`, `-scaling 1.5` and `-measure <file>`, which moves and zooms it for
half a minute and writes down how long the frames took. Measure a release build: `-c Release -p:Measure=true`.

## Where things are

| In servera-build/ios | Holds |
|---|---|
| `Servera/API/` | Requests, streams, the answers it reads |
| `Servera/Model/` | Installations, pairing, live changes, links, the demo |
| `Servera/Frame/` | The bar, the way from one place to the next, its wide form |
| `Servera/Pages/` | The pages, a folder for each place |
| `Servera/Design/`, `Shared/` | The parts every page is made of; colours, words, numbers |
| `Mac/` | Windows, keys, the menu bar's item, the drop, the first screen, updates |
| `Host/`, `HostShared/`, `Mac/Model/MacHome.swift` | The Mac as a server: not for the app, see [This PC as a server](this-pc.md) |

## In which order

1. **The frame, on the demo:** a window with the bar, the projects, a project's map, the pages of a service, light and
   dark. By one person, in parts: the map, the bar, the projects, a service's overview, its
   deployments and the logs are here, the other pages follow.
2. **A real installation:** signing in, several installations, live changes, redeploy and rollback, logs, variables,
   settings with their changes.
3. **What a PC adds:** the tray and its toasts, `servera:` links, several windows, dropping a folder.
4. **The rest:** databases, the terminal, servers, all of Settings, adding every kind of service.

`ServeraMacUITests/FrameUITests.swift` walks through every place of the Mac app: a good list to check a version against.

## What is ours to do

The signing certificate, the Store page, the update feed, notifications while the app is closed, and the dashboard's words
that name only an iPhone and a Mac. A pull request needs none of them. The app's id is `build.servera.windows`.
