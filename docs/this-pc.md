# This PC as a server

On a Mac, **Use This Mac** makes the computer a whole Servera of its own: a small Linux is set up in the background,
Servera is installed in it, and a project folder dropped on the window runs right there. It can be published to
everyone, and moved to a rented server later. The other way round, the Mac can join an installation as one more server
([Your own computer](https://github.com/servera-build/servera/blob/main/docs/guides/your-own-computer.md)).

This page is what we know about doing the same on Windows. **Nothing in the app does it yet, and we have not tried any of it
on Windows ourselves**: it is put together from the Mac's code, Microsoft's documentation and the reports of people who did.
Where something turns out otherwise, correct it here.

## The order

1. **The guide**, by hand and tested: [servera#249](https://github.com/servera-build/servera/issues/249), which Yuj100 has
   taken.
2. **A written plan** for one click, before its code. The [open questions](#open-questions) below belong in it.
3. **The helper and its screens.**

## The way: WSL2

A Linux distribution of our own in WSL2, on every edition of Windows, Home included. Hyper-V is not on Home.

What the server needs from it is all there on paper: Ubuntu 24.04 or 26.04, systemd, WireGuard, nftables and iptables, and
Docker Engine inside. [Issue 255](https://github.com/servera-build/servera/issues/255) reports a whole installation
running in it.

| | On the Mac (Lima) | On Windows (WSL2) |
|---|---|---|
| Setting up | Part of the app | `wsl --install --no-distribution`: needs an administrator, and usually a restart. Where WSL is there already, this table needs 2.5.4 or newer (`wsl --version`, `wsl --update`); one that does not know `--version` is older |
| The Linux | A cloud image in a virtual machine of its own | Ubuntu's `.wsl` file, checked against its SHA-256 ([list](https://github.com/microsoft/WSL/blob/master/distributions/DistributionInfo.json)), as a distribution of our own: `wsl --install --from-file … --name Servera --location … --no-launch` |
| Hidden | Nothing to see | WSL makes a Start menu entry and a Terminal profile while it installs, unless `/etc/wsl-distribution.conf` in the `.wsl` file turns `[shortcut]` and `[windowsterminal]` off. Later is too late: check Ubuntu's file and repack it, or remove both afterwards. It stays in `wsl --list` |
| Removing | `limactl delete` | `wsl --unregister`, which deletes everything at once and asks nothing |
| Staying on | The machine runs until it is stopped | **It stops about 15 seconds after the last Windows program lets go of it**, whatever runs inside |
| Processors, memory | For this machine | In `.wslconfig`, for all of the person's distributions together, and only after `wsl --shutdown` |
| Disk | For this machine | For this distribution (`--vhd-size`, `wsl --manage … --resize`) |
| Network | Its own | **Shared by all distributions**, Docker Desktop's too: ports, interfaces and firewall rules |
| The computer's files | Not in it | In it by default: `enabled=false` under `[automount]` and `[interop]` in `/etc/wsl.conf`, before anything is installed. Keep `systemd=true` under `[boot]` there. It counts after `wsl --terminate Servera` |

## What follows from that

- **Hold it open.** A hidden `wsl.exe -d Servera --exec sleep infinity` that the helper keeps running holds this one
  distribution up. The setting `instanceIdleTimeout` would do it for all of the person's distributions: do not touch
  `.wslconfig` without asking.
- **Look after it.** Somebody's `wsl --shutdown` stops Servera too, and after sleep WSL sometimes hangs or has no network
  ([WSL#12747](https://github.com/microsoft/WSL/issues/12747), [WSL#14005](https://github.com/microsoft/WSL/issues/14005)).
  Look every minute, as on the Mac, and give every call of `wsl.exe` a time limit: it can hang as well.
- **Never `wsl --shutdown`.** It stops the person's other distributions. `wsl --terminate Servera` ends ours, after Docker
  was stopped inside, so that databases close properly.
- **Ports.** Inside, Servera needs 80, 443 and 8080, and 8080 cannot be changed
  ([servera#254](https://github.com/servera-build/servera/issues/254)). Look whether they are free first and say what holds
  them. On the Mac, equal answers of `/healthz` inside and outside prove that the port is ours. Here they do not,
  as the Servera of another distribution would answer both: look whether our own `servera-server` container runs, and,
  once paired, whether `installation` in `http://127.0.0.1:8080/api/home` is the id the app knows.
- **No firewall from the installer.** It turns `ufw` on, whose rules would hold for the person's other distributions as well.
  Hence `--no-firewall` below.
- **The clock.** Ubuntu 24.04's `systemd-timesyncd` and WSL both set it, and it can run wrong
  ([WSL#42426](https://github.com/microsoft/WSL/issues/42426)). Turn the first one off in our distribution.
- **No sparse disk.** WSL itself calls it experimental, and there are reports of damaged disks.
- **Signing out** of Windows ends WSL that was started from the desktop. Say it as it is: it runs while you are signed in and
  the PC is awake, as on the Mac.

## What the helper does

A program of its own beside the app, started at sign-in, so that closing or updating the app does not stop the server.
It cannot be in the app's own MSIX package, since an update of a package waits for its programs or closes them. And what a
packaged program writes to `AppData` is deleted with it: keep the distribution, its mark and the copy of its keys elsewhere. How
the helper gets onto the PC belongs in the plan.

On the Mac it is `Host/` in [servera-build/ios](https://github.com/servera-build/ios), and
[mac.md](https://github.com/servera-build/ios/blob/main/docs/mac.md#a-whole-installation-on-this-mac) explains it. Two files
can be carried over almost as they are, as they decide things without touching a machine:

- `HostShared/HostProtocol.swift`: what the app may ask, and the status it reads.
- `HostShared/HostRole.swift`: what the Linux is (a home, a server of another installation, one that is moving) and what may
  be done with it. `ServeraMacTests/HomeMovedTests.swift` goes through it.

**Making an installation.** Every step looks whether it is done before it does it, so that a helper that was killed goes on:

1. Download Linux and check it.
2. Make the distribution, and write a mark outside it, before it first runs, that says that it holds an installation.
3. As root inside, in a systemd unit, so that it outlives the call that started it. The unit does not hold the distribution
   open, so start the `sleep infinity` above first, and expect to find an installation that was cut off halfway:

   ```bash
   curl -fsSL https://get.servera.build -o servera-get.sh && bash servera-get.sh --private --no-firewall --node-name <name> --yes
   ```
4. Wait until `http://127.0.0.1:8080/healthz` answers.
5. The app reads `SERVERA_SETUP_TOKEN` from `/opt/servera/.env`, makes the owner's account with `POST /setup`, and pairs as with
   any other installation ([Signing in](porting.md#signing-in)). It keeps a copy of that file with the PC's secrets: without its
   keys the installation's backups cannot be opened.

The dashboard is then at port 8080, and an app at `http://<app>.localhost` through port 80.

**Joining as a server.** `POST /nodes` with `{"name", "noPublicAddress": true}` answers with a `joinCommand`, which runs inside,
with `--no-firewall` added at its end. Nothing on the server side has to know that it is Windows
([A machine behind a router](https://github.com/servera-build/servera/blob/main/docs/guides/servers.md#a-machine-behind-a-router)).

**Removing.** The most dangerous button there is. Only when a person typed it; for an installation that is published, only after
it closed its addresses at Cloudflare; never while Servera is moving to another server; and never a distribution without our
mark.

> **Moving away.** An installation can move from a computer to a rented server. Afterwards the Linux on the PC is a server of that
> installation, and no longer its home. A helper that does not know this waits for a dashboard that is gone, or deletes
> a server with data. The first version that makes installations has to follow it (`VMLook` in `HostRole.swift`,
> [ADR 0115](https://github.com/servera-build/servera/blob/main/docs/adr/0115-moving-the-home.md)).

## Open questions

These decide whether one click can promise on Windows what it promises on a Mac. The plan has to answer them, with a try on a
real PC:

1. **Keeping apps from the PC and the home network.** On the Mac, a published app that is broken into reaches neither the Mac
   nor the network at home
   ([ADR 0114](https://github.com/servera-build/servera/blob/main/docs/adr/0114-apps-kept-from-the-mac-they-run-on.md)).
   Firewall rules inside do that there. In WSL2 the same rules would also cut off the person's other distributions, since
   the network is shared. And Microsoft says itself that a distribution
   [is not a security boundary](https://github.com/microsoft/WSL/blob/master/doc/docs/technical-documentation/security.md)
   towards Windows. Rules for our own containers alone may be enough for the network. What is left has to be said to the
   person before **Publish**, or publishing from a PC waits.
2. **Before anyone signs in.** After a restart by Windows Update the server is gone until someone does. Whether WSL can be started
   earlier, reliably, is not clear ([WSL#9231](https://github.com/microsoft/WSL/issues/9231)).
3. **Sleep.** What the apps and the connection do after sleep and after hibernation, on a laptop and on a desktop.
4. **Beside Docker Desktop.** Ports, and what a restart of either does to the other
   ([servera#255](https://github.com/servera-build/servera/issues/255)).
5. **How much it may take.** Without touching `.wslconfig`, a limit for Servera has to be set inside Linux.
6. **`.localhost` in browsers.** They ask `::1` first, and WSL may forward only `127.0.0.1`.

Two things to watch, not to begin with: [WSL containers](https://learn.microsoft.com/windows/wsl/wsl-container), which have
limits of their own but no systemd, and QEMU with the Windows Hypervisor Platform, which would be a machine of its own as on
the Mac.
