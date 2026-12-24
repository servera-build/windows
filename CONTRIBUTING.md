# Contributing

- **Say what you take first**, in an [issue](https://github.com/servera-build/windows/issues), so that two people do
  not build the same thing. The first pull request is the frame everything else stands in: one person brings it.
- **Send a pull request** against `main`. Say what you tried it on (Windows version, processor, scaling), and add
  pictures of what changed, in light and dark.
- **Already have a port?** Send it as it is, as one pull request. It does not have to be finished: say
  what works and what does not yet.
- **English** in code, comments, commit messages and texts on screen.
- **Sign off your commits** with `git commit -s`: it certifies that you may submit the change under the
  [Apache License 2.0](LICENSE) ([Developer Certificate of Origin](https://developercertificate.org)).
  `git rebase --signoff main` signs off the commits you already have.
- **A new dependency** needs a licence that goes with Apache 2.0, and a line in the pull request about what it is for.
- **Never commit secrets**: signing certificates, device tokens, or the address of your own installation.
  `.gitignore` leaves the usual files out.

A change to the server, such as a missing API, goes to
[servera-build/servera](https://github.com/servera-build/servera).

Found a security problem? Do not open an issue: report it under **Security → Report a vulnerability**.
