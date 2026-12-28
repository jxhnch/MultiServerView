`scrcpy-server-v5.2` is the unchanged server of [scrcpy](https://github.com/Genymobile/scrcpy) 5.2 (release file, Apache License 2.0, see `LICENSE`).

SHA-256: `24c077cb675b72adfa759e9d46a561585201a999fba172e196de85c71aae7e56`

It is embedded in the app and copied to `/data/local/tmp` of the device while the live screen is open. The protocol between client and server changes with every version: for an update replace the file and change the version and the checksum in `ScrcpySession.cs`, then compare `ui/src/scrcpy.ts` with the new sources.
