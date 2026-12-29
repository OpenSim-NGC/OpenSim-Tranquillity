#!/bin/sh
# Gives a certificate of certbot (Let's Encrypt) to the grid and region servers, which do not run as root and
# cannot read /etc/letsencrypt. The servers look at the folder once a minute and need no restart.
#
# certbot runs this as root. Install it where only root can change it:
#
#   sudo install -m 755 certbot-deploy-hook.sh /usr/local/sbin/opensim-certbot-hook
#   sudo certbot certonly ... --deploy-hook "/usr/local/sbin/opensim-certbot-hook /etc/opensim/https opensim"
#
#   1st argument: the folder for the copies, which cert_path or http_listener_cert_path names. It and the folders
#                 above it must belong to root.
#   2nd argument: the group of the user the servers run as
#
# certbot runs it for the first certificate and after every renewal, with the folder of the certificate in
# RENEWED_LINEAGE. By hand, for a certificate that is there already:
#
#   sudo RENEWED_LINEAGE=/etc/letsencrypt/live/grid.example.org \
#       /usr/local/sbin/opensim-certbot-hook /etc/opensim/https opensim
set -eu

if [ $# -ne 2 ] || [ -z "${RENEWED_LINEAGE:-}" ]; then
    echo "usage: RENEWED_LINEAGE=<certbot's folder of the certificate> $0 <folder> <group>" >&2
    exit 2
fi
folder=${1%/}
group=$2

umask 022
mkdir -p "$folder"
# In a folder of another user, that user could turn root's writes to other files
if [ -h "$folder" ] || [ ! -O "$folder" ]; then
    echo "$0: $folder is a link or belongs to another user: name a folder that is not there yet, such as /etc/opensim/https" >&2
    exit 1
fi
chgrp "$group" "$folder"
chmod 750 "$folder"

# Complete new files take the place of the old ones, so a server never reads half a file
umask 077
key=
chain=
trap 'rm -f "$key" "$chain"' EXIT
key=$(mktemp "$folder/.new.XXXXXX")
chain=$(mktemp "$folder/.new.XXXXXX")
cat "$RENEWED_LINEAGE/privkey.pem" > "$key"
cat "$RENEWED_LINEAGE/fullchain.pem" > "$chain"
chgrp "$group" "$key" "$chain"
chmod 640 "$key" "$chain"
mv -f "$key" "$folder/privkey.pem"
mv -f "$chain" "$folder/fullchain.pem"
