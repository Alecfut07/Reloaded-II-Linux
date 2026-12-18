# Sonic Heroes sound fix: community note draft

A paste-ready note on fixing corrupted sound effects in Sonic Heroes under Proton. Post it on a Reloaded-II GitHub
discussion, a comment on SH: Fixed Edition's GameBanana page, or r/SteamDeck. ProtonDB doesn't work for this: it only
has pages for games sold on Steam, and Sonic Heroes never was.

Fill in the two blanks under "Tested on" before posting.

---

**Sonic Heroes (PC) + Reloaded-II on Steam Deck / Proton: fix for corrupted sound effects**

**Problem:** The game runs as a non-Steam shortcut through Proton, with mods through Reloaded-II and Ultimate ASI
Loader. The sound effects come out corrupted, while the plain game without the loader sounds fine. It happens even
with every mod disabled, so no mod is causing it.

**Cause:** any `dsound.dll` in the game folder:

- **Ultimate ASI Loader installed as `dsound.dll`** (with `WINEDLLOVERRIDES="dsound=n,b"`) corrupts the sound effects.
- **IndirectSound (`dsound.dll` + `dsound.ini`)**, the usual sound fix for Windows 10/11, also corrupts them under
  Proton. Wine's built-in DirectSound already handles what IndirectSound is meant to fix, so it isn't needed on Linux.

**Fix:**

1. Deploy Ultimate ASI Loader as **`winmm.dll`** instead (Heroes imports winmm). It's the same file, just renamed.
2. Remove any `dsound.dll` from the game folder.
3. Set the launch options to:

   ```
   WINEDLLOVERRIDES="winmm=n,b" %command%
   ```

**Result:** Clean sound effects and music, with the full mod set enabled (SH: Fixed Edition, Graphics Essentials with
3D Sound on, Widescreen Revamp, etc.).

**Tested on:** Steam Deck (SteamOS), Proton ___, Reloaded-II ___.

---

## How it was found (Steam Deck tests, December 2026)

| Game folder | Sound effects |
|---|---|
| Plain game (sh-pc-installer only) | Clean |
| Loader as `dsound.dll`, every mod off | Corrupted |
| Loader as `winmm.dll` + IndirectSound `dsound.dll`, with or without Reloaded starting | Corrupted |
| Neither DLL | Clean |
| Loader as `winmm.dll` only, Reloaded off / every mod off / every mod on | Clean |
| Loader as `winmm.dll` + DSOAL (`DSOAL/Win32` from ThreeDeeJay's latest-master, speakers), every mod on, 3D Sound on | Clean |
| Loader as `winmm.dll` + DSOAL (`DSOAL+HRTF/Win32`, Reloaded-II Linux's alsoft.ini), wired headphones (Logitech G432, 3.5 mm jack) | Clean, full 3D: front/behind and left/right |

DSOAL is the exception among `dsound.dll` files: it hands DirectSound to OpenAL Soft rather than to Wine, and it
works. The launch options Reloaded-II Linux set for it were
`WINEDLLOVERRIDES="winmm=n,b;dsoal-aldrv=n,b;dsound=n,b" %command%`.

DSOAL's own log (`DSOAL_LOGLEVEL=2 DSOAL_LOGFILE=dsoal.log` added to the launch options) confirmed it was active. It
showed a single harmless warning at startup, `Listener3D::GetAllParameters Invalid DS3DLISTENER (… 0)`: the game
asks for the 3D listener's settings with a size field of 0, which DSOAL refuses once. Play isn't affected.

The `DSOAL+HRTF` variant, with Reloaded-II Linux's alsoft.ini for headphones, was tested with wired headphones
(Logitech G432 in the Deck's 3.5 mm jack, analog, so no headset surround processing). Music and effects were
clean, and sounds were placed clearly front/behind and left/right. On the Deck's own speakers HRTF sounds odd,
as expected: use the plain `DSOAL/Win32` variant there. Wired headphones are the better choice for HRTF; Bluetooth
adds latency and can drop to mono in headset mode.

Reloaded-II Linux now sets this up for Heroes: its game profile (`tsonic_win.exe.json`) prefers `winmm`, avoids
`dsound` (Repair moves older setups), and warns before installing IndirectSound's `dsound.dll`.
