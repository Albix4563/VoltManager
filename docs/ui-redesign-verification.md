# T10: verifica finale del redesign

Destinazione: `ui/clean-redesign`. Matrice grafica con dati fittizi, senza app o profilo Windows reale. Non è un via libera per `Dev` o per una release.

## Inventario WebView

| Schermata | Elementi da verificare | Prova |
|---|---|---|
| Panoramica | Stato del piano, letture e azioni rapide | `overview-page-probe.html` + matrice |
| Monitoraggio | Hardware, Processi, Batteria: salute, flusso, storico; nessuna batteria | `monitoring-page-probe.html` + matrice |
| Piani energetici | Piano attivo, storico, Fonte (Schermo/Batteria), Mantieni attivo, Avanzate (CPU/Dispositivi/Pulizia) | `power-plans-page-probe.html` + matrice |
| Automazioni | Regole e campionamento, Profili, Gaming (Rilevamento/Regole), Programmate (Una volta/Ogni giorno) | `automations-page-probe.html` + matrice |
| Impostazioni | Generale (Finestra/Interfaccia/Scorciatoie), Aspetto, Manutenzione (Backup/Avvio/Diagnostica), Aggiornamenti (Corrente/Storico/Info) | `settings-page-probe.html` + matrice |
| Finestre e notifiche | Benvenuto (4 passi), configurazione richiesta, piani extra, aggiornamento, Novità nel pannello Storico, avviso canale, override manuale, notifiche aggiornamento e conflitto piano | `overlays-page-probe.html` |

## Windows e installer

| Superficie nativa | Evidenza automatica prevista | Collaudo manuale da completare su Windows |
|---|---|---|
| Finestra principale WPF e WebView2 | Build, UI smoke, lettura pixel/soglie barra e riaperture dalla tray | Caption, comandi finestra e tastiera; contrasto elevato e scala 150%; PC portatile/reale |
| Area di notifica, menu e sottomenu | Harness delle transizioni tray e regressioni dei contratti XAML | Aprire menu/sottomenu, verificare selezione/focus, scala e contrasto elevato |
| Finestra Programmazione spegnimento | Test .NET e controllo stili/layout/risorse | Provare navigazione e annullamento senza confermare lo spegnimento |
| Setup e aggiornamento interattivo | Test `VoltManager.Setup.Tests` e layout XAML | SetupWindow + UpdateWindow su due monitor e DPI misti; tab, scroll e selezione del log col trascinamento |
| Cinque pagine installer | WelcomePage, OptionsPage, ProgressPage, DonePage, UninstallConfirmPage | Provare nel profilo/VM di collaudo; non installare, aggiornare o disinstallare sul profilo personale |

Le finestre di sistema e l'UAC sono controlli Windows: non sono ridisegnati né simulati come successo. Le prove manuali richiedono un ambiente di collaudo autorizzato; non dare consenso al posto dell'utente.

## Esiti e limiti

