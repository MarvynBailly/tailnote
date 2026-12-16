#!/usr/bin/env bash
# Install or update the Tailnote hub as a systemd user service in WSL.
# Run from this folder inside WSL:  bash install.sh
# The vault lives in ~/tailnote/notes; the program is copied to ~/.local/share/tailnote-hub.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
app="$HOME/.local/share/tailnote-hub"
unit_dir="$HOME/.config/systemd/user"
port="${TAILNOTE_PORT:-8790}"

mkdir -p "$app" "$unit_dir" "$HOME/tailnote/notes" "$HOME/.config/tailnote-hub"
install -m 0644 "$here/tailnote_hub.py" "$app/tailnote_hub.py"
# An empty token file means no token. Put a token in it to require one.
[ -f "$HOME/.config/tailnote-hub/token" ] || : > "$HOME/.config/tailnote-hub/token"

cat > "$unit_dir/tailnote-hub.service" <<EOF
[Unit]
Description=Tailnote hub - notes sync over the tailnet
After=network-online.target tailscaled.service
Wants=network-online.target

[Service]
Type=simple
ExecStart=/usr/bin/python3 $app/tailnote_hub.py serve --port $port --token-file $HOME/.config/tailnote-hub/token
Restart=always
RestartSec=10
StartLimitIntervalSec=0
SyslogIdentifier=tailnote-hub

[Install]
WantedBy=default.target
EOF

systemctl --user daemon-reload
systemctl --user enable tailnote-hub.service >/dev/null
systemctl --user restart tailnote-hub.service
sleep 2
systemctl --user --no-pager status tailnote-hub.service | head -5
