# Reaching OpenBook from outside the office

Two kinds of people reach OpenBook from outside the office, and they need different things:

- **Your own people** sign in and do the books. They need the whole of OpenBook, but nobody else should even see its sign-in page.
- **Customers, donors and payment services** open the links OpenBook sends (the customer portal, payment and "View invoice" links, donation pages) and post payment webhooks. They need a handful of pages, from anywhere, and never sign in.

So keep them apart. Your own people come in over a **private network** (a VPN), so the sign-in page never faces the internet. Customers come in through a **tunnel or proxy to OpenBook's public port**, which answers their pages and nothing else. A server whose only outside users are your own people needs only the first half. One with no outside users needs neither.

This guide is for OpenBook Server: Docker, or a server installed some other way. Server for Windows works the same way, and has a step-by-step helper for Tailscale and Funnel, **OpenBook Server - Reach from outside** in its Start menu ([windows-server.md](windows-server.md#reaching-it-from-outside-the-office)), which does what the Tailscale sections below describe. OpenBook Desktop can only be reached from its own computer. The basics (HTTPS, forwarded addresses, approved devices) are in the server guide's [Reaching OpenBook from the internet](server.md#reaching-openbook-from-the-internet).

## The public port

`OpenBook:PublicPort` (in Docker, `OpenBook__PublicPort`) is a second port OpenBook listens on. It answers:

| Path | What it is |
|---|---|
| `/portal/…` | The customer portal and its invoices, estimates and saved card |
| `/pay/…` | Payment links and the pages customers come back to after paying |
| `/view/…` | "View invoice" links in emails and texts |
| `/give`, `/give/thanks` | Online giving |
| `/hooks/stripe`, `/hooks/paypal`, `/hooks/square` | Payment providers' webhooks (posted only) |
| `/reach` | The connection check below |
| Styles, scripts, fonts and icons | The files those pages use |

Anything else on that port is "Not found.", the sign-in page and the API included. Nobody is signed in there, whatever their browser sends. The ordinary port is unchanged and still answers everything.

The public port is plain HTTP: the tunnel or proxy in front of it gives customers HTTPS. Never forward or publish the ordinary port to the internet, only the public one.

How to set it:

- **Docker, with the compose file**: it's already set to `8081` and isn't published on the computer, so only the other containers in the file can reach it, the Cloudflare one below among them.
- **Docker without the compose file, or a server installed another way**: set `OpenBook__PublicPort=8081`. OpenBook listens on it as well as on the addresses in `ASPNETCORE_URLS` or `ASPNETCORE_HTTP_PORTS`, on the same host as the first of those: every address in a container, only the computer itself when OpenBook listens on `localhost` (right for a tunnel or proxy on the same computer).
- **Server for Windows**: `"OpenBook": { "PublicPort": 8081 }` in `settings.json` in its folder, then restart the service.
- **With `Kestrel:Endpoints` in the settings**: those are the only addresses OpenBook listens on, so add one on the public port yourself.

OpenBook won't start if the public port is one it already listens on for everything. **Settings → System → Reaching OpenBook from outside** says whether it's listening on the public port.

## Your own people: a private network

With a private network, OpenBook is only reachable from devices you've added to it. A stolen password is then no use to someone who isn't on your network. Add the trusted devices rule (approved passkeys, in the server guide) and a stolen password is no use even to someone who is.

### Tailscale

Tailscale connects your devices into a private network (a tailnet). Its free plan covers a small office. [Headscale](https://headscale.net) is a self-hosted coordination server that the same Tailscale apps can use, if you'd rather not depend on Tailscale's own.

**With the compose file:**

1. In Tailscale's admin console, under **DNS**, turn on MagicDNS and HTTPS certificates. Under **Settings → Keys**, make an auth key.
2. Beside `docker-compose.yml`, put the key in a file named `.env`: `TS_AUTHKEY=tskey-auth-…`.
3. `docker compose --profile tailscale up -d`. The `tailscale` service joins your tailnet as `openbook`, and gives OpenBook an HTTPS address, `https://openbook.<your tailnet>.ts.net`, using `compose/tailscale/serve.json`.
4. Believe forwarded addresses from the compose network only. Look up its subnet with `docker network inspect openbook_default` (under `IPAM`, `Config`; the network is named after the compose file's folder) and set `OpenBook__TrustedProxies` to it in `docker-compose.override.yml` ([server guide](server.md#your-own-settings)), for example `"172.18.0.0/16"`. Then `docker compose up -d` again.
5. Install Tailscale on each person's computer and phone, sign them in to your tailnet, and open the address.

**Without Docker**, install Tailscale on the server and run `tailscale serve --bg 8080` (the ordinary port: `5190` for Server for Windows). It gives the same kind of address. `tailscale serve` connects to OpenBook from the server itself, so set `OpenBook__TrustedProxies` to `127.0.0.1`.

Then:

- **Use the tailnet address everywhere**, in the office too (with Tailscale running there as well). A passkey works only at the address it was made at.
- **Check the address OpenBook sees.** Under **Settings → Sign-in and two-factor → Trusted devices**, it should be your device's tailnet address (`100.x.y.z`), not the Tailscale container's.
- **Choose a trusted devices rule.** **Only approved devices, everywhere** is the strongest. If every device on your tailnet is the business's, you can list the tailnet, `100.64.0.0/10`, as a trusted network instead, so people sign in there as they do in the office.
- **Single sign-on** redirects to the address shown on **Settings → Sign-in**: register the tailnet address with your identity provider.

### WireGuard or your router's VPN

A WireGuard server, or the VPN built into many office routers, puts people at home on the office network. OpenBook then sees them at an address in the VPN's range, so list that range as a trusted network, or choose **Only approved devices, everywhere**. Passkeys need HTTPS: give OpenBook a name and certificate on the office network as in the server guide's [HTTPS behind a reverse proxy](server.md#https-behind-a-reverse-proxy).

### With only a browser: the outside port

If installing something on each device is too much, your own people can come in from the internet through a tunnel to a door made for that: `OpenBook:OutsidePort` (in Docker, `OpenBook__OutsidePort=8082`). It answers the whole of OpenBook, sign-in page included, but always asks for an approved device (a passkey an administrator has approved), whatever the trusted devices rule says. For a computer that can't make a passkey, an administrator can tick **From the internet, also accept a password with a two-factor code** under **Settings → Sign-in and two-factor → Trusted devices** (with **Any device** chosen): a password with a code from the person's authenticator app then gets in there too, and passkeys added that way still wait for approval. Wrong passwords there never lock anyone out elsewhere, an API key works only with an address list, and first-time setup and `/healthz` aren't there.

Point the tunnel's address for your own people, such as `books.example.com`, at that port. **Never point one at the ordinary port.** Set `OpenBook__TrustedProxies` to the tunnel, as below, so OpenBook sees each person's own address. Approve the first device from the office, under **Settings → Sign-in and two-factor → Trusted devices**. The tunnel's company (Cloudflare) can read what passes; a private network is still the more private way.

## Customers: a tunnel to the public port

Customers' links have to open for anyone, so they need a public address. Point that address at the public port and nothing else.

### Cloudflare Tunnel

A Cloudflare Tunnel connects out from your server to Cloudflare, which gives the public address HTTPS, so no port is opened on your router. It needs a domain managed by Cloudflare. Cloudflare decrypts what passes through the tunnel: customers' pages, invoice PDFs and webhooks. If that isn't acceptable for your business, use your own proxy (below).

On Server for Windows, the helper can set this up for you ([With only a browser, through Cloudflare](windows-server.md#with-only-a-browser-through-cloudflare)). With Docker:

1. In Cloudflare's Zero Trust dashboard, under **Networks → Tunnels**, create a tunnel and choose Docker. Copy its token.
2. Beside `docker-compose.yml`, put it in `.env`: `CLOUDFLARE_TUNNEL_TOKEN=…`.
3. In the tunnel's settings, add a public hostname such as `pay.example.com` with the service `http://openbook:8081`. Never use `8080`, the ordinary port that signs people in.
4. `docker compose --profile cloudflare up -d`.
5. Set `OpenBook__TrustedProxies` to the compose network's subnet, as in step 4 of Tailscale above, so rate limits count each customer's own address.

Without Docker, install `cloudflared` on the server and use the service `http://localhost:8081`, with `OpenBook__TrustedProxies` set to `127.0.0.1`.

### Your own proxy

If you'd rather nobody else decrypted the traffic, run your own HTTPS proxy and forward port 443 on the router to it. Make it pass requests to the public port only. With [Caddy](https://caddyserver.com), which gets its certificate by itself, the whole configuration is:

```
pay.example.com {
    reverse_proxy localhost:8081
}
```

Set `OpenBook__TrustedProxies` to the address Caddy connects from (`127.0.0.1` on the same computer).

### Tailscale Funnel

Tailscale Funnel can publish a port of a tailnet device to the internet. If you use it for customers, publish the public port (`8081`), never the ordinary one, on a Funnel port of its own (443, 8443 or 10000) so the tailnet-only address stays as it is. On the server: `tailscale funnel --bg --https=8443 http://127.0.0.1:8081`, which gives customers `https://<computer>.<tailnet>.ts.net:8443`; Funnel's relays don't decrypt it, and the public name points at them, not at your office. The first time, Tailscale may ask an admin of the tailnet to allow Funnel. Server for Windows's helper does this for you.

### Then

1. Under **Settings → Online payments**, set **Public address of OpenBook** to the public address, for example `https://pay.example.com`. If you send "View invoice" links, also set **Address customers open OpenBook at** under **Settings → Email** (it defaults to the online payments one).
2. Give the payment providers the webhook addresses there: `https://pay.example.com/hooks/stripe`, `/hooks/paypal` or `/hooks/square`.
3. Run the connection check (below).

## Checking it

**Settings → System → Reach from outside** takes you through what's left once the tunnel is up (customers' links, passkeys and approved devices) and has the same check. **Settings → System → Reaching OpenBook from outside** shows the public port, how forwarded addresses are believed, who may sign in, and the address in customers' links. **Check the address** opens `/reach` at that address from the server, the way a customer's browser would, and says what came back:

| It says | What it means |
|---|---|
| reaches OpenBook's public port | All's well: customers' links and webhooks work there, and nothing else answers. |
| reaches the whole of OpenBook, sign-in included | The tunnel or proxy points at the ordinary port. If your own people come in privately, point it at the public port. |
| is on a private or local network | The name leads to an address on your own network, so customers elsewhere can't open it. |
| This is a Tailscale address | A `….ts.net` address, opened through the server's own tailnet: the check shows OpenBook answers there, but can't see it as the internet does. Whether customers reach it is Funnel's setting (`tailscale funnel status`; Server for Windows's helper checks it). |
| isn't found, nothing answered, didn't answer | The name, the DNS record or the tunnel isn't right yet, or the tunnel isn't running. |
| The HTTPS certificate … wasn't accepted | Customers' browsers would warn them too. |
| sends browsers on to | The address redirects. Use the address it sends them to. |
| Something answered, but not this OpenBook | The tunnel or proxy points at something else, or at another copy of OpenBook. |
| It isn't HTTPS | Browsers call the page not secure, and online payments and passkeys need HTTPS. |

The check goes out through the server's own internet connection. A tunnel that works from outside but not from the server itself, which some routers do with their own public address, shows up as not answering.

## What stays private

On the public port, these are "Not found." Your own people reach them over the private network:

- signing in, the whole app and the API;
- invitation links (sent at the address of the person inviting, so invite people while you're on the private address, and have them join the private network first);
- the capture page on phones (**Time → Capture on a phone**), which signs in, so the phone needs to be on the private network;
- the single sign-on return address.

Programs that use API keys from outside the private network need the ordinary port behind an HTTPS proxy. Give each key an address list (**Only from these addresses**), as in the server guide.