- Chromium: il coordinatore ha verificato **54 esecuzioni** delle sei sonde (tre palette ufficiali × scale simulate 100/125/150%) e **960 viste/sotto-schede** (italiano, inglese, spagnolo e cinese semplificato × tre temi × 664×420, 680×460, 900×600, 1440×900 e 1920×1080). Nessun errore JS o overflow orizzontale; contenuto minimo 1856 px a 1920 px. La sonda Monitoraggio confronta l'outline con un riferimento da 2 CSS px misurato nello stesso documento, senza ridurre l'indicatore visibile né il controllo dell'ingombro.
- Runner versionato: **54/54 sonde** e **1560/1560 visite** ai 26 pannelli/dettagli, con selezione reale da tastiera, controllo principale visibile, larghezza/overflow e titolo nella fascia attesa; nessuna chiamata di scrittura nel bridge fittizio della matrice. Test Node: **310 pass, 4 skip, 0 fail** su Linux.
- Windows app/tray: [CI #75](https://github.com/Albix4563/VoltManager/actions/runs/52541818822) con build, .NET, WebView2 e transizioni tray; Claude ha verificato [cinque test STA e 977/977 .NET](https://github.com/Albix4563/VoltManager/pull/75#issuecomment-8188988961). La PR #79 ha anche [CI Windows verde](https://github.com/Albix4563/VoltManager/actions/runs/52557184290) e [sonda Overlay in Edge a 125%](https://github.com/Albix4563/VoltManager/pull/79#issuecomment-8191448956) sul suo SHA.
- Setup: [CI #73](https://github.com/Albix4563/VoltManager/actions/runs/52551865898) 317/317. Dopo la correzione della chiusura del test host STA, Claude ha ripetuto [12/12 sessioni su Windows 11](https://github.com/Albix4563/VoltManager/pull/73#issuecomment-8190621350), 315 test superati e uscita del processo in ogni sessione. Non dimostra che un blocco sia impossibile su altre macchine.
- Non sono stati verificati visivamente su hardware reale caption/comandi della finestra, menu tray e sottomenu, contrasto elevato, focus e scorciatoie native al 150%, spostamento delle finestre Setup tra due monitor e trascinamento col log espanso. Le scale Chromium non sostituiscono le verifiche di Windows su monitor fisici. Le CI citate sono relative alle PR precedenti, non certificano la CI del commit T10.

La pulizia CSS riguarda solo `vm-divider`, `vm-legacy-view`, `vm-acc-title`, `vm-acc-chevron`, `vm-acc-body` e `vm-acc-body-inner`: nessun produttore nei template HTML, nei renderer JS, né nei sorgenti C#/XAML; rimosse anche le relative regole di movimento ridotto. Restano i selettori semantici collegati a test e i selettori di compatibilità ancora referenziati dal router.

## Difetto funzionale preesistente, fuori perimetro

[Nota nella PR #77](https://github.com/Albix4563/VoltManager/pull/77#issuecomment-8189950808). Con bridge sintetico, dichiarare batteria presente e aprire **Fonte → Schermo** lasciando pendente la prima risposta `getPlanTimeouts`. Passare a **Batteria**, consegnare la risposta vecchia e tornare a **Schermo**, senza notificare cambi di piano. Sia sulla base T4 sia su `f600170` si osservano una lettura del catalogo, una dei timeout, zero scritture e il caricamento ancora visibile dopo 1,2 s. La risposta vecchia non rende visibili dati nel pannello sbagliato, ma non parte una lettura nuova. Non corretto da T10; da trattare separatamente. La matrice grafica può emettere un cambio di piano fittizio per popolare i controlli in Avanzate: non è una prova che la lettura parta da sola col catalogo caldo.

## Riproduzione

- Node 24: `node --test tests/*.test.mjs 'tests/web/**/*.test.js'`.
- Senza Playwright, dalla radice della repo eseguire `python -m http.server 8000 --bind 127.0.0.1`, poi aprire `http://127.0.0.1:8000/tests/web/` in Chromium/Edge e una delle sei pagine `*-page-probe.html` riportate sopra. Leggere `PASS` o `FAIL`; le sonde Automazioni/Overlay accettano `?theme=blue|black|white`. Non aprirle nell'app Windows.
- Runner opzionale (Python 3 con Playwright già disponibile e Chromium installato): `python tests/web/redesign-matrix.py --chromium PERCORSO_CHROMIUM`. Senza `--chromium` usa il Chromium di Playwright, se già installato. `--mode probes` e `--mode matrix` isolano le due verifiche; il server usa una porta temporanea su loopback, blocca le richieste esterne e usa solo risposte sintetiche. Non è richiesto da build, CI o app.
- Riferimenti Windows: `dotnet test tests/VoltManager.Tests -c Release`; `dotnet test tests/VoltManager.Setup.Tests -c Release`; `dotnet run --project tests/VoltManager.WindowsHarness -c Release -- --mode ui-smoke --output TestResults/ui-smoke`. Usare un ambiente isolato e seguire [la guida della prova tray](../tests/VoltManager.WindowsHarness/TrayVisualGate.md); non confermare azioni energetiche, installazioni o aggiornamenti reali.
