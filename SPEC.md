# WinSqueeze: Specification

## Overview

WinSqueeze is a standalone Windows app that browses, controls and plays music from any Lyrion Music Server without touching the server. You launch it, browse your library, and it plays bit-perfect through your chosen output. You never open the server's web UI.

**A synchronising client, which is what makes it different.** WinSqueeze keeps a complete local mirror of the server's library (tracks, tags, contributors, folders, cover art) and keeps it in sync automatically. Every Lyrion controller we know of asks the server live for each screen. WinSqueeze browses and searches its own synced copy, so it is instant over any connection, and it can offer views the server doesn't, such as folder-grouped search. The server stays the single source of truth; WinSqueeze only ever follows it.

**USP: fully autonomous of the server.** No server plugins, no skin switching, no server settings changed. WinSqueeze only reads the library through Lyrion's standard JSON-RPC API and controls playback like any other Squeezebox player.

**Who it's for:**

- **Audiophile listeners**, especially of jazz and classical, who want bit-perfect playback and browsing that goes beyond artist and album, such as by composer and by performer, conductor or ensemble.
- **Careful archivists** who have built their collection over many years so that each folder on disk is one CD, LP or album. WinSqueeze treats that folder structure as a first-class view of the library.

**Signature feature: search by tag, grouped by folder.** Search and browse use the ID3/Vorbis tags (composer, performer, genre, artist), but the results are grouped by music folder, so each hit shows up as the physical CD or LP it belongs to. We haven't found another Lyrion controller that does this.

Why it exists:

- Material Skin and the default web UI are cluttered, make browsing the catalogue hard, and hide transport controls at narrow widths.
- Running Squeezelite on Windows means a hidden console window, a hand-made Startup shortcut and Task Manager to stop it.
- Browser playback goes through the Windows mixer and Lyrion's browser stream is MP3, so neither is bit-perfect.
- Browsing over a VPN or slow link is sluggish when every click hits the server.
- Building a playlist while browsing is awkward in every existing controller.

## Goals

1. **Server untouched.** Read-only use of the library API. Never write server settings or plugin state. The only commands sent are normal player control (play, pause, queue, volume, shuffle, power, sleep), the player's own crossfade and ReplayGain prefs when the user changes them in Settings › Playback, favourites or saved playlists the user explicitly asks for, and library scans the user starts in Settings › Server › Library.
2. **Self-contained playback.** Squeezelite is bundled and run hidden. Quitting the app stops it cleanly. No console windows, shortcuts or Task Manager.
3. **Local-first.** A full local index of the library and cached cover art. Browsing and search are served from the cache and feel instant.
4. **Slow-link friendly.** Works well over VPN or poor Wi-Fi. Only playback, control and cache deltas cross the network.
5. **Sensible cache refresh.** Detect server rescans and fetch only what changed. Manual Refresh available.
6. **Scale.** Fast from a few hundred albums to 200,000+ tracks. Must work well for other people's libraries, not just the author's (~900 albums, ~9,600 tracks).
7. **Fidelity first.** Lossless end to end, bit-perfect where the device allows, native sample rates, signal path shown on screen.
8. **Native output selection.** Pick the audio output inside the app, remembered by name, hot-plug aware.

## Architecture

One Windows app with three parts: a C# shell, a web front end hosted in WebView2, and a bundled Squeezelite. The server is only ever a data source and a playback service.

```
+---------------- WinSqueeze (your PC) -----------------+
|                                                        |
|  Web UI (WebView2) <--bridge--> C# shell --------------+--- JSON-RPC: library + control ---> Lyrion server
|                                   |     \              |                                     (unchanged)
|                                   |      \ start/stop  |                                          ^
|                     Local cache (SQLite   Squeezelite  +------ lossless audio stream ------------+
|                     index + cover art)    (hidden)     |
+-------------------------------------------|------------+
                                            | WASAPI exclusive
                                            v
                                        USB DAC
```

- **C# shell (.NET 8, WPF):** owns the window, tray, settings, server discovery, the Squeezelite process, and all HTTP calls to Lyrion. The UI never calls the server directly, which avoids CORS and keeps credentials out of the web layer.
- **Web UI:** HTML/CSS/TypeScript in WebView2, served from app resources. Talks to the shell over the WebView2 message bridge. Queries the local index through the shell for all browsing and search.
- **Squeezelite:** pinned FFmpeg build, launched hidden with `-s <server> -n <player name> -o "<device name> [<host API>]" -a 200:0` (shared; `-a 200:1` when exclusive mode is on; 40 ms latency caused stream restarts on the DragonFly), restarted on device or server change, stopped on quit. Registers with Lyrion as a normal player.
- **Live state:** current track, queue and transport state come from Lyrion via JSON-RPC polling (about 1 s while visible, slower when hidden) or the CometD subscription if reliable.

## Library model and cache

The app builds and keeps its own SQLite index of the whole library, one database per server profile, in `%LOCALAPPDATA%\WinSqueeze`. All browsing, grouping and search run against it.

**What is fetched (paged, e.g. 2,000 tracks per request):**

- Per track: id, title, track/disc number, duration, URL (gives the folder path), album id, contributors with roles, genres, year, content type, sample rate, bit depth, bitrate.
- Contributors with every role Lyrion knows: artist, album artist, track artist, composer, conductor, band/orchestra.
- Albums, genres, favourites, playlists, cover art (thumbnails on demand, then cached on disk).

**Album source is a switch (key design point).** Two modes, chosen in settings, switchable at any time without re-downloading:

- **Tag albums:** Lyrion's own albums, built from tags.
- **Folder albums:** one folder = one album/CD, built locally by grouping tracks on their parent folder from the track URL. Multi-disc folders (`CD1`, `CD2`) are grouped under the parent folder.

**Contributor grouping is a switch.** For an artist, "contributing" albums can be matched by:

- **Any credit:** the name appears in a multi-name album artist (e.g. "Keith Jarrett, Gary Peacock") or as a track artist, composer, conductor or band.
- **Album artist text only:** the name appears within the album artist field.

Name matching splits on common separators (`,` `;` `&` `/` `feat.` `with` `and`) and is case- and accent-insensitive. The separator list is configurable. Artist and album artist names never split on commas or get turned round: a name with a comma stays whole ("Earth, Wind & Fire"). For composers and conductors, a name written "Surname, Forename" (one word before the comma, up to three after: "Kapustin, Nikolai", "Tchaikovsky, P.I.", "Bach, Johann Sebastian") is one person, not two, and is matched as "Nikolai Kapustin" (a Settings › Library tickbox, on by default). Settings › Library chooses how composers and conductors are shown and sorted: "Surname, Forename" (default; the last word is taken as the surname) or "Forename Surname". Artists, bands and soloists sort the way Lyrion lists them (a Settings › Library tickbox, on by default): its sort name, from ARTISTSORT tags ("Bowie, David") or the name without a leading "The". Lyrion returns no sort name, so the index keeps each artist's first letter (`textkey`) and place in Lyrion's artists list; a name Lyrion doesn't list on its own (part of a split credit) goes under its own letter after its nearest listed neighbour. Composers and conductors keep the name order above.

**Refresh:**

- On launch and every few minutes, poll `serverstatus` for last-scan time and library totals. If unchanged, do nothing.
- If changed, fetch a delta (tracks added or modified since the last sync) and remove tracks that no longer exist. Fall back to a full background rebuild if the delta can't be trusted. Browsing keeps working from the old cache meanwhile.
- Manual "Refresh library" and "Rebuild cache" in settings.
- Never sync while the server is scanning (`serverstatus` `rescan` 1): its library is partial until the scan ends.
- The first build shows a progress bar; the app is usable as soon as the first pages land.

## Browsing

Sidebar sections, in this order: Favourites, Radio, Apps, Artists, Genres, Composers, Performers, Folders, Queue.

Back and Forward (buttons, Alt+Left/Right, mouse side buttons, Esc for Back) work like a browser: each view keeps its scroll position and any search typed on it (the text, This list or Everything, and how far down the results were), so going back returns to exactly where it was, search results included. A newly opened view starts at the top with no search, and clicking a sidebar section starts that section afresh from the top; Back then returns to the section you left, at the same level, search and scroll. The cover art on the transport bar flips between Now playing and the view you were on: flipping back returns to the same drill-down level, search and scroll position, every time.

