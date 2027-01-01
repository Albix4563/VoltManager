<p align="center">
  <img src="src/VoltManager/wwwroot/images/project_logo.png" alt="Logo VoltManager" width="140" />
</p>

<h1 align="center">VoltManager</h1>

<p align="center"><strong>Gestisci batteria, prestazioni e consumi del PC Windows in un unico posto.</strong></p>

<p align="center">
  Cambia piano energetico in un clic, automatizza le situazioni tipiche di un portatile e tieni d’occhio CPU, GPU e memoria — senza scavare nelle impostazioni avanzate di Windows.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?logo=windows&logoColor=white" alt="Platform" />
  <img src="https://img.shields.io/badge/Architecture-x64-555555" alt="Architecture" />
  <img src="https://img.shields.io/badge/Lingue-IT%20%2F%20EN%20%2F%20ES%20%2F%20ZH-orange" alt="Languages" />
  <img src="https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white" alt=".NET" />
  <a href="https://albix4563.github.io/voltmanager-landing/"><img src="https://img.shields.io/badge/Sito%20ufficiale-albix4563.github.io%2Fvoltmanager--landing-512BD4?logo=globe&logoColor=white" alt="Sito ufficiale" /></a>
</p>

<p align="center">
  <a href="#sito-ufficiale">Sito ufficiale</a> ·
  <a href="#installazione">Installazione</a> ·
  <a href="#cosa-puoi-fare">Cosa puoi fare</a> ·
  <a href="#primo-avvio">Primo avvio</a> ·
  <a href="#disinstallare">Disinstallare</a> ·
  <a href="#risoluzione-dei-problemi">Problemi comuni</a>
</p>

---

## Sito ufficiale

Il sito ufficiale dell'app è **[https://albix4563.github.io/voltmanager-landing/](https://albix4563.github.io/voltmanager-landing/)** — fonte ufficiale per download, informazioni e novità su VoltManager.

---

## A chi è utile

VoltManager è pensato per chi usa un PC Windows (soprattutto un **portatile**) e vuole:

- **far durare di più la batteria** quando sei in mobilità;
- **avere più prestazioni** quando colleghi l’alimentatore o avvii un gioco;
- **vedere in tempo reale** quanto sta lavorando l’hardware;
- **automatizzare** le operazioni che di solito fai a mano nelle impostazioni di Windows.

Non serve essere esperti di sistemi: le funzioni automatiche sono opzionali e si possono disattivare in qualsiasi momento.

---

## Cosa puoi fare

### In pratica, giorno per giorno

| Situazione | Cosa fa VoltManager |
|---|---|
| Scolleghi il caricabatterie | Può passare da solo al piano di risparmio che hai scelto |
| Ricolleghi l’alimentatore | Ripristina il piano previsto per la rete elettrica |
| Avvii un gioco o un’app pesante | Applica il profilo o la modalità gaming associati |
| Guardi un film o fai un download lungo | Tiene il PC attivo senza cambiare in modo permanente i timeout di Windows |
| Chiudi la finestra | L’app resta nell’area di notifica e continua a lavorare in background |

### Funzioni principali

**Controllo energia**

- **Piani rapidi** — Risparmio, Bilanciato e Prestazioni dalla Home, dall’icona nell’area di notifica o dalla jump list della barra delle applicazioni.
- **Cronologia cambi piano** — mostra fino agli ultimi 500 eventi della sessione con origine, motivo ed esito, inclusi cambi automatici, manuali, esterni e tentativi non riusciti. La cronologia resta disponibile quando la finestra è nell’area di notifica e si azzera quando VoltManager viene chiuso o riavviato.
- **Comportamento su alimentazione / batteria** — regole separate per quando sei collegato alla corrente e quando sei a batteria.
- **Modalità gaming** — mantiene le prestazioni elevate e ti propone di tornare alla modalità automatica quando il carico cala.
- **Mantieni PC attivo** — evita sospensione e spegnimento dello schermo durante film, presentazioni o attività lunghe.

**Monitoraggio e desktop**

