# Servera for Windows

The desktop app for [Servera](https://github.com/servera-build/servera), the self-hosted platform for apps and
databases: your projects in a window of their own, a folder dropped on it goes online, and the tray says when
something needs you.

**In the making:** a port of [Servera for Mac](https://github.com/servera-build/ios/blob/main/docs/mac.md). There is
nothing to install yet. Until then, the dashboard does everything in a browser, and
[the command line](https://github.com/servera-build/servera/blob/main/docs/guides/cli.md) runs on Windows.

## Building it

There are two pieces of work, and they do not wait for each other:

| | What it is | Start here |
|---|---|---|
| **The app** | Connects to a Servera that runs somewhere, and shows and changes what is on it | [Porting guide](docs/porting.md) |
| **This PC as a server** | Runs Servera on the PC itself, in WSL2, with one click | [This PC as a server](docs/this-pc.md), after [servera#249](https://github.com/servera-build/servera/issues/249) |

[Contributing](CONTRIBUTING.md) says how a change gets in. Say in an
[issue](https://github.com/servera-build/windows/issues) what you take before you begin.

`shared/` holds what every Servera app has in common. Do not edit it by hand: `scripts/sync.py` copies it from
the other repositories.

| File | Holds |
|---|---|
| `words.json` | The words for every state, their tones, and how times, sizes and counts are written, with cases to test against |
| `design-tokens.json` | The dashboard's colours, shadows, corners, type scale and motion |
| `demo.json` | Answers of a sample installation, for a demo and for tests |
| `leave.json`, `vectors.json` | What stays behind when a folder is packed, and the cases every packer has to answer alike |
| `logo.svg`, `icon-1024.png` | The mark and the app icon |

## License

Apache 2.0, as Servera itself.