| Section | List shows | Click opens |
| --- | --- | --- |
| Favourites | Lyrion favourites: streams (Radio 3, Radio 4), random mixes (e.g. jazz), albums, artists, playlists | Plays it, or opens it if it's a container |
| Radio | The server's radio plugins (`radios`), as an icon grid | That plugin's menu |
| Apps | The server's apps and streaming services (`apps`: Qobuz, TIDAL, Spotty, BBC Sounds, podcasts…), as an icon grid | That app's menu |
| Artists | One merged list of every artist and album artist (no separate "album artist" concept) | That artist's albums: their own first, then a separate "Also appears on" group of contributing albums |
| Album artists | Off by default (Customise sidebar adds it). Only names on an album artist tag, so artists who just appear on compilations stay out (as Lyrion's own Album Artists menu) | That artist's page, as Artists |
| Genres | All genres | Albums in that genre, grouped under album artist headings, with contributing albums folded under the main artist as above |
| Composers | Everyone credited as composer | Albums (CDs) containing at least one work by them, not a list of works |
| Performers | Merged conductors, bands/orchestras/ensembles and soloists, with a role filter chip | Albums they appear on |
| Folders | The music folder tree as stored on disk. A server with several music folders (e.g. on two drives) shows each under one "Music" root. If the server gives no file paths at all, browsing uses tag albums instead so no list is empty. Its own sidebar entry, shown to everyone whatever counts as an album; the Albums entry beside it lists every album (each folder, or Lyrion's albums, as Settings > Library & cache > What counts as an album says) with the usual Sort plus Random and Shuffle again | Subfolders; a folder of tracks opens as an album, and so do CD1/Disc 2 subfolders (as the whole album they belong to). A breadcrumb above the folder (Folders › … › this folder) goes back up |
| Compilations | Off by default (Customise sidebar adds it). Albums Lyrion marks as compilations, plus any album whose album artist is Various Artists (in Folder albums mode, a folder counts when most of its tracks are on a compilation) | The album |
| New music | Off by default (Customise sidebar adds it). The newest albums (as many as the server's New Music Limit, Server Settings > Behavior, 100 if it can't be read) in the server's own New Music order (Lyrion's albums sort:new: an album counts from when its first track was first seen, kept when files change; offline, the index's added time), grouped by month added, newest first; no Sort menu. A chip at the top switches to **Updated** (the newest, same limit, by their newest file change, as Lyrion's Recently Updated, grouped by that month); the choice is remembered | The album |
| Queue | Current player's queue | — |

**Search-as-you-type:**

- Starts after the second character, debounced about 150 ms, served entirely from the local index.
- Scope toggle next to the box: **This list** (default; filters the current view) or **Everything** (results grouped as Artists, Composers, Performers, Albums, Tracks).
- In Folder albums mode, album and track hits are grouped by music folder (the signature feature).
- Accent- and case-insensitive, matching from the start of any word ("jarr" finds Keith Jarrett).
- Typing in an artist search immediately shows that artist's albums underneath the best match.

**Album lists (second-level browsing):** a toolbar at the top right of every album view with three glass dropdowns, each remembered per area:

- **Sort:** album artist (then year), title, year, recently added.
- **Group:** none, album artist, year, decade, date added (month), format, first letter. Defaults: Genres and Composers and Performers by album artist; Artists and Albums ungrouped (an artist keeps "Albums" and "Also appears on", grouped inside each).
- **View:** Large covers (default), Compact (small covers), List.

Settings › Browsing chooses which groupings the Group menu offers and each area's starting grouping.

**Page header:** every browse page (top level, second level and custom views) has a pinned title bar: a big title with its count on the left, and the page's controls and view switcher on the right. It stays in place while the page scrolls.

**List, Cards or Tiles:** Artists, Genres, Composers, Performers and every custom view step switch between List, Cards and Tiles in the header (remembered per list). A card is a taller glass row with one cover (or the first letter) on the left, the name and its count in bold. A tile is a square mosaic of up to four covers from inside it (newest first: one fills the square, two split it, three are one large and two small), with the name and its count in bold.

**Playlists as tiles:** the Playlists page has the same switcher (Tiles to start with) and a Sort of Name, Newest, Longest and Most tracks, both remembered. Every view shows the playlist's covers as a collage (six albums or more: one large and five round it; the albums with the most tracks first), its tracks, number of genres and play time, and how long ago it was made. The play time is drawn too, as blocks of one hour each, as many on every playlist as the longest needs (3 to 12), so they compare at a glance; tiles and cards add whose music it is. Lyrion lists playlists by name alone, so each one's tracks are read once and the result is kept on this PC (`ui/src/lib/playlistFacts.svelte.ts`); each round after that asks only for its track count, and reads the tracks again when that changed or after 30 minutes. Lyrion gives dates only written out in words, in its own language and date style: `ui/src/lib/playlistDates.ts` reads them back (check: `node --experimental-strip-types tools/playlist-dates.mjs`), and a date it can't read isn't shown. It has no reliable date for the last change, so none is shown.

**Playlists the server loses:** Lyrion keeps each saved playlist as a file in its Playlists folder, and at its next scan forgets any without one (it can't write there, or the folder was moved or is away). The server isn't changed for that. A copy of every playlist's track addresses stays on this PC (`ui/src/lib/playlistCopies.svelte.ts`, IndexedDB), taken shortly after the start, after every change made here and every 30 minutes. When some are gone since a scan, the Playlists page says which, with Put back (made again with the same tracks in the same order) and a cross to let them go (with Undo). A playlist deleted here isn't called lost, nor one known to have had a file, nor one missing while others without a file came through the same scan. A server with no Playlists folder at all can't save playlists, and Save says so.

## Custom views

The built-in lists browse the whole library one way: pick a composer, see their albums. A custom view first narrows the library to genres you choose, then steps through the order you choose (for example Genre, then Composer, then albums). A Classical view therefore lists only classical composers, without the pop songwriters credited on other albums, and answers questions the built-in lists can't, such as which composers you have in Choral or which genres you have of Bach. (The successor to Custom Browse and Multi Library menus from the old Logitech Media Server, built into WinSqueeze so it needs no server plugin or setup.)

- **A view** has a name, an on/off switch, an optional sidebar menu (shown as "Sidebar menu"; stored as Group), a genre list (empty = whole library) and up to four steps, each one of Genre, Composer, Artist (album, track or guest artist) or Performer (conductors, bands and orchestras). After the last step it shows albums, with the usual Sort, Group and View toolbar.
- **Scope:** a track belongs to a view when it has one of the view's genres and matches every step chosen so far. Genre steps list only the view's own genres. Counts are albums and tracks within the scope. Selecting rows and playing them plays only the tracks in scope.
- **Sidebar:** switched-on views appear in the sidebar. Views with the same sidebar menu sit in one entry of that name, which opens a page of views shown as List, Cards or Tiles (the header switcher, remembered). Press and hold a card or tile and drag it to reorder; the order is saved (the Custom views page has the same order, with drag and arrows). Each card has a mosaic of covers from inside it, its full name and steps, its album count, and its first step's biggest rows as chips with album counts that jump straight in; a view with no group gets its own entry. They can be moved and hidden like any section.
- **Editing:** a Custom views page in the main window (from Customise sidebar, from a group's page, or Settings › Browsing, which also carries the explainer above). Changes save at once, in the settings file, so settings export and import carry them. Sidebar menu names that other views use show beside a view's Sidebar menu field; one click fills it in.
- **Demos**, switched off out of the box, all in group "Classical" and limited to Baroque, Chamber Music, Choral, Classical, Minimalist, Opera, Orchestral, Piano Music, String Music and Symphony: Composers (composer, then albums), Composers by genre, Genres by composer, Composers by artist.

## Album view, queue and favourites

**Album view (CD view):** opening an album shows large cover art, album artist, year, format summary (e.g. FLAC 24/96), then the track list grouped by disc. In folder mode, a CD holding works by several composers shows each track's composer in a quiet line under the title.

- Buttons: **Play** (replaces the queue), **Play next**, **Add to queue**, **Favourite** (star).
- Track row: click plays from that track onward; right-click or ⋯ menu has Play next, Add to queue, Go to artist, Go to composer, Open folder.

**Queue:** full view in the sidebar section and inside the expanded now-playing view. Drag to reorder, remove, clear, save as Lyrion playlist. Shows total remaining time. Clear can be undone (same tracks, track and position).

**When the queue ends** (Up next header, remembered): Stop, Repeat all (Lyrion's repeat-all on the player), or Keep playing. Keep playing adds a whole album or about ten tracks just before the last track ends (under 20 s left), looking at the same album artist, then the playing track's genres, then anything; it skips anything queued or added by Keep playing in the last 3 days, and each top-up can be undone. Radio and remote streams are left alone.

**Play order** (same Up next menu, above "When the queue ends"): In order, Shuffle tracks or Shuffle albums (Lyrion's `playlist shuffle`). No extra control: the menu's button shows a small ⤮ only while shuffle is on. Hidden offline.

**Long tracks** (20 min and up) remember where you left them partway (more than a minute in and a minute from the end); playing one again carries on from there, with Undo to start from the beginning. Kept per device for the last 50 such tracks.

**Favourites:** star any album, artist, folder, playlist or stream from anywhere; unstar the same way. Changes go to Lyrion's own favourites, so they stay in sync with other controllers. Only on user action.

**Radio and apps:** no plugin gets its own code. Every radio and app plugin serves Lyrion's shared menu format (`<cmd> items`, the same one Favourites uses), so one browser covers them all: folders open, streams and episodes play (Play now / next / add to end via `<cmd> playlist`), search entries ask for words, and anything with an address can be added to favourites. Any app page can be pinned to the sidebar, so a much-used app gets its own entry without crowding the sidebar for people with many plugins. Radio and streams show their own artwork (`artwork_url`) wherever playback was started. **Extras:** plugins that bring their own web pages instead (Dynamic Playlists, Virtual Library Creator, Info Browser…, Lyrion's "Extras" menu) show as a second row of tiles on the Apps page, read from the Extras section of Lyrion's Default web home page, joined with Material Skin's own list (`material-skin extras`) when that is installed, which adds the links plugins register for iPeng only, e.g. SugarCube and RandomFlow; each opens its page in a window of its own. No sidebar entry.

**Players:** a player switcher in the transport bar. Defaults to this PC's bundled Squeezelite; any other player on the server (other Squeezeboxes in the house) can be picked and controlled the same way.

- **Power:** each connected player in the switcher has an on/off button (Lyrion's `power`); a player in standby reads "off".
- **Multi-room (sync groups):** each other player in the switcher has a link button that joins it to the selected player's group (Lyrion's `sync`) or takes it out. Grouped players sit indented under the selected one, each with its own thin volume slider; the main volume stays the selected player's. The switcher button reads "Living room + 2" while grouped; a player in another group shows "with …". Nothing else in the main window changes. Hidden offline.
- **Sleep timer:** in the switcher menu (15, 30, 45, 60, 90 min, End of track, Off) and the tray menu, for the selected player (Lyrion's `sleep`). While it runs, a small moon shows on the switcher button. Power and sleep are hidden offline.

## Playlist builder

Building a playlist works like opening a case: start it, browse anywhere while it stays open, add things as you go, then close it off. Lyrion and its existing controllers have no comfortable way to do this.

1. **Start:** "New playlist" from the sidebar, the tray menu, or Ctrl+N. Give it a name, or keep the default "Untitled playlist". It can also start from the current queue, or by reopening an existing playlist.
2. **Stays open while you browse:** the playlist docks as a slim panel on the right in Desktop mode, or as a bottom sheet above the transport bar in Vertical mode. It shows the name, track count and running total time. It can be collapsed to a small chip without closing it.
3. **Add from anywhere:** while a playlist is open, every album, track, folder, artist, composer and search result shows a "+ Add to <name>" button next to Play, which changes to "✓ Added" once added. You can also drag items onto the panel. Adding an album or folder adds all its tracks in order. Duplicates are flagged, not blocked. Each add shows a short toast with Undo.
4. **Edit the running total:** expand the panel to reorder by dragging, remove tracks, or undo the last add. Click a track to preview it without losing your place.
5. **Close it off:** "Save & close" saves it as a Lyrion playlist, so other controllers can use it too, with a "Save as favourite" tick box that is on by default. "Discard" throws it away.
6. **Never lost:** an open playlist is autosaved locally as a draft and survives a restart or crash. Only one playlist is open at a time.
7. **Saving is the user's choice:** saving a playlist, like favouriting something, is a deliberate write to the server. Nothing is written until the user saves.

## Transport and now playing

**Bottom bar, always visible in every window mode:** cover art, title, artist, previous / play-pause / next, seek bar with times, volume, player switcher, output device indicator, level meters and the signal readout.

- The bar never drops transport controls at narrow widths. Lower-priority items collapse first, in this order: format readout, player switcher, seek times, volume slider (becomes an icon popover).
- **Click the volume, then scroll:** a click on the volume slider (or its icon, when narrow) selects it: a ring and the number show. The wheel over the transport bar then moves the volume, 2 a notch, until a click elsewhere or Esc. It never moves the position, and lists elsewhere scroll as usual. The grouped players' sliders in the switcher do the same, with the mouse over the slider.
- **Press and hold for fine control:** the seek bar and the volume slider look and click as plain bars, but holding either still for 0.45 s opens a big display over the whole WinSqueeze window (not the screen), in every window size: the value in large figures over the track's waveform (or the volume scale), sliding under a fixed mark. The mouse pointer is hidden meanwhile and the mark stands in for it. Near where it was held the band moves with the mouse (10 px a second, 18 px a volume step) and faster towards the window's edges, so both ends stay in reach. While a track plays, dragging the seek band scrubs: the music hops to the spot under the mark every 0.45 s (0.7 s on another player), so you hear where you are; a paused track stays silent, and the last 5 s aren't scrubbed so the next track doesn't start. Letting go seeks; volume changes as it moves; Esc puts it back. No setting. The waveform comes from the downloaded copy, or the file fetched from Lyrion, decoded by Windows and kept in `<data>\waveforms`; it's asked for only when the mouse rests on the seek bar of a playing track or holds it, never in the background (#383). Until it's there, for streams and for formats Windows can't decode, the band is a flat row of low bars.
- **Knocks in a haptic mouse:** a mouse that supports Windows 11's haptics (such as the MX Master 4) gives one small knock per step while a control is held: each volume step and each second in fine control, each half dB and each fader crossed in the equaliser. Steps closer than 40 ms apart are left out, so a fast drag doesn't buzz. No setting of our own: Windows' Mouse settings hold the switch (Haptic signals) and the strength, and without such a mouse or on older Windows nothing happens. `logs\haptics.log` says whether a mouse was linked.
- Clicking the art or title opens the **expanded now-playing view**: large art over a blurred-art backdrop, full metadata (composer, performers, album in italics with its year in brackets from the tags, programme-notes style), signal path readout, large meters, and the queue alongside.
- **Meters** are driven by the real playback level of the bundled Squeezelite (see Risks). No player shares its levels with Lyrion, so while another player is picked (and not synced with this PC) every meter view shows the real path instead: This PC, a control blip to Lyrion and back on each status check, then music dots from Lyrion to that player while it plays, all in the accent colour and slow, under "Playing on …" (or "Paused on …", "Nothing playing on …", "… is switched off"; switched off also stops the control blips). In hi-fi mode the meter window becomes a second dot-matrix tube matching the VFD (same teal, glass and bezel, unlit dots ghosting) with the same picture drawn dot by dot. The Transporter keeps its resting VU and its top line takes turns with "PLAYING ON …". With this PC's player switched off, the meters dim as if switched off. Several styles, cycled by clicking the meters (Settings › Meters lists them all: tick the ones a click moves through and drag them into order; beige VU, green fluorescent and spectrum are ticked to start; with just one ticked, a click taps the meter so the needles jump and wobble): analogue **VU needles**, **OLED VU** (needle meters drawn as a glowing display) or a **spectrum analyser** (segmented cyan columns in a recessed glass window, matching the EQ; segments brighten up the scale, and a floating peak segment holds about 0.8 s over each column before drifting down). All spectrum displays (the small one by the volume, Now playing's and the EQ window's) use the same 10-octave analysis and scale. By default the meters show the sound after the EQ but before WinSqueeze's volume, and 0 VU follows each track's average loudness. **Settings › Meters** can switch each of those (follow EQ, follow volume, automatic 0 VU), and tunes the fixed 0 VU reference (−18 dBFS), VU ballistics and spectrum fall. Our Squeezelite exports two rings (before and after the EQ, both before the volume) plus the volume gain.
- **Signal readout:** format, sample rate, bit depth, and a "bit-perfect" badge when the whole chain is untouched.

### Now playing views

The queue panel in Now playing has tabs along its top: **Up next** (the queue) on its own, then a group about the playing track, led by a small copy of its cover: **Artist** (biography and photo), **Album** (review and background) and **Lyrics**. The group follows the track; Up next stays as it was. Lyrics are looked up as each track starts, so the Lyrics tab greys out when there are none. Unticking all three tabs in Settings gives the plain Up next panel. The chosen tab is remembered. The mini player has no tabs.

Each tab tries its ticked sources in order and shows the first that has something, with the source named underneath (and a link where there is one):

| Tab | Sources (default order) |
|---|---|
| Artist | Server plugin (Lyrion's Music & Artist Information: `musicartistinfo biography` and `artistphoto`), Wikipedia (the artist found on MusicBrainz, its Wikidata link naming the English Wikipedia page, whose introduction is shown), Last.fm (only with the user's own API key; off until one is entered) |
| Album | Server plugin (`musicartistinfo albumreview`; skipped when it returns the artist's own page, as it can for self-titled albums), Wikipedia (the release group found on MusicBrainz, then as for Artist), Last.fm |
| Lyrics | The file's own tags (Lyrion's lyrics tag), server plugin (`musicartistinfo lyrics`), LRCLIB |

Radio and other streams skip the server plugin and go straight to the online sources: the plugin looks in the music folder for pictures and lyric files, which would wake a sleeping music drive. For the same reason the plugin is asked only on demand, as Lyrion's own web pages do: for the Artist, Album or Lyrics tab being looked at, or the Lyrics window, and only once something has played since the app opened. Lookups made early (as a track starts, for the tabs not showing, and for the transport bar's Lyrics button) use the online sources, plus the file's own lyrics tag, which Lyrion answers from its database (songinfo tag `w`) without touching the music folder; opening a tab asks again in full. Streams count as streams when Lyrion flags them remote, their track id is negative, or their URL isn't a file.

The Artist tab is the bio (its opening, then Show more; the opening never ends on a heading), with a **View artist timeline** button above it, badged with a small drawn timeline, when there is one; the Timeline has "← Artist bio" to go back, and a new artist opens on the bio. Timeline albums that are in the library open from it: they are found by any name the library knows them by, the folder's (when folders are the albums) or the tags' album title, ignoring accents, punctuation, a leading "The", edition notes, disc numbers and an "Artist - " in front of a folder's name. A tag album opens as the folder it fills at least half of, otherwise as itself. The Album tab works the same way: the album text, with a **View album credits** button above it (badged with a small drawing of the credits list) when there are credits; Credits has "← Album" to go back, and a new album opens on its text. Above the album text, **From your music files** lists what the album's own tags say (from the library index, local tracks only): album artist, other track artists, composers, conductor, orchestra, genre, year (a range if tracks differ; Lyrion keeps only the year), tracks, length and discs, and format per kind of file (lossless as bit depth and sample rate, lossy as bitrate with its CBR/VBR mode, a range when VBR tracks differ, with track counts when the album mixes formats). The online text follows under **From** its source, with Read more. As each track starts, every ticked tab's lookups (and Timeline and Credits) are asked for straight away, so they're ready before a tab is opened; the shell keeps the answers for the session.

**Lyrics view.** Lyrics follow the song wherever the source has timed (synced, LRC) lyrics: LRCLIB's synced lyrics (a timed hit of the right length is preferred to an untimed exact match), or timestamps in the file's tags or from the plugin. The sung line is lit (brighter and a little heavier), lines already sung stay a shade brighter than those to come, and the list keeps the sung line about a third of the way down; scrolling by hand pauses that for a few seconds. Clicking a line plays from it. Untimed lyrics show as verses with nothing lit. Lyrics are set like a book: Newsreader (bundled, OFL), a book face with optical sizes, rather than the UI font, with curly quotes and apostrophes (’cause, ’79 and rock ’n’ roll elide), dashes, ellipses and old-style numbers; the title is an italic heading about 1.5× the lines and the artist is in small capitals; a line too long for the column carries on indented, as poetry is set. The Lyrics tab has a **full screen** button (kept in view as the lyrics scroll) that opens the lyrics alone on the main window's screen, over the playing cover blurred: the track's small cover, title (italic) and artist at the top, the lyrics in big type below. Esc (or the button) closes it. In the mini player a lyrics button (shown only when the playing track has lyrics) opens the same view in a window of its own, which remembers its size and place and can itself go full screen (F11, the button or a double-click; Esc returns to the window). Space plays and pauses; the controls and, in full screen, the pointer fade while reading. It is never called karaoke.

**Credits** (Settings › Now playing views can turn it off) lists everyone on the album from MusicBrainz relationships: the release's own (producer, engineers, mastering, artwork, photography, liner notes), each recording's (instruments, vocals, mixing, recording) and each song's writers (composer, lyricist, arranger). MusicBrainz often credits only one of an album's pressings, so the three earliest official releases are read and the best-credited one is used; the source line names it. People are grouped as Performers, Writers, Production and Artwork and notes, one row each: name, roles, and a strip with one cell per track, filled where they're on it. The playing track's cell (matched by title) is blue only for the people on it, whose rows are highlighted; everyone else's cell stays grey, so the strip has three states: grey (not on that track), light (on it), blue (on the one playing); hovering a row lists each role's tracks. Hovering a cell names that track. A key above the groups is itself a highlighted row: "Credits for track N" in small capitals over the track's title and two beamed quavers, with a strip that has only that track lit; a small arrow above each group's strips marks the same column. Everyone on the playing track gets the same quavers after their name. A first-run hint, "Each bar is a track in the album", sits on the first strip until closed (Settings › General can hide or restore hints). Opening the Timeline scrolls it so the album playing now sits in the middle of the view. The View artist timeline and View album credits buttons carry a quiet second line: "Bands, labels and albums, year by year" and "Who plays on each track".

Artist and album text is never a disambiguation ("may refer to") page and must name the track's artist, or that source is skipped (this stops loose title matches, e.g. another song of the same name). It is tidied into paragraphs, headings and lists (Markdown, wiki and HTML formatting removed; references and link sections dropped), and long text shows its opening with Show more. The shell does the lookups (MusicBrainz is held to one request a second, every request carries a WinSqueeze User-Agent) and keeps the results for the session. Online sources are sent only the artist, album and track names. The plugin is used only when the server has it (`can musicartistinfo biography ?`).

Songs on streams (radio programmes, stations, any service): the lookups are about the song the stream names, never the programme. `StreamSong` tidies what the stream says ("Artist - Song" titles, channel names, guests; a sentence about the programme means no song is named), and the album the song came out on is found by artist and title on MusicBrainz, then Apple's iTunes Search when MusicBrainz is busy or doesn't know. The stream's own album counts only when the song is on an album of that name, or nobody knows the song. Lyrics are timed only when the stream is as long as the song. The server plugin is asked as for library tracks: only for the tab on screen. A lookup a source couldn't answer says the music database is busy and is asked again every 15 seconds, never "Nothing found".

MusicBrainz is asked at most once a second; a busy answer (503, 429, timeout) is retried twice, then MusicBrainz is left alone for two minutes. Every MusicBrainz and Wikidata answer is kept on disk (<data>\InfoCache) for 30 days, so an artist or album is looked up once a month at most, and an older copy is used while MusicBrainz can't answer. The timeline reads an artist's whole discography (100 release groups a page). Nothing is fetched in the background for music that isn't playing.

## Playback and fidelity

Fidelity is a headline feature, not an afterthought. Playback always goes through the bundled Squeezelite (FFmpeg build), never the browser engine.

1. **Lossless end to end.** The server sends original files in their native format (FLAC, ALAC, WAV, AIFF, hi-res). Squeezelite decodes locally. No MP3 transcoding.
2. **Bypass the Windows mixer.** Exclusive mode (Settings › Audio, off by default because some sound card drivers refuse it) uses the device's WASAPI endpoint exclusively, giving bit-perfect output with no other system sounds mixed in. Our Squeezelite feeds it in WASAPI polling mode (topping up whatever room the driver's buffer has), because event mode's fixed-size chunks played as sound-gap-sound on some USB DACs. If the device won't open in exclusive mode, WinSqueeze restarts Squeezelite in shared mode for that device until the app restarts, and the tray note, player status ("shared (exclusive refused: …)") and Copy diagnostics give the reason in plain words, from the Windows error our Squeezelite logs behind PortAudio's "Invalid device" (e.g. another program or the DAC's ASIO driver holds the device, or Windows doesn't allow exclusive control of it). Exclusive mode lets go of the device 10 seconds after a pause or stop (Squeezelite `-C 10`), and unticking it restarts Squeezelite in shared mode straight away, so other apps never need WinSqueeze closed. Settings shows an amber note saying so while it's on.
3. **Native sample rates.** 44.1, 48, 88.2, 96, 176.4 and 192 kHz pass straight through; the DAC switches rate per track. Only rates the device can't take (e.g. 22.05 kHz internet radio in exclusive mode) are resampled (Squeezelite `-R hE`), so they play instead of failing.
4. **Volume:** Squeezelite scales the audio, independent of Windows' volume (no link to the device's hardware volume). A badge above the volume slider shows a verified rosette and "Bit-perfect" when the source is lossless at its native rate, output is exclusive, volume is 100 and the EQ is off; below 100 it shows "Scaled", and clicking it explains that setting 100 and using Windows' volume (or the DAC's knob) gives bit-perfect playback.
5. **Server-side check (read-only).** Read the player's bitrate-limit and transcoding prefs from the server. If anything would force transcoding, show a warning explaining which server setting to change. Never change it.
6. **Gapless** playback preserved (native Squeezelite behaviour).
7. **Signal path on screen:** source format → decoder → output mode → device rate, with the bit-perfect badge.

Bandwidth note: CD-quality FLAC needs about 1–1.5 Mbps, hi-res 24/96 about 3–5 Mbps; fine for typical VPN links.

## Equaliser

- Opened by clicking the transport's spectrum analyser (it appears only once its panel is drawn, and closing it just hides it, so it reopens instantly). Its own window, styled like a classic hi-fi graphic EQ: black brushed panel, gold legends, a fader bank per channel (±12 dB, true dB), a recessed cyan analyser between them (10 octave bands, L+R or L/R display, fast or slow decay), and a smoked-glass reflection over the front.
- **Bands:** 10 (octaves 31.5 Hz–16 kHz), 7 (63 Hz–16 kHz, 1⅓-octave spacing) or 3 (bass shelf 150 Hz, mid 1 kHz, treble shelf 5 kHz).
- **Character:** Vintage (default) models an analogue gyrator EQ: bands are broad at gentle settings and narrow to about an octave at full boost. Precise keeps a constant Q.
- **Stereo:** linked (one curve, both banks move together) or L/R independently, with copy L→R and R→L. Reset sets the current band layout flat.
- **Editing:** Draw (default) sweeps across the faders and each one jumps to the pointer; Single moves only the fader you grabbed. Shift swaps the mode while held. Hovering highlights the fader and shows its frequency and gain; double-click returns it to 0 dB; the wheel steps 0.5 dB.
- **Processing:** inside our Squeezelite, before volume (biquads from WinSqueeze via shared memory, redesigned for each sample rate). Preamp: MANUAL (default, fixed −6 dB headroom, adjustable 0 to −12 dB) so raising a band only ever makes that band louder, or AUTO (lowered as bands rise so the curve's peak stays at 0 dBFS). A transparent safety limiter (instant attack, ~150 ms release, −0.2 dBFS ceiling) catches any overshoot, and a red CLIP lamp lights while it works. The big square button bypasses it completely: bypass is bit-perfect and the readout's badge reflects it.
- **Docking:** the window snaps magnetically to any edge of the main window and then moves with it; dragging it away undocks it. It works both ways: dragging the main window near the undocked EQ snaps the main window to its edge (for example underneath it), and the two then move together. It keeps its own size whatever the main window's mode. When docked, resizing it snaps an edge to the main window's matching edge within 8 px, so it takes the same width or height.

## Recording

Record a radio station (or any other stream) to FLAC, for personal listening.

- **Button:** a small red ring beside the title in the transport bar, shown only while this PC's player plays a stream (Lyrion's `remote`). Never for library files, never for other players. Click to record: it turns solid red, pulses and shows the elapsed time; click again to stop. Settings › Recording can hide it completely.
- **Capture:** inside our Squeezelite (`vendor/squeezelite/src/output_rec_win.c`, shared memory `Local\squeezelite-rec-<mac>`). The decoded audio about to play, before EQ and volume, goes through a ring to a writer thread that encodes 24-bit FLAC at the stream's own sample rate, so the audio thread never touches the disk. A rate change mid-recording continues in "(part 2)".
- **Files:** by default one folder per recording, `<folder>\<station> - yyyy-MM-dd, HH.mm.ss\NN <artist> - <title>.flac` (numbered in order; ALBUM = station and start time, plus TRACKNUMBER, so each recording is one album). Settings › Recording can instead use one folder per station, `<folder>\<station>\<yyyy-MM-dd HH.mm> <artist> - <title>.flac` (ALBUM = station). Also tagged TITLE, ARTIST, DATE and COMMENT. Default folder `Music\WinSqueeze recordings`. With "new file per song" (default on), each song change the station announces starts a new file. Song changes show late (the station and Lyrion announce them late, and the app polls once a second, kept at once a second while recording even when the window is hidden), so Squeezelite holds a few seconds back and each split lands earlier by Settings › Recording › "Split N s before the song change shows" (0-6 s, default 2 s).
- **Ends** when you click stop, the player leaves the stream for a library file or stops, or WinSqueeze quits (the file is finished cleanly). A Squeezelite restart (device change) finishes the file and carries on in a new one.
- A toast says where the files went. The UI and Settings say recordings are for personal use only.

## Play history
Every play is kept for good in history.db (per server profile), once it has run 20 seconds: library tracks by id, radio and other streams by URL, so an episode can be played again. The History section lists plays by day, newest first. An album played through (3 or more of its tracks in a row) is one block; each radio programme is its own row with Play again; everything else groups by hour. Selection actions: Play now / next / add to end, Track info, Remove from history; Clear history asks first.

## Offline downloads

Albums (or any selection: artists, genres, folders, tracks, playlists) can be downloaded to this PC and played without the server.

- **Where:** **Download** in the selection bar (any list, any number of items) and on the album page. Covers of downloaded albums carry a small badge (outlined when only some tracks are on this PC).
- **Fetching:** the shell downloads each track's original file from Lyrion (`/music/<track id>/download`), lossless and untouched, two at a time in the order asked. A partial file resumes with an HTTP Range request; a dropped connection puts the track back in the queue and retries a minute later. The queue survives restarts. Covers are cached at every size the UI uses.
- **Storage:** `<data folder>\Offline\<profile>\<album artist>\<album>\<disc-track title>.<ext>`, with a `downloads.db` per server profile recording each track's album, tags, size and state. Downloads follow Lyrion track ids, re-linked by file URL after a full rescan.
- **Downloaded** (sidebar section): what's still downloading sits on top, one row per album with a progress bar and ✕ (cancel the rest of the album); expanding a row lists its tracks, each with its own ✕. Retry failed and Cancel all are in its header. Below, the downloaded albums as a normal album grid with the usual Sort / Group / View, where the selection bar offers **Remove download** (deletes the files). The footer shows tracks and size on this PC and opens the folder.
- **Offline playback:** Squeezelite only plays what a server streams to it, so the shell carries a small offline server: it speaks slimproto to our Squeezelite on 127.0.0.1, streams the downloaded files over local HTTP and answers the player commands the UI uses (status, play, pause, seek, volume, next/previous, queue add/insert/move/delete/clear, repeat) with Lyrion-shaped replies. Playback stays bit-perfect through the same Squeezelite, EQ, meters and recording; tracks follow each other gaplessly (the next stream is sent when the decoder finishes, never before the previous track has started). Seeking is frame-exact for FLAC, sample-exact for WAV/AIFF and approximate for MP3; other formats restart from the beginning.
- **Going offline:** automatically when five player polls in a row fail and Lyrion's port doesn't answer either (a slow reply, e.g. over a VPN, is still online; polls wait 30 s) and something is downloaded (tray note "Playing offline"), or by hand from the player picker (**Play offline**). The downloaded part of the current queue carries on at the same spot. The app opens Downloaded; browsing still works from the local index, and only downloaded tracks can be queued.
- **Why?** (on the Downloaded banner while offline): opens three checks made there and then, each with a tick or cross: **Network** (is this PC connected, and by Wi-Fi or Ethernet), **Server PC** (does the server's address answer a ping) and **Lyrion** (does it answer on its port; else nothing listening, timed out, wrong password or the HTTP error), under a one-line verdict such as "The server PC is on, but Lyrion isn't answering." Below: since when it has been offline and whether that was five failed checks or Play offline, and **Check again**. Going offline, each check and coming back are written to `logs\connection.log` (no addresses; last 300 lines), which Copy diagnostics includes.
- **Going back online:** checked every 30 seconds. If nothing is playing it goes back by itself; while playing it offers "The server is back · Go online" instead of interrupting.

## Copy to folder

Any selection (playlists, albums, artists, genres, folders, tracks) can be copied into a folder the user picks, such as a USB stick for the car.

- **Where:** **Copy to folder…** in the selection bar, a menu of two: **As MP3** ("plays in most cars") or **Original files** ("same format as on the server"), then a Windows folder picker.
- **Files:** straight into the chosen folder, numbered in play order so a car plays them in order: `01 <artist> - <title>.mp3` (more digits past 99 tracks). A file already there with that name is skipped, so copying again carries on.
- **Source:** a track downloaded for offline play is read from this PC; the rest come from Lyrion like a download (`/music/<track id>/download`).
- **MP3:** Windows' own Media Foundation decodes (FLAC, ALAC, AAC, WAV and others Windows reads) and encodes 320 kbps stereo at 44.1 kHz (hi-res and surround are converted first), then writes ID3 tags (title, artist, album, track). Files already MP3 are copied unchanged. Nothing extra ships.
- **Progress:** in the action strip, "Copying 3 of 12 to E:\…", then "Copied 12 tracks to E:\" or how many couldn't be copied and why, each with **Open folder**. One copy at a time.

## Output device selection

1. **Picker in the app:** a dropdown in the transport bar's device indicator, in settings (Audio tab) and in the tray menu.
2. **Friendly names, grouped by driver:** WASAPI, ASIO (if present), DirectSound/MME. Names are shown as Windows gives them, with no exclusive label; whether exclusive is in use shows in the player status.
3. **One-click switch:** restarts the hidden Squeezelite on the new device; if it was playing, playback resumes at the same position.
4. **Remembered by name and driver, never by index.** Windows device numbers change when hardware is plugged in.
5. **Player name:** the name this PC's player shows in the server's player list and in every other controller. Defaults to the Windows computer name; the user can change it in Settings › Audio, and the change applies straight away (Squeezelite restarts with the new `-n`). Each install also keeps its own stable player MAC, so it never collides with another Squeezelite on the same PC.
6. **Windows default until the user picks one:** "Windows default (<device>)" is the first choice in every picker and is what a new install uses, so music plays straight away. It plays through that device's WASAPI endpoint (so exclusive mode still applies) and follows Windows when the default output is switched there. It never needs a fallback.
7. **Missing device at startup:** show a clear warning and either wait for it to return or use a user-chosen fallback. Never silently play through laptop speakers.
8. **Hot-plug:** device list refreshes automatically when a USB DAC is connected or removed; if the chosen device returns, switch back to it.

## Window modes and layout

One resizable window that changes layout by its own size. Breakpoints are in device-independent pixels, so they scale with Windows display scaling.

| Mode | Triggered when | Layout |
| --- | --- | --- |
| Desktop | Wider than ~900 | Left sidebar, main browse area, bottom transport bar |
| Vertical | ~420–900 wide, taller than wide | Sidebar becomes a bottom tab bar above the transport bar; single-column browsing |
| Mini | Smaller than ~420 × ~260 | Winamp-style strip, roughly 2:1: small art, title, artist, prev/play/next, small switchable meters, seek line; the speaker icon (or the mouse wheel) swaps the seek line for a volume slider. No browsing |

- Modes switch automatically as the window is resized, and Ctrl+1/2/3 jumps straight to a mode (restoring the size last used for it).
- Selected text can be copied (Ctrl+C or right-click › Copy); clicking elsewhere clears the selection.
- Mini mode has an **always-on-top** pin. It floats freely; no edge snapping.
- After an update, Mini shows the same kind of dot for What's new; its notice has a Details button that opens the full window and the card.
- When an update is ready, Mini shows a small pulsing accent dot in the top-right corner; clicking it slides the "Update now" notice down over the player.
- **Multi-monitor:** size, position and mode are remembered per monitor configuration (keyed by the set of connected displays and their resolutions). When a monitor is unplugged or the resolution changes, any window left off-screen is moved back onto the nearest visible display.
- **Per-monitor DPI aware (v2):** stays sharp when dragged between screens with different scaling.
- Minimum size is the Mini layout; there is no maximum.

## Look and feel

Chosen direction: **Frosted Dark**, frosted glass meets Squeezebox hardware. iOS-style translucent panels over blurred cover art, with a nod to the old Squeezebox through analogue VU meters and a display-style readout. See the mock-ups canvas.

- **Glass:** sidebar, transport bar and dialogs are frosted panels over a blurred, darkened version of the current album art. Windows 11 Mica/Acrylic backdrop used for the window frame where available.
- **Colour:** an accent chosen in Settings › Appearance (colour picker, reset to the default blue), or optionally (off by default) one picked from the current album's cover in the frosted skins, applied sparingly (play button, progress, active nav item). Text on the accent switches between dark and white for contrast.
- **Now playing backdrop:** the blurred colours of the current cover behind Now playing, on by default; Settings › Appearance can turn it off for the plain skin background.
- **Glass:** Appearance sliders for the glass tint's transparency and hue (neutral by default), previewed live, with a reset. The glass stays frosted when another app has focus (Windows would turn it solid); an Appearance checkbox restores Windows' behaviour.
- **Meters:** a pair of needle VU meters with a warm backlit face, ballistics close to real VU (~300 ms, a damped spring that swings slightly past a new reading and settles). The beige VU behaves like a physical object: tapered needles rise from a dark movement cover with a zero-adjust screw, two lamps low in the case each cast a faint needle shadow that fans as the needle swings, dragging the window jogs the needles, and the lamp warms up through orange when the meter appears and dims warmer when the music stops. Dragging the zero-adjust screw sideways sets a fixed 0 VU (double-click it for automatic). The red lens is a peak lamp: a small bulb lit by peaks past 1 to 3 dB under full scale (lower when 0 VU is set lower), brighter the further past; it heats in ~30 ms and cools over ~300 ms, so a brief peak only glows dull red and a sustained one burns orange. In the full-window meters, dragging anywhere (the meters or the blank glass around them) moves the window. Right-click cycles: Now playing, full-window meters, hi-fi mode, Transporter mode, then back to Now playing. The inner glass edge is smooth light, never pixel-displaced. Reference: `docs/reference/analogue-vu-reference.png` (cream face, lamp glow falling off upward and outward from below). Also an **OLED VU**: the same two needle meters drawn as a Squeezebox Transporter-style display, with glowing cyan arc scales from 20 to +3 that widen into the red zone, VU labels and thin glowing needles on black glass (reference: `docs/reference/oled-vu-reference.png`). Third style: an OLED-style bar graph (segmented left and right bars with peak hold). Click the meters to cycle, or set it in Settings › Appearance.
- **Hi-fi mode:** the window turns into a slim hi-fi separate (about 3.9:1, centred on the normal window, which comes back exactly as it was, maximised or not). A champagne-aluminium faceplate like late-70s hi-fi with brushed grain: the meters set straight into the plate on the left, no black surround: each meter window sits in its own machined cut-out (the beige VU pair split apart by a strip of metal; panel styles lose their own front, keeping only their windows, with their legends engraved on the plate), and the spectrum analyser keeps its whole glass window, title, scales and legends inside it; a VFD in the middle (5x7 dot matrix title and artist · album, scrolling when long; 7-segment track number and elapsed time; play, pause, repeat, shuffle, format, sample rate and bit depth indicators; a segmented position bar you click or drag to seek); five aluminium keys below it (previous, rewind, play/pause, fast-forward, next; rewind and fast-forward hop 10 s per click and scan while held); a knurled volume knob on the right (drag up or right to turn it up, or scroll). A green standby lamp by the WinSqueeze name, red when not playing. Dragging bare metal moves the window; right-click anywhere moves on to Transporter mode; Esc or the mode switch go back to the normal player (a chrome bat-handle toggle top right, engraved HI-FI above and LIBRARY below; flicking it down throws the lever, then returns. Never a power button, which reads as stopping the music, or an ✕, which reads as quitting; the full-window meters use a return button). Updates, firmware style: when an update is ready the standby lamp turns blue and breathes and an UPDATE indicator blinks on the VFD; hovering the lamp shows the new version on the display and slides out an UPDATE key; pressing it blanks the tube, shows "UPGRADING FIRMWARE" with a percentage and a filling bar for about two seconds, then the updater takes over. After the restart the app comes back in hi-fi mode with "UPDATED TO V…" on the display for 20 s; clicking the display goes to the normal player, where the What's new card is waiting. The window can be resized to any shape: the unit scales evenly to fit and the plate fills the rest; the meters fit their window on every monitor and scaling.
- **VU Builder:** The **VU Builder** is opened from Settings › Meters › VU Builder…: a window in the Settings look (white cards on grey) with the meter pair live on black on the left (moving with the music; with nothing playing the needles swing on their own), starting points below it (Dark room VU, Tungsten, Red alert, Studio 1974, Fine line, Lab meter, Teal 60s; picking one keeps the name) and every setting on the right: text (font: modern, engraved, art deco, thirties, 70s hi-fi, typewriter, condensed, terminal, all bundled under the SIL Open Font Licence; size; bottom label VU, L or R, the 0 VU level, or none; a name on the face), scale (flat to round, set a third of the way down the face, sized so its end numbers always fit inside the casing, numbers shrinking where the 10 to 7 gap is tight; arc: line, line and red band, double line, wide band, dotted, segments or marks only, the segments split so every mark falls on a gap; line weight; colours below and above 0), needle (blade, line, bar, or fine with an arrow, lance, spade, flag or ball tip; finish: flat colour, polished brass, chrome or black lacquer, where the polished ones show a bright edge on the side facing the light and a glint that slides along the needle as it swings; shadow strength; from the bottom or hanging from the top, always swinging from the arc's centre so it never changes length (on a flat scale the pivot sits below the face's edge, under a cover); base none, ring, filled, dome, dome with screw, knurled chrome or brass cap; colour), face and light (back colour; a lamp, each with its own sources, reach, hot spot, shadow and switch-on (tungsten: two warm bulbs that glow up as they heat; halogen: brighter, whiter, tighter hot spots and crisp shadows; pilot lamp: one small bulb in the middle falling away fast; LED strip: a row of small sources giving an even wash; fluorescent tube: one long even band, soft shadows, flickering as it strikes; neon: short orange-red reach, never quite steady), a colour filter (natural, amber, red, green, blue), from below, above, left or right, with a brightness that sets how far the light reaches across the face: hidden behind the casing's edge, the lamps light a pale face brightly near them and dimly further away, printing and needle included, throwing the needle's shadow; on a dark face they show as a glow; analogue or OLED display (crisp ink lit pixel by pixel on a fine grid, a faint bloom, on black); glow) and case (none, line, bezel, brushed metal with a chamfered inner edge, wood with mitred rails and grain running along each, clear acrylic, polished chrome, champagne gold, Bakelite, a rack panel with a screw in each corner, cream enamel; the face's corners follow the casing's, its lip shades the face's edge and bulb light shows through the edge; glass none, clear, curved (bright along the top, darker edges), a window reflected in it, anti-glare or old and dusty). Also: the name on the face's size and side (left or right); proportions (standard, taller 4:3, wider 2:1; a meter keeps its height wherever it shows); a clip light at the face's corner, lit by peaks like the beige VU's (none, in a chrome ring, behind a jewel lens, a bare LED, a flat dot, a flat bar or the word PEAK; flat ones are drawn pixel by pixel on OLED) in any colour; lamp distance (close: tight hot pools, far back: a broad even wash); and inset depth, how far the face sits back in its casing. New meter starts from the meter you were just working on. Colours offer swatches and More… (the Windows colour picker). Save adds the meter to the meter styles, ticked, so a click on the meters reaches it; Delete, and Export… / Import… as a small .vu.json file to share. A meter is drawn the same way everywhere meters show (bottom bar, Now playing, full window, hi-fi). Reset to defaults in Settings › Meters keeps your own meters. The first starting point, **Dark room VU** (pure black, a flat dim green scale with a dull red zone over 0, an ivory blade needle, a thin border, no glow, glass or lamp, so it adds almost no light in a dark room), was a built-in style in earlier dev builds; if it was ticked, it becomes your own meter in the same place.
- **Full screen meters:** the full-window meters go full screen with F11, a double-click or the full-screen button beside the return button: the screen the window is on, over the taskbar, on black; the buttons and the pointer fade after 2.5 s and come back when the mouse moves. Esc leaves full screen, then the full-window meters; the window comes back exactly as it was.
- **Transporter mode:** the fourth view in the right-click cycle, after hi-fi: the window becomes a two-display network player in the style of the Slim Devices Transporter (about 7.1:1, 1200 to 1600 wide, centred on the normal window, which comes back exactly as it was). Black glass across the top with two 320×32 dot VFDs (teal, every element drawn in whole dots), a brushed-silver key strip below with fourteen small domed silver keys and their engraved names, a turned aluminium TransNav knob in the middle (endless, no pointer) under a boxed WIN|SQUEEZE badge, chrome handles at both ends. None of the app's other meters appear. Left display: Now playing (top line "NOW PLAYING (5 OF 9)" in the 5x7 font with a progress bar, the elapsed time or the time left; big line artist - title in the unit's own font, Lyrion's Graphics/standard.2.font.bmp, bundled in vendor/lyrion-graphics (credited, used with Lyrion's blessing) and turned into ui/src/parts/lyrionFont.ts by tools/lyrion_font.py; for letters it lacks (Cyrillic, Polish…), a 15-dot font with 2-dot strokes generated from Liberation Sans by tools/vfd_font.py; other scripts fall back to a proportional font, scrolling when long; a note when playing). Right display (VISUAL switches, remembered): a wide stereo spectrum (53 bars a channel, 1/6 octave from 35 Hz to 18 kHz, bass at both outer edges, thin bars with peak dots that hang, then fall; the shell sends these bands only while the mode is up) or the unit's own analog VU meters, one a channel (Lyrion's Graphics/vumeter.bmp, 48 needle positions in four grey levels, bundled in vendor/lyrion-graphics and turned into ui/src/parts/lyrionVu.ts by tools/lyrion_vu.py; needle frame placed on the bitmap's own scale marks, same ballistics and 0 VU as the other meters). Keys, left to right: POWER (pauses and shows a dimmed clock; any key wakes it), NOW PLAYING (back to Now playing; again cycles progress bar, elapsed, time left), SEARCH (type on the keyboard, or turn the knob through the letters; Enter or the knob runs it; results list artists, albums and songs), BROWSE (Artists, Albums, Genres, New music, Playlists, each opening into its albums and songs, "Artists (1 OF 650)" on the top line, an arrow when there is more inside), SIZE (big line, or small text with title, artist and album), BRIGHTNESS (four steps, the last dark), BACK (up a level, then Now playing); PLAY (plays the highlighted item: a song plays its list from that song; elsewhere resumes), ADD (adds the highlighted item to the end of the queue and says so on the display), REW (back to the start of the song, or the previous song in its first seconds; hold to scan), PAUSE, FWD (next; hold to scan), VOLUME (block bar for three seconds; the knob sets it), VISUAL. The knob: drag, scroll or the arrow keys turn it; in a list it moves through the list, elsewhere it sets the volume; clicking it (or Enter, Right) goes in or plays, and in Now playing lists the song's details (title, artist, album, year, genre, format), whose artist and album open. Backspace or Left go back, Space pauses, Esc backs out of menus, then leaves. Size, brightness, visual and Now playing format are remembered. Dragging bare panel moves the window; right-click or Esc go back to the normal player. Key names and display legends stay in English, like the unit; menu names, library text and search are in the app's language (text the 5x7 font can't draw uses a small proportional font).
- **Display readout:** the signal path and time shown in a clean monospaced display face (Share Tech Mono, cyan with a soft glow). It echoes the Squeezebox display without using a pixel font.
- **Theme:** Frosted Dark is the default. A Light view is a full equal, not an afterthought (see Skins).
- **Typography:** Segoe UI Variable for UI text; the display face only for the readout.
- **Motion:** short, calm transitions (150–250 ms); respects Windows "reduce animations".

