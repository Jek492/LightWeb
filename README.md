# LightWeb

Browser leggero per Windows, basato sul motore Chromium già presente nel sistema (Microsoft WebView2).
L'eseguibile pesa circa 4 MB.

## Funzioni
- **Schede** nella barra del titolo, rotellina di caricamento, chiusura col tasto centrale, Ctrl+Maiusc+T per riaprire l'ultima scheda chiusa
- **Schede fissate** (tasto destro su una scheda → *Fissa scheda*): restano a sinistra, mostrano solo l'icona e si riaprono a ogni avvio. Dal menu della scheda anche *Nuova scheda a destra*, *Chiudi le schede a destra* e *Riapri la scheda chiusa*
- **Gruppi di schede** (tasto destro su una scheda → *Aggiungi a un nuovo gruppo* o *Aggiungi al gruppo*): etichetta colorata con nome davanti al gruppo e linea dello stesso colore sotto le sue schede. Clic sull'etichetta per comprimere o aprire il gruppo; tasto destro per nome, colore (9 colori), *Nuova scheda nel gruppo*, *Separa* e *Chiudi il gruppo*. Trascinando una scheda tra due schede di un gruppo ci entra, portandola fuori ne esce. I gruppi si riaprono con la sessione
- **Cerca nelle schede** (Ctrl+Maiusc+A o la freccia in alto a destra): elenco delle schede di tutte le finestre, filtrato per titolo o indirizzo, frecce e Invio per aprirne una, X per chiuderla
- **Video in una finestrella** (Picture-in-Picture, Alt+P o menu ☰): il video della pagina resta visibile sopra le altre finestre; di nuovo Alt+P per riportarlo nella pagina
- **Screenshot** (menu ☰ → *Screenshot*): della parte visibile (Ctrl+Maiusc+S) o della pagina intera, salvato in PNG nella cartella dei download e copiato negli appunti
- **Modalità lettura** (F9 o menu ☰): solo il testo e le immagini dell'articolo, con i colori del tema, carattere più grande o più piccolo e tempo di lettura; Esc per tornare alla pagina
- **Traduci la pagina** (menu ☰ → *Traduci in italiano*): la pagina si riapre tradotta con Google Traduttore; dallo stesso menu *Mostra la pagina originale*
- **Ctrl+Tab nell'ordine di uso**: tenendo premuto Ctrl si scorrono le schede dalla più recente (con l'elenco al centro), lasciandolo si apre quella scelta; Ctrl+PagSu/PagGiù per andare in ordine nella barra. **Anteprima** passando col mouse su una scheda: titolo, sito e miniatura della pagina
- **Vista divisa** (tasto destro su una scheda → *Affianca alla scheda aperta*, o menu ☰ → *Vista divisa*): due schede affiancate con una barra in mezzo da trascinare (doppio clic per tornare a metà); la barra indirizzi segue la pagina su cui si clicca. Dallo stesso menu *Inverti i lati* e *Chiudi la vista divisa*
- **Chiuse di recente** (menu ☰ → Cronologia): le ultime schede e finestre chiuse; Ctrl+Maiusc+T riapre anche una finestra intera, con le sue schede e i gruppi, dov'era
- **Password**: dopo un accesso LightWeb chiede se salvare (o aggiornare) la password; entrando nel campo propone gli account salvati per quel sito e, nelle registrazioni, una password sicura generata. Impostazioni → *Password*: ricerca, mostra/copia, modifica, aggiunta, siti "mai", import ed export CSV (Chrome, Brave, Edge, Firefox, Bitwarden) e **controllo** di password deboli, ripetute o trovate in violazioni note (Have I Been Pwned, inviando solo 5 caratteri dell'impronta). Il file è cifrato con il tuo account di Windows (DPAPI) e non viene mai sincronizzato; la pagina non vede mai l'elenco degli account
- **Estensioni di Chrome**: si aggiungono dal Chrome Web Store (aprendo la pagina dell'estensione compare l'invito ad aggiungerla, o incollando l'indirizzo in Impostazioni → *Estensioni*) o da una cartella spacchettata; pulsante nella barra con le finestrelle delle estensioni; attiva/disattiva, opzioni e rimozione nelle impostazioni
- **Scorciatoie di ricerca**: "yt gatti" nella barra indirizzi cerca su YouTube (anche w = Wikipedia, m = Maps, a = Amazon, gh = GitHub, r = Reddit…); si modificano in Impostazioni → *Motore di ricerca*
- **Informazioni sul sito** (clic sul lucchetto): connessione, permessi del sito (fotocamera, microfono, posizione, notifiche, appunti, download multipli, video in automatico) con *Chiedi / Consenti / Blocca*, popup e cookie del sito. I popup aperti senza un clic vengono bloccati, con l'avviso per consentirli
- **Browser predefinito** (Impostazioni → Generale): LightWeb si registra in Windows per link e file .html
- **Ripresa dopo un arresto**: se una pagina o il motore si bloccano, le schede si ricaricano da sole
- **Strumenti per sviluppatori** (F12, Ctrl+Maiusc+I), **sorgente della pagina** (Ctrl+U) e **gestione attività** del motore (Maiusc+Esc)
- **Trascina le schede** per riordinarle, fuori dalla barra per aprirle in una nuova finestra, o sulla barra di un'altra finestra per spostarle lì (anche dal menu col tasto destro). La pagina si sposta così com'è: video, moduli e accessi restano
- **Barra indirizzi** con suggerimenti da cronologia e preferiti, ricerca col motore scelto (Google di default)
- **Scudo**: blocco di annunci e tracker con le stesse liste predefinite di uBlock Origin e Brave (EasyList, EasyPrivacy, EasyList Italia e le liste uBlock filters, badware, privacy, quick-fixes, unbreak, con le direttive `!#include`, `!#if` e `$badfilter`) con regole per dominio, indirizzo parziale, tipo di risorsa e sito; filtri cosmetici applicati alla nascita della pagina; **scriptlet** (`sito##+js(...)`: json-prune, set-constant, abort-on-property-read, no-fetch-if e gli altri più usati), che tolgono anche gli spot inseriti nel lettore come su Netflix; spot di YouTube rimossi dal lettore. Attivabile per tutti i siti o solo per alcuni, con contatore degli elementi bloccati
- **Rifiuto automatico dei cookie**: sui banner dei cookie (OneTrust, Cookiebot, Didomi, iubenda, Quantcast, Usercentrics, Google e banner generici) preme da solo "Rifiuta" o "Solo necessari". Si attiva e disattiva dal menu dello scudo; si spegne anche sui siti con la protezione disattivata
- **Preferiti**: stella nella barra indirizzi (Ctrl+D), barra dei preferiti con cartelle, gestione, import ed export in HTML
- **Cronologia** con ricerca (Ctrl+H)
- **Download**: pannello con avanzamento, apertura del file o della cartella, cartella a scelta, opzione "chiedi dove salvare"
- **Import da Brave**: preferiti e cronologia, dal profilo installato o da una cartella di backup; preferiti anche da file HTML
- **Finestra privata** (Ctrl+Maiusc+N) e **schede in incognito** anche nelle finestre normali (Ctrl+Maiusc+P o tasto destro sul "+"), ripristino delle schede all'avvio, prevenzione del tracciamento
- **Nuova scheda** con ricerca e **scorciatoie rapide** (aggiungi, modifica, trascina per riordinare)
- **Temi**: 14 predefiniti (Scuro, Chiaro, Mezzanotte, Nero OLED, Grafite, Foresta, Oceano, Vinaccia, Caffè, Prugna, Sabbia, Menta, Lavanda, Cielo) e **temi personalizzati** (nome, colore di sfondo e d'accento, il resto si ricava da solo); colore d'accento anche libero; **modalità notturna** per le pagine (Alt+N)
- **Icone nitide** nella Nuova scheda: oltre alla favicon da 16 px, LightWeb scarica l'icona grande del sito (apple-touch-icon, SVG) e la salva in `favicons\hd`
- **Audio delle schede**: altoparlante sulla scheda che suona, clic o Ctrl+M per silenziarla; menu col tasto destro sulle schede
- **Clic con la rotellina** o Ctrl+clic su un link: si apre in una scheda in background
- **Schede sempre attive**: le schede in background non vengono mai messe in pausa e i video (anche senza audio) continuano. All'avvio si carica solo la scheda visibile; volendo, nelle impostazioni le schede inutilizzate possono andare a riposo dopo un tempo a scelta
- **Aggiornamenti**: automatici, oppure Impostazioni → Informazioni → *Controlla aggiornamenti*
- **Menu ☰**: nuova scheda, nuova finestra e finestra privata, zoom (− 100% +), schermo intero (F11, Esc per uscire), download, preferiti, cronologia, trova nella pagina, stampa e impostazioni, con le scorciatoie da tastiera accanto a ogni voce. Quando la pagina non è al 100% lo zoom compare nella barra indirizzi: un clic lo riporta al 100% (anche Ctrl+0)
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
La versione Linux ha ancora la sincronizzazione tramite cartella condivisa, ma LightWeb per Windows non la ha più: i due non si sincronizzano tra loro.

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
In `%LOCALAPPDATA%\LightWeb\`: `settings.json`, `bookmarks.json`, `history.db`, `downloads.json`, `favicons\`, `filters\`, `passwords.dat` (password, cifrate con DPAPI), `Extensions\` (estensioni spacchettate), `Profile\` (cookie, cache) ed `error.log`.
Con la variabile d'ambiente `LIGHTWEB_DATA` si usa un'altra cartella (per esempio per una versione portatile).

## Struttura
- `MainWindow.xaml(.cs)`: finestra del browser (schede, barra indirizzi, scudo, download, preferiti, cerca nelle schede, screenshot, Picture-in-Picture); `MainWindow.TabDrag.cs` trascinamento delle schede, `MainWindow.TabGroups.cs` + `TabGroup.cs` gruppi di schede, `MainWindow.Reader.cs` modalità lettura e traduzione, `MainWindow.TabSwitch.cs` Ctrl+Tab e anteprime, `MainWindow.Split.cs` vista divisa, `MainWindow.Closed.cs` chiuse di recente, `MainWindow.Passwords.cs` + `PasswordScript.cs` password, `MainWindow.Extensions.cs` estensioni, `MainWindow.SiteInfo.cs` informazioni e permessi del sito, `MainWindow.Tools.cs` ripresa dopo un arresto e strumenti per sviluppatori
- `SettingsWindow.xaml(.cs)`: impostazioni (`SettingsWindow.Passwords.cs`, `SettingsWindow.Extensions.cs`)
- `DefaultBrowser.cs`: registrazione come browser predefinito; `SingleInstance.cs`: un solo processo (i link aperti da altre app arrivano alla finestra già aperta)
- `AdBlock/FilterEngine.cs`: motore di blocco annunci
- `Data/`: cronologia (SQLite), preferiti, password (`PasswordStore.cs`), estensioni (`Extensions.cs`), cache delle icone dei siti, import da Brave
- `Downloads/DownloadManager.cs`: elenco dei download
- `Assets/LightWeb.ico`: icona
