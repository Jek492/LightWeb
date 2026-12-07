#!/bin/sh
# Crea il pacchetto .deb di LightWeb per Linux Mint / Ubuntu / Debian.
#   sh linux/build-deb.sh            -> linux/dist/lightweb_<versione>_all.deb
# Non serve compilare nulla: l'app è in Python e usa GTK e WebKitGTK del sistema.
set -e
cd "$(dirname "$0")"
VERSION=$(sed -n 's/^VERSION = "\(.*\)"/\1/p' lightweb/__init__.py)
ROOT=build/lightweb_${VERSION}_all
rm -rf build && mkdir -p "$ROOT/DEBIAN" "$ROOT/usr/lib/lightweb" "$ROOT/usr/bin" \
    "$ROOT/usr/share/applications" "$ROOT/usr/share/icons/hicolor/256x256/apps" "$ROOT/usr/share/icons/hicolor/48x48/apps"

cp -r lightweb "$ROOT/usr/lib/lightweb/"
find "$ROOT" -name '__pycache__' -prune -exec rm -rf {} +
cp lightweb/data/lightweb.png "$ROOT/usr/share/icons/hicolor/256x256/apps/lightweb.png"
cp lightweb/data/lightweb-48.png "$ROOT/usr/share/icons/hicolor/48x48/apps/lightweb.png"
# Permessi puliti anche se i sorgenti arrivano da un disco Windows (dove tutto risulta eseguibile)
find "$ROOT" -type d -exec chmod 755 {} +
find "$ROOT/usr" -type f -exec chmod 644 {} +

cat > "$ROOT/usr/bin/lightweb" <<'EOF'
#!/bin/sh
exec python3 -I -c 'import sys; sys.path.insert(0, "/usr/lib/lightweb"); from lightweb.app import main; sys.exit(main(sys.argv))' "$@"
EOF
chmod 755 "$ROOT/usr/bin/lightweb"

cat > "$ROOT/usr/share/applications/lightweb.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=LightWeb
GenericName=Browser web
Comment=Browser leggero, sincronizzato con LightWeb per Windows
Exec=lightweb %U
Icon=lightweb
Terminal=false
Categories=Network;WebBrowser;
MimeType=text/html;x-scheme-handler/http;x-scheme-handler/https;
StartupNotify=true
StartupWMClass=app.lightweb.LightWeb
Actions=new-window;private-window;

[Desktop Action new-window]
Name=Nuova finestra
Exec=lightweb

[Desktop Action private-window]
Name=Nuova finestra privata
Exec=lightweb --private
EOF

SIZE=$(du -sk "$ROOT/usr" | cut -f1)
cat > "$ROOT/DEBIAN/control" <<EOF
Package: lightweb
Version: $VERSION
Section: web
Priority: optional
Architecture: all
Depends: python3 (>= 3.10), python3-gi, python3-gi-cairo, gir1.2-gtk-3.0, gir1.2-webkit2-4.1, gir1.2-secret-1
Recommends: gstreamer1.0-plugins-good, gstreamer1.0-libav, gnome-keyring | kwalletmanager
Installed-Size: $SIZE
Maintainer: LightWeb <lightweb@localhost>
Description: Browser leggero basato su WebKitGTK
 LightWeb per Linux: schede, blocco annunci (EasyList), rifiuto automatico dei
 cookie, gestore delle password, temi e sincronizzazione di preferiti,
 impostazioni e cronologia con
 LightWeb per Windows tramite una cartella condivisa.
EOF

cat > "$ROOT/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
command -v update-desktop-database >/dev/null && update-desktop-database -q /usr/share/applications || true
command -v gtk-update-icon-cache >/dev/null && gtk-update-icon-cache -q -t /usr/share/icons/hicolor || true
EOF
chmod 755 "$ROOT/DEBIAN/postinst"

mkdir -p dist
dpkg-deb --root-owner-group --build "$ROOT" "dist/lightweb_${VERSION}_all.deb"
echo "Pronto: linux/dist/lightweb_${VERSION}_all.deb"