**Skins:**

- A skin is a named theme package: colour tokens, glass treatment (blur and tint), meter style and readout colour. Each is a small file in the skins folder, so skins can be shared. Build the UI on CSS custom properties so a skin is just a token set.
- Built in: **Frosted Dark** (default), **Frosted Light**, **Squeezebox Classic** and **Hi-fi Amber**.
- **Automatic switching** (Settings › Appearance): follow Windows light/dark (default pair: Frosted Dark and Frosted Light), switch on a schedule (set times, or sunset and sunrise), or stay fixed. Switches fade over about 250 ms.
- Optional override per window mode (for example, Mini always uses Squeezebox Classic).

## Windows integration

**Tray icon:** on by default; Settings › General › "Show system tray icon" turns it off. Without it the window never hides: "Start minimised" and "Close (X) keeps WinSqueeze running" use the taskbar instead (their labels say so), a restart for an update that was hidden comes back minimised, and tray balloons are skipped.

- Left-click: show/hide the main window.
- Right-click menu: Play/Pause, Next, Previous, New playlist, Output device ▸, Player ▸, Sleep ▸, Window mode ▸, Skin ▸, Settings, Quit.
- Mouse wheel over the icon: volume.
- Tooltip: current track and artist.

**Other Squeezelite instances:** at launch, WinSqueeze looks for any other Squeezelite running on the PC, even one whose exe has been renamed. Candidates are processes connected to a server's player port (TCP 3483) or with "squeezelite" in their name, confirmed by Squeezelite's own banner text inside the exe. For each one it offers to stop it, and if a Startup-folder shortcut or HKCU Run entry launches it at login, to switch that off (moved aside, never deleted). Settings › General sets this to Ask (default), Always stop or Leave it running.