- **Dashboard hardware** — CPU, GPU, RAM, disco, frequenze e processi principali (quando i driver espongono i dati necessari).
- **Interfaccia multilingua** — italiano, inglese, spagnolo e cinese semplificato.

**Automazioni e strumenti**

- **Profili per app** — associa un programma a un piano energetico e ripristina quello precedente alla chiusura.
- **Regole CPU** — cambia piano quando il processore resta sotto o sopra certe soglie (con cooldown anti-rimbalzo).
- **Rilevamento app pesanti** — riconosce carichi impegnativi e può applicare il profilo adatto.
- **Azioni pianificate** — spegnimento, riavvio o sospensione dopo un intervallo o ogni giorno a un orario.
- **Parametri avanzati** — stato minimo/massimo CPU, boost e gestione energetica PCI Express (per chi li conosce).
- **Aggiornamenti integrati** — canali stable, preview e dev, con installazione silenziosa opzionale.

---

## Installazione

> 💡 **Download ufficiale:** la pagina ufficiale dell'app è [albix4563.github.io/voltmanager-landing](https://albix4563.github.io/voltmanager-landing/); i pacchetti ufficiali sono disponibili anche dalla pagina [Releases](../../releases).

### Installer (consigliato)

1. Apri [l’ultima release stabile](../../releases/latest), non la prima voce nell’elenco di tutte le release.
2. Scarica `VoltManagerSetup-<versione>.exe` dagli asset di quella release. Evita le release `-alpha` (Dev) e `-beta` (Preview) se vuoi la versione stabile.
3. Avvia l’installer e conferma il controllo account utente (UAC).
4. Apri **VoltManager** dal menu Start.

