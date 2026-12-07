# LightWeb

Browser leggero per Windows, basato sul motore Chromium già presente nel sistema (Microsoft WebView2).
L'eseguibile pesa circa 4 MB.

## Funzioni
- **Schede** nella barra del titolo, rotellina di caricamento, chiusura col tasto centrale, Ctrl+Maiusc+T per riaprire l'ultima scheda chiusa
- **Trascina le schede** per riordinarle, fuori dalla barra per aprirle in una nuova finestra, o sulla barra di un'altra finestra per spostarle lì (anche dal menu col tasto destro). La pagina si sposta così com'è: video, moduli e accessi restano
- **Barra indirizzi** con suggerimenti da cronologia e preferiti, ricerca col motore scelto (Google di default)
- **Scudo**: blocco di annunci e tracker con le stesse liste predefinite di uBlock Origin e Brave (EasyList, EasyPrivacy, EasyList Italia e le liste uBlock filters, badware, privacy, quick-fixes, unbreak, con le direttive `!#include`, `!#if` e `$badfilter`) con regole per dominio, indirizzo parziale, tipo di risorsa e sito; filtri cosmetici applicati alla nascita della pagina; **scriptlet** (`sito##+js(...)`: json-prune, set-constant, abort-on-property-read, no-fetch-if e gli altri più usati), che tolgono anche gli spot inseriti nel lettore come su Netflix; spot di YouTube rimossi dal lettore. Attivabile per tutti i siti o solo per alcuni, con contatore degli elementi bloccati
- **Rifiuto automatico dei cookie**: sui banner dei cookie (OneTrust, Cookiebot, Didomi, iubenda, Quantcast, Usercentrics, Google e banner generici) preme da solo "Rifiuta" o "Solo necessari". Si attiva e disattiva dal menu dello scudo; si spegne anche sui siti con la protezione disattivata
- **Preferiti**: stella nella barra indirizzi (Ctrl+D), barra dei preferiti con cartelle, gestione, import ed export in HTML
- **Cronologia** con ricerca (Ctrl+H)
- **Download**: pannello con avanzamento, apertura del file o della cartella, cartella a scelta, opzione "chiedi dove salvare"
- **Import da Brave**: preferiti e cronologia, dal profilo installato o da una cartella di backup; preferiti anche da file HTML
- **Finestra privata** (Ctrl+Maiusc+N) e **schede in incognito** anche nelle finestre normali (Ctrl+Maiusc+P o tasto destro sul "+"), ripristino delle schede all'avvio, salvataggio delle password, prevenzione del tracciamento
- **Nuova scheda** con ricerca e **scorciatoie rapide** (aggiungi, modifica, trascina per riordinare)
- **Temi**: 14 predefiniti (Scuro, Chiaro, Mezzanotte, Nero OLED, Grafite, Foresta, Oceano, Vinaccia, Caffè, Prugna, Sabbia, Menta, Lavanda, Cielo) e **temi personalizzati** (nome, colore di sfondo e d'accento, il resto si ricava da solo); colore d'accento anche libero; **modalità notturna** per le pagine (Alt+N)
- **Icone nitide** nella Nuova scheda: oltre alla favicon da 16 px, LightWeb scarica l'icona grande del sito (apple-touch-icon, SVG) e la salva in `favicons\hd`
- **Audio delle schede**: altoparlante sulla scheda che suona, clic o Ctrl+M per silenziarla; menu col tasto destro sulle schede
- **Clic con la rotellina** o Ctrl+clic su un link: si apre in una scheda in background
- **Schede sempre attive**: le schede in background non vengono mai messe in pausa e i video (anche senza audio) continuano. All'avvio si carica solo la scheda visibile; volendo, nelle impostazioni le schede inutilizzate possono andare a riposo dopo un tempo a scelta
- **Aggiornamenti**: automatici, oppure Impostazioni → Informazioni → *Controlla aggiornamenti*
- **Impostazioni** (icona ⚙ accanto allo scudo): pagina iniziale, motore di ricerca (anche personalizzato con `%s`), protezione, download, privacy e cancellazione dei dati

## Linux (Mint, Ubuntu, Debian)
Versione separata in `linux/`: Python + GTK3 + WebKitGTK, con gli stessi temi, scudo, rifiuto dei cookie e menu ☰.

**Password** (Impostazioni → Password, anche dal menu ☰):
- custodite nel portachiavi del sistema (GNOME Keyring o KWallet, tramite libsecret), cifrate con la password di accesso al PC; nessun file in chiaro
- dopo un accesso compare la barra *Salvare la password?* (o *Aggiornare…* se è cambiata), con *Mai per questo sito*; anche negli accessi in due passaggi (prima il nome utente, poi la password)
- toccando il campo del nome utente o della password compare il menu con gli account del sito; nei moduli di registrazione propone una **password sicura**
- gestore: ricerca, mostra/copia (la password esce dagli appunti dopo un minuto), modifica, elimina, aggiungi a mano con generatore
- **import da CSV** di Brave, Chrome, Edge, Opera, Firefox, Bitwarden… (in Brave: `brave://password-manager/settings` → *Esporta password*) ed **export** in CSV
- **controllo delle password**: riutilizzate, deboli e violate (Have I Been Pwned: parte solo un pezzo dell'impronta SHA-1, mai la password)
- lo script che compila i moduli gira in un mondo JavaScript separato: la pagina non può chiedergli le password, che arrivano solo dopo un clic. Le password non si sincronizzano con gli altri PC
Si sincronizza con LightWeb per Windows (preferiti, scorciatoie, impostazioni, temi, cronologia; **non** le password) tramite una cartella condivisa (Syncthing, Nextcloud, Dropbox…): Impostazioni → Sincronizzazione, stessa cartella su tutti i PC.

**Installare il pacchetto:** scarica `lightweb_<versione>_all.deb` dalle [Releases](https://github.com/Jek492/LightWeb/releases) (quelle `linux-v…`) e poi
```sh
sudo apt install ./lightweb_1.1.0_all.deb
```

**Lavorare dai sorgenti:**
```sh
sudo apt install python3-gi python3-gi-cairo gir1.2-gtk-3.0 gir1.2-webkit2-4.1 gir1.2-secret-1 gstreamer1.0-plugins-good gstreamer1.0-libav
cd linux
python3 -m lightweb                         # avvia dai sorgenti
LIGHTWEB_DATA=/tmp/lw-prova python3 -m lightweb   # con un profilo di prova separato
sh build-deb.sh                             # crea linux/dist/lightweb_<versione>_all.deb
```
La versione è in `linux/lightweb/__init__.py`. I file condivisi con Windows (script dei cookie, pagina Nuova scheda…) si rigenerano da Windows con `linux/update-shared.ps1`.

## Compilare
```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish
```
Servono il .NET 8 Desktop Runtime e WebView2, già presenti su Windows 11.

## Installer e aggiornamenti
L'installer e gli aggiornamenti automatici usano [Velopack](https://velopack.io), con le versioni pubblicate su GitHub Releases.

**Una volta sola:**
1. Installa lo strumento: `dotnet tool install -g vpk`
2. Il repository delle versioni è https://github.com/Jek492/LightWeb (indirizzo in `Updater.cs` → `RepoUrl`)
3. Accesso a GitHub: `gh auth login` (GitHub CLI, `winget install GitHub.cli`). `release.ps1` usa quel login; in alternativa si può impostare la variabile `GITHUB_TOKEN`

**Ogni versione:**
```powershell
.\release.ps1 1.0.1 -Pubblica
```
La versione deve essere più alta della precedente. Senza `-Pubblica` crea solo `Releases\LightWeb.App-win-Setup.exe` per una prova in locale.

**Cosa succede da chi ha già LightWeb:** all'avvio, e poi ogni 6 ore, l'app controlla GitHub e scarica la nuova versione in background (si scarica solo la differenza). Nella barra compare *Aggiornamento pronto · Riavvia*: cliccando si riavvia subito e le schede vengono riaperte, altrimenti l'aggiornamento si installa alla chiusura.

**Link da dare ai nuovi utenti** (punta sempre all'ultima versione):
`https://github.com/<utente>/<repo>/releases/latest/download/LightWeb.App-win-Setup.exe`

Il programma viene installato in `%LOCALAPPDATA%\LightWeb.App` (senza permessi di amministratore), con collegamenti sul desktop e nel menu Start, e si disinstalla da Impostazioni → App. I dati dell'utente restano in una cartella separata e non vengono cancellati.

> Windows SmartScreen può mostrare "Windows ha protetto il PC" finché l'installer non è firmato con un certificato di firma del codice: basta cliccare *Ulteriori informazioni → Esegui comunque*.

## Dati
In `%LOCALAPPDATA%\LightWeb\`: `settings.json`, `bookmarks.json`, `history.db`, `downloads.json`, `favicons\`, `filters\`, `Profile\` (cookie, password, cache) ed `error.log`.
Con la variabile d'ambiente `LIGHTWEB_DATA` si usa un'altra cartella (per esempio per una versione portatile).

## Struttura
- `MainWindow.xaml(.cs)`: finestra del browser (schede, barra indirizzi, scudo, download, preferiti)
- `SettingsWindow.xaml(.cs)`: impostazioni
- `AdBlock/FilterEngine.cs`: motore di blocco annunci
- `Data/`: cronologia (SQLite), preferiti, cache delle icone dei siti, import da Brave
- `Downloads/DownloadManager.cs`: elenco dei download
- `Assets/LightWeb.ico`: icona