**Playback at startup:** Lyrion restarts whatever a player was playing when it reconnects, so Squeezelite starts held (playing silence, `-H`) and WinSqueeze first asks the server what this player was doing. Playback carries on only if Settings › General › "Resume playing on startup" is ticked (off by default) and the server was still playing to this player; otherwise WinSqueeze pauses it (queue and position kept) before the hold lifts. A restart for an update or version switch carries on from the same spot if "Resume playing after WinSqueeze update" is ticked (on by default); unticked, it pauses like a normal start.

**Close (X):** quits (default). Settings › General › "Close (X) keeps WinSqueeze running in the tray" makes it hide to tray and keep playing instead; the first time, a one-off toast explains this. Quitting always ends the process (a watchdog exits after 5 s if anything hangs), so its WebView2 and Squeezelite processes go too.

**Single instance:** launching WinSqueeze while it runs (even hidden in the tray) brings the running window to the front. If the running copy doesn't answer within 8 s (hung, or stuck quitting), the new launch ends it and starts normally.

**Media integration:**

- Keyboard media keys (play/pause, next, previous) control WinSqueeze.
- Windows media overlay (System Media Transport Controls): track, artist and art in the volume flyout and lock screen, with working controls.
- Taskbar thumbnail buttons: previous, play/pause, next.
- Track-change toast notifications: available, off by default.

