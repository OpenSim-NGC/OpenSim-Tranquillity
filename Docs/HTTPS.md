# HTTPS

The grid server and the region server can serve HTTPS themselves, with a certificate from Let's Encrypt or any other
authority. Files as certbot writes them are used as they are, and a renewed certificate is picked up while the server
runs.

What HTTPS covers:

- The login (user name, password hash and the session's secrets) and the grid info page.
- The region's web traffic: capabilities, inventory, textures and meshes.
- URLs that scripts ask for with `llRequestSecureURL`. `llRequestURL` gives `http://` addresses in any case.

It does not cover the UDP traffic between viewer and region (movement, objects, local chat). The viewer protocol has no
encryption for that.

Start with the login. It is the part with the password, and nothing else on the grid has to change for it.

## 1. A certificate with certbot

You need a host name that points to the server, here `grid.example.org`. Authorities do not normally give certificates
for `localhost` or for addresses in a home network.

The servers should not run as root, and `/etc/letsencrypt` can be read by root only. The script
`Scripts/certbot-deploy-hook.sh`, which comes with both servers, copies the certificate to a folder that the group of
your OpenSim user can read. certbot runs it as root, for the first certificate and after every renewal, so install it
where only root can change it:

```sh
sudo install -m 755 Scripts/certbot-deploy-hook.sh /usr/local/sbin/opensim-certbot-hook

sudo certbot certonly --standalone -d grid.example.org \
    --deploy-hook "/usr/local/sbin/opensim-certbot-hook /etc/opensim/https opensim"
```

- `--standalone` needs port 80 free and open to the internet for a moment, now and at each renewal. If a web server runs
  there, use `--webroot -w /var/www/html` instead. If port 80 cannot be opened, use one of certbot's DNS plugins.
- `opensim` is the group of the user the servers run as.
- Take a folder for the copies that only root can change, such as `/etc/opensim/https`, not one in the home folder of
  the OpenSim user. The script makes it, and refuses one that belongs to another user.
- If a region server runs under another host name on the same machine, add it with a second `-d`.

For a certificate that certbot has already, run the script once by hand and put the same command in for the renewals:

```sh
sudo RENEWED_LINEAGE=/etc/letsencrypt/live/grid.example.org \
    /usr/local/sbin/opensim-certbot-hook /etc/opensim/https opensim
sudo certbot reconfigure --cert-name grid.example.org \
    --deploy-hook "/usr/local/sbin/opensim-certbot-hook /etc/opensim/https opensim"
```

Other programs that write PEM files work too. The certificate's file must hold the whole chain, not only the server's own
certificate: without the rest a viewer cannot tell who signed it and refuses the login.

## 2. Login over HTTPS

In `GridServer.ini` or `GridServer.HG.ini`:

```ini
[ServiceList]
    LLLoginServiceHttps = "8443/OpenSim.Server.Handlers.dll:LLLoginServiceInConnector"
    GridInfoServerHttps = "8443/OpenSim.Server.Handlers.dll:GridInfoServerInConnector"

[Network]
    https_listener = True
    https_port = 8443
    cert_path = "/etc/opensim/https"

[GridInfoService]
    login = https://grid.example.org:8443/
```

These lines are added to the ones that are there. The login on the public port goes on working, so nobody is locked out
while users change over. When all have changed, remove `LLLoginServiceInConnector` from `[ServiceList]` to end logins
without encryption. Leave `GridInfoServerInConnector`: region servers and other grids ask it.

Open port 8443 in the firewall, restart the grid server and check:

```sh
curl https://grid.example.org:8443/get_grid_info
```

This must show the grid info without `-k`. Then give out `https://grid.example.org:8443/` as the login address. Users who
have the grid in their viewer already must remove it and add it again with the new address.

## 3. Regions over HTTPS

In `RegionServer.ini`:

```ini
[Network]
    http_listener_ssl = true
    http_listener_sslport = 9001
    http_listener_cn = "grid.example.org"
    http_listener_cert_path = "/etc/opensim/https"
```

- `ExternalHostName` of every region of this server must be the name in `http_listener_cn`, and the certificate must be
  for it. An address such as `203.0.113.5` or `SYSTEMIP` does not work with a certificate for a name.
- Open port 9001 for TCP. The port in `http_listener_port` stays open as well: some services still use it.
- The grid server and the other region servers now call this region at an `https://` address. With their default
  settings (`NoVerifyCertChain` and `NoVerifyCertHostname` are true) they accept any certificate. Set both to false once
  every region has a certificate from a known authority.

For `llRequestSecureURL`, open one more port in the same section, with a number of its own:

```ini
    ExternalHostNameForLSL = "grid.example.org"
    https_listener = True
    https_port = 9002
    cert_path = "/etc/opensim/https"
```

Parts of the Hypergrid still take an address without `http://` or `https://` in front of it as `http://`. Write
addresses out in full, and test visits from and to other grids before you change a Hypergrid grid's public addresses.

## Renewals

Both servers look at the files once a minute. When there is a new certificate, new connections get it and the log says
`New certificate on port 8443`. Connections that are open stay open. If the new files cannot be used, the server keeps
the certificate it has and logs the reason: the key belongs to another certificate, the chain is not complete, the
certificate has run out, it is self signed while the old one was not, or it is for another host. To make such a change
on purpose, restart the server. A new certificate that leaves out some of the old names is used, with a warning.

`show certificates` on the console looks at the files at once and shows the names and the last day of each port's
certificate. The log has a warning once a day when a certificate is close to its end and was not renewed.

`sudo certbot renew --dry-run` tests whether certbot can renew. It does not run the deploy hook by default.

## Without an authority

For tests, `EnableRobustSelfsignedCertSupport` (grid server) and `EnableSelfsignedCertSupport` (region server) make a self
signed certificate at the start, `SSL/ssl/Robust.p12` or `SSL/ssl/OpenSim.p12`; give that file and its password in `cert_path` and `cert_pass`, or in
`http_listener_cert_path` and `http_listener_cert_pass`. Every user then has to set the viewer's debug setting
`NoVerifySSLCert`, which turns the check off for all grids. Do not ask that of the users of a public grid.

## When it does not work

| What you see | Reason |
| --- | --- |
| `holds no private key and there is no privkey.pem beside it` | Set `cert_key_path` or `http_listener_cert_key_path`, or give the folder. |
| `Access to the path ... is denied` | The server's user cannot read the files. Use the deploy hook and check the group. |
| `the certificate is for ..., not for ...` | `http_listener_cn` is not one of the certificate's names. |
| `main http cert CN doesn't match region External IP` | A region's `ExternalHostName` is not one of the certificate's names. |
| `holds the server's certificate without the one of the authority` or `curl` works with `-k` only | The file holds the server's certificate alone. Use `fullchain.pem`, not `cert.pem`. |
| `curl` says `wrong version number` | The port serves HTTP. Check `https_port` and the port in `[ServiceList]`. |
| The viewer says it cannot connect | Port 8443 is closed in the firewall, or the login address still has the old port. |
