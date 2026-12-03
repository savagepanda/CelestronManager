# Security

OpenGoTo moves motorised equipment and runs a small web server on your network, so security problems matter. Thanks for reporting them responsibly.

## Reporting

Please **don't open a public issue** for a security problem. Use GitHub's private reporting instead: the repository's **Security** tab → **Report a vulnerability**. Include what an attacker could do, how to reproduce it, and the version or commit.

You should get a reply within a week. Once a fix is released, the report will be credited unless you'd rather not be named.

## What's in scope

- The server and the desktop app's phone remote: the key checks on telescope pages and the admin page, the HTTPS setup, and anything reachable from the network.
- The local certificate authority the phone is asked to trust. It is limited to local network addresses and `.local` / `.lan` / `.home.arpa` names; a way around that limit is a serious bug.
- Anything that could move a telescope without the key, or past its GoTo limits, or towards the Sun without the warning.

## How it's meant to be used

OpenGoTo is built for a home or field network you trust. Each telescope page needs its own key, but don't expose the server's ports to the internet. If you need remote access, use a VPN such as Tailscale or WireGuard.