**Keyboard shortcuts (rebindable in settings):** Space play/pause; Ctrl+Left/Right previous/next; Ctrl+Up/Down volume; Ctrl+F search (Down from the search box moves into the results; arrows move between them, by row in grids; Enter plays or opens; Esc goes back to the search box); Ctrl+N new playlist; Ctrl+1/2/3 window mode; Ctrl+, settings; Ctrl+Q quit. Optional global hotkeys, off by default.

**Esc closes one layer per press, innermost first:** an open menu, dropdown, popover or drag; then sidebar editing; info panels; hi-fi mode; full-window meters; a multi-selection; a toast; the search text; and only then goes back a level.

## Damaged files

Squeezelite logs each decode error (for example a FLAC frame it can't read). WinSqueeze ties the errors to the track they belong to (decoding runs ahead of playback, so "codec open" and "track start" log lines are matched up), and only counts library files, not radio. On the first error it says the file has damaged frames and is playing past them, and Now playing shows the same note. It never skips a damaged file: the decoder resyncs past bad frames and plays as much of the file as it can. The first error message is kept with the file. A file the decoder rejects outright is reported as unplayable. Damaged files are remembered (`damaged-files.json` in the data folder): track lists mark them with ⚠, and Library health lists them with their server paths and first error, with Copy list and Clear list buttons. There is no up-front scan of the library.

## Dropped streams

Squeezelite treats a broken connection to the server as the end of the file: it plays what it has buffered (about a minute) and the server moves on to the next track, so the rest of the track is silently skipped. The usual cause is a track left paused while the PC slept or the network changed, so its half-read stream is dead by the time it resumes. When Squeezelite logs a read error on the stream of the track that is playing, WinSqueeze asks the server where the track is and seeks it there, which opens a fresh stream with only a brief gap. At most three times a track; not in its last 3 seconds; a drop while the next track is still loading, or while paused or stopped, is only logged. Each drop is written to `logs\playback.log` (time, track, position, the Windows error in plain words, and whether it reconnected; last 300 lines), which Copy diagnostics includes.

## Library sync problems

WinSqueeze checks Lyrion for library changes every few minutes (Settings › Library & cache › Cache). When that sync fails:
- **Retries** by itself after 1, 2, 4, 8, then every 10 minutes. Each failure, and the recovery, goes to logs\library.log (no addresses, last 300 lines; also in Copy diagnostics). Blips that fix themselves within 3 minutes never show anything else.
- **Bar:** once a failure has lasted 3 minutes (and the app isn't offline, where the Downloaded banner already explains it), a slim amber bar sits where the update notice goes: "Library sync isn't working: <why> · since <time>", with Details and ×. Never toasts, never the sidebar. Details opens Settings › Library & cache.
- **× only hides the bar.** It comes back if the failure changes kind, or fails again after recovering. While it fails, an amber dot stays on the sidebar Settings button and on the Library & cache page, so the details are always one click away (docs/DESIGN.md: every amber dot leads to its message).
- **Library sync card** (top of Settings › Library & cache): Working (green LED, last sync) or Not working since (breathing amber LED, last good sync, tries, next try), the network / server PC / Lyrion checks from Offline downloads › Why?, a plain verdict with the error's own words, Try again now (checks, then the sync with live progress), Open log, Copy details, and the last log lines.
- **Recovery:** if the bar was showing, it turns green for 6 seconds ("Library sync is working again · synced <time>"), then goes. The old error text never lingers.

## Library health

A sidebar section (and a button in Settings › Library & cache) listing what in the library needs fixing in a tagger. WinSqueeze never changes files or the server. Checks run on the local index, per album folder (one folder = one CD), or per tag album when the library has no folders:

- **Missing cover art:** no cover in the files or folder, or the server only has its placeholder (each cover is fetched once at list size, which also warms the art cache).
- **Missing composer:** albums with tracks that have no composer tag, with how many. Shows classical albums (a conductor or orchestra credit, or a classical genre) by default, or all albums.
- **Duplicate albums:** folders with identical track lists, or the same artist and title with at least half the tracks in common.
- **Tag problems:** no artist at all; album artist missing on some tracks, differing between tracks, or missing on a multi-artist album (not on compilations, which are meant to have different artists and often no album artist); a folder the server reads as several albums; missing, repeated or skipped track numbers (per disc); no year, an odd year (before 1900 or in the future) or mixed years.
- **Name problems:** two names (same role) that only ever appear together where one is a single word or together they make a name already in the library ("Earth" + "Wind & Fire"); one person spelled two ways (same words in another order or punctuation).
- **Damaged files** (see Damaged files).

Each row opens its album (a damaged file opens its album at that track; a person opens their page). Summary tiles jump to each section; each section has Copy list (artist — title — folder — problem). **Export…** (next to Rescan) saves every problem as one flat list, JSON or plain text (picked by file type in the Save dialog), for a script or an AI to work through: each problem has a type id (missing-cover-art, missing-composer, duplicate-album, album-artist, split-album, track-numbers, year, split-name, spelled-twice, damaged-file), artist, album, the folder's server path and the problem text, plus the affected files when only some tracks are affected; a short description of each type heads the file. Missing composer exports every album, flagged classical or not. The report is cached per profile (`health.json`) until the index changes; Rescan asks the server for changes, checks missing covers again and rebuilds the report.

## Diagnostics

Unhandled errors, background task errors, WebView2 renderer failures and UI-thread freezes over 8 seconds (hang watchdog) are written to `logs\crash.log` with the version and the last shell activity. The next launch shows a tip pointing to it. Squeezelite's log keeps at most 50 lines a second, so a retry loop can't flood it.

**Copy diagnostics** (Settings › About) copies a plain-text report to the clipboard: version and channel, Windows, server address, player state, output device, and the end of crash.log, connection.log, playback.log and squeezelite.log. No passwords.

**Send diagnostics…** (next to it) shows the same report in an editable box with server and other URL host names, PC, player and Windows user names, IP and MAC addresses and folder paths replaced by `<server>`, `<host>`, `<pc>`, `<player>`, `<user>`, `<ip>`, `<mac>`, `<path>`. Copy and open GitHub Discussions copies it and opens a new Discussion (General) with a "What happened?" prompt and the report filled in (or a note to paste it, when the link would be too long). Nothing is sent until the user posts it there. There is no telemetry.

## Privacy

Settings › About says: "The developer takes privacy seriously. Apart from update checks and the Artist, Album and Lyrics lookups (which you can turn off in Now playing views), WinSqueeze sends nothing outside your network." An expander, What leaves your network, tables each case: update checks (GitHub, the release list, no ID or usage data), Artist / Album / Lyrics (MusicBrainz, Wikipedia, Wikidata, Cover Art Archive, LRCLIB, iTunes Search for songs on streams, Last.fm only with the user's key; artist, album and track names) and Send diagnostics (GitHub Discussions, only when the user posts it). Keep both accurate whenever a feature starts talking to the internet.

## Languages

English, German, Ukrainian, Spanish, French, Japanese, Chinese (Simplified), Polish, Italian, Dutch, Portuguese (European), Swedish, Czech, Danish, Norwegian (Bokmål) and Finnish (next: more European languages; no Russian). The app follows Windows' display language; Settings › General › Language overrides it (Same as Windows, English, Deutsch) and offers Restart now, since the tray menu and windows are built once. Translations use the informal "you" (du, ти, tú, tu, ty, je).

- The English text is the key: `locales/<code>.json` maps it to the translation, and anything missing stays English. One file serves both the shell (embedded resource, `L.T` / `L.N` in C#, `L.Translate` for the fixed text in XAML) and the web UI (`t` / `tn` in `ui/src/lib/i18n.ts`, language passed as `?lang=`).
- `{name}` placeholders are filled after translating; plurals are a singular and a plural key. Languages with more plural forms (Ukrainian, Polish, Czech) give them in one translation as "one|few|many", picked by `{count}`.
- Album, artist and track names, tags and server text are never translated. The Artist tab reads German Wikipedia when there is a page; Wikidata labels prefer German. Diagnostics stay in English.
- `node tools/locales.mjs` lists text with no translation (CI shows each as a warning); `--missing` prints them as JSON to translate.

## Server library

Settings › Server › Library starts Lyrion's own library scans and follows them, for when music was added or retagged.

- **Status card** (polled every 2 s while the page is open, from `serverstatus` and `rescanprogress`): while scanning, the current step (the server's own wording), a progress bar with done / total, the time so far, the file or folder being read, and the list of steps with a tick on finished ones; a Stop scan button (`abortscan`). For its first seconds a new scan still reports the previous scan's steps, all finished: that shows as "Starting the scan". Otherwise a tick, "Last library scan finished <date, time> (<how long ago>)" (a playlists-only scan doesn't change it) and the server's track, album and artist totals; a warning callout if the last scan failed.
- **Buttons:** Scan for changes (`rescan`), Playlists only (`rescan playlists`), Clear and rescan everything (`wipecache`, after a confirm saying every player sees a partial library until it finishes). An expandable table explains the three. Disabled while a scan runs, offline, or when the server can't be reached.
- When a scan it saw running finishes, WinSqueeze refreshes its own index straight away (meanwhile the callout says "Getting the results of the latest scan…" with a moving bar and the index's own progress, e.g. "Fetching tracks · 3,000 of 9,600"), then the callout lists the albums the server first saw after its previous scan ("This scan added 3 albums", up to six by name, "and N more") with Show in New music. It stays for the session while the server's last scan time is unchanged.
- This page is the home for later server-side library features. Settings › Library & cache stays for WinSqueeze's own index.

## Settings and servers

A separate Settings window with tabs, in standard Windows style, listed in a sidebar under section headings: Server (Servers, Library), Player (Audio, Playback, Now playing views, Recording), Library (Library & cache, Browsing), Look, App. Changes apply immediately (no OK/Apply). Each page is a column of cards with headings; explanations are info or warning callouts, longer detail sits in expandable panels (with tables where it helps, e.g. how names are split), and keyboard shortcuts are tables of keycaps. First run opens it straight on the Servers tab.

| Tab | Settings |
| --- | --- |
| General | Settings export / import (JSON; everything except passwords and other secrets); Start with Windows; resume playing on startup (off; when both are on, an amber bracket joins them with a warning that music may start as soon as the PC restarts); resume playing after an update (on); show system tray icon (on); start minimised to tray (to the taskbar without the icon); other Squeezelite at launch (ask / always stop / leave); minimise to tray when minimised; close (X) quits / keeps running in the tray (off); remember window position; language |
| Servers | Server finder (auto-discovery); profiles list (name, address, port, optional username/password); default profile; test connection |
| Library (server) | Scan status and progress; Scan for changes; Playlists only; Clear and rescan everything (see Server library) |
| Audio | Output device; driver type; exclusive mode on/off; volume mode (fixed / digital); player name (defaults to the computer name); extra Squeezelite arguments (advanced); fidelity warnings |
| Now playing views | Tabs: Up next first and fixed (ticked, locked), then Artist, Album, Lyrics, each with a tickbox, a drag grip and up/down arrows to set the order; Timeline as a view of Artist (on); Credits as a view of Album (on). Sources: one list per tab, each source with a tickbox and drag grip (the plugin shows whether the server has it; Last.fm needs a key). Last.fm API key (stored encrypted for this Windows user, never exported) |
| Playback | For the selected player (Lyrion player prefs, written only when changed): between tracks (nothing/gapless, crossfade, fade in, fade out, fade out and in), its length, smart (no crossfade within an album); ReplayGain (off, track, album, smart). On this PC these break bit-perfect, and the fidelity badge says so |
| Library & cache | Album source (tags / folders); contributor grouping (any credit / album artist text only); name separators; refresh interval; Refresh now; Rebuild cache; cache size and location; clear art cache; Library health (damaged file count, Open library health) |
| Appearance | Skin; auto-switch rule (follow Windows / schedule / fixed); light and dark skin pair; meter style (VU needle / OLED VU / OLED bars); album list default (grid / list); accent from cover art on/off; reduce transparency |
| Shortcuts | Rebind in-app shortcuts; enable global hotkeys; media keys on/off |
| Notifications | Track-change toasts; device missing alerts |
| Recording | Show the record button; new file per song, and how far before the song change shows to split (default 2 s); save folder (choose / open) |
| About | Version; update channel (stable / dev); version switcher with per-version comments; check now; auto-update on/off; licences (Squeezelite GPL notice and source link); logs folder |

**Server finder:** uses Lyrion's UDP discovery on port 3483 to list servers on the local network, showing name, address and version. Manual address entry for VPN or other subnets.

**Profiles:** several servers (e.g. home, office) can be saved and switched from settings or the tray. Each profile has its own cache and remembered player/output. Switching restarts Squeezelite pointed at the new server.

## Install, updates and licensing

- **Two downloads, each a single file:**
  - **Portable:** `WinSqueeze-Portable.exe`, one self-contained 64-bit exe with the web UI and Squeezelite embedded (unpacked to the data folder on first run). Settings and cache live next to the exe in a `WinSqueeze-data` folder. It updates itself in place (download, swap on restart).
  - **Installer:** `WinSqueeze-Setup.exe`, per-user, no admin rights. Installs to `%LOCALAPPDATA%\WinSqueeze`, adds a Start menu entry, optional Start with Windows, and updates through Velopack. Its only advantage is not having to remember where the portable exe lives.
- **Code signing:** releases are signed so Windows trusts the publisher. Preferred: SignPath Foundation (free for open-source projects, signs from GitHub Actions). Fallback: Azure Trusted Signing. SmartScreen reputation still builds over the first weeks of downloads.
- **Icon:** a custom app icon in the Frosted Dark style (tray, taskbar, installer, exe).
- **Prerequisites:** Windows 10 21H2+ / Windows 11, x64. WebView2 runtime (bootstrapped by the installer if missing). .NET 8 bundled self-contained.
- **Updates:** see Updates and versions below.
- **Repo:** GitHub repository `winsqueeze`, private during development and public from the first release, with `/app` (C# shell), `/ui` (web front end) and `/vendor/squeezelite` (pinned binary + licence + source link).
- **Licensing:** Squeezelite is GPLv3. Ship its licence and a link to its exact source with every release; WinSqueeze itself released under GPLv3.

## Updates and versions

Updating should be effortless, and is how the author tests every build.

- **Updater:** Velopack, which installs per user, downloads in the background, stages the new version and applies it on restart. The same packages serve the installer and the portable zip.
- **Checking:** on launch, then every 15 minutes on stable and every 20 seconds on dev. Checks never use GitHub's API (60 anonymous calls an hour): dev reads the releases Atom feed with `If-None-Match`, stable follows the `/releases/latest` redirect, and Velopack then reads that release's own feed from its download URL. Only the version list in Settings › About calls the API, on demand.
- **Seamless apply:** a found update is downloaded and staged silently. A small, calm notice appears in the window and in Settings › About. Nothing pops up by itself (Mat 18 Nov): no Windows balloon, no card. WinSqueeze's own glass card (bottom right, never a Windows notification) only appears when the tray dot is clicked, with **Update WinSqueeze now** (never "Restart"); its LED is the hi-fi standby lamp's blue pulse. **Update notifications** (Settings › About › Updates, on) turns off both the window's update bar (and hi-fi lamp) and the tray dot; Settings › About still shows a ready update, and What's new after an update always shows. **Tray dot:** a blue dot on the tray icon flashes (900 ms on, 500 ms off) until the update is seen (card clicked open or tray menu opened), then stays solid until updated; hover text starts "🔵 Update ready: 0.4"; left-click still opens or hides the window and also brings up the update card; the tray menu's top row "Update WinSqueeze to 0.4" carries the same blue dot (flashing while the menu is open). Same colours as WinSwitch and WinGCal: blue #4CC2FF = update, amber #E0912F = a message (WinSqueeze has none yet). A dot is never shown without a click that explains it. One click relaunches into the new version, resuming playback. Nothing is installed without that click, and auto-download can be turned off.
- **Channels:** every push to `main` is published as a *dev* pre-release, and deliberate releases (run the build by hand with a version, or push a tag `vX.Y.Z`; notes from `docs/releases/<version>.md`, translated in `docs/releases/<version>.<code>.md`; dev notes take translations from `Notes-<code>:` commit trailers; What's new shows the user's language) go out on *stable*. Dev builds are numbered just above the latest stable (after 1.0.0 they are 1.1.N), so the dev channel is always ahead. Users choose a channel in Settings › About; the default is stable.
- **Version switcher:** Settings › About lists available versions (releases and, on the dev channel, dev builds) with date and notes. Picking one downloads it and relaunches into it, downgrades included.
- **Comments per version:** each release has its own GitHub Discussion (not an Issue). From the version switcher a user can read and add comments for that version. Posting signs into GitHub once using the device-code flow (a short code entered on github.com), then posts to that release's discussion under the user's own name. The comment box states clearly, next to the Post button, that comments are public on GitHub and show the user's GitHub name. Anonymous comments would need a small relay server and are out of scope for now.
- **Repo:** in-app updates need the release assets to be public.



**Verify before building on them:**

| Risk | Why it matters | Check |
| --- | --- | --- |
| WASAPI exclusive mode in the Windows Squeezelite build | Bit-perfect promise depends on it | Test the pinned build with the AudioQuest DragonFly at 44.1 and 96 kHz; if unsupported, build Squeezelite with PortAudio WASAPI exclusive enabled |
| Meter level source | Exclusive mode bypasses Windows loopback capture, so levels can't be read from the OS | Use Squeezelite's visualiser/level export if available on Windows, otherwise a small patch exposing peak levels via shared memory or stdout |
| Delta sync | Lyrion has no clean "changed since" query | Use last-scan time + totals to detect change, then compare track ids/modification data; full rebuild as fallback. Measure full-fetch time on a 200k-track test library |
| Folder albums at scale | Grouping 200k track URLs | Done once at sync time into an indexed table, not at browse time |
| Server-side transcoding | Server prefs could force MP3/FLAC re-encoding | Read player prefs and the server's convert rules; warn only |
| Contributor name splitting | Separators vary across libraries | Configurable separator list in Library settings |

**Build phases (stop for review after each):**

1. **Shell + player:** C# tray app, bundled hidden Squeezelite, output picker, server finder, start/stop, settings window skeleton. Verify exclusive mode first.
2. **Cache (synchronising client):** SQLite index, full sync, change detection, art cache.
3. **Browse UI:** WebView2 front end with sidebar, Artists, Albums, Genres, Composers, Performers, Folders, Favourites, search (including folder-grouped results), album view.
4. **Transport, queue and playlist builder:** bottom bar, expanded now-playing, queue editing, playlist builder, player switcher, media keys, SMTC, taskbar buttons.
5. **Look:** Frosted Dark and Frosted Light skins, skin switching, VU, OLED VU and OLED bar meters, display readout, window modes including Mini, multi-monitor handling. Then the Squeezebox Classic and Hi-fi Amber skins.
6. **Ship:** installer, single-file portable exe, icon, code signing, update check, settings export/import, licences, README.
