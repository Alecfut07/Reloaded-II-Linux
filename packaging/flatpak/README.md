# Installing Reloaded-II Linux on a Steam Deck

CI builds a single-file bundle, `ReloadedIILinux-x86_64.flatpak`. You can download it from the `flatpak-bundle` artifact of a CI run, or from a `linux-v*` release.

## Install

Use Desktop Mode, and pick one of these two ways.

**Discover:** double-click the file and Discover opens to install it.

**Konsole:** this way skips Discover entirely, and it works even when Discover won't open:

```sh
flatpak install --user ~/Downloads/ReloadedIILinux-x86_64.flatpak
```

Run the same command again to update to a newer bundle.

## If Discover doesn't open

Discover sometimes keeps running in the background after you close its window. Until that hidden copy is gone, nothing opens Discover: not double-clicking a `.flatpak` file, and not its own icon. You can either:

- run `killall plasma-discover` in Konsole, then try again; or
- install with the Konsole command above instead.

Restarting the Deck also works, because it clears the hidden copy.

## Uninstall

```sh
flatpak uninstall --user io.github.Alecfut07.ReloadedIILinux
```

This doesn't delete your mods, settings and backups, because they live outside the Flatpak in `~/.local/share/ReloadedIILinux`.