Il Setup mostra il canale del pacchetto incluso. Puoi usare quel pacchetto o scaricare Preview da GitHub; la scelta non cambia un canale di aggiornamento già salvato. Se il canale non era impostato, il Setup lo inizializza solo quando conosce il canale del pacchetto installato. Se manca WebView2, il bootstrapper incluso richiede Internet. Su un PC senza rete, segui la procedura [Installazione senza connessione](#installazione-senza-connessione).

Il log di installazione e aggiornamento si trova normalmente in `%APPDATA%\VoltManager\logs\setup-update.log`.

### Versione portable

1. Scarica `VoltManager-portable-<versione>-win-x64.zip` dall’[ultima release stabile](../../releases/latest).
2. Estrai **tutto** l’archivio in una cartella vuota in cui puoi scrivere, anche quando aggiorni la versione portable. Non serve cancellare le impostazioni personali.
3. Avvia `VoltManager.exe`.

> Non avviare l’app direttamente dallo ZIP: estraila prima in una cartella.

**Avvio con Windows:** richiede una cartella di installazione protetta. La versione portable continua a funzionare con avvio manuale; se la tua cartella non è adatta e vuoi l’avvio automatico, installa VoltManager con il Setup nella cartella proposta. Le registrazioni esistenti vengono ricontrollate all’apertura dell’app.

### Verificare il download

Da [Releases](../../releases) scarica anche `SHA256SUMS` dalla **stessa release** del file EXE o ZIP. Apri PowerShell nella cartella del download e sostituisci `NOME-ESATTO-DEL-FILE` con il nome del pacchetto:

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath '.\NOME-ESATTO-DEL-FILE'
```

Confronta l’hash di 64 caratteri con quello sulla riga del medesimo file in `SHA256SUMS`. Maiuscole e minuscole non contano. Se non coincide, non usare il file e scaricalo di nuovo dalla release ufficiale. La pipeline non firma i pacchetti generati: il checksum verifica che il file corrisponda all’hash pubblicato, ma non autentica il produttore e non è una firma Authenticode. La build controlla la firma del bootstrapper Microsoft incluso; questo non equivale a firmare VoltManager.

### Installazione senza connessione

1. Da un PC con Internet procurati i pacchetti VoltManager e i checksum dalla release scelta. Se mancano sul PC di destinazione, scarica anche [Microsoft .NET Framework 4.8 Offline Installer](https://support.microsoft.com/en-us/servicing/dotnetframework/2019/10/microsoft-net-framework-4-8-offline-installer-for-windows) e [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/it-it/microsoft-edge/webview2/), scegliendo **Programma di installazione autonomo Evergreen → x64** (Evergreen Standalone Installer), non il bootstrapper.
2. Trasferisci i file già verificati. Sul PC offline installa prima i prerequisiti mancanti e riavvia se richiesto. Per WebView2, [Microsoft spiega come installare il runtime per tutto il PC](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution#installing-the-runtime-as-per-machine-or-per-user).
3. Dal Setup dell’[ultima release stabile](../../releases/latest) scegli il **pacchetto incluso**, oppure estrai lo ZIP portable della stessa release e avvia l’app. L’opzione per scaricare **Preview (Beta)** richiede Internet.

---

## Requisiti di sistema

| | Minimo | Consigliato |
|---|---|---|
| Sistema | Windows 10 64 bit (1809+) | Windows 11 64 bit |
| Processore | x64 dual-core | 4 o più core logici |
| Memoria | 4 GB RAM | 8 GB o più |
| Schermo | 640×480 | 1280×720 o superiore |
| Spazio | ~250 MB | ~500 MB |
| Runtime | [WebView2 Runtime](https://developer.microsoft.com/it-it/microsoft-edge/webview2/) e .NET Framework 4.8 o successivo per il Setup e la Jump List | Versioni aggiornate |
| Account | Amministratore | Amministratore |

Windows 10 versione 1809 include originariamente .NET Framework 4.7.2: installa **.NET Framework 4.8** se non è già presente. [Tabella Microsoft delle versioni incluse in Windows](https://learn.microsoft.com/en-us/dotnet/framework/install/on-windows-and-server#windows-10). L’app e la portable includono il runtime .NET 8; non occorre installarlo separatamente. La Jump List (menu della barra delle applicazioni) usa comunque un componente .NET Framework 4.8.

**Perché serve l’amministratore?**  
VoltManager gestisce piani energetici, alcune operazioni di sistema e strumenti Windows che richiedono privilegi elevati.

**PC meno potenti**  
L’interfaccia si adatta da sola: su macchine con poca RAM o pochi core riduce effetti e frequenza di aggiornamento, ma automazioni e monitoraggio restano disponibili.

---

## Primo avvio

1. Scegli **lingua** e **tema**.
2. Controlla i **piani energetici** rilevati (se ne manca qualcuno, VoltManager può provarne a ripristinare i predefiniti di Windows).
3. Imposta cosa fare **con alimentatore** e **a batteria**.
4. Lascia attiva la **modalità automatica**, oppure scegli un piano a mano.
5. Attiva solo ciò che ti serve: avvio con Windows, regole e automazioni.

Suggerimento: inizia con le impostazioni base. Le automazioni avanzate si possono aggiungere dopo, quando hai chiaro cosa ti serve.

---

## Uso quotidiano

### Area di notifica

Di default, chiudere la finestra **non chiude** VoltManager: l’app resta nell’area di notifica (vicino all’orologio).

Mentre è ridotta a icona:

- la dashboard smette di aggiornare i grafici (meno consumo);
- regole, profili app, cambio piano e azioni pianificate **continuano a funzionare**.

Per uscire del tutto: clic destro sull’icona → **Esci**.  
Le azioni pianificate funzionano solo se VoltManager è in esecuzione (anche solo in background).

### Dove cambiare piano in fretta

- **Home** dell’app  
- **Menu dell’icona** nell’area di notifica  
- **Jump list** (clic destro sull’icona di VoltManager nella barra delle applicazioni)

---

## Disinstallare

- **Installer:** in Windows apri **Impostazioni → App → App installate** (su Windows 10, **App e funzionalità**), seleziona **VoltManager → Disinstalla** e segui le istruzioni. Il programma prova a rimuovere anche l’attività di avvio e i collegamenti creati dall’installer. Per impostazione predefinita conserva impostazioni (`settings.json` e `settings.json.bak`), cronologia della batteria e collegamenti del launcher. Seleziona **Elimina anche impostazioni e cronologia** per rimuovere i dati; i file personali e i piani energetici aggiuntivi possono restare. Se era attivo un piano gestito dall’app, il programma prova a riattivare il piano Bilanciato di Windows.
- **Portable:** disattiva **Avvio con Windows** nelle impostazioni di VoltManager, scegli **Esci** dall’area di notifica, poi elimina la cartella estratta. Se hai già eliminato la cartella, può rimanere l’attività `VoltManagerAutostart`: in **Utilità di pianificazione** verifica che punti alla tua copia portable prima di rimuoverla. Restano le impostazioni e la cronologia in `%APPDATA%\VoltManager` e i piani energetici di Windows. Più copie di VoltManager possono condividere quella cartella dati: fanne una copia prima di rimuoverla e non eliminarla se ne usi ancora una.

Se ti serve conservare il [log del Setup](#installer-consigliato), copialo prima di disinstallare.

---

## Privacy e rete

- Tutto resta **sul tuo PC**: non serve un account VoltManager.
- Dashboard, automazioni e cambio piano funzionano **offline**.
- Durante l’installazione, il bootstrapper scarica WebView2 da Microsoft se il runtime manca. Dopo l’installazione, VoltManager può usare Internet per **controllare e scaricare aggiornamenti** da GitHub, se la funzione è attiva.
- Nessun invio di telemetria o dati di utilizzo a servizi esterni (oltre agli aggiornamenti che scegli tu).

---

## Risoluzione dei problemi

### La finestra è vuota

Se VoltManager rileva che manca Microsoft Edge WebView2 Runtime, mostra **Scarica WebView2 da Microsoft** accanto a **Riprova**. Il pulsante apre la [pagina ufficiale Microsoft](https://developer.microsoft.com/en-us/microsoft-edge/webview2/): VoltManager non scarica né esegue l’installer. Installa il runtime e seleziona **Riprova**. Il bootstrapper richiede Internet; per installare senza connessione usa l’[installer autonomo Evergreen x64](#installazione-senza-connessione).

Per gli altri errori di apertura, inclusi i problemi temporanei alla riapertura dal tray, usa **Riprova**. Il messaggio generico non indica che il runtime sia assente.

### Una metrica mostra “N/D”

Alcune frequenze, metriche GPU o dati della batteria non sono disponibili su tutti i PC: dipende da hardware, driver e firmware. Le altre funzioni continuano a funzionare normalmente.

### Il piano energetico non cambia

- conferma il prompt di amministratore all’avvio;
- disattiva temporaneamente utility OEM (Lenovo Vantage, MyASUS, Armoury Crate, ecc.) che possono imporre un proprio profilo;
- attiva la **modalità automatica** per togliere un override manuale;
- riavvia VoltManager.

### L’app resta aperta dopo aver chiuso la finestra

È il comportamento previsto: **chiudi nell’area di notifica**.  
Puoi disabilitarlo nelle impostazioni, oppure usare **Esci** dal menu dell’icona.

### Dove sono impostazioni e log

| Cosa | Percorso |
|---|---|
| Impostazioni | `%APPDATA%\VoltManager\settings.json` |
| Copie prima di un’importazione | `%APPDATA%\VoltManager\settings-import-backups\settings-before-import-*.json` |
| Log | `%APPDATA%\VoltManager\logs\voltmanager.log` |
| Eventi di ripristino | `%APPDATA%\VoltManager\logs\supervisor-events.jsonl` |
| Report di crash | `%APPDATA%\VoltManager\crashes\crash-*.json` |

VoltManager salva una copia delle impostazioni prima di sostituirle con quelle di un backup. Per ripristinarla, apri **Impostazioni → Backup e diagnostica → Backup → Importa** e scegli la copia desiderata.

---

## Per sviluppatori

Dettagli tecnici per orientarsi nella codebase, estendere funzioni e compilare dal sorgente.

### Stack

| Componente | Tecnologia |
|---|---|
| App principale | WPF, .NET 8, WebView2, UI in `src/VoltManager/wwwroot` |
| Supervisor | Processo esterno .NET 8 (`src/VoltManager.Supervisor`) per restart limitato dopo crash |
| Installer | WPF `net48` (`src/VoltManager.Setup`) |
| Jump list helper | `net48` (`src/VoltManager.PlanSwitch`), eseguito non elevato |

### Prerequisiti

- Windows 10/11 x64
- .NET 8 SDK
- PowerShell 5.1+
- Node.js 21+ (test JS con glob quotati e verifica sintassi con `node --check`)
- Rete per restore NuGet e bootstrapper WebView2

### Struttura del codice

| Cartella (`src/VoltManager/`) | Ruolo |
|---|---|
| `Host/` | Ciclo di vita app, istanza singola, jump list, log, comandi remoti, ambiente WebView2 |
| `Shell/` | Finestra principale, area di notifica, hotkey globali, limiti finestra, risorse adattive |
| `WebView/` (`Rpc/`) | HostBridge, factory handler, cache/policy WebView2; in `Rpc/` interfaccia e dispatcher JSON-RPC |
| `Interop/` | P/Invoke Win32, struct native, query WMI e runner processi esterni |
| `Features/` | Moduli di dominio: `Gaming`, `Monitoring`, `Power`, `Settings`, `SystemTools`, `Updates` |
| `Models/` | Modelli impostazioni e dati condivisi |
| `Performance/` | Campionamento metriche, pressione risorse, trim memoria, controllo risorse WebView2 |
| `Reliability/` | Primitive resilienza, single-flight, monitor interno, policy eccezioni non gestite |
| `Localization/` | `LocalizationService`, `LanguageResolver` e risorse `.resx` native |
| `Windows/` | Finestra nativa `SchedulePowerActionWindow` |
| `wwwroot/` | UI web: `js/core`, `js/sections`, `js/i18n`, `css`; `js/main.js` è il punto di ingresso della dashboard |

Altri progetti e progetti di test:
- `src/VoltManager.Supervisor`: processo esterno che riavvia l'app con backoff e protezione anti crash-loop.
- `src/VoltManager.Setup`: installer/updater WPF `net48`.
- `src/VoltManager.PlanSwitch`: helper `net48` della jump list senza UAC aggiuntivo.
- `src/Shared`: sorgenti condivisi, collegati in `VoltManager` e `VoltManager.Setup`; `NamedObjects.cs` anche in `VoltManager.Supervisor`.
- `tests/VoltManager.Tests`: test xUnit dell'app principale e del supervisor.
- `tests/VoltManager.Setup.Tests`: test xUnit `net48` dell'installer.
- `tests/VoltManager.WindowsHarness`: harness eseguibile per `ui-smoke`, `deterministic` e `tray-lifecycle`.

File collegati tra progetti tramite `<Compile Include ... Link=...>`:
- In `src/VoltManager.Setup/VoltManager.Setup.csproj`: `src/VoltManager/Host/VoltManagerArtifacts.cs`, `src/VoltManager/Features/Updates/UpdateSessionProtocol.cs`, tutti i file di `src/Shared`.
- In `src/VoltManager/VoltManager.csproj`: tutti i file di `src/Shared`.
- In `src/VoltManager.Supervisor/VoltManager.Supervisor.csproj`: `src/Shared/NamedObjects.cs`.
- In `src/VoltManager.PlanSwitch/VoltManager.PlanSwitch.csproj`: `src/VoltManager/Host/RemoteCommandProtocol.cs`.

Aggiungere, spostare o rinominare questi file richiede di aggiornare i relativi `.csproj`; per quelli collegati all'installer anche l'elenco dei percorsi in `.github/workflows/ci.yml`.

I namespace seguono le cartelle (`Features/Power` → `VoltManager.Features.Power`), con una sola eccezione: `App` e i suoi file partial in `Host/` restano in `VoltManager`. La logica delle funzioni sta in classi con dipendenze passate dal costruttore, non in partial di `MainWindow` o `App`, e `Features/Gaming` non dipende da `Features/Power`. Namespace e dipendenza sono verificati da `tests/VoltManager.Tests/FeatureDependencyBoundaryTests.cs`.

### Moduli JavaScript

- I file in `wwwroot/js` sono moduli ES nativi, senza bundler. Fa eccezione `theme.js`, script classico caricato nell'`<head>` per applicare il tema prima del primo disegno.
- Importare un modulo non ha effetti: ogni sezione esporta una funzione `init…()`. `js/main.js` le chiama nell'ordine dell'elenco `startup`, che conta: decide l'ordine di eventi, impostazioni e ciclo di vita. Per una nuova sezione importa la sua `init…()` e aggiungila lì.
- I moduli comunicano con `import`/`export`. Le sole globali `window.*` sono quelle lette da host C#, harness e `theme.js`, elencate in `js/core/host-globals.js` e pubblicate con `publish(...)`, che rifiuta ogni altro nome.
- Ogni modulo ha un solo URL, senza `?v=`: con due URL diversi il browser lo caricherebbe due volte. Dopo un aggiornamento la cache su disco viene svuotata da `WebView/WebViewBuildCache.cs`.
- Timer, polling e ascoltatori legati a una vista si registrano con `installLifecycle().register(...)` (`js/core/lifecycle.js`), così si fermano quando si cambia vista. La finestra nascosta va gestita nel modulo (`document.hidden`, `getResourceProfile()`), come in `js/sections/monitoring/processes.js`.
- Lo store delle impostazioni e le azioni di monitoraggio usate da più viste vivono in `js/shared/`. Il pannello di recupero e i selettori degli editor rimangono in `js/sections/settings/settings-recovery.js`.
- I tre editor dei piani (`plan-catalog.js`, `timeouts.js`, `advanced-params.js`) si caricano solo al bisogno da `js/shared/power-editor-loader.js`: non importarli in modo statico da codice eseguito all'avvio.
- I test importano i moduli reali con `installBrowser()` di `tests/helpers/browser-env.mjs`; `tests/module-graph.test.mjs` verifica import senza effetti, globali e caricamento al bisogno.

### Aggiungere una RPC

1. Nel file `*RpcHandler.cs` che implementa `IBridgeRpcHandler`, aggiungi il nome in `RegisteredMethods` e gestiscilo nello `switch` di `HandleAsync` (esempio reale: `setCloseToTray` in `src/VoltManager/Features/Settings/SettingsRpcHandler.cs`).
2. `src/VoltManager/WebView/BridgeHandlerFactory.cs` (e `.Services.cs`) istanzia gli handler; la mappa di `src/VoltManager/WebView/Rpc/BridgeRpcDispatcher.cs` viene derivata automaticamente da `handler.Methods`.
3. Dal frontend chiama `Host.call('nomeMetodo', { ... })` (`src/VoltManager/wwwroot/js/core/bridge.js`). Non esiste una tabella di timeout per metodo: il default è 120000 ms, sovrascrivibile con il terzo argomento `{ timeoutMs }` (`0` per nessuna scadenza).
4. Aggiorna gli inventari e i test: `tests/VoltManager.Tests/BridgeContractInventoryTests.cs`, il file `*RpcHandlerTests.cs` dell'handler (es. `tests/VoltManager.Tests/SettingsRpcHandlerTests.cs`) e `tests/bridge-contract.test.mjs`.

### Aggiungere un'impostazione

Esempio di riferimento: `CloseToTray` (`closeToTray`).
1. Aggiungi proprietà con `[JsonPropertyName]` e valore di default in `src/VoltManager/Models/AppSettings.cs`.
2. Aggiungi la normalizzazione in `src/VoltManager/Models/AppSettings.Normalization.cs` se il campo richiede vincoli o fallback.
3. `DeepClone()` in `AppSettings.cs` usa `MemberwiseClone()`: tipi valore e `string` sono già copiati, ma per nuovi oggetti o liste mutabili aggiungi la copia esplicita.
4. Esponi o estendi la RPC in `*RpcHandler.cs` (es. `setCloseToTray` in `SettingsRpcHandler.cs` con `_settings.Update(...)`).
5. Aggiungi il controllo in `src/VoltManager/wwwroot/index.html` (es. `#toggle-tray`) e la logica in `src/VoltManager/wwwroot/js/sections/settings/` (es. `preferences-tools.js`).
6. Aggiungi le chiavi tradotte nelle 4 lingue (vedi [Traduzioni](#traduzioni)) e aggiorna i test (`SettingsRpcHandlerTests.cs` e `BridgeContractInventoryTests.cs` se nuova RPC).

### Traduzioni

- UI web: `src/VoltManager/wwwroot/js/i18n/core/{it,en,es,zh}.js` e `src/VoltManager/wwwroot/js/i18n/sections/<sezione>/{it,en,es,zh}.js` (`automations`, `monitoring`, `overview`, `power-plans`, `settings`, `system-tools`).
- Colloca una chiave nel catalogo della sezione che la usa; per i testi condivisi usa il catalogo comune quando appropriato. Il namespace usato dai chiamanti non dipende dal file: ogni coppia namespace/chiave deve avere un solo proprietario per lingua.
- Stringhe native (tray, finestre WPF, dialoghi): `src/VoltManager/Localization/NativeStrings.resx` (EN), `.it.resx`, `.es.resx`, `.zh-Hans.resx`.
- Test di parità chiavi, testi non vuoti e placeholder: `tests/i18n-contract.test.mjs` e `tests/VoltManager.Tests/LocalizationContractTests.cs`.

### Build e test

```powershell
# Compilazione soluzione (0 warning: TreatWarningsAsErrors attivo)
dotnet build VoltManager.sln -c Release

# Pacchetti portable self-contained + installer (o solo portable con -SkipInstaller)
.\build.ps1
.\build.ps1 -SkipInstaller

# Test .NET
dotnet test tests/VoltManager.Tests/VoltManager.Tests.csproj -c Release --no-build
dotnet test tests/VoltManager.Setup.Tests/VoltManager.Setup.Tests.csproj -c Release --no-build

# Test JS (glob quotati per PowerShell 5.1, richiede Node.js 21+)
node --test "tests/*.test.mjs" "tests/web/*.test.js"

# Verifica sintassi di tutti i file JS (ricorsiva)
Get-ChildItem src\VoltManager\wwwroot\js -Recurse -Filter *.js -File | ForEach-Object {
    node --check $_.FullName
    if ($LASTEXITCODE -ne 0) { throw "Sintassi non valida: $($_.FullName)" }
}

# Harness Windows: esegui in sequenza, mai in parallelo
dotnet run --project tests/VoltManager.WindowsHarness -c Release --no-build -- --mode ui-smoke --output TestResults/ui-smoke
dotnet run --project tests/VoltManager.WindowsHarness -c Release --no-build -- --mode deterministic --output TestResults/resource-validation
```

Dopo modifiche al C# lancia anche `.\build.ps1 -SkipInstaller`: i pacchetti si compilano senza la costante `VOLTMANAGER_VALIDATION_HOOKS`, e un errore in quella variante non compare con `dotnet build`.

Gli scenari `--mode tray-lifecycle` richiedono un desktop usa e getta e girano solo in CI (`.github/workflows/ci.yml`).
Ogni push su `Dev` (oltre a `Preview` e `main`) avvia CI e pubblica una release GitHub tramite `.github/workflows/release.yml` (prerelease `-alpha` su `Dev`, salvo commit con prefisso `[diagnostics-only] `).

### Note operative

- Istanza singola (mutex + eventi nominati).
- Supervisor con backoff, jitter, budget temporale e protezione anti crash-loop.
- Jump list tramite `VoltManagerPlanSwitch.exe` senza secondo UAC se l'app è già aperta.
- Avvio con Windows: attività pianificata `VoltManagerAutostart` con privilegi elevati.
- I piani energetici sono gestiti tramite GUID (`powercfg`), non tramite nomi localizzati.
